using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal static class LauncherPlan
    {
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        private const string ChinaExe = ClientInfo.ChinaExe;
        private const string ChinaEntry = "LocalAceSwitch.China";
        internal static readonly string LoginHelper = InstallLocation.Helper;
        private static readonly RegistryView Native = Environment.Is64BitOperatingSystem
            ? RegistryView.Registry64 : RegistryView.Registry32;

        private sealed class StartupEntry
        {
            internal RegistryHive Hive;
            internal RegistryView View;
            internal string Name;
            internal string Exe;
            internal bool Helper;
        }

        internal static void Build(Plan plan, Mode mode, bool openClient = false)
        {
            plan.OpenClient = mode == Mode.Ace && openClient;
            if (plan.OpenClient)
            {
                var entries = FindEntries(plan);
                plan.ClientPath = ClientInfo.InstalledPath(plan.Value);
                ConfigureClient(plan, entries, true, plan.ClientPath);
            }
            // ACE's native Run value is controlled alongside the ACE pre-start driver.
            SetTrayApproval(plan, "ACE-Tray", mode == Mode.Ace);
        }

        internal static void RemoveOwned(Plan plan)
        {
            var value = plan.Value(RegistryHive.CurrentUser, Native, Run, ChinaEntry) as string;
            if (value != null && ReadHelperTarget(value, ChinaEntry) != null)
                plan.Set(RegistryHive.CurrentUser, Native, Run, ChinaEntry, null);
        }

        private static List<StartupEntry> FindEntries(Plan plan)
        {
            List<StartupEntry> entries = new List<StartupEntry>();
            ReadEntries(plan, entries, RegistryHive.CurrentUser, Native);
            ReadEntries(plan, entries, RegistryHive.LocalMachine, Native);
            // HKCU Run is shared. HKLM Run is redirected on 64-bit Windows.
            if (Environment.Is64BitOperatingSystem)
                ReadEntries(plan, entries, RegistryHive.LocalMachine, RegistryView.Registry32);
            return entries;
        }

        private static void ReadEntries(Plan plan, List<StartupEntry> entries, RegistryHive hive, RegistryView view)
        {
            foreach (string name in plan.Names(hive, view, Run))
            {
                if (String.Equals(name, "LocalAceSwitch.Verify", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("LocalAceSwitch.Game.", StringComparison.OrdinalIgnoreCase)) continue;
                string command = plan.Value(hive, view, Run, name) as string;
                string path = ClientInfo.CommandPath(command);
                bool helper = path != null && InstallLocation.IsHelperPath(path);
                if (helper)
                {
                    path = ReadHelperTarget(command, name);
                    bool valid = hive == RegistryHive.CurrentUser && view == Native && path != null;
                    plan.Check(valid, "登录检查程序的启动项位置或参数异常：" + name);
                    if (!valid) continue;
                }
                if (!IsExe(path, ChinaExe)) continue;
                entries.Add(new StartupEntry { Hive = hive, View = view, Name = name, Exe = path, Helper = helper });
            }
        }

        internal static string ReadHelperTarget(string command, string name)
        {
            if (!String.Equals(name, ChinaEntry, StringComparison.OrdinalIgnoreCase)) return null;
            string helper = ClientInfo.CommandPath(command);
            if (helper == null || !InstallLocation.IsHelperPath(helper)) return null;
            string prefix = "\"" + helper + "\" china \"";
            if (!command.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !command.EndsWith("\"", StringComparison.Ordinal) || command.Length <= prefix.Length + 1) return null;
            string path = command.Substring(prefix.Length, command.Length - prefix.Length - 1);
            if (path.IndexOf('"') >= 0 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !IsExe(path, ChinaExe)) return null;
            var normalized = ClientInfo.Normalize(path);
            return String.Equals(normalized,path,StringComparison.OrdinalIgnoreCase) ? normalized : null;
        }

        private static string HelperPrefix()
        {
            return "\"" + LoginHelper + "\" china \"";
        }

        private static void ConfigureClient(Plan plan, List<StartupEntry> entries, bool active, string path)
        {
            const RegistryHive user = RegistryHive.CurrentUser;
            const string vendorName = "ACLOS", ownedName = ChinaEntry;
            bool vendorAvailable = plan.Value(user, Native, Run, vendorName) == null;
            bool ownedAvailable = plan.Value(user, Native, Run, ownedName) == null;
            foreach (StartupEntry entry in entries)
            {
                if (entry.Helper)
                {
                    if (Matches(entry, user, ownedName)) ownedAvailable = true;
                    continue;
                }
                // A matching file name alone cannot authorize changing another application's startup permission.
                bool vendor = path != null && String.Equals(path, ClientInfo.Normalize(entry.Exe), StringComparison.OrdinalIgnoreCase);
                bool reserved = String.Equals(entry.Name, ownedName, StringComparison.OrdinalIgnoreCase)
                    || String.Equals(entry.Name, "ACE-Tray", StringComparison.OrdinalIgnoreCase);
                if (!vendor || reserved)
                {
                    plan.Check(false, "登录启动项 " + entry.Name + " 与国服安装记录或本工具的启动项冲突，已保留原设置。");
                    continue;
                }
                if (Matches(entry, user, vendorName)) vendorAvailable = true;
                SetApproval(plan, entry.Hive, ApprovalGroup(entry), entry.Name, false);
            }
            plan.Check(vendorAvailable, "登录启动项 " + vendorName + " 已由其他程序占用。");
            plan.Check(ownedAvailable, "登录启动项 " + ownedName + " 已由其他程序占用。");
            if (!vendorAvailable || !ownedAvailable) return;
            if (!active) { plan.Set(user, Native, Run, ownedName, null); return; }
            plan.Check(path != null, "未找到与安装记录匹配的国服启动器，请用官方客户端修复安装。");
            if (path == null) return;
            plan.Set(user, Native, Run, ownedName, HelperPrefix() + path + "\"");
            SetApproval(plan, user, "Run", ownedName, true);
        }

        private static bool Matches(StartupEntry entry, RegistryHive hive, string name)
        {
            return entry.Hive == hive && entry.View == Native && String.Equals(name, entry.Name, StringComparison.OrdinalIgnoreCase);
        }

        private static string ApprovalGroup(StartupEntry entry)
        {
            return entry.View == Native ? "Run" : "Run32";
        }

        private static void SetTrayApproval(Plan plan, string name, bool enabled)
        {
            SetApproval(plan, RegistryHive.LocalMachine, "Run", name, enabled);
            // An existing per-user approval can cover a machine entry. Avoid a same-named user startup command.
            if (plan.Value(RegistryHive.CurrentUser, Native, Run, name) == null &&
                plan.Value(RegistryHive.CurrentUser, Native, Approved + "Run", name) != null)
                SetApproval(plan, RegistryHive.CurrentUser, "Run", name, enabled);
        }

        internal static void SetApproval(Plan plan, RegistryHive hive, string group, string name, bool enabled)
        {
            string key = Approved + group;
            object value = plan.Value(hive, Native, key, name);
            if (value == null && enabled) return;
            if (value != null)
            {
                byte[] marker = value as byte[];
                int state = marker != null && marker.Length == 12 ? BitConverter.ToInt32(marker, 0) : -1;
                if (enabled && (state == 2 || state == 6) || !enabled && state == 3) return;
                bool known = state == 2 || state == 3;
                plan.Check(known, "Windows 对启动项 " + name + " 使用了无法识别的审批状态，请检查启动应用设置。");
                if (!known) return;
            }
            byte[] next = new byte[12];
            next[0] = enabled ? (byte)2 : (byte)3;
            plan.Set(hive, Native, key, name, next);
        }

        private static bool IsExe(string path, string exe)
        {
            if (path == null) return false;
            int separator = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
            return String.Equals(path.Substring(separator + 1), exe, StringComparison.OrdinalIgnoreCase);
        }
    }
}
