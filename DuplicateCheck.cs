using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace LocalAceSwitch
{
    internal sealed class DuplicateReport
    {
        internal string Summary, Detail;
        internal bool Warning;
        internal List<string> Evidence = new List<string>();
    }

    // Inventory only. Never open a device, load a binary, query a driver or run an uninstall command.
    internal static class DuplicateCheck
    {
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        private const string Apps = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string Services = @"SYSTEM\CurrentControlSet\Services\";

        internal sealed class Folder
        {
            internal string Path;
            internal bool Missing, Unknown;
            internal readonly HashSet<string> Sources = new HashSet<string>(Same);
            internal readonly HashSet<string> Records = new HashSet<string>(Same);
            internal readonly HashSet<string> Files = new HashSet<string>(Same);
            internal bool Complete
            {
                get
                {
                    // A setup payload alone, versioned .sys files and shared Windows drivers do not qualify.
                    return !Missing && !Unknown && Files.Count >= 2 &&
                        (Files.Contains("ACE-BOOT.sys") || Files.Contains("ACE-Tray.exe") || Files.Contains("Uninstaller.exe"));
                }
            }
        }

        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file,StringBuilder output,uint size,uint flags);

        private static string DirectoryIdentity(string path)
        {
            // OPEN_EXISTING, zero desired access, share read/write/delete, directory handles only.
            using (var h = CreateFile(path,0,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                var buffer = new StringBuilder(1024);
                uint count = GetFinalPathNameByHandle(h,buffer,(uint)buffer.Capacity,0);
                if (count == 0 || count >= buffer.Capacity) return null;
                string name = buffer.ToString();
                return name.StartsWith(@"\\?\",StringComparison.Ordinal) ? name.Substring(4) : name;
            }
        }

        private static string Read(RegistryKey key, string name)
        {
            if (key == null) return null;
            string value = key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            return String.IsNullOrWhiteSpace(value) ? null : Environment.ExpandEnvironmentVariables(value.Trim());
        }

        internal static string FromCommand(string command, params string[] names)
        {
            if (String.IsNullOrWhiteSpace(command)) return null;
            string text = command.Trim();
            if (text.StartsWith("\""))
            {
                int end = text.IndexOf('"',1);
                if (end < 2) return null;
                text = text.Substring(1,end-1);
            }
            if (text.StartsWith(@"\??\",StringComparison.Ordinal)) text = text.Substring(4);
            foreach (string name in names)
            {
                int i = text.IndexOf("\\" + name,StringComparison.OrdinalIgnoreCase);
                if (i < 3) continue;
                int end = i + name.Length + 1;
                if (end == text.Length || Char.IsWhiteSpace(text[end])) return text.Substring(0,i);
            }
            return null;
        }

        private sealed class Inventory
        {
            internal readonly Dictionary<string,Folder> Roots = new Dictionary<string,Folder>(Same);
            internal readonly HashSet<string> Unknown = new HashSet<string>(Same);

            internal void Add(string raw,string source,string record = null,bool standard = false)
            {
                if (String.IsNullOrEmpty(raw)) { Unknown.Add(source); return; }
                try
                {
                    string path = raw.Trim().Trim('"').Replace('/','\\').TrimEnd('\\');
                    if (path.Length < 4 || path.Length > 240 || !Char.IsLetter(path[0]) || path[1] != ':' ||
                        path[2] != '\\' || path.IndexOf(':',2) >= 0 || new DriveInfo(path.Substring(0,3)).DriveType != DriveType.Fixed)
                    { Unknown.Add(source); return; }
                    path = Path.GetFullPath(path).TrimEnd('\\');
                    if (path.Length < 4) { Unknown.Add(source); return; }
                    string current = path.Substring(0,3);
                    bool missing = false;
                    foreach (string part in path.Substring(3).Split('\\'))
                    {
                        current = Path.Combine(current,part);
                        FileAttributes flags;
                        try { flags = File.GetAttributes(current); }
                        catch (FileNotFoundException) { missing = true; break; }
                        catch (DirectoryNotFoundException) { missing = true; break; }
                        if ((flags & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Directory)) != FileAttributes.Directory)
                        { Unknown.Add(source + "　" + path); return; }
                    }
                    if (missing && standard) return;
                    string identity = missing ? path : DirectoryIdentity(path);
                    if (identity == null) { Unknown.Add(source + "　" + path); return; }
                    Folder folder;
                    if (!Roots.TryGetValue(identity,out folder))
                    {
                        folder = new Folder { Path = identity, Missing = missing };
                        Roots.Add(identity,folder);
                        if (!missing)
                            foreach (string name in new[] { "ACE-BOOT.sys","ACE-Tray.exe","ACE-Service64.exe","Uninstaller.exe" })
                            {
                                try
                                {
                                    var flags = File.GetAttributes(Path.Combine(path,name));
                                    if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0)
                                        folder.Files.Add(name);
                                    else folder.Unknown = true;
                                }
                                catch (FileNotFoundException) { }
                                catch (DirectoryNotFoundException) { }
                                catch (Exception) { folder.Unknown = true; }
                            }
                    }
                    folder.Sources.Add(source);
                    if (record != null) folder.Records.Add(record);
                }
                catch (Exception) { Unknown.Add(source); }
            }

            internal void ReadApps(RegistryHive hive, RegistryView view)
            {
                string zone = hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(hive,view))
                    {
                        using (var run = baseKey.OpenSubKey(Run))
                        {
                            string tray = Read(run,"ACE-Tray");
                            if (tray != null) Add(FromCommand(tray,"ACE-Tray.exe"),"托盘启动项");
                        }
                        using (var apps = baseKey.OpenSubKey(Apps))
                        {
                            if (apps == null) return;
                            foreach (string id in apps.GetSubKeyNames())
                            {
                                try
                                {
                                    using (var item = apps.OpenSubKey(id))
                                    {
                                        if (item == null || (!Match(id) && !Match(Read(item,"DisplayName")))) continue;
                                        // DisplayIcon commonly points to an installer bundled with an individual game.
                                        string root = Read(item,"InstallLocation") ?? FromCommand(Read(item,"UninstallString"),
                                            "Uninstaller.exe","Uninstall.exe");
                                        // A shared key seen through two registry views represents one record.
                                        string logical = zone + "\\" + id;
                                        Add(root,"卸载记录 " + logical,logical);
                                    }
                                }
                                catch (Exception) { if (Match(id)) Unknown.Add(zone + " 卸载记录"); }
                            }
                        }
                    }
                }
                catch (Exception) { Unknown.Add(zone + " 软件登记"); }
            }

            private static bool Match(string text)
            {
                return text != null && Regex.IsMatch(text,@"^Anti[\s_-]*Cheat[\s_-]*Expert(?:$|[\s_(.-])", RegexOptions.IgnoreCase);
            }

            internal void Service(string name,params string[] paths)
            {
                try
                {
                    using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                    using (var entry = machine.OpenSubKey(Services + name))
                    {
                        if (entry == null) return;
                        Add(FromCommand(Read(entry,"ImagePath"),paths),name);
                    }
                }
                catch (Exception) { Unknown.Add(name); }
            }
        }

        internal static DuplicateReport Describe(IEnumerable<Folder> folders,IEnumerable<string> unavailable)
        {
            var report = new DuplicateReport();
            int count = 0, stale = 0, unknown = 0;
            bool repeated = false;
            foreach (var entry in folders.OrderByDescending(f => f.Complete).ThenBy(f => f.Path))
            {
                string state;
                if (entry.Complete) { count++; state = "安装目录"; }
                else if (entry.Unknown) { unknown++; state = "无法确认"; }
                else { stale++; state = entry.Missing ? "目录已不存在" : "核心文件不完整"; }
                if (entry.Records.Count > 1) repeated = true;
                string files = entry.Files.Count == 0 ? "" : "\n核心文件　" + String.Join("、",entry.Files);
                report.Evidence.Add(state + "　" + entry.Path + "\n来源　" + String.Join("、",entry.Sources) + files);
            }
            foreach (string source in unavailable) { unknown++; report.Evidence.Add("无法核实　" + source); }
            report.Warning = count > 1 || stale > 0 || unknown > 0 || count == 0 || repeated;
            if (count > 1) report.Summary = "疑似重复安装";
            else if (unknown > 0) report.Summary = "部分位置无法确认";
            else if (stale > 0) report.Summary = "可能存在安装残留";
            else if (repeated) report.Summary = "仅卸载记录重复";
            else report.Summary = count == 1 ? "未发现重复安装" : "未找到系统安装";
            report.Detail = "确认 " + count + " 个系统安装目录。";
            if (count > 1) report.Detail += "多个目录都有核心文件，请先核对来源。";
            if (repeated) report.Detail += "多条卸载记录指向同一目录。";
            if (stale > 0) report.Detail += stale + " 个目录缺失或文件不完整。";
            if (unknown > 0) report.Detail += unknown + " 处无法核实。";
            report.Detail += "游戏内安装包和不同版本的驱动不单独计数。";
            return report;
        }

        internal static DuplicateReport Inspect()
        {
            var scan = new Inventory();
            foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86 })
            {
                string path = Environment.GetFolderPath(folder);
                if (!String.IsNullOrWhiteSpace(path)) scan.Add(Path.Combine(path,"AntiCheatExpert"),"标准目录",null,true);
            }
            foreach (var hive in new[] { RegistryHive.LocalMachine,RegistryHive.CurrentUser })
                foreach (var view in new[] { RegistryView.Registry64,RegistryView.Registry32 }) scan.ReadApps(hive,view);
            scan.Service("ACE-BOOT","ACE-BOOT.sys");
            scan.Service("AntiCheatExpert Protection","ACE-Service64.exe","ACE-Service.exe");
            scan.Service("AntiCheatExpert Service",@"SGuard\x64\SGuardSvc64.exe",@"SGuard\x86\SGuardSvc.exe","ACE-Service64.exe");
            return Describe(scan.Roots.Values,scan.Unknown);
        }
    }
}
