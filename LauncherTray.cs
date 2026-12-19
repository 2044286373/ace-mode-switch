using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace LocalAceSwitch
{
    internal static class LauncherTray
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct IconKey
        {
            public int Size;
            public IntPtr Owner;
            public uint Id;
            public Guid Guid;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        private delegate bool Visit(IntPtr window,IntPtr param);
        [DllImport("user32.dll")] private static extern bool EnumWindows(Visit visit,IntPtr param);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int size);
        [DllImport("shell32.dll",ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int Shell_NotifyIconGetRect(ref IconKey icon,out Rect bounds);

        private static string ClassName(IntPtr window)
        {
            var s = new StringBuilder(256);
            return GetClassName(window,s,s.Capacity) == 0 ? "" : s.ToString();
        }
        private static List<IntPtr> Windows(int pid)
        {
            var handles = new List<IntPtr>();
            bool ok = EnumWindows(delegate(IntPtr w,IntPtr unused) {
                int owner;
                if (GetWindowThreadProcessId(w,out owner) != 0 && owner == pid) handles.Add(w);
                return true;
            },IntPtr.Zero);
            if (!ok) handles.Clear();
            return handles;
        }
        private static int Icon(IntPtr window,uint id)
        {
            var key = new IconKey { Size=Marshal.SizeOf(typeof(IconKey)), Owner=window, Id=id };
            Rect bounds;
            return Shell_NotifyIconGetRect(ref key,out bounds);
        }

        private const string HostClass = "Electron_NotifyIconHostWindow";
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool PostMessage(IntPtr window,uint message,UIntPtr id,IntPtr notification);

        internal static IntPtr Host(int pid,out uint icon)
        {
            icon = 0;
            var hosts = Windows(pid).Where(w => ClassName(w) == HostClass).ToList();
            if (hosts.Count != 1 || IsWindowVisible(hosts[0])) return IntPtr.Zero;
            // Match the HWND and ID registered with the shell. No screen coordinates.
            for (uint id=1; id<=10; ++id)
                if (Icon(hosts[0],id) == 0)
                {
                    if (icon != 0) return IntPtr.Zero;
                    icon = id;
                }
            return icon == 0 ? IntPtr.Zero : hosts[0];
        }

        internal static bool Matches(int pid,IntPtr host,uint icon)
        {
            uint live;
            return pid>0 && host!=IntPtr.Zero && icon!=0 && Host(pid,out live)==host && live==icon;
        }

        private static bool ExitItem(AutomationElement item, int pid)
        {
            var info = item.Current;
            return info.ProcessId == pid && info.IsEnabled && !info.IsOffscreen &&
                info.ControlType == ControlType.MenuItem && IsExitName(info.Name);
        }

        internal static bool IsExitName(string name)
        {
            return name=="退出" || name=="退出登录器" || name=="退出启动器" ||
                name=="退出无畏契约登录器" || name=="Exit" || name=="Quit";
        }

        private static bool MenuWindow(IntPtr hwnd,int pid)
        {
            int owner;
            if (!IsWindowVisible(hwnd) || GetWindowThreadProcessId(hwnd,out owner)==0 || owner!=pid) return false;
            return ClassName(hwnd)=="Chrome_WidgetWin_2";
        }

        private static List<AutomationElement> ExitItems(IntPtr menu,int pid)
        {
            var root = AutomationElement.FromHandle(menu);
            if (root.Current.ProcessId != pid) throw new InvalidOperationException();
            var items = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.MenuItem));
            return items.Cast<AutomationElement>().Where(x => ExitItem(x,pid)).ToList();
        }

        // Electron's Windows notification host dispatches the tray context event.
        // See electron/shell/browser/ui/win/notify_icon_host.cc. This only opens
        // the launcher's own menu. Never send menu IDs, global keystrokes or clicks.
        internal static bool Exit(ExitTarget target,CancellationToken stop,Func<bool> verify)
        {
            int pid = target.Pid;
            if (target.Game || !target.Tray || stop.IsCancellationRequested ||
                !Matches(pid,target.Window,target.Icon)) return false;
            var all = Windows(pid);
            if (!all.Contains(target.Window)) return false;
            var before = new HashSet<IntPtr>(all.Where(IsWindowVisible));
            if (stop.IsCancellationRequested ||
                !PostMessage(target.Window,0x8001,new UIntPtr(target.Icon),new IntPtr(0x0204))) return false;
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 3000 && !stop.WaitHandle.WaitOne(120))
            {
                var menus = Windows(pid).Where(w => !before.Contains(w) && MenuWindow(w,pid)).ToList();
                if (menus.Count == 0) continue;
                if (menus.Count != 1) return false;
                IntPtr menu = menus[0];
                var exits = ExitItems(menu,pid);
                if (exits.Count == 0) continue;
                if (exits.Count != 1 || stop.IsCancellationRequested || !verify() ||
                    stop.IsCancellationRequested || timer.ElapsedMilliseconds >= 5000 ||
                    !Windows(pid).Where(w => !before.Contains(w) && MenuWindow(w,pid)).SequenceEqual(new[]{menu})) return false;
                var live = ExitItems(menu,pid);
                object action;
                if (live.Count != 1 || !Automation.Compare(exits[0],live[0]) ||
                    !live[0].TryGetCurrentPattern(InvokePattern.Pattern,out action) ||
                    !MenuWindow(menu,pid) || !ExitItem(live[0],pid) ||
                    timer.ElapsedMilliseconds >= 5000 || stop.IsCancellationRequested) return false;
                ((InvokePattern)action).Invoke();
                return true;
            }
            return false;
        }
    }
}
