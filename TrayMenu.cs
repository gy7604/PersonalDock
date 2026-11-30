using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

internal static class TrayMenu
{
    delegate bool Visitor(IntPtr window,IntPtr unused);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,string title);
    [DllImport("user32")] static extern bool EnumWindows(Visitor visit,IntPtr unused);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr w,out int pid);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr w,StringBuilder value,int capacity);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr w,out Rect rect);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr w);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr w,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32")] static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
    [DllImport("user32")] static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] static extern bool GetClipCursor(out Rect rect);
    [DllImport("user32")] static extern bool ClipCursor(ref Rect rect);
    [DllImport("user32",EntryPoint="ClipCursor")] static extern bool ReleaseCursorClip(IntPtr unused);
    [DllImport("user32")] static extern int GetSystemMetrics(int index);
    [DllImport("user32")] static extern IntPtr MonitorFromPoint(Point point,uint flags);
    [DllImport("user32")] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    struct Rect { public int Left,Top,Right,Bottom; }
    struct Point { public int X,Y; }
    struct MonitorInfo { public int Size; public Rect Bounds,Work; public int Flags; }

    static void RequestContextMenu()
    {
        // Explorer moves the pointer to the tray icon when it processes the Apps key release.
        // Limit only that handoff; menu detection and interaction run with the normal cursor.
        Point cursor;
        Rect previous;
        if(!GetClipCursor(out previous) || !GetCursorPos(out cursor)) return;
        var hold=new Rect{Left=cursor.X,Top=cursor.Y,Right=cursor.X+1,Bottom=cursor.Y+1};
        bool held=ClipCursor(ref hold);
        try {
            keybd_event(0x5d,0,0,UIntPtr.Zero);
            keybd_event(0x5d,0,2,UIntPtr.Zero);
            if(held) Thread.Sleep(80);
        } finally {
            Rect current;
            if(held && GetClipCursor(out current) && current.Equals(hold)) {
                int left=GetSystemMetrics(76),top=GetSystemMetrics(77);
                if(previous.Left==left && previous.Top==top && previous.Right==left+GetSystemMetrics(78) &&
                    previous.Bottom==top+GetSystemMetrics(79)) ReleaseCursorClip(IntPtr.Zero);
                else ClipCursor(ref previous);
            }
        }
    }

    static AutomationElement FindIcon(HashSet<string> names,out IntPtr root)
    {
        root=IntPtr.Zero;
        AutomationElement result=null;
        var condition=new PropertyCondition(AutomationElement.AutomationIdProperty,"NotifyItemIcon");
        foreach(string cls in new[]{"Shell_TrayWnd","TopLevelWindowForOverflowXamlIsland"})
        {
            IntPtr window=FindWindowEx(IntPtr.Zero,IntPtr.Zero,cls,null);
            if(window==IntPtr.Zero) continue;
            // The XAML bridge exposes realized icons even when Explorer hides the parent.
            IntPtr bridge=FindWindowEx(window,IntPtr.Zero,"Windows.UI.Composition.DesktopWindowContentBridge",null);
            var element=AutomationElement.FromHandle(bridge==IntPtr.Zero ? window : bridge);
            foreach(AutomationElement icon in element.FindAll(TreeScope.Descendants,condition))
            {
                if(!names.Contains(icon.Current.Name.Trim().Split('\r','\n')[0].Trim())) continue;
                if(result!=null) return null;
                result=icon;
                root=window;
            }
        }
        return result;
    }

    static HashSet<IntPtr> Menus(HashSet<int> owners)
    {
        var found=new HashSet<IntPtr>();
        EnumWindows(delegate(IntPtr w,IntPtr unused){
            if(!IsWindowVisible(w)) return true;
            int pid;
            GetWindowThreadProcessId(w,out pid);
            if(!owners.Contains(pid)) return true;
            var cls=new StringBuilder(128);
            GetClassName(w,cls,cls.Capacity);
            string name=cls.ToString();
            if(name=="#32768" || name.StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal) ||
                name.StartsWith("WindowsForms10.",StringComparison.Ordinal) || name.StartsWith("Qt",StringComparison.Ordinal) ||
                name=="Xaml_WindowedPopupClass" || name=="Popup" || name.StartsWith("HwndWrapper[",StringComparison.Ordinal)) found.Add(w);
            return true;
        },IntPtr.Zero);
        return found;
    }

    internal static bool Open(string path,int x,int y,IntPtr dock)
    {
        if(!File.Exists(path)) return false;
        IntPtr tray=IntPtr.Zero;
        try {
            var owners=new HashSet<int>();
            string executable=Path.GetFileNameWithoutExtension(path);
            foreach(var app in Process.GetProcessesByName(executable)) using(app) {
                if(string.Equals(Desktop.ProcessPath(app.Id),path,StringComparison.OrdinalIgnoreCase)) owners.Add(app.Id);
            }
            if(owners.Count==0) return false;
            var file=FileVersionInfo.GetVersionInfo(path);
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase){executable,file.ProductName,file.FileDescription};
            var icon=FindIcon(names,out tray);
            if(icon==null) return false;
            var before=Menus(owners);
            icon.SetFocus();
            for(int i=0;i<8 && !icon.Current.HasKeyboardFocus;i++) Thread.Sleep(25);
            if(!Automation.Compare(icon,AutomationElement.FocusedElement)) return false;
            RequestContextMenu();
            for(int i=0;i<24;i++) {
                Thread.Sleep(45);
                foreach(IntPtr menu in Menus(owners)) {
                    Rect rect;
                    if(before.Contains(menu) || !GetWindowRect(menu,out rect)) continue;
                    int width=rect.Right-rect.Left, height=rect.Bottom-rect.Top;
                    if(width<60 || height<30) continue;
                    var monitor=new MonitorInfo{Size=Marshal.SizeOf(typeof(MonitorInfo))};
                    if(GetMonitorInfo(MonitorFromPoint(new Point{X=x,Y=y},2),ref monitor)) {
                        int left=Math.Max(monitor.Work.Left,Math.Min(x,monitor.Work.Right-width));
                        int top=Math.Max(monitor.Work.Top,Math.Min(y-height,monitor.Work.Bottom-height));
                        SetWindowPos(menu,IntPtr.Zero,left,top,0,0,0x15);
                    }
                    return true;
                }
            }
        }
        catch(ElementNotAvailableException) { }
        catch(InvalidOperationException) { }
        catch(COMException) { }
        catch(Win32Exception) { }
        catch(IOException) { }
        finally {
            if(tray!=IntPtr.Zero && GetForegroundWindow()==tray) SetForegroundWindow(dock);
        }
        return false;
    }
}
