using System;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal static class InstallLocation
    {
        private const string Install = @"SOFTWARE\LocalAceSwitch\Install";
        private const string Accounts = @"SOFTWARE\LocalAceSwitch\AccountLocations";
        internal static readonly string Folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        internal static readonly string Helper = Path.Combine(Folder,"ModeLogin.exe");
        internal static readonly string LegacyHelper = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.ProgramFiles),"Local ACE Mode Switch","ModeLogin.exe");
        private static bool Same(string a, string b) { return String.Equals(a,b,StringComparison.OrdinalIgnoreCase); }
        private static string Read(string name)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(Install))
                return key == null ? "" : (key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "").TrimEnd('\\');
        }
        private static string Account
        {
            get { using (var id = WindowsIdentity.GetCurrent()) return id.User.Value; }
        }
        private static string[] Custom()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(Accounts))
            {
                var value = key == null ? null : key.GetValue(Account,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (value == null) return null;
                var parts = value as string[];
                if (parts == null || parts.Length != 3 || String.IsNullOrWhiteSpace(parts[1]))
                    throw new IOException("账户的数据位置记录不完整，请检查安装。");
                return parts;
            }
        }
        internal static bool IsInstalled { get { return Same(Folder,Read("ProgramPath")); } }
        internal static string SharedDataFolder { get { return IsInstalled ? Read("DataPath") : DataFolder; } }
        internal static bool PausePending
        {
            get
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\LocalAceSwitch"))
                    return key != null && key.GetValue("PausedComponents") != null;
            }
        }
        internal static string DataFolder
        {
            get
            {
                if (!IsInstalled) return Path.Combine(Folder, "Data");
                var root = Read("DataPath");
                if (String.IsNullOrEmpty(root)) throw new IOException("找不到已登记的数据位置，请检查安装。");
                var custom = Custom();
                return custom != null && Same(root,custom[0]) ? custom[1] : root;
            }
        }
        internal static string PreviousDataFolder
        {
            get
            {
                var custom = Custom();
                if (custom != null && Same(Read("DataPath"),custom[0])) return custom[2];
                return custom != null ? custom[1] : Read("PreviousData");
            }
        }
        // Keep a verified account pointer outside MSI ownership. A later reinstall
        // or an account skipping several upgrades can still find the last good data.
        internal static void RememberAccount()
        {
            if (!IsInstalled) return;
            var root = Read("DataPath");
            var custom = Custom();
            using (var key = Registry.LocalMachine.CreateSubKey(Accounts))
            {
                if (custom == null || !Same(root,custom[0]))
                    key.SetValue(Account,new [] { root,DataFolder,PreviousDataFolder },RegistryValueKind.MultiString);
                if (!Same(root,key.GetValue("LastDataPath") as string))
                    key.SetValue("LastDataPath",root,RegistryValueKind.String);
            }
        }
        internal static void SetAccountFolder(string path)
        {
            if (!IsInstalled) throw new InvalidOperationException("请从已安装的程序更改数据位置。");
            var parts = new [] { Read("DataPath"), Path.GetFullPath(path).TrimEnd('\\'), DataFolder };
            using (var key = Registry.LocalMachine.CreateSubKey(Accounts))
                key.SetValue(Account,parts,RegistryValueKind.MultiString);
        }
        internal static bool IsHelperPath(string path)
        {
            if (String.IsNullOrEmpty(path)) return false;
            if (Same(path,Helper) || Same(path,LegacyHelper)) return true;
            foreach (string folder in Read("PreviousApps").Split('|'))
                if (folder.Length > 3 && Same(path,folder.TrimEnd('\\') + @"\ModeLogin.exe")) return true;
            return false;
        }
    }
}
