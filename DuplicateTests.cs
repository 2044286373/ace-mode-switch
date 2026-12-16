using System;
using System.Linq;

namespace LocalAceSwitch
{
    internal static class DuplicateTests
    {
        private static void Check(bool ok,string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        internal static int Main()
        {
            var one = new DuplicateCheck.Folder { Path = @"C:\Program Files\AntiCheatExpert" };
            one.Files.UnionWith(new[] { "ACE-BOOT.sys","ACE-Tray.exe","ACE-Service64.exe" });
            one.Records.Add(@"HKLM\AntiCheatExpert");
            one.Records.Add(@"HKLM\AntiCheatExpert");
            var two = new DuplicateCheck.Folder { Path = @"D:\Installed\AntiCheatExpert" };
            two.Files.UnionWith(new[] { "ACE-BOOT.sys","ACE-Service64.exe" });
            string[] clear = new string[0];
            Check(!DuplicateCheck.Describe(new[]{one},clear).Warning,"Mirrored entry");
            var duplicate = DuplicateCheck.Describe(new[]{one,two},clear);
            Check(duplicate.Warning && duplicate.Summary == "疑似重复安装" && duplicate.Evidence.Count == 2,"Two roots");
            one.Records.Add(@"HKCU\Other");
            Check(DuplicateCheck.Describe(new[]{one},clear).Summary == "仅卸载记录重复","Repeated registration");
            two.Missing = true;
            Check(DuplicateCheck.Describe(new[]{one,two},clear).Summary == "可能存在安装残留","Stale registration");
            Check(DuplicateCheck.Describe(new[]{one},new[]{"Blocked"}).Summary == "部分位置无法确认","Unknown");
            Check(DuplicateCheck.FromCommand(@"\??\C:\Program Files\AntiCheatExpert\ACE-BOOT.sys","ACE-BOOT.sys") == one.Path,"Driver path");
            Check(DuplicateCheck.FromCommand("\"" + one.Path + "\\SGuard\\x64\\SGuardSvc64.exe\" -autorun",
                @"SGuard\x64\SGuardSvc64.exe") == one.Path,"Nested service");
            Check(DuplicateCheck.FromCommand(@"D:\Game\AntiCheatExpert\ACE-Setup64.exe","Uninstaller.exe") == null,"Bundled installer");
            Console.WriteLine("PASS two installs, mirrored and duplicate records, stale/unknown, command paths");
            var actual = DuplicateCheck.Inspect();
            Console.WriteLine(actual.Summary + "  " + actual.Detail);
            foreach (string evidence in actual.Evidence) Console.WriteLine(evidence);
            Check(!actual.Evidence.Any(e => e.IndexOf("ACE-Setup64.exe",StringComparison.OrdinalIgnoreCase) >= 0),"Game payload counted");
            return 0;
        }
    }
}
