using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace LocalAceSwitch
{
    internal static class BackupCatalogTests
    {
        private const string Program = "AceModeSwitch.exe.bak", Helper = "ModeLogin.exe.bak";
        private const string RegFolder = "ACE-Registration-20250115-0907";
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private static int tests;

        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            tests++;
        }
        private static string Digest(string file)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(file))).Replace("-","");
        }
        private static string Line(string folder, string file)
        {
            return Digest(Path.Combine(folder,file)) + "  " + file;
        }
        private static BackupItem Get(string root, string name)
        {
            return BackupCatalog.Read(root).Items.Single(x => x.Name == name);
        }
        private static void CheckResult(BackupItem item, BackupState expected)
        {
            var checkedItem = BackupCatalog.Verify(item);
            Require(checkedItem.State == expected, "Expected " + expected + ", got " + checkedItem.State);
        }

        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        [return: MarshalAs(UnmanagedType.I1)]
        private static extern bool CreateSymbolicLink(string linkName, string targetName, int flags);

        private static void TestLinks(string root, string app, BackupItem item)
        {
            string link = Path.Combine(app,"Fake.lnk.bak");
            if (!CreateSymbolicLink(link,Path.Combine(app,Helper),0))
            {
                Console.WriteLine("SKIP optional symbolic link fixtures (Windows permission)");
                return;
            }
            try { CheckResult(item,BackupState.Invalid); }
            finally { File.Delete(link); }
            string alias = Path.Combine(root,"Alias");
            Require(CreateSymbolicLink(alias,Path.Combine(root,"Backups"),1),"Directory link creation");
            try { Require(BackupCatalog.Read(Path.Combine(alias,"Backup-4.4")).Warnings.Count > 0,"Parent link accepted"); }
            finally { Directory.Delete(alias,false); }
        }

        private static void Exercise(string root)
        {
            Require(BackupCatalog.Read(root).Items.Count == 0 && BackupCatalog.Read(root).Warnings.Count == 0,
                "Fresh install lacks Backups");
            Require(!Directory.Exists(Path.Combine(root,"Backups")),"Reader created backups");
            foreach (var bad in new[] { "", @"D:folder", @"\\server\share\test",Path.Combine(root,"..","target") })
                Require(BackupCatalog.Read(bad).Warnings.Count == 1,"Accepted invalid root");
            string folder = Directory.CreateDirectory(Path.Combine(root,"Backups")).FullName;
            string app = Directory.CreateDirectory(Path.Combine(folder,"Backup-4.4")).FullName;
            string manifest = Path.Combine(app,"SHA256.txt");
            File.WriteAllText(Path.Combine(app,Program),"sample",Utf8);
            Require(Get(root,"Backup-4.4").State == BackupState.Missing,"Missing helper");
            File.WriteAllText(Path.Combine(app,Helper),"helper",Utf8);
            File.WriteAllText(Path.Combine(app,"OldShortcut.lnk.bak"),"link",Utf8);
            var item = Get(root,"Backup-4.4");
            Require(item.State == BackupState.NoList && item.FileCount == 3 && item.Scope.Contains("快捷方式"),
                "Legacy shape and unverified label");
            CheckResult(item,BackupState.NoList);
            Require(!File.Exists(manifest),"Created a replacement checksum");
            string first = Line(app,Program);
            string valid = first + "\n" + Line(app,Helper) + "\n" + Line(app,"OldShortcut.lnk.bak") + "\n";
            File.WriteAllText(manifest,valid,Utf8);
            string original = Digest(manifest);
            Require(Get(root,"Backup-4.4").State == BackupState.Pending,"Unverified marked verified");
            CheckResult(item,BackupState.Verified);
            Require(original == Digest(manifest),"Modified the manifest");
            File.WriteAllText(manifest,valid.Replace("\n","\r\n"),Encoding.UTF8);
            CheckResult(item,BackupState.Verified);
            File.WriteAllText(manifest,first,Utf8);
            CheckResult(item,BackupState.Unlisted);
            File.WriteAllText(manifest,valid + first.ToLowerInvariant(),Utf8);
            CheckResult(item,BackupState.Invalid);
            foreach (var path in new[] { @"..\ModeLogin.exe.bak", @"D:\ModeLogin.exe.bak", @"\\host\share\file",
                @"sub\ModeLogin.exe.bak", "x/y","ModeLogin.exe.bak:stream", "SHA256.txt", "ModeLogin.exe.bak " })
            {
                File.WriteAllText(manifest,valid + first.Substring(0,66) + path,Utf8);
                CheckResult(item,BackupState.Invalid);
            }
            foreach (var text in new[] { "", "bad", new string('x',65537) })
            {
                File.WriteAllText(manifest,text,Utf8);
                CheckResult(item,BackupState.Invalid);
            }
            File.WriteAllBytes(manifest,new byte[] { 0xFF,0xFE,0x30 });
            CheckResult(item,BackupState.Invalid);
            File.WriteAllText(manifest,valid,Utf8);
            using (File.Open(manifest,FileMode.Open,FileAccess.Read,FileShare.None))
                CheckResult(item,BackupState.Unreadable);
            TestLinks(root,app,item);
            File.WriteAllText(Path.Combine(app,Helper),"changed",Utf8);
            CheckResult(item,BackupState.Mismatch);
            File.Delete(Path.Combine(app,Helper));
            CheckResult(item,BackupState.Missing);
            CheckResult(new BackupItem { Root=root, Name=@"..\Backup-4.4" },BackupState.Invalid);

            string reg = Directory.CreateDirectory(Path.Combine(folder,RegFolder)).FullName;
            string[] names = { "ACE-CORE1.reg", "ACE-CORE2.reg", "ACE-CORE3.reg", "ace-game-0.reg", "恢复说明.txt", "records.json" };
            foreach (var file in names) File.WriteAllText(Path.Combine(reg,file),"fixture " + file,Utf8);
            string list = Path.Combine(reg,"SHA256.txt");
            File.WriteAllLines(list,names.Select(n => Line(reg,n)),Utf8);
            item = Get(root,RegFolder);
            Require(item.Time == new DateTime(2025,1,15,9,7,0) && item.FileCount == names.Length &&
                item.Title.Contains("4 项") && item.Scope.Contains("ace-game-0") && !item.Scope.Contains(".reg"),"Registration metadata");
            CheckResult(item,BackupState.Verified);
            File.Delete(Path.Combine(reg,names[0]));
            CheckResult(item,BackupState.Missing);
            Require(BackupCatalog.Read(root,root.ToLowerInvariant()).Items.Count == 2,"Duplicate roots");
            string second = Directory.CreateDirectory(Path.Combine(root,"Custom")).FullName;
            Directory.CreateDirectory(Path.Combine(second,"Backups","Backup-4.0"));
            Require(BackupCatalog.Read(second,root).Items.Count == 3,"Missing shared or custom backups");
        }

        private static int Inspect(string root)
        {
            var catalog = BackupCatalog.Read(root);
            int verified = 0, unknown = 0;
            foreach (var item in catalog.Items)
            {
                var result = BackupCatalog.Verify(item);
                if (result.State == BackupState.Verified) verified++;
                if (result.State == BackupState.NoList) unknown++;
                Console.WriteLine("{0}: {1}, {2} files",item.Name,result.State,result.FileCount);
            }
            Console.WriteLine("Read-only verification: {0} checked, {1} unverified legacy, {2} warnings",
                verified,unknown,catalog.Warnings.Count);
            return verified + unknown == catalog.Items.Count && catalog.Warnings.Count == 0 ? 0 : 1;
        }

        public static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--inspect") return Inspect(args[1]);
            if (args.Length != 0) return 2;
            string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(),"AceBackupTests-" + Guid.NewGuid().ToString("N")));
            if (Directory.Exists(root)) throw new InvalidOperationException("Unexpected existing fixture");
            Directory.CreateDirectory(root);
            try
            {
                Exercise(root);
                Console.WriteLine("PASS {0} backup catalogue checks",tests);
                return 0;
            }
            finally
            {
                if (String.Equals(Path.GetDirectoryName(root),Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(root).StartsWith("AceBackupTests-",StringComparison.Ordinal)
                    && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0)
                    Directory.Delete(root,true);
            }
        }
    }
}
