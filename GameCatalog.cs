using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal sealed class GameInfo
    {
        internal string Name, Root, Evidence, Launcher, SteamId;
        internal bool IsValorant;

        // ACLOS exits after starting the signed desktop client. Its installation
        // may be on a different drive from the actual game.
        internal string TrayLauncher
        {
            get
            {
                if (!IsValorant || !String.IsNullOrEmpty(SteamId) || String.IsNullOrEmpty(Launcher) ||
                    !String.Equals(ClientInfo.Normalize(Launcher),Launcher,StringComparison.OrdinalIgnoreCase)) return null;
                return Path.Combine(Path.GetDirectoryName(Launcher),@"Launcher\无畏契约登录器.exe");
            }
        }
    }

    // Discovery only. An entry is never a permission to launch its files.
    internal static class GameCatalog
    {
        private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        private static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        private static readonly HashSet<string> Containers = new HashSet<string>(new[] {
            "AntiCheatExpert", "Program Files", "Program Files (x86)", "ProgramData", "Users", "Windows",
            "Common Files", "WindowsApps", "System Volume Information", "$Recycle.Bin", "AppData",
            "Steam", "steamapps", "common", "Epic Games", "Tencent Games", "WeGame", "Games",
            "Documents", "Desktop", "Downloads", "Local", "LocalLow", "Roaming", "Temp"
        }, Same);
        private static readonly HashSet<string> Skip = new HashSet<string>(new[] {
            "Content", "Paks", "logs", "log", "update-cache", "Cache", "Saved", "node_modules",
            "CrashReportClient", "locales", "Resources", "redist", "Engine", "ThirdParty", "Movies",
            "Backup", "Profiles", "screenshots", "userdata", "workshop", "GameOverlayRenderer"
        }, Same);
        private static readonly HashSet<string> First = new HashSet<string>(new[] {
            "Game", "ShooterGame", "live", "Binaries", "Bin", "Win64", "Win32", "x64", "x86", "Client", "Plugins"
        }, Same);

        private static bool Under(string path, string root)
        {
            return !String.IsNullOrEmpty(root) && (Same.Equals(path,root) ||
                path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase));
        }

        private static bool Ordinary(string path, bool folder)
        {
            try
            {
                FileAttributes a = File.GetAttributes(path);
                return (a & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System)) == 0 &&
                    ((a & FileAttributes.Directory) != 0) == folder;
            }
            catch (Exception) { return false; }
        }

        // Validate all ancestors before accessing any final path. Never traverse UNC, mapped
        // network volumes, junctions, cloud placeholders, drive roots or Windows system folders.
        internal static string Local(string value, bool folder)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            try
            {
                string path = value.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
                if (path.Length < 4 || path.Length > 255 || !Char.IsLetter(path[0]) || path[1] != ':' ||
                    path[2] != '\\' || path.IndexOf(':',2) >= 0 || path.IndexOfAny(new[] {'*','?'}) >= 0) return null;
                path = Path.GetFullPath(path).TrimEnd('\\');
                if (path.Length < 4 || Under(path, Windows) || Under(path, Path.Combine(ProgramData,"Package Cache"))) return null;
                string root = path.Substring(0,3);
                if (new DriveInfo(root).DriveType != DriveType.Fixed) return null;
                string current = root;
                string[] parts = path.Substring(3).Split('\\');
                if (parts.Length > 28) return null;
                for (int i = 0; i < parts.Length; i++)
                {
                    current = Path.Combine(current, parts[i]);
                    if (!Ordinary(current, i < parts.Length - 1 || folder)) return null;
                }
                return path;
            }
            catch (Exception) { return null; }
        }

        private static string Value(RegistryKey key, string name)
        {
            string text = key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            return String.IsNullOrWhiteSpace(text) || text.Length > 1024 ? null : Environment.ExpandEnvironmentVariables(text.Trim());
        }

        private static string Icon(string value)
        {
            if (String.IsNullOrEmpty(value)) return null;
            string path = Regex.Replace(value, @",\s*-?\d+\s*$", "").Trim().Trim('"');
            if (!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) return null;
            return Local(path,false);
        }

        private static string Title(string text)
        {
            if (String.IsNullOrWhiteSpace(text) || text.Length > 120 || text.Any(c =>
                Char.IsControl(c) || Char.GetUnicodeCategory(c) == UnicodeCategory.Format)) return null;
            return text.Trim();
        }

        // Inputs must have passed Local. The caller still validates registration and publisher at launch.
        internal static string Launcher(string root, string icon)
        {
            if (root == null || icon == null || !Under(icon, root) || !Same.Equals(Path.GetExtension(icon),".exe")) return null;
            string name = Path.GetFileNameWithoutExtension(icon);
            if (!Regex.IsMatch(name, @"(launcher|启动器)([-_.]?(x?64|x?86|win64|win32))?$", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(name, "unins|卸载|安装|setup|install|update|repair|bootstrap|steam|epicgames|wegame|riotclient|ubisoft|aclos|anticheat|battle[.]net",
                    RegexOptions.IgnoreCase)) return null;
            return icon;
        }

        // An empty directory or a substring in an unrelated file name is insufficient evidence.
        private static string Marker(string folder)
        {
            foreach (var name in new[] { "ACE-Setup64.exe", "ACE-Setup32.exe", "ACE-Setup.exe" })
            {
                string file = Path.Combine(folder,name);
                if (File.Exists(file) && Ordinary(file,false)) return file;
            }
            if (Same.Equals(Path.GetFileName(folder),"AntiCheatExpert"))
            {
                string data = Path.Combine(folder,"ACE-GameInfo.dat");
                if (Ordinary(data,false) && (Ordinary(Path.Combine(folder,"ACE-Base64.dll"),false) ||
                    Ordinary(Path.Combine(folder,"ACE-Base32.dll"),false))) return data;
            }
            return null;
        }

        private static string Search(string root, int depth, ref int limit)
        {
            if (limit <= 0 || root.Length > 231) return null;
            limit--;
            var direct = Marker(root);
            if (direct != null) return direct;
            string ace = Path.Combine(root,"AntiCheatExpert");
            if (Directory.Exists(ace) && Ordinary(ace,true))
            {
                var marker = Marker(ace);
                if (marker != null) return marker;
            }
            if (depth <= 0) return null;
            try
            {
                var branches = Directory.EnumerateDirectories(root).Take(100)
                    .Select(path => new { Path = path, Name = Path.GetFileName(path) })
                    .Where(x => !x.Name.StartsWith(".") && !Containers.Contains(x.Name) && !Skip.Contains(x.Name))
                    .OrderByDescending(x => First.Contains(x.Name) ? 2 : x.Name.EndsWith("Game",StringComparison.OrdinalIgnoreCase) ? 1 : 0);
                foreach (var branch in branches)
                {
                    if (limit <= 0) break;
                    if (!Ordinary(branch.Path,true)) continue;
                    var result = Search(branch.Path, depth-1, ref limit);
                    if (result != null) return result;
                }
            }
            catch (Exception) { } // One unreadable or concurrently removed game must not hide the others.
            return null;
        }

        private static IEnumerable<string> Files(string directory, string pattern, int count)
        {
            if (directory == null) return new string[0];
            try { return Directory.EnumerateFiles(directory,pattern).Take(count).ToArray(); }
            catch (Exception) { return new string[0]; }
        }

        private static byte[] SmallFile(string path)
        {
            if (Local(path,false) == null) return null;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length == 0 || stream.Length > 1024 * 1024) return null;
                using (var reader = new BinaryReader(stream)) return reader.ReadBytes((int)stream.Length);
            }
        }

        private static IEnumerable<string> Values(string text, string key)
        {
            string pattern = @"(?im)^[ \t]*"""+ key + @"""[ \t]+""([^""\r\n]{1,512})""[ \t]*\r?$";
            foreach (Match m in Regex.Matches(text, pattern))
                yield return m.Groups[1].Value.Replace(@"\\",@"\");
        }

        [DataContract]
        private sealed class EpicItem
        {
            [DataMember] public string InstallLocation { get; set; }
            [DataMember] public string DisplayName { get; set; }
            [DataMember] public bool bIsIncompleteInstall { get; set; }
        }

        private sealed class Sources
        {
            internal readonly Dictionary<string,GameInfo> Candidates = new Dictionary<string,GameInfo>(Same);
            internal readonly HashSet<string> Libraries = new HashSet<string>(Same);
            internal string Client, Valorant;

            internal void Add(string root,string title,string launcher = null,string steam = null)
            {
                if (root == null || title == null || Containers.Contains(Path.GetFileName(root)) ||
                    Same.Equals(root,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))) return;
                GameInfo item;
                if (!Candidates.TryGetValue(root,out item))
                    Candidates[root] = item = new GameInfo { Name = title, Root = root };
                if (steam != null) { item.SteamId = steam; item.Launcher = null; item.Name = title; }
                if (launcher != null && item.SteamId == null) { item.Launcher = launcher; item.Name = title; }
            }

            internal void Library(string path)
            {
                if (String.IsNullOrEmpty(path) || Libraries.Count >= 24) return;
                string apps = Local(path.Trim().Trim('"').TrimEnd('\\','/') + @"\steamapps",true);
                if (apps != null) Libraries.Add(apps);
            }

            internal void Entry(string id, RegistryKey entry)
            {
                string name = Title(Value(entry,"DisplayName"));
                string folder = Local(Value(entry,"InstallLocation"), true);
                string icon = Icon(Value(entry,"DisplayIcon"));
                if (Same.Equals(id,"ACLOS"))
                {
                    if (icon == null && folder != null) icon = Local(Path.Combine(folder,"aclos-launcher.exe"),false);
                    if (icon != null && Same.Equals(Path.GetFileName(icon),"aclos-launcher.exe") &&
                        Same.Equals(FileVersionInfo.GetVersionInfo(icon).ProductName,"无畏契约"))
                    {
                        if (Client == null) Client = icon;
                        var parent = Path.GetDirectoryName(Path.GetDirectoryName(icon));
                        if (Valorant == null && parent != null)
                            Valorant = Local(parent + @"\Tencent Games\VALORANT",true);
                    }
                    return;
                }
                if (Same.Equals(id,"AntiCheatExpert") || Same.Equals(name,"AntiCheatExpert"))
                {
                    // The shared component's InstallLocation must never be listed as a game.
                    const string suffix = @"\live\ShooterGame\Binaries\Win64\AntiCheatExpert\ACE-Setup64.exe";
                    if (icon != null && icon.EndsWith(@"\VALORANT" + suffix,StringComparison.OrdinalIgnoreCase))
                        Valorant = icon.Substring(0,icon.Length - suffix.Length);
                    return;
                }
                if (Same.Equals(id,"Steam"))
                {
                    Library(folder ?? (icon == null ? null : Path.GetDirectoryName(icon)));
                    return;
                }
                if (name == null) return;
                if (id.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase))
                {
                    if (folder == null) return;
                    string common = Path.GetDirectoryName(folder);
                    if (Same.Equals(Path.GetFileName(common),"common"))
                    {
                        string apps = Path.GetDirectoryName(common);
                        if (Same.Equals(Path.GetFileName(apps),"steamapps") && Libraries.Count < 24) Libraries.Add(apps);
                    }
                    Add(folder,name);
                    return;
                }
                if (Regex.IsMatch(name,@"anti.?cheat|redistributable|Visual C\+\+|\.NET Framework|Windows SDK|Windows Driver|Microsoft Update|Windows Desktop Runtime", RegexOptions.IgnoreCase)) return;
                Add(folder ?? (icon == null ? null : Path.GetDirectoryName(icon)),name,Launcher(folder,icon));
            }

            internal void WindowsEntries()
            {
                foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                    foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                        try
                        {
                            using (var baseKey = RegistryKey.OpenBaseKey(hive,view))
                            {
                                using (var steam = baseKey.OpenSubKey(@"SOFTWARE\Valve\Steam"))
                                    if (steam != null) Library(Value(steam,"SteamPath") ?? Value(steam,"InstallPath"));
                                using (var apps = baseKey.OpenSubKey(Uninstall))
                                {
                                    if (apps == null) continue;
                                    foreach (string id in apps.GetSubKeyNames().Take(1024))
                                    {
                                        try { using (var key = apps.OpenSubKey(id)) if (key != null) Entry(id,key); }
                                        catch (Exception) { }
                                    }
                                }
                            }
                        }
                        catch (Exception) { }
            }

            internal void SteamEntries()
            {
                foreach (string apps in Libraries.ToArray())
                    try
                    {
                        byte[] data = SmallFile(Path.Combine(apps,"libraryfolders.vdf"));
                        if (data != null)
                            foreach (string path in Values(Encoding.UTF8.GetString(data), "path").Take(24)) Library(path);
                    }
                    catch (Exception) { }
                int remaining = 512;
                foreach (string apps in Libraries)
                {
                    foreach (string manifest in Files(apps,"appmanifest_*.acf",remaining))
                    {
                        remaining--;
                        try
                        {
                            var file = Regex.Match(Path.GetFileName(manifest),@"^appmanifest_([1-9][0-9]{0,9})\.acf$",RegexOptions.IgnoreCase);
                            uint id;
                            if (!file.Success || !UInt32.TryParse(file.Groups[1].Value,out id)) continue;
                            byte[] data = SmallFile(manifest);
                            if (data == null) continue;
                            string text = Encoding.UTF8.GetString(data);
                            string appId = Values(text,"appid").FirstOrDefault();
                            string folder = Values(text,"installdir").FirstOrDefault();
                            if (appId != file.Groups[1].Value || Values(text,"StateFlags").FirstOrDefault() != "4" ||
                                String.IsNullOrWhiteSpace(folder) || folder != Path.GetFileName(folder) || folder == "." || folder == "..") continue;
                            string common = Path.Combine(apps,"common");
                            string root = Local(Path.Combine(common,folder),true);
                            if (root == null || !Same.Equals(Path.GetDirectoryName(root),common)) continue;
                            Add(root,Title(Values(text,"name").FirstOrDefault()),null,appId);
                        }
                        catch (Exception) { }
                    }
                }
            }

            internal void EpicEntries()
            {
                var location = Local(Path.Combine(ProgramData,@"Epic\EpicGamesLauncher\Data\Manifests"),true);
                var json = new DataContractJsonSerializer(typeof(EpicItem));
                foreach (string path in Files(location,"*.item",128))
                    try
                    {
                        byte[] data = SmallFile(path);
                        if (data == null) continue;
                        using (var input = new MemoryStream(data))
                        {
                            var item = (EpicItem)json.ReadObject(input);
                            if (!item.bIsIncompleteInstall) Add(Local(item.InstallLocation,true),Title(item.DisplayName));
                        }
                    }
                    catch (Exception) { }
            }
        }

        internal static List<GameInfo> Scan(string extraFolder = null)
        {
            var sources = new Sources();
            sources.WindowsEntries();
            sources.SteamEntries();
            sources.EpicEntries();
            string extra = Local(extraFolder,true);
            if (extra != null) sources.Add(extra,Title(Path.GetFileName(extra)));
            if (sources.Valorant != null) sources.Add(sources.Valorant,"无畏契约");

            int total = 5500;
            var found = new Dictionary<string,GameInfo>(Same);
            foreach (GameInfo item in sources.Candidates.Values
                .OrderByDescending(i => Same.Equals(i.Root, sources.Valorant) ? 5 : i.SteamId != null ? 4 :
                    i.Launcher != null ? 3 : Same.Equals(i.Root,extra) ? 2 : 1).ThenByDescending(i => i.Root.Length))
            {
                bool manual = Same.Equals(item.Root,extra);
                bool valorant = Same.Equals(item.Root,sources.Valorant);
                int limit = manual ? 640 : Math.Min(total, item.SteamId != null || valorant ? 200 : 48);
                if (limit <= 0) continue;
                int start = limit;
                string evidence = Search(item.Root,manual ? 8 : 6,ref limit);
                if (!manual) total -= start - limit;
                if (evidence == null) continue;
                if (valorant && Under(evidence, item.Root + @"\live\ShooterGame\Binaries\Win64\AntiCheatExpert") &&
                    Local(item.Root + @"\live\VALORANT.exe",false) != null)
                {
                    item.IsValorant = true;
                    item.Name = "无畏契约";
                    item.Launcher = sources.Client;
                    item.SteamId = null;
                }
                else if (valorant) continue;
                if (found.ContainsKey(evidence)) continue;
                item.Evidence = evidence;
                found.Add(evidence,item);
            }
            return found.Values.OrderByDescending(i => i.IsValorant).ThenBy(i => i.Name).ToList();
        }
    }
}
