using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // This adapter can only re-register a previously captured, missing,
    // demand-start entry. There are no start, stop, delete, ACL or edit calls.
    internal sealed class RegistrationWindows : IRegistrationSource
    {
        private const string Root = @"SYSTEM\CurrentControlSet\Services";
        private const int Connect = 1, Create = 2, QueryStatus = 4;
        private const int DoesNotExist = 1060, AlreadyExists = 1073, DuplicateDisplay = 1078;
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr OpenSCManager(string machine,string database,int rights);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr OpenService(IntPtr manager,string name,int rights);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr CreateService(IntPtr manager,string name,string display,int rights,
            int type,int start,int error,string path,string group,IntPtr tag,string dependencies,string account,string password);
        [DllImport("advapi32.dll")]
        private static extern bool CloseServiceHandle(IntPtr handle);

        public string[] Candidates()
        {
            return new SystemStore().ComponentNames().Where(RegistrationEntry.Candidate)
                .OrderBy(s=>s,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        private static bool Held(string name)
        {
            return PausePlan.Load(new SystemStore().Read(PausePlan.Record)).ContainsKey(name);
        }
        private static bool Missing(RegistrationEntry r)
        {
            if (!r.Valid()) return false;
            // An inaccessible folder, link or a newly returned binary is not evidence of a stale entry.
            try
            {
                for (var parent = Directory.GetParent(r.FilePath); parent != null; parent=parent.Parent)
                    BackupCatalog.CheckPath(parent.FullName,true);
                return PausePlan.ConfirmedMissing(r.FilePath);
            }
            catch (Exception) { return false; }
        }
        public RegistrationEntry Capture(string name)
        {
            if (!RegistrationEntry.Candidate(name) || Held(name)) return null;
            using (var key = Registry.LocalMachine.OpenSubKey(Root + "\\" + name))
            using (var service = new ServiceController(name))
            {
                var r = RegistrationEntry.Read(name,key);
                if (r == null || !Missing(r) || service.Status != ServiceControllerStatus.Stopped) return null;
                return r;
            }
        }
        public string Skip(RegistrationEntry r)
        {
            if (r == null || !r.Valid()) return "登记不在支持范围";
            using (var key = Registry.LocalMachine.OpenSubKey(Root + "\\" + r.Name))
                if (key != null) return "已有登记，保留当前版本";
            if (Held(r.Name)) return "当前模式仍保存着这项配置";
            if (!Missing(r)) return "驱动文件已出现或路径无法确认，请用官方客户端核对";
            var manager = OpenSCManager(null,null,Connect);
            if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var svc = OpenService(manager,r.Name,QueryStatus);
                if (svc == IntPtr.Zero)
                    return Marshal.GetLastWin32Error() == DoesNotExist ? null : "无法确认服务状态";
                CloseServiceHandle(svc);
                return "系统已登记该服务，保留现状";
            }
            finally { CloseServiceHandle(manager); }
        }
        public string Block()
        {
            var info = ComponentReport.Inspect();
            if (info.GameActive) return "请先正常退出游戏和启动器，再预览恢复。";
            if (info.Unknown) return "部分组件状态无法确认。请退出游戏和启动器，刷新后再试。";
            return null;
        }
        public string Restore(RegistrationEntry r)
        {
            var manager = OpenSCManager(null,null,Connect | Create);
            if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                string skip = Skip(r);
                if (skip != null) return skip;
                string title = r.Values.DisplayName.Data;
                var handle = CreateService(manager,r.Name,title,QueryStatus,1,3,1,
                    r.Values.ImagePath.Data,null,IntPtr.Zero,null,null,null);
                int code = handle == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
                // Older versions of the same component can share a display label.
                // Windows requires a unique one. Never rename the existing registration.
                if (code == DuplicateDisplay && !String.Equals(title,r.Name,StringComparison.OrdinalIgnoreCase))
                {
                    skip = Skip(r);
                    if (skip != null) return skip;
                    title = r.Name;
                    handle = CreateService(manager,r.Name,title,QueryStatus,1,3,1,
                        r.Values.ImagePath.Data,null,IntPtr.Zero,null,null,null);
                    code = handle == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
                }
                if (handle == IntPtr.Zero)
                {
                    if (code == AlreadyExists) return "已有新登记，未覆盖";
                    throw new Win32Exception(code);
                }
                try
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(Root + "\\" + r.Name))
                    using (var service = new ServiceController(r.Name))
                    {
                        if (key == null || !Object.Equals(key.GetValue("Type"),1) ||
                            service.Status != ServiceControllerStatus.Stopped ||
                            !String.Equals(service.DisplayName,title,StringComparison.OrdinalIgnoreCase) ||
                            !Object.Equals(key.GetValue("Start"),3) || !Object.Equals(key.GetValue("ErrorControl"),1) ||
                            !String.Equals(PausePlan.Resolve(r.Name,1,key.GetValue("ImagePath",null,
                                RegistryValueOptions.DoNotExpandEnvironmentNames) as string),r.FilePath,
                                StringComparison.OrdinalIgnoreCase)) return "已登记，回读不一致，请核对";
                    }
                    return null;
                }
                catch (Exception) { return "已登记，回读失败，请核对"; }
                finally { CloseServiceHandle(handle); }
            }
            finally { CloseServiceHandle(manager); }
        }
    }
}
