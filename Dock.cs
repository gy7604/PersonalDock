using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Microsoft.Win32;
using System.Windows.Threading;
using Ellipse = System.Windows.Shapes.Ellipse;

class Dock : Window
{
    readonly StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
    readonly Border tray = new Border();
    readonly GlassShelf shelf = new GlassShelf { IsHitTestVisible=false };
    readonly List<string> pins = new List<string>();
    readonly List<string> appOrder = new List<string>();
    readonly HashSet<string> dismissedRunning = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly Border dropMark = new Border { Width=3, Background=Brushes.DeepSkyBlue, CornerRadius=new CornerRadius(1.5), Visibility=Visibility.Hidden };
    string dragging;
    readonly string settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PersonalDock", "settings.xml");
    List<Desktop.Entry> windows = new List<Desktop.Entry>();
    readonly Dictionary<string,string> targets = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer edgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
    readonly Stopwatch edgeDwell = new Stopwatch();
    readonly TranslateTransform dockMotion = new TranslateTransform();
    readonly Canvas bursts = new Canvas { IsHitTestVisible = false };
    TextBlock clock, date;
    static readonly System.Globalization.CultureInfo Korean = System.Globalization.CultureInfo.GetCultureInfo("ko-KR");
    int size = 48;
    bool light;
    bool suppressTaskbar = true;
    bool openingTrayMenu;

    Desktop.ForegroundChanged foregroundChanged;
    IntPtr foregroundHook, locationHook, dockHandle;
    bool locationUpdateQueued;
    IntPtr autoHideWindow, switcherWindow;
    bool dockRevealed=true;

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--enable-autohide")) return Desktop.AutoHide(true) ? 0 : 2;
        bool first;
        using (var mutex = new Mutex(true, "Local\\PersonalDock.Launcher" + (args.Contains("--check") ? ".Check" : ""), out first))
        {
            if (!first) return 0;
            var app = new Application();
            var dock = new Dock(args.Contains("--check"));
            if (args.Contains("--check"))
            {
                dock.Show();
                dock.UpdateLayout();
                if (dock.row.Children.Count < dock.pins.Count + 3 || dock.ActualWidth <= 0 ||
                    dock.Top + dock.ActualHeight > SystemParameters.WorkArea.Bottom) return 1;
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(dock.ActualWidth), (int)Math.Ceiling(dock.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(dock);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var file = File.Create(Path.Combine(Path.GetTempPath(), "personal-dock-preview.png"))) encoder.Save(file);
                dock.Close();
                return 0;
            }
            return app.Run(dock);
        }
    }

    Dock(bool checking)
    {
        Title = "개인 Dock";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        SourceInitialized += delegate {
            dockHandle=new WindowInteropHelper(this).Handle;
            Desktop.ExcludeFromTaskSwitcher(dockHandle);
        };
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        tray.Child = new ScrollViewer { Content = row, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        tray.Padding = new Thickness(20, 2, 20, 3);
        var stack = new Grid { RenderTransform=dockMotion };
        stack.Children.Add(shelf);
        stack.Children.Add(tray);
        stack.Children.Add(bursts);
        bursts.Children.Add(dropMark);
        AllowDrop=true;
        PreviewDragOver += HandleDrop;
        PreviewDrop += HandleDrop;
        PreviewDragLeave += delegate { dropMark.Visibility=Visibility.Hidden; };
        Content = stack;
        windows = Desktop.Windows();
        edgeTimer.Tick += delegate { UpdateAutoHide(); };
        timer.Tick += delegate {

            if (!checking && suppressTaskbar) Desktop.TaskbarVisible(false);
            if (!checking && dockRevealed) Desktop.AlignStartPanel(dockHandle);
            Poll();
        };
        Loaded += delegate {
            if (!checking) {
                Position();
                foregroundChanged = delegate(IntPtr hook,uint evt,IntPtr window,int obj,int child,uint thread,uint time) {
                    if (evt==0x800B) { // EVENT_OBJECT_LOCATIONCHANGE for the foreground window itself
                        if (obj!=0 || child!=0 || locationUpdateQueued || window!=Desktop.GetForegroundWindow()) return;
                        locationUpdateQueued=true;
                        Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(delegate {
                            locationUpdateQueued=false;
                            UpdateAutoHide();
                        }));
                        return;
                    }
                    Dispatcher.BeginInvoke(new Action(delegate {
                        UpdateAutoHide();
                        if (dockHandle!=IntPtr.Zero && dockRevealed) Desktop.AlignStartPanel(dockHandle);
                    }));
                };
                foregroundHook = Desktop.SetWinEventHook(3,3,IntPtr.Zero,foregroundChanged,0,0,0);
                locationHook = Desktop.SetWinEventHook(0x800B,0x800B,IntPtr.Zero,foregroundChanged,0,0,2);
                Desktop.AlignStartPanel(dockHandle);
                UpdateAutoHide();
                edgeTimer.Start();
            }
            if (!checking && suppressTaskbar) Desktop.TaskbarVisible(false);
            timer.Start();
        };
        Closed += delegate {
            dockHandle=IntPtr.Zero;
            edgeTimer.Stop();
            if (foregroundHook != IntPtr.Zero) Desktop.UnhookWinEvent(foregroundHook);
            if (locationHook != IntPtr.Zero) Desktop.UnhookWinEvent(locationHook);
            timer.Stop();
            if (!checking && suppressTaskbar) Desktop.TaskbarVisible(true);
        };
        LoadPins();
        Refresh();
        SizeChanged += delegate { Position(); };
        SystemParameters.StaticPropertyChanged += SystemChanged;
        Closed += delegate { SystemParameters.StaticPropertyChanged -= SystemChanged; };
    }
    void UpdateAutoHide()
    {
        if (dockHandle==IntPtr.Zero) return;
        IntPtr foreground=Desktop.GetForegroundWindow();
        if (Desktop.IsTaskSwitcher(foreground,switcherWindow)) {
            if (switcherWindow!=foreground) {
                edgeDwell.Reset();
                SetDockRevealed(false,true);
                switcherWindow=foreground;
            }
            return;
        }
        if (foreground==IntPtr.Zero && switcherWindow!=IntPtr.Zero) return;
        switcherWindow=IntPtr.Zero;
        bool wasAutoHide=autoHideWindow!=IntPtr.Zero;
        autoHideWindow=Desktop.AutoHideWindow(foreground,autoHideWindow,dockHandle);
        bool autoHide=autoHideWindow!=IntPtr.Zero;
        bool keepVisible=dockRevealed && wasAutoHide;
        bool pointerInRange=autoHide && Desktop.PointerRevealsDock(dockHandle,keepVisible);
        if (pointerInRange && !keepVisible) edgeDwell.Start();
        else edgeDwell.Reset();
        bool show=!autoHide || (pointerInRange && (keepVisible || edgeDwell.ElapsedMilliseconds>=2000)) ||
            openingTrayMenu || dragging!=null || dropMark.IsVisible ||
            row.Children.OfType<Button>().Any(b=>b.ContextMenu!=null && b.ContextMenu.IsOpen);
        if (show!=dockRevealed) SetDockRevealed(show,false);
    }

    void SetDockRevealed(bool show,bool immediate)
    {
        dockRevealed=show;
        var surface=(Grid)Content;
        double opacity=surface.Opacity, offset=dockMotion.Y;
        double target=show ? 1 : 0;
        surface.Opacity=target;
        dockMotion.Y=show ? 0 : 6;
        if (immediate || !SystemParameters.ClientAreaAnimation) {
            surface.BeginAnimation(OpacityProperty,null);
            dockMotion.BeginAnimation(TranslateTransform.YProperty,null);
            Desktop.OverlayVisible(dockHandle,show);
            return;
        }
        if (show) Desktop.OverlayVisible(dockHandle,true);
        // Reverse from the current frame when the pointer or window state changes mid-transition.
        var duration=TimeSpan.FromMilliseconds((show ? 125 : 100)*Math.Abs(target-opacity));
        var fade=new DoubleAnimation(opacity,target,duration) {
            EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut }, FillBehavior=FillBehavior.Stop
        };
        var slide=new DoubleAnimation(offset,show ? 0 : 6,duration) {
            EasingFunction=fade.EasingFunction, FillBehavior=FillBehavior.Stop
        };
        if (!show) fade.Completed+=delegate {
            if (!dockRevealed && dockHandle!=IntPtr.Zero && surface.Opacity==0) Desktop.OverlayVisible(dockHandle,false);
        };
        surface.BeginAnimation(OpacityProperty,fade);
        dockMotion.BeginAnimation(TranslateTransform.YProperty,slide);
    }

    void Position()
    {
        Rect area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Bottom - ActualHeight - 8;
    }
    void SystemChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(delegate { Refresh(); Position(); }));
    }
    void LoadPins()
    {
        if (File.Exists(settings))
        {
            try
            {
                var root = XElement.Load(settings);
                size = (int?)root.Attribute("size") ?? 48;
                if (size != 40 && size != 56) size = 48;
                suppressTaskbar = (bool?)root.Attribute("suppressTaskbar") ?? true;
                light = (bool?)root.Attribute("light") ?? false;
                pins.AddRange(root.Elements("pin").Select(x => x.Value).Where(Allowed).Distinct(StringComparer.OrdinalIgnoreCase));
                appOrder.AddRange(root.Elements("position").Select(x=>x.Value).Where(Allowed).Distinct(StringComparer.OrdinalIgnoreCase));
                return;
            }
            catch (Exception e) { MessageBox.Show("설정을 읽지 못했습니다. 기본 Dock을 엽니다.\n" + e.Message); }
        }
        pins.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        foreach (string name in new[] { "notepad.exe", "Taskmgr.exe" })
            pins.Add(Path.Combine(Environment.SystemDirectory, name));
    }

    static bool Allowed(string path)
    {
        return InstalledApp(path) || new[] { ".exe", ".lnk" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    }
    void Save()
    {
        Refresh();
        string temp = settings + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings));
            new XElement("dock", new XAttribute("size", size), new XAttribute("light", light), new XAttribute("suppressTaskbar", suppressTaskbar),
                pins.Select(p => new XElement("pin", p)), appOrder.Select(p=>new XElement("position",p))).Save(temp);
            if (File.Exists(settings)) File.Replace(temp, settings, null);
            else File.Move(temp, settings);
        }
        catch (Exception e) { MessageBox.Show("Dock 설정 저장 실패\n" + e.Message); }
    }
    static Brush ColorBrush(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }
    const string AppsFolder = @"shell:AppsFolder\";
    readonly Dictionary<string,string> appNames = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    static bool InstalledApp(string path)
    {
        return path.StartsWith(AppsFolder,StringComparison.OrdinalIgnoreCase) &&
            System.Text.RegularExpressions.Regex.IsMatch(path.Substring(AppsFolder.Length),@"^[A-Za-z0-9._-]+![A-Za-z0-9._-]+$");
    }
    string Target(string path)
    {
        bool appPin=InstalledApp(path);
        if (!appPin && !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
        string result;
        if (targets.TryGetValue(path,out result)) return result;
        try {
            result=null;
            if (!appPin) {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic shortcut = shell.CreateShortcut(path);
                try { result = shortcut.TargetPath; }
                finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(shortcut); System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); }
            }
            if (string.IsNullOrEmpty(result)) {
                dynamic explorer=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                try {
                    string id;
                    if (appPin) id=path.Substring(AppsFolder.Length);
                    else {
                        dynamic link=explorer.NameSpace(Path.GetDirectoryName(path)).ParseName(Path.GetFileName(path));
                        id=link.ExtendedProperty("System.Link.TargetParsingPath") as string;
                    }
                    if (!string.IsNullOrEmpty(id) && id.Contains("!")) {
                        dynamic app=explorer.NameSpace("shell:AppsFolder").ParseName(id);
                        if (appPin) appNames[path]=(string)app.Name;
                        string folder=app.ExtendedProperty("System.AppUserModel.PackageInstallPath");
                        var manifest=XElement.Load(Path.Combine(folder,"AppxManifest.xml"));
                        var ns=manifest.Name.Namespace;
                        var entry=manifest.Element(ns+"Applications").Elements(ns+"Application")
                            .FirstOrDefault(a=>(string)a.Attribute("Id")==id.Substring(id.IndexOf('!')+1));
                        if (entry!=null && entry.Attribute("Executable")!=null)
                            result=Path.Combine(folder,(string)entry.Attribute("Executable"));
                    }
                } finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(explorer); }
            }
        } catch { result = path; }
        return targets[path] = string.IsNullOrEmpty(result) ? path : result;
    }
    bool Matches(string path, string actual)
    {
        string target = Target(path);
        if (string.Equals(target,actual,StringComparison.OrdinalIgnoreCase)) return true;
        return string.Equals(target,Path.Combine(Environment.SystemDirectory,"notepad.exe"),StringComparison.OrdinalIgnoreCase)
            && actual.IndexOf(@"\Microsoft.WindowsNotepad_",StringComparison.OrdinalIgnoreCase)>=0
            && string.Equals(Path.GetFileName(actual),"Notepad.exe",StringComparison.OrdinalIgnoreCase);
    }
    void UpdateClock()
    {
        var now = DateTime.Now;
        clock.Text = now.ToString("HH:mm", Korean);
        date.Text = now.ToString("M월 d일 (ddd)", Korean);
    }

    void Poll()
    {
        UpdateClock();
        if (openingTrayMenu) return;
        var next = Desktop.Windows();
        bool changed = !new HashSet<string>(windows.Select(x=>x.Path),StringComparer.OrdinalIgnoreCase).SetEquals(next.Select(x=>x.Path));
        if (changed && (dragging!=null || dropMark.IsVisible || row.Children.OfType<Button>().Any(b=>b.ContextMenu!=null && b.ContextMenu.IsOpen))) return;
        windows = next;
        if (changed) dismissedRunning.IntersectWith(next.Select(w=>w.Path));
        if (changed) Refresh();
    }
    void Pop(Button button)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        Point center = button.TranslatePoint(new Point(button.ActualWidth/2, button.ActualHeight/2),bursts);
        for (int i=0; i<8; i++) {
            double angle = i*Math.PI/4, distance = size*.51;
            var dot = new Ellipse { Width = i%2==0 ? 5 : 3, Height = i%2==0 ? 5 : 3,
                Fill = i%2==0 ? Brushes.Aquamarine : Brushes.White };
            Canvas.SetLeft(dot,center.X-dot.Width/2);
            Canvas.SetTop(dot,center.Y-dot.Height/2);
            var move = new TranslateTransform();
            dot.RenderTransform = move;
            bursts.Children.Add(dot);
            var duration = TimeSpan.FromMilliseconds(340);
            move.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(Math.Cos(angle)*8,Math.Cos(angle)*distance,duration));
            move.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(Math.Sin(angle)*8,Math.Sin(angle)*distance,duration));
            var fade = new DoubleAnimation(1,0,duration);
            fade.Completed += delegate { bursts.Children.Remove(dot); };
            dot.BeginAnimation(OpacityProperty,fade);
        }
    }
    static readonly ResourceDictionary MenuStyles = LoadMenuStyles();
    static ResourceDictionary LoadMenuStyles()
    {
        using (var stream = typeof(Dock).Assembly.GetManifestResourceStream("GlassMenu.xaml"))
            return (ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream);
    }

    ContextMenu GlassMenu()
    {
        var menu = new ContextMenu();
        if (SystemParameters.HighContrast) return menu;
        menu.Style = (Style)MenuStyles["GlassMenu"];
        menu.Foreground = light ? ColorBrush("#152432") : Brushes.White;
        menu.Background = ColorBrush(light ? "#66F6FCFF" : "#6622313E");
        menu.Resources["GlassHighlight"] = ColorBrush(light ? "#26213955" : "#32FFFFFF");
        return menu;
    }

    Grid ShelfItem(FrameworkElement icon,double slotWidth,double faceWidth,TileBrush mirror)
    {
        var face=new Grid { Width=slotWidth, Height=size*1.25 };
        if (mirror!=null) {
            var shadow=new RadialGradientBrush(Color.FromArgb(105,12,19,29),Colors.Transparent);
            face.Children.Add(new Ellipse { Width=faceWidth+size*.04,Height=size*.12,Fill=shadow,
                VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,size*.82,0,0),IsHitTestVisible=false });
            mirror.Stretch=Stretch.Fill;
            mirror.RelativeTransform=new ScaleTransform(1,-1,.5,.5);
            face.Children.Add(new System.Windows.Shapes.Rectangle { Width=faceWidth,Height=size*.29,Fill=mirror,
                OpacityMask=new LinearGradientBrush(Color.FromArgb(103,255,255,255),Colors.Transparent,90),
                VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,size*.87,0,0),IsHitTestVisible=false });
        }
        double height=double.IsNaN(icon.Height) ? size*.68 : icon.Height;
        icon.Margin=new Thickness(0,size*.83-height,0,0);
        icon.VerticalAlignment=VerticalAlignment.Top;
        icon.HorizontalAlignment=HorizontalAlignment.Center;
        face.Children.Add(icon);
        return face;
    }

    void Refresh()
    {
        shelf.Light=light;
        shelf.InvalidateVisual();
        // Leave room inside the scrolling viewport for the enlarged end and top edges.
        double room=Math.Ceiling(size*.14);
        row.Margin=new Thickness(room,room,room,0);
        tray.Padding=new Thickness(20-room,2,20-room,3);
        row.Children.Clear();
        ((ScrollViewer)tray.Child).MaxWidth = Math.Max(size, SystemParameters.WorkArea.Width - 48);
        var running = windows.Select(x=>x.Path).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(x=>!dismissedRunning.Contains(x) && !pins.Any(p=>Matches(p,x))).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase);
        var visible = pins.Concat(running).ToList();
        var paths = appOrder.Where(p=>visible.Contains(p,StringComparer.OrdinalIgnoreCase))
            .Concat(visible.Except(appOrder,StringComparer.OrdinalIgnoreCase));
        foreach (string path in paths)
        {
            bool appPin=InstalledApp(path);
            if (appPin) Target(path);
            string title;
            if (!appNames.TryGetValue(path,out title)) title=Path.GetFileNameWithoutExtension(path);
            FrameworkElement icon = new TextBlock { Text = "◇", Foreground = light ? Brushes.Black : Brushes.White };
            try
            {
                using (var native = appPin ? Desktop.AppIcon(path) : System.Drawing.Icon.ExtractAssociatedIcon(path))
                {
                    var source = Imaging.CreateBitmapSourceFromHIcon(native.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    source.Freeze();
                    icon = new Image { Source = source, Width = size * .68, Height = size * .68 };
                }
            }
            catch (Exception) { /* Missing shortcuts remain removable. */ }
            bool active = windows.Any(x=>Matches(path,x.Path));
            var image=icon as Image;
            var face=ShelfItem(icon,size,size*.68,image==null ? null : new ImageBrush(image.Source));
            if (active) face.Children.Add(new Ellipse { Fill=light ? Brushes.DarkSlateGray : Brushes.Aquamarine,
                Width=4,Height=4,VerticalAlignment=VerticalAlignment.Bottom, Margin=new Thickness(0,0,0,2) });
            var button = Tile(icon, title, face);
            EnableDrag(button,path);
            button.Click += delegate {
                var open = Desktop.Windows().Where(x=>Matches(path,x.Path)).ToList();
                if (open.Count==1) { Desktop.Activate(open[0].Handle); return; }
                if (open.Count>1) {
                    var list = GlassMenu();
                    list.PlacementTarget = button;
                    foreach (var entry in open) Add(list,entry.Title,delegate { Desktop.Activate(entry.Handle); });
                    list.IsOpen=true;
                    return;
                }
                if (!pins.Contains(path)) { Poll(); return; }
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
                catch (Exception e) { MessageBox.Show(title + " 실행 실패\n" + e.Message); }
            };
            button.ContextMenu = GlassMenu();
            if (pins.Contains(path)) Add(button.ContextMenu, "Dock에서 제거", delegate { RemoveIcon(path); });
            else if (Allowed(path)) Add(button.ContextMenu,"Dock에 고정",delegate { pins.Add(path); Save(); });
            button.ContextMenuOpening += async delegate(object sender, ContextMenuEventArgs e) {
                if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift)!=0) return;
                e.Handled=true;

                if (openingTrayMenu) return;
                openingTrayMenu=true;
                Point anchor=button.PointToScreen(new Point(button.ActualWidth/2,0));
                string target=Target(path);
                try {
                    await System.Threading.Tasks.Task.Run(delegate {
                        return TrayMenu.Open(target,(int)anchor.X,(int)anchor.Y,dockHandle);
                    });
                } finally { openingTrayMenu=false; }
            };
            row.Children.Add(button);
        }
        var ink = light ? Brushes.Black : Brushes.White;
        row.Children.Add(new Border { Width=1,Height=size*.55,Background=ColorBrush("#709BAFBB"),Margin=new Thickness(5,0,6,0) });
        var gear=new Viewbox { Width=size*.68, Height=size*.68,
            Child=new TextBlock { Text="\uE713",FontFamily=new FontFamily("Segoe MDL2 Assets"),Foreground=ink } };
        var quick=Tile(gear,"빠른 설정 (Win+A)",ShelfItem(gear,size,gear.Width,new VisualBrush(gear)));
        quick.ToolTip = "빠른 설정 (Win+A) · 우클릭하면 Dock 설정";
        quick.Click += delegate { Desktop.QuickSettings(); };
        row.Children.Add(quick);
        clock=new TextBlock { FontFamily=new FontFamily("Segoe UI"),FontSize=14,FontWeight=FontWeights.SemiBold,
            Foreground=ink,TextAlignment=TextAlignment.Center };
        date=new TextBlock { FontFamily=new FontFamily("Malgun Gothic"),FontSize=11,
            Foreground=ink,TextAlignment=TextAlignment.Center };
        var lines=new StackPanel();
        lines.Children.Add(clock);
        lines.Children.Add(date);
        UpdateClock();
        row.Children.Add(new Viewbox { Child=lines, Height=size*.86, VerticalAlignment=VerticalAlignment.Bottom,
            Margin=new Thickness(4,0,4,0) });
        quick.ContextMenu = GlassMenu();
        Add(quick.ContextMenu, "앱 추가…", delegate {
            var dialog = new OpenFileDialog { Filter = "앱 또는 바로 가기|*.exe;*.lnk", Multiselect = true, DereferenceLinks = false };
            if (dialog.ShowDialog(this) == true)
            {
                foreach (var path in dialog.FileNames)
                    if (Allowed(path) && !pins.Contains(path, StringComparer.OrdinalIgnoreCase)) pins.Add(path);
                Save();
            }
        });
        Add(quick.ContextMenu, light ? "어두운 배경으로 변경" : "밝은 배경으로 변경", delegate { light = !light; Save(); });
        foreach (int choice in new[] { 40, 48, 56 })
        {
            var item = Add(quick.ContextMenu, "아이콘 크기  " + choice, delegate { size = choice; Save(); });
            item.IsChecked = size == choice;
        }
        var suppress = Add(quick.ContextMenu,"화면 아래에서 Windows 작업표시줄 표시 차단",delegate {
            suppressTaskbar = !suppressTaskbar;
            Desktop.TaskbarVisible(!suppressTaskbar);
            Save();
        });
        suppress.IsChecked = suppressTaskbar;
        var hide = Add(quick.ContextMenu,"Windows 작업표시줄 자동 숨김",delegate {
            bool wanted=!Desktop.AutoHide(null);
            if (Desktop.AutoHide(wanted)!=wanted) MessageBox.Show("작업표시줄 설정에서 자동 숨김을 변경해 주세요.");
        });
        hide.IsEnabled = !suppressTaskbar;
        quick.ContextMenu.Opened += delegate { hide.IsChecked=Desktop.AutoHide(null); };
        quick.ContextMenu.Items.Add(new Separator());
        Add(quick.ContextMenu, "Dock 종료", Close);
    }
    void RemoveIcon(string path)
    {
        foreach (var window in windows.Where(w=>Matches(path,w.Path))) dismissedRunning.Add(window.Path);
        pins.Remove(path);
        appOrder.Remove(path);
        Save();
    }

    void EnableDrag(Button button,string path)
    {
        button.Tag=path;
        Point? pressed=null;
        bool desktopRelease=false;
        button.QueryContinueDrag += (sender,e) => {
            if (!e.EscapePressed && e.KeyStates==DragDropKeyStates.None && Desktop.PointerOnDesktop()) {
                desktopRelease=true;
                // Finish locally so Explorer never receives a file or shortcut.
                e.Action=DragAction.Cancel;
                e.Handled=true;
            }
        };
        button.GiveFeedback += (sender,e) => {
            if (e.Effects==DragDropEffects.None && Desktop.PointerOnDesktop()) {
                e.UseDefaultCursors=false;
                System.Windows.Input.Mouse.SetCursor(System.Windows.Input.Cursors.Arrow);
                e.Handled=true;
            }
        };
        button.PreviewMouseLeftButtonDown += (sender,e) => pressed=e.GetPosition(this);
        button.PreviewMouseLeftButtonUp += delegate { pressed=null; };
        button.PreviewMouseMove += (sender,e) => {
            if (!pressed.HasValue || !button.IsMouseCaptured || e.LeftButton!=System.Windows.Input.MouseButtonState.Pressed) return;
            Vector distance=e.GetPosition(this)-pressed.Value;
            if (Math.Abs(distance.X)<SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(distance.Y)<SystemParameters.MinimumVerticalDragDistance) return;
            pressed=null;
            button.ReleaseMouseCapture();
            dragging=path;
            desktopRelease=false;
            try { DragDrop.DoDragDrop(button,new DataObject("PersonalDock.Reorder",path),DragDropEffects.Move); }
            finally { dragging=null; dropMark.Visibility=Visibility.Hidden; }
            if (desktopRelease) RemoveIcon(path);
        };
    }

    void HandleDrop(object sender,DragEventArgs e)
    {
        bool commit=e.RoutedEvent==DragDrop.PreviewDropEvent;
        e.Handled=true;
        e.Effects=DragDropEffects.None;
        dropMark.Visibility=Visibility.Hidden;
        bool internalMove=dragging!=null && e.Data.GetDataPresent("PersonalDock.Reorder",false);
        string[] files=internalMove ? new[] {dragging} : null;
        if (!internalMove && e.Data.GetDataPresent(DataFormats.FileDrop,false))
            files=e.Data.GetData(DataFormats.FileDrop,false) as string[];
        if (files==null) return;
        var moved=internalMove ? files.ToList() : files.Where(p=>!string.IsNullOrEmpty(p) && Allowed(p) &&
            (!commit || File.Exists(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (moved.Count==0) return;
        DragDropEffects effect=internalMove ? DragDropEffects.Move :
            ((e.AllowedEffects & DragDropEffects.Link)!=0 ? DragDropEffects.Link : DragDropEffects.Copy);
        if ((e.AllowedEffects & effect)==0) return;
        e.Effects=effect;

        row.UpdateLayout();
        var tiles=row.Children.OfType<Button>().Where(b=>b.Tag is string).ToList();
        double x=e.GetPosition(row).X;
        int slot=tiles.TakeWhile(b=>x>=b.TranslatePoint(new Point(b.ActualWidth/2,0),row).X).Count();
        if (!commit) {
            double edge=slot<tiles.Count ? tiles[slot].TranslatePoint(new Point(),row).X :
                (tiles.Count==0 ? 0 : tiles.Last().TranslatePoint(new Point(tiles.Last().ActualWidth,0),row).X);
            Point mark=row.TranslatePoint(new Point(edge,4),bursts);
            Canvas.SetLeft(dropMark,mark.X-1.5);
            Canvas.SetTop(dropMark,mark.Y);
            dropMark.Height=Math.Max(6,row.ActualHeight-8);
            dropMark.Visibility=Visibility.Visible;
            return;
        }
        var before=tiles.Select(b=>(string)b.Tag).ToList();
        string next=before.Skip(slot).FirstOrDefault(p=>!moved.Contains(p,StringComparer.OrdinalIgnoreCase));
        var order=appOrder.Concat(before).Distinct(StringComparer.OrdinalIgnoreCase)
            .Except(moved,StringComparer.OrdinalIgnoreCase).ToList();
        order.InsertRange(next==null ? order.Count : order.FindIndex(p=>string.Equals(p,next,StringComparison.OrdinalIgnoreCase)),moved);
        appOrder.Clear();
        appOrder.AddRange(order);
        if (!internalMove) pins.AddRange(moved.Except(pins,StringComparer.OrdinalIgnoreCase).ToList());
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(Save));
    }

    static MenuItem Add(ContextMenu menu, string label, Action action)
    {
        var item = new MenuItem { Header = label };
        item.Click += delegate { action(); };
        menu.Items.Add(item);
        return item;
    }
    Button Tile(FrameworkElement icon, string title, FrameworkElement content=null)
    {
        var button = new Button { Width = size, Height = content==null ? size : content.Height, ToolTip = title, Content = content ?? icon, Cursor = System.Windows.Input.Cursors.Hand };
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var hit = new FrameworkElementFactory(typeof(Border));
        hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        hit.AppendChild(presenter);
        button.Template = new ControlTemplate(typeof(Button)) { VisualTree = hit };
        var scale = new ScaleTransform();
        icon.RenderTransform = scale;
        icon.RenderTransformOrigin = new Point(.5, .5);
        Action animate = delegate {
            bool enlarged=button.IsMouseOver || button.IsKeyboardFocused;
            double target = enlarged ? 1.8 : 1;
            Panel.SetZIndex(button,enlarged ? 1 : 0);
            var anim = new DoubleAnimation(scale.ScaleX,target, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 120 : 0)) { FillBehavior=FillBehavior.Stop };
            scale.ScaleX=scale.ScaleY=target;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        };
        button.MouseEnter += delegate { animate(); };
        button.MouseLeave += delegate { animate(); };
        button.IsKeyboardFocusedChanged += delegate { animate(); };
        button.Click += delegate {
            Pop(button);
            if (!SystemParameters.ClientAreaAnimation) return;
            var bounce = new DoubleAnimationUsingKeyFrames { FillBehavior=FillBehavior.Stop };
            bounce.KeyFrames.Add(new LinearDoubleKeyFrame(.84,TimeSpan.FromMilliseconds(45)));
            bounce.KeyFrames.Add(new LinearDoubleKeyFrame(1.24,TimeSpan.FromMilliseconds(125)));
            bounce.KeyFrames.Add(new LinearDoubleKeyFrame((double)scale.GetAnimationBaseValue(ScaleTransform.ScaleXProperty),TimeSpan.FromMilliseconds(240)));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,bounce);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,bounce);
        };
        return button;
    }
}











