using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LocalAceSetup
{
    internal static class LocationRules
    {
        internal static readonly string DefaultProgram = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.ProgramFiles), "Local ACE Mode Switch");
        internal static readonly string DefaultData = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory),
            "Local ACE Mode Switch Data");
        internal static string Registered(string name)
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                using (var key = machine.OpenSubKey(@"SOFTWARE\LocalAceSwitch\Install"))
                {
                    var value = key == null ? null : key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (!String.IsNullOrEmpty(value)) return value.TrimEnd('\\');
                }
                if (name == "DataPath")
                    using (var key = machine.OpenSubKey(@"SOFTWARE\LocalAceSwitch\AccountLocations"))
                        if (key != null) return (key.GetValue("LastDataPath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "").TrimEnd('\\');
                return "";
            }
        }
        private static bool HasLegacyInstall()
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
            foreach (var id in new [] { "{D468A621-F790-4475-A84F-DC8EEE652BA3}", "{7B9AA103-5CA2-4C51-8257-7A68F2CDC4C2}",
                                         "{3E2C68E0-BEB2-4BCD-9632-D108BF53EE58}", "{E815C9A4-C4C9-4F52-BD5B-2B97B52805B1}" })
                using (var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + id))
                    if (key != null && Object.Equals(key.GetValue("WindowsInstaller"),1)) return true;
            return false;
        }
        private static bool Trusted(string sid, string user)
        {
            return sid == "S-1-5-18" || sid == "S-1-5-32-544" || sid == user ||
                sid == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
        }
        private static void CheckControl(string path, bool parent)
        {
            string user;
            using (var account = WindowsIdentity.GetCurrent()) user = account.User.Value;
            var acl = Directory.GetAccessControl(path);
            var owner = acl.GetOwner(typeof(SecurityIdentifier));
            if (owner == null || !Trusted(owner.Value,user)) throw new IOException("此目录属于其他账户，请更换位置。\n" + path);
            if (!parent) return;
            const FileSystemRights unsafeRights = FileSystemRights.DeleteSubdirectoriesAndFiles |
                FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow &&
                    (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0 &&
                    (rule.FileSystemRights & unsafeRights) != 0 && !Trusted(rule.IdentityReference.Value,user))
                    throw new IOException("此目录允许其他账户替换子目录，请选择受保护的位置。\n" + path);
        }
        internal static bool Same(string a, string b) { return String.Equals(a,b,StringComparison.OrdinalIgnoreCase); }
        private static bool Within(string path, string parent)
        {
            return !String.IsNullOrEmpty(parent) && (path + "\\").StartsWith(parent.TrimEnd('\\') + "\\",StringComparison.OrdinalIgnoreCase);
        }
        private static bool Exists(string path)
        {
            try
            {
                var flags = File.GetAttributes(path);
                if ((flags & FileAttributes.ReparsePoint) != 0 || (flags & FileAttributes.Directory) == 0)
                    throw new IOException("不能选择文件、符号链接或目录联接，请使用本机普通文件夹。\n" + path);
                return true;
            }
            catch (DirectoryNotFoundException) { return false; }
            catch (FileNotFoundException) { return false; }
        }
        internal static string Clean(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !Regex.IsMatch(path,@"^[A-Za-z]:\\") || path.Length > 155)
                throw new IOException(@"请输入本机完整路径，长度不超过 155 个字符，例如 D:\工具\ACE。");
            path = path.TrimEnd('\\');
            if (path.Length < 4) throw new IOException("请指定磁盘下的专用文件夹。");
            foreach (string name in path.Substring(3).Split('\\'))
                if (name.Length == 0 || name != name.Trim() || name.EndsWith(".") ||
                    name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny("%[];".ToCharArray()) >= 0 ||
                    Regex.IsMatch(name,@"^(CON|NUL|PRN|AUX|CLOCK\$|COM[0-9¹²³]|LPT[0-9¹²³])(\.|$)",RegexOptions.IgnoreCase))
                    throw new IOException("文件夹名称无效。请检查特殊字符、空格和路径分隔符。");
            string full = Path.GetFullPath(path);
            if (!Same(full,path)) throw new IOException("请使用文件夹的完整名称。");
            return full;
        }
        private static string CheckOne(string path, bool program)
        {
            path = Clean(path);
            var drive = new DriveInfo(Path.GetPathRoot(path));
            if (!drive.IsReady || drive.DriveType != DriveType.Fixed || !Same(drive.DriveFormat,"NTFS"))
                throw new IOException("请选择可用的本机 NTFS 固定磁盘。");
            string root = drive.RootDirectory.FullName;
            foreach (string name in new [] { "Windows", "$Recycle.Bin", "Recovery", "System Volume Information", "Boot", "EFI", "Config.Msi" })
                if (Within(path,Path.Combine(root,name))) throw new IOException("请避开 Windows 和系统保留文件夹。");
            foreach (string name in new [] { "Program Files", "Program Files (x86)", "ProgramData", "Users", "Documents and Settings" })
                if (Same(path,Path.Combine(root,name))) throw new IOException("请在此位置下选择一个专用子目录。");
            if (Within(path,Environment.GetFolderPath(Environment.SpecialFolder.Windows)))
                throw new IOException("请避开系统目录。");
            bool nearest = true;
            for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
                if (Exists(parent.FullName) && nearest) { CheckControl(parent.FullName,true); nearest = false; }
            string old = Registered(program ? "ProgramPath" : "DataPath");
            bool current = Same(path,old);
            bool legacy = program && old.Length == 0 && Same(path,DefaultProgram) && HasLegacyInstall() &&
                File.Exists(Path.Combine(path,"AceModeSwitch.exe")) && File.Exists(Path.Combine(path,"ModeLogin.exe"));
            bool exists = Exists(path);
            if (exists) CheckControl(path,false);
            if (exists && !legacy && !current && Directory.EnumerateFileSystemEntries(path).Any())
                throw new IOException("该文件夹已有内容，请另选空文件夹，或在其下新建专用子目录。\n" + path);
            if (current && !program && !exists)
                throw new IOException("原数据目录不可用。请检查磁盘，避免把缺失的记录当作新账户。");
            return path;
        }
        internal static void Check(string program, string data)
        {
            program = CheckOne(program,true);
            data = CheckOne(data,false);
            string oldProgram = Registered("ProgramPath"), oldData = Registered("DataPath");
            if (oldProgram.Length == 0) oldProgram = DefaultProgram;
            if (Within(program,data) || Within(data,program) ||
                Within(program,oldData) || Within(oldData,program) ||
                Within(data,oldProgram) || Within(oldProgram,data))
                throw new IOException("程序和数据需要各自的文件夹，两者不能相同或互相包含。");
            if ((!Same(data,oldData) && (Within(data,oldData) || Within(oldData,data))) ||
                (!Same(program,oldProgram) && (Within(program,oldProgram) || Within(oldProgram,program))))
                throw new IOException("新目录和原来的目录不能互相包含。");
        }
    }
}
