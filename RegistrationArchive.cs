using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // The old export has other fields, including ACLs. Never interpret those,
    // materialise a binary or import a registry file from the backup.
    [DataContract]
    internal sealed class RegistrationEntry
    {
        [DataContract]
        internal sealed class TextValue
        {
            [DataMember(IsRequired=true)] public string Type;
            [DataMember(IsRequired=true)] public string Data;
        }
        [DataContract]
        internal sealed class NumberValue
        {
            [DataMember(IsRequired=true)] public string Type;
            [DataMember(IsRequired=true)] public int Data;
            internal bool Is(int expected) { return Type == "DWord" && Data == expected; }
        }
        [DataContract]
        internal sealed class Settings
        {
            [DataMember(IsRequired=true)] public TextValue DisplayName, ImagePath;
            [DataMember(IsRequired=true)] public NumberValue Type, Start, ErrorControl;
        }
        [DataMember(IsRequired=true)] public string Name;
        [DataMember(IsRequired=true)] public Settings Values;
        internal string FilePath { get { return PausePlan.Resolve(Name,1,Values.ImagePath.Data); } }
        private static readonly Regex Names = new Regex(@"\AACE-(?:CORE[0-9]{1,8}|GAME-[0-9]{1,3})\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        internal static bool Candidate(string name) { return name != null && Names.IsMatch(name); }
        internal bool Valid()
        {
            if (!Candidate(Name) || Values == null || Values.Type == null || !Values.Type.Is(1) ||
                Values.Start == null || !Values.Start.Is(3) || Values.ErrorControl == null || !Values.ErrorControl.Is(1) ||
                Values.DisplayName == null || Values.DisplayName.Type != "String" || Values.ImagePath == null ||
                (Values.ImagePath.Type != "String" && Values.ImagePath.Type != "ExpandString")) return false;
            string title = Values.DisplayName.Data;
            if (!String.Equals(title,Name,StringComparison.OrdinalIgnoreCase) &&
                !(Name.StartsWith("ACE-CORE",StringComparison.OrdinalIgnoreCase) &&
                  String.Equals(title,"ACE-CORE",StringComparison.OrdinalIgnoreCase))) return false;
            string image = Values.ImagePath.Data;
            return !String.IsNullOrEmpty(image) && image.Length <= 260 && image == image.Trim() &&
                image.IndexOfAny(new[]{'"','\r','\n','\0','%'}) < 0 && FilePath != null;
        }
        internal static RegistrationEntry Read(string name, RegistryKey key)
        {
            if (!Candidate(name) || key == null || key.ValueCount != 5 ||
                key.GetSubKeyNames().Any(s => !String.Equals(s,"Security",StringComparison.OrdinalIgnoreCase))) return null;
            Func<string,TextValue> text = field => new TextValue { Type=key.GetValueKind(field).ToString(),
                Data=key.GetValue(field,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string };
            Func<string,NumberValue> number = field => new NumberValue { Type=key.GetValueKind(field).ToString(),
                Data=(int)key.GetValue(field) };
            var record = new RegistrationEntry { Name=name, Values=new Settings { DisplayName=text("DisplayName"),
                ImagePath=text("ImagePath"), Type=number("Type"), Start=number("Start"), ErrorControl=number("ErrorControl") } };
            return record.Valid() ? record : null;
        }
        internal static RegistrationEntry[] Decode(BackupItem item)
        {
            if (item.State != BackupState.Verified || item.RecordBytes == null || item.RegistrationNames == null)
                throw new InvalidDataException("备份文件未通过校验。");
            RegistrationEntry[] records;
            using (var buffer = new MemoryStream(item.RecordBytes,false))
                records = (RegistrationEntry[])new DataContractJsonSerializer(typeof(RegistrationEntry[])).ReadObject(buffer);
            var names = new HashSet<string>(item.RegistrationNames,StringComparer.OrdinalIgnoreCase);
            if (records == null || records.Length < 1 || records.Length > 64 || names.Count != records.Length ||
                records.Any(r => r == null || !r.Valid() || !names.Remove(r.Name)))
                throw new InvalidDataException("备份项目不匹配或不属于可恢复的旧登记。");
            return records;
        }
        internal static byte[] Encode(RegistrationEntry[] records)
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(RegistrationEntry[])).WriteObject(stream,records);
                return stream.ToArray();
            }
        }
    }

    internal static class RegistrationArchive
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false,true);
        private static bool Privileged(SecurityIdentifier id)
        {
            return id != null && (id.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                id.IsWellKnown(WellKnownSidType.LocalSystemSid));
        }
        internal static void CheckProtected(string path, bool folder)
        {
            BackupCatalog.CheckPath(path,folder);
            FileSystemSecurity acl = folder ? (FileSystemSecurity)Directory.GetAccessControl(path) : File.GetAccessControl(path);
            const FileSystemRights writes = FileSystemRights.Write | FileSystemRights.Delete |
                FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            if (!Privileged(acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier) ||
                !new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0).ControlFlags.HasFlag(ControlFlags.DiscretionaryAclPresent) ||
                new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0).DiscretionaryAcl == null)
                throw new InvalidDataException("备份目录权限需要核对，当前只能查看。");
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & writes) != 0 &&
                    !Privileged(rule.IdentityReference as SecurityIdentifier))
                    throw new InvalidDataException("备份位置允许普通账户修改，当前只能查看。");
        }
        internal static void CheckLocation(string root, BackupItem item)
        {
            var backups = BackupCatalog.AtRoot(root);
            CheckProtected(root,true);
            string seals = Path.Combine(root,"RegistrationProofs");
            foreach (string folder in new[]{ backups,seals })
            {
                try { CheckProtected(folder,true); }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            if (item != null && item.State == BackupState.Verified)
                CheckProtected(SealPath(item,false),false);
        }
        internal static string Hash(byte[] contents)
        {
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(contents)).Replace("-","");
        }
        private static void NewFile(string path, byte[] value)
        {
            using (var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                file.Write(value,0,value.Length);
                file.Flush(true);
            }
        }
        private static string SealPath(BackupItem item, bool create)
        {
            // Re-validate the root before each use. No input from a manifest
            // is ever a file path. The protected receipt is outside the export.
            BackupCatalog.AtRoot(item.Root);
            if (item.State != BackupState.Verified || !item.IsRegistration ||
                !Regex.IsMatch(item.Name,@"\AACE-Registration-[0-9]{8}-[0-9]{4}(?:[0-9]{2})?\z"))
                throw new InvalidDataException();
            var seals = Path.Combine(item.Root,"RegistrationProofs");
            if (create) Directory.CreateDirectory(seals);
            BackupCatalog.CheckPath(seals,true);
            return Path.Combine(seals,item.Name + ".bin");
        }
        private static byte[] Binding(BackupItem item)
        {
            return Utf8.GetBytes("LocalAceSwitch/Registration/v1\n" + item.Name + "\n" + item.ManifestDigest);
        }
        // A successful public checksum alone never authorises recovery.
        // Only called for a freshly captured local set or by the local migration test tool.
        internal static void Bind(BackupItem item, string expectedDigest)
        {
            if (item.State != BackupState.Verified || item.ManifestDigest == null ||
                item.ManifestDigest != expectedDigest) throw new InvalidDataException("备份内容发生变化。");
            RegistrationEntry.Decode(item);
            byte[] computer = ProtectedData.Protect(Binding(item),null,DataProtectionScope.LocalMachine);
            byte[] user = ProtectedData.Protect(computer,null,DataProtectionScope.CurrentUser);
            NewFile(SealPath(item,true),user);
        }
        internal static bool Bound(BackupItem item)
        {
            try
            {
                var path = SealPath(item,false);
                BackupCatalog.CheckPath(path,false);
                using (var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                using (var reader = new BinaryReader(stream))
                {
                    if (stream.Length <= 0 || stream.Length > 16384) return false;
                    byte[] computer = ProtectedData.Unprotect(reader.ReadBytes((int)stream.Length),null,DataProtectionScope.CurrentUser);
                    return ProtectedData.Unprotect(computer,null,DataProtectionScope.LocalMachine).SequenceEqual(Binding(item));
                }
            }
            catch (Exception) { return false; }
        }
        internal static BackupItem Capture(string root, RegistrationEntry[] records, DateTime time)
        {
            if (records == null || records.Length == 0 || records.Length > 64 ||
                records.Any(x => x == null || !x.Valid()) ||
                records.Select(x=>x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != records.Length)
                throw new InvalidDataException("没有可安全备份的登记或记录重复。");
            string folder = BackupCatalog.AtRoot(root);
            Directory.CreateDirectory(folder);
            BackupCatalog.CheckPath(folder,true);
            string name = "ACE-Registration-" + time.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture);
            string finalPath = Path.Combine(folder,name);
            string staging = Path.Combine(folder,".working-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            BackupCatalog.CheckPath(staging,true);
            var entries = new List<string>();
            Action<string,byte[]> save = (file,bytes) => {
                NewFile(Path.Combine(staging,file),bytes);
                entries.Add(Hash(bytes) + "  " + file);
            };
            save("records.json",RegistrationEntry.Encode(records));
            save("恢复说明.txt",Utf8.GetBytes("请在创建这份备份的电脑和 Windows 账户中打开「备份中心」。\r\n" +
                "这份备份只有已停止、文件缺失的按需驱动登记，不包含驱动或访问权限。恢复前请核对预览。\r\n"));
            foreach (var r in records)
                save(r.Name + ".entry.txt",Utf8.GetBytes(r.Name + "\r\n按需启动，备份时已停止且文件缺失。\r\n"));
            var manifest = Utf8.GetBytes(String.Join("\r\n",entries) + "\r\n");
            NewFile(Path.Combine(staging,"SHA256.txt"),manifest);
            // Same parent, locally generated directory names, no overwrites.
            BackupCatalog.CheckPath(BackupCatalog.AtRoot(root),true);
            BackupCatalog.CheckPath(staging,true);
            Directory.Move(staging,finalPath);
            var verified = BackupCatalog.Verify(new BackupItem { Root=root,Name=name });
            Bind(verified,Hash(manifest));
            if (!Bound(verified)) throw new InvalidDataException("备份未通过本机身份校验，暂时只能查看。");
            return verified;
        }
    }
}
