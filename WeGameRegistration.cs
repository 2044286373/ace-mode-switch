using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // Discovery only. An installation record never authorizes a request to a process.
    internal static class WeGameRegistration
    {
        private const string WindowsApps = @"SOFTWARE\Microsoft\Windows\CurrentVersion\";
        private const string Tencent = "Tencent Technology (Shenzhen) Company Limited";
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        private static readonly string[] Clients = { "WeGame.exe", "WeGameLauncher.exe", "WeGameApp.exe" };
        private static readonly string[] Products = { "WeGame", "Tencent WeGame", "腾讯WeGame", "腾讯 WeGame",
            "WeGame客户端", "WeGame 客户端", "WeGame游戏平台", "WeGame游戏大厅", "WeGameLauncher",
            "WeGame Launcher", "WeGameApp", "WeGame App" };
        private static readonly Regex Excluded = new Regex(
            @"(?:^|\\)ACE(?:[-_.\\]|$)|SGuard|anti.?cheat|battleye|service|helper|uninst|updater|卸载|反作弊|\\WeGameApps\\",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static bool SafePath(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || path.Length < 4 || path.Length > 255 ||
                !Char.IsLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                path.IndexOf(':',2) >= 0 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                path.IndexOfAny(new[] { '/','*','?' }) >= 0 || Excluded.IsMatch(path)) return false;
            return path.Substring(3).Split('\\').All(p => p.Length > 0 && p.Trim() == p && !p.EndsWith("."));
        }

        // Caller supplies the WinVerifyTrust signer of the very same registered file.
        internal static bool Matches(string path,string product,string original,string signer)
        {
            return SafePath(path) && path.IndexOf('\\',3) > 3 && Same.Equals(signer,Tencent) &&
                Products.Contains(product,Same) && Clients.Contains(original,Same) &&
                Same.Equals(Path.GetFileName(path),original);
        }

        private static string Value(RegistryKey key,string name)
        {
            string value = key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            return String.IsNullOrWhiteSpace(value) || value.Length > 1024 ? null : value.Trim();
        }

        private static void Read(RegistryKey root,HashSet<string> folders)
        {
            foreach (string key in new[] { @"SOFTWARE\Tencent\WeGame", @"SOFTWARE\Tencent\TGP" })
            using (var app = root.OpenSubKey(key))
            {
                if (app == null) continue;
                foreach (string property in new[] { "InstallPath", "InstallDir", "InstallLocation" })
                    Add(folders,Value(app,property),false);
            }
            foreach (string name in Clients)
            using (var app = root.OpenSubKey(WindowsApps + @"App Paths\" + name))
            {
                if (app != null) Add(folders,Value(app,""),true);
            }
            using (var apps = root.OpenSubKey(WindowsApps + "Uninstall"))
            {
                if (apps == null) return;
                foreach (var name in apps.GetSubKeyNames())
                using (var app = apps.OpenSubKey(name))
                {
                    if (app == null || !Products.Contains(Value(app,"DisplayName"),Same)) continue;
                    Add(folders,Value(app,"InstallLocation"),false);
                    Add(folders,Value(app,"DisplayIcon"),true);
                }
            }
        }

        // Only an exact icon filename can identify a directory. Ignore command lines,
        // uninstall commands, arbitrary helper names, drive roots and relative paths.
        internal static void Add(HashSet<string> folders,string value,bool icon)
        {
            if (String.IsNullOrWhiteSpace(value)) return;
            string path = Environment.ExpandEnvironmentVariables(value.Trim()).Replace('/','\\');
            if (icon) path = Regex.Replace(path,@",\s*-?[0-9]+\z","").TrimEnd();
            if (path.Length > 1 && path[0] == '"' && path[path.Length-1] == '"')
                path = path.Substring(1,path.Length-2);
            if (!icon) path = path.TrimEnd('\\');
            if (!SafePath(path)) return;
            if (icon || path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            {
                if (!Clients.Contains(Path.GetFileName(path),Same)) return;
                path = Path.GetDirectoryName(path);
                if (!SafePath(path)) return;
            }
            folders.Add(path);
        }

        internal static IEnumerable<string> Resolve(IEnumerable<string> folders,Func<string,bool> localFile)
        {
            var paths = new List<string>();
            foreach (string folder in folders.Distinct(Same))
            {
                if (!SafePath(folder)) continue;
                var found = Clients.Select(name => Path.Combine(folder,name)).Where(localFile).ToList();
                if (found.Count == 0) continue;
                if (paths.Count != 0) return new string[0]; // Different live installations conflict.
                paths.AddRange(found);
            }
            return paths;
        }

        internal static IEnumerable<string> Paths()
        {
            try
            {
                var folders = new HashSet<string>(Same);
                foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    using (var root = RegistryKey.OpenBaseKey(hive,view)) Read(root,folders);
                return Resolve(folders,path => Same.Equals(GameCatalog.Local(path,false),path));
            }
            catch (Exception) { return new string[0]; }
        }
    }
}
