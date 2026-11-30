using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

internal static class Desktop
{
    internal sealed class Entry
    {
        internal IntPtr Handle;
        internal string Title, Path;
    }
    delegate bool Visitor(IntPtr window, IntPtr arg);
    [DllImport("user32")] static extern bool EnumWindows(Visitor visitor, IntPtr arg);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr w, uint cmd);
    [DllImport("user32", EntryPoint="GetWindowLongW")] static extern int Style(IntPtr w, int index);
    [DllImport("user32", EntryPoint="SetWindowLongW")] static extern int SetStyle(IntPtr w,int index,int value);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr w,StringBuilder title,int length);
    [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr w,StringBuilder title,int length);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr w,out int pid);
    [DllImport("kernel32")] static extern IntPtr OpenProcess(int access,bool inherit,int pid);
    [DllImport("kernel32", CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr proc,int flags,StringBuilder text,ref int count);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr w,int attr,out int val,int size);
    [DllImport("user32")] static extern bool IsIconic(IntPtr w);
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr w);
    [DllImport("user32")] static extern bool ShowWindowAsync(IntPtr w,int cmd);
    [DllImport("user32")] static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
    static readonly int OwnPid = Process.GetCurrentProcess().Id;

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct ShellFileInfo {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] public string TypeName;
    }
    [DllImport("shell32",CharSet=CharSet.Unicode)] static extern int SHParseDisplayName(string name,IntPtr context,out IntPtr id,uint mask,out uint attributes);
    [DllImport("shell32",CharSet=CharSet.Unicode)] static extern IntPtr SHGetFileInfo(IntPtr id,uint attributes,out ShellFileInfo info,uint size,uint flags);
    [DllImport("user32")] static extern bool DestroyIcon(IntPtr icon);
    internal static System.Drawing.Icon AppIcon(string shellName)
    {
        uint attrs;
        IntPtr id;
        Marshal.ThrowExceptionForHR(SHParseDisplayName(shellName,IntPtr.Zero,out id,0,out attrs));
        try {
            ShellFileInfo info;
            if(SHGetFileInfo(id,0,out info,(uint)Marshal.SizeOf(typeof(ShellFileInfo)),0x108)==IntPtr.Zero || info.Icon==IntPtr.Zero)
                throw new InvalidOperationException("앱 아이콘을 읽을 수 없습니다.");
            try { return (System.Drawing.Icon)System.Drawing.Icon.FromHandle(info.Icon).Clone(); }
            finally { DestroyIcon(info.Icon); }
        } finally { Marshal.FreeCoTaskMem(id); }
    }

    struct ScreenPoint { public int X,Y; }
    [DllImport("user32")] static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(ScreenPoint point);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr window,uint kind);
    [DllImport("user32")] static extern IntPtr GetShellWindow();

    internal static bool PointerOnDesktop()
    {
        ScreenPoint point;
        if (!GetCursorPos(out point)) return false;
        IntPtr root=GetAncestor(WindowFromPoint(point),2); // GA_ROOT
        IntPtr shell=GetShellWindow();
        if (root==IntPtr.Zero || shell==IntPtr.Zero) return false;
        if (root==shell) return true;
        var cls=new StringBuilder(32);
        GetClassName(root,cls,cls.Capacity);
        int pid,shellPid;
        GetWindowThreadProcessId(root,out pid);
        GetWindowThreadProcessId(shell,out shellPid);
        return cls.ToString()=="WorkerW" && pid==shellPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WindowRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr window,out WindowRect rect);
    [DllImport("user32")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern bool IsZoomed(IntPtr window);
    [DllImport("user32")] static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int cx,int cy,uint flags);
    internal delegate void ForegroundChanged(IntPtr hook,uint evt,IntPtr window,int obj,int child,uint thread,uint time);
    [DllImport("user32")] internal static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,ForegroundChanged handler,uint pid,uint thread,uint flags);
    [DllImport("user32")] internal static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32")] static extern short GetAsyncKeyState(int key);

    internal static bool IsTaskSwitcher(IntPtr window,IntPtr previousSwitcher)
    {
        if (window==IntPtr.Zero) return false;
        var cls=new StringBuilder(64);
        GetClassName(window,cls,cls.Capacity);
        switch (cls.ToString()) {
            case "XamlExplorerHostIslandWindow":
                // Explorer reuses this class. Recognize Alt entry, then track this switcher
                // until focus returns to an app (including the latched Ctrl+Alt+Tab UI).
                if (window!=previousSwitcher && GetAsyncKeyState(0x12)>=0) return false;
                break;
            case "MultitaskingViewFrame": case "TaskSwitcherWnd": case "#32771": break;
            default: return false;
        }
        int owner,shell;
        GetWindowThreadProcessId(window,out owner);
        GetWindowThreadProcessId(GetShellWindow(),out shell);
        return owner!=0 && owner==shell;
    }

    internal static IntPtr AutoHideWindow(IntPtr window, IntPtr previous, IntPtr dock)
    {
        int pid;
        GetWindowThreadProcessId(window,out pid);
        // Keep tracking the underlying app while interacting with the Dock or its menus.
        if (window==IntPtr.Zero || pid==OwnPid) window=previous;
        WindowRect bounds;
        if (window==IntPtr.Zero || !IsWindowVisible(window) || IsIconic(window) ||
            MonitorFromWindow(window,0)!=MonitorFromWindow(dock,0)) return IntPtr.Zero;
        if (!IsZoomed(window) && (!GetWindowRect(window,out bounds) || bounds.Left>0 || bounds.Top>0 ||
            bounds.Right<GetSystemMetrics(0) || bounds.Bottom<GetSystemMetrics(1))) return IntPtr.Zero;
        var cls=new StringBuilder(64);
        GetClassName(window,cls,cls.Capacity);
        switch (cls.ToString()) {
            case "Progman": case "WorkerW": case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd":
                return IntPtr.Zero;
        }
        return window;
    }

    internal static bool PointerRevealsDock(IntPtr dock,bool revealed)
    {
        ScreenPoint p;
        WindowRect bar;
        if (!GetCursorPos(out p) || !GetWindowRect(dock,out bar)) return false;
        int bottom=GetSystemMetrics(1);
        if (p.X<0 || p.X>=GetSystemMetrics(0) || p.Y>=bottom) return false;
        return p.Y>=bottom-2 || (revealed && p.X>=bar.Left && p.X<bar.Right && p.Y>=bar.Top);
    }

    internal static void OverlayVisible(IntPtr dock,bool visible)
    {
        if (visible) SetWindowPos(dock,new IntPtr(-1),0,0,0,0,0x0053); // show on top without activating
        else ShowWindow(dock,0);
    }

    internal static void ExcludeFromTaskSwitcher(IntPtr dock)
    {
        const int extendedStyle=-20, toolWindow=0x80, appWindow=0x40000;
        SetStyle(dock,extendedStyle,(Style(dock,extendedStyle) | toolWindow) & ~appWindow);
    }

    internal static void AlignStartPanel(IntPtr dock)
    {
        WindowRect bar;
        if (!GetWindowRect(dock,out bar)) return;
        // Search can hold focus while the separate Start surface is still visible.
        IntPtr panel = IntPtr.Zero;
        while ((panel = FindWindowEx(IntPtr.Zero,panel,"Windows.UI.Core.CoreWindow",null)) != IntPtr.Zero)
            AlignShellWindow(panel,bar);
    }

    static void AlignShellWindow(IntPtr panel, WindowRect bar)
    {
        int cloaked;
        WindowRect menu;
        if (!IsWindowVisible(panel) || (DwmGetWindowAttribute(panel,14,out cloaked,4)==0 && cloaked!=0) ||
            !GetWindowRect(panel,out menu) ||
            menu.Right <= bar.Left || menu.Left >= bar.Right || menu.Bottom <= bar.Top || menu.Top >= bar.Bottom) return;
        int pid;
        GetWindowThreadProcessId(panel,out pid);
        try {
            using (var process = Process.GetProcessById(pid)) {
                string name = process.ProcessName;
                if (name != "StartMenuExperienceHost" && name != "SearchHost") return;
            }
        } catch (ArgumentException) { return; }
        // Preserve size, stacking order and keyboard focus as the shell panel opens.
        SetWindowPos(panel,IntPtr.Zero,menu.Left,menu.Top + bar.Top - menu.Bottom,0,0,0x0015);
    }

    internal static List<Entry> Windows()
    {
        var result = new List<Entry>();
        EnumWindows(delegate(IntPtr w,IntPtr unused) {
            int ext = Style(w,-20), cloaked;
            if (!IsWindowVisible(w) || (ext & 0x80) != 0 ||
                (GetWindow(w,4) != IntPtr.Zero && (ext & 0x40000) == 0) ||
                (DwmGetWindowAttribute(w,14,out cloaked,4) == 0 && cloaked != 0)) return true;
            int pid;
            GetWindowThreadProcessId(w,out pid);
            if (pid == OwnPid) return true;
            var title = new StringBuilder(1024);
            if (GetWindowText(w,title,title.Capacity) == 0) return true;
            var cls = new StringBuilder(128);
            GetClassName(w,cls,cls.Capacity);
            if (cls.ToString()=="Progman" || cls.ToString()=="WorkerW") return true;
            if (cls.ToString()=="ApplicationFrameWindow") {
                IntPtr content=FindWindowEx(w,IntPtr.Zero,"Windows.UI.Core.CoreWindow",null);
                if (content!=IntPtr.Zero) GetWindowThreadProcessId(content,out pid);
            }
            result.Add(new Entry { Handle=w, Title=title.ToString(), Path=ProcessPath(pid) ?? "@"+pid });
            return true;
        },IntPtr.Zero);
        return result;
    }
    internal static string ProcessPath(int pid)
    {
        IntPtr process=OpenProcess(0x1000,false,pid);
        if(process==IntPtr.Zero) return null;
        try {
            var path=new StringBuilder(32768);
            int length=path.Capacity;
            return QueryFullProcessImageName(process,0,path,ref length) ? path.ToString() : null;
        } finally { CloseHandle(process); }
    }
    internal static void Activate(IntPtr w)
    {
        if (IsIconic(w)) ShowWindowAsync(w,9);
        SetForegroundWindow(w);
    }
    internal static void QuickSettings()
    {
        keybd_event(0x5b,0,0,UIntPtr.Zero);
        keybd_event(0x41,0,0,UIntPtr.Zero);
        keybd_event(0x41,0,2,UIntPtr.Zero);
        keybd_event(0x5b,0,2,UIntPtr.Zero);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct AppBar { public int size; public IntPtr window; public uint message, edge; public int left,top,right,bottom; public IntPtr flags; }
    [DllImport("shell32")] static extern UIntPtr SHAppBarMessage(uint message,ref AppBar data);
    [DllImport("user32")] static extern int GetSystemMetrics(int index);
    [DllImport("user32", CharSet=CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string className,string title);
    [DllImport("user32")] static extern bool ShowWindow(IntPtr window,int command);

    internal static void TaskbarVisible(bool visible)
    {
        foreach (string name in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            IntPtr window = IntPtr.Zero;
            while ((window=FindWindowEx(IntPtr.Zero,window,name,null))!=IntPtr.Zero)
                if (IsWindowVisible(window)!=visible) ShowWindow(window,visible ? 8 : 0);
        }
    }
    internal static bool AutoHide(bool? enable)
    {
        var data = new AppBar { size = Marshal.SizeOf(typeof(AppBar)) };
        long state = (long)SHAppBarMessage(4,ref data).ToUInt64();
        if (enable.HasValue && ((state & 1)!=0)!=enable.Value)
        {
            data.flags = new IntPtr(enable.Value ? state | 1 : state & ~1L);
            SHAppBarMessage(10,ref data);
            return AutoHide(null);
        }
        return (state & 1)!=0;
    }
}



