using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace LocalAceSwitch
{
    // Only synthetic data in a private scratch directory. Neither UserData.Current
    // nor the real registry reader is used by this executable.
    internal static class UserDataTests
    {
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        private static void Blocked(Action operation, string message)
        {
            try { operation(); }
            catch (IOException) { return; }
            catch (InvalidDataException) { return; }
            catch (CryptographicException) { return; }
            throw new InvalidOperationException(message);
        }
        internal static byte[] Original()
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Encoding.UTF8))
            {
                writer.Write(1);
                writer.Write(DateTime.UtcNow.Ticks);
                writer.Write(1);
                writer.Write(true);
                writer.Write(@"SOFTWARE\LocalAceSwitch");
                writer.Write("TrayCommand");
                writer.Write(false);
                writer.Write("");
                writer.Write(-1);
                writer.Write(1);
                writer.Write("sample");
                writer.Flush();
                return ProtectedData.Protect(stream.ToArray(), Encoding.ASCII.GetBytes("LocalAceSwitch.Profile.v1"),
                    DataProtectionScope.CurrentUser);
            }
        }
        private static AccountData.Record NoLegacy()
        {
            throw new InvalidOperationException("Unexpected fallback to old registry.");
        }
        private static void CheckFeedbackRights(AccountData data, string folder, string sid)
        {
            string feedback = Path.Combine(folder, "recent.bin");
            var original = File.GetAccessControl(feedback);
            var explicitRights = original.GetAccessRules(true, false, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().Where(rule => rule.IdentityReference.Value == sid &&
                    rule.AccessControlType == AccessControlType.Allow).ToArray();
            Check(explicitRights.Any(rule => (rule.FileSystemRights & FileSystemRights.WriteData) != 0),
                "Sign-in helper write permission");
            Check(!explicitRights.Any(rule => (rule.FileSystemRights &
                (FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.WriteAttributes)) != 0),
                "Sign-in helper received excessive permissions");
            // Simulate the helper with no inherited administrator write rights.
            var restricted = File.GetAccessControl(feedback);
            restricted.SetAccessRuleProtection(true, false);
            restricted.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),
                FileSystemRights.Read | FileSystemRights.ChangePermissions, AccessControlType.Allow));
            File.SetAccessControl(feedback, restricted);
            try
            {
                data.WriteRecent(new[] { "登录反馈" });
                Check(data.ReadRecent().Single() == "登录反馈", "Helper cannot store feedback");
            }
            finally
            {
                original.SetAccessRuleProtection(false, true);
                File.SetAccessControl(feedback, original);
            }
        }
        private static void Exercise(string root)
        {
            string sid = UserData.Sid;
            string first = Directory.CreateDirectory(Path.Combine(root, "旧 数据")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root, "新 数据")).FullName;
            string third = Directory.CreateDirectory(Path.Combine(root, "third")).FullName;
            string folder = Path.Combine(first, sid);
            byte[] original = Original();
            var legacy = new AccountData(first, "", sid, () => new AccountData.Record
                { Backup = original, OnLaunch = false, Recent = new[] { "旧记录", "旧记录 2" } });
            Check(legacy.ReadBackup().SequenceEqual(original) && !Directory.Exists(folder), "Read-only compatibility");
            Blocked(() => legacy.WriteBackup(null), "No writes before migration");
            legacy.Migrate();
            var data = new AccountData(first, "", sid, NoLegacy);
            data.Migrate();
            Check(data.ReadBackup().SequenceEqual(original) && data.CheckOnLaunch == false, "Backup and preference");
            Check(data.ReadRecent().SequenceEqual(new[] { "旧记录", "旧记录 2" }), "Recent import");
            CheckFeedbackRights(data, folder, sid);
            data.WriteRecent(Enumerable.Repeat("新记录", 31).Concat(new[] { new string('Q', 230) }).ToArray());
            Check(data.ReadRecent().Length == 30, "Recent bound");
            data.CheckOnLaunch = true;
            Blocked(() => data.WriteBackup(new byte[] { 1, 2, 3 }), "Invalid replacement accepted");
            Check(data.ReadBackup().SequenceEqual(original), "Invalid replacement damaged backup");
            string profile = Path.Combine(folder, "profile.bin");
            using (var locked = new FileStream(profile, FileMode.Open, FileAccess.Read, FileShare.Read))
                Blocked(() => data.WriteBackup(null), "Locked backup replaced");
            Check(data.ReadBackup().SequenceEqual(original) && !Directory.EnumerateFiles(folder, "*.tmp").Any(),
                "Failed write damaged backup or left temporary data");
            var moved = new AccountData(second, first, sid, NoLegacy);
            moved.Migrate();
            Check(moved.CheckOnLaunch == true && moved.ReadRecent().Length == 30 &&
                moved.ReadBackup().SequenceEqual(original), "Path migration lost data");
            moved.WriteRecent(new string[0]);
            moved.CheckOnLaunch = null;
            moved.WriteBackup(null);
            moved.Migrate();
            Check(moved.ReadBackup() == null && moved.CheckOnLaunch == null && moved.ReadRecent().Length == 0,
                "Cleared data resurrected");
            Check(data.ReadBackup().SequenceEqual(original), "Original profile modified");
            var returned = new AccountData(first, second, sid, NoLegacy);
            returned.Migrate();
            Check(returned.ReadBackup() == null && returned.ReadRecent().Length == 0, "Old target was reused");
            returned.WriteBackup(original);
            var invalid = new AccountData(third, null, sid, () => new AccountData.Record { Backup = new byte[] { 1 } });
            Blocked(invalid.Migrate, "Accepted damaged registry backup");
            Check(!Directory.EnumerateFileSystemEntries(third).Any(), "Partial migration committed");
            var missing = new AccountData(Path.Combine(root, "missing"), "", sid, NoLegacy);
            Blocked(missing.Migrate, "Missing data root re-created");
            Blocked(() => missing.ReadBackup(), "Ignored missing data root");
            var stale = new AccountData(third, Path.Combine(root, "lost"), sid, NoLegacy);
            Blocked(stale.Migrate, "Missing previous root ignored");
            var other = new AccountData(first, "", "S-1-5-21-111-222-333-1234", () => new AccountData.Record());
            other.Migrate();
            Check(other.ReadBackup() == null && other.CheckOnLaunch == null && returned.ReadBackup().SequenceEqual(original),
                "Accounts not isolated");
            File.WriteAllBytes(profile, new byte[] { 3, 4, 5 });
            Blocked(returned.Migrate, "Corrupt destination replaced");
            Blocked(() => returned.WriteBackup(null), "Corrupt backup discarded");
            Blocked(() => returned.CheckOnLaunch = true, "Preference overwrote corrupt profile");
            var fromBroken = new AccountData(third, first, sid, NoLegacy);
            Blocked(fromBroken.Migrate, "Corrupt previous account ignored");
            Check(File.ReadAllBytes(profile).SequenceEqual(new byte[] { 3, 4, 5 }), "Corrupt source was overwritten");
            File.Delete(profile);
            Blocked(returned.Migrate, "Missing profile re-imported");
        }
        private static int Main()
        {
            string name = "AceModeDataTest-" + Guid.NewGuid().ToString("N");
            string parent = Path.GetFullPath(Path.GetTempPath());
            string root = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
            try
            {
                Exercise(root);
                Console.WriteLine("User data migration, isolation, safe writes, clear and corruption tests passed.");
                return 0;
            }
            finally
            {
                if (String.Equals(root, Path.Combine(parent, name), StringComparison.OrdinalIgnoreCase) &&
                    (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0)
                    Directory.Delete(root, true);
            }
        }
    }
}
