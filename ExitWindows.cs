using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace LocalAceSwitch
{
    internal sealed class ExitTarget
    {
        internal string Name, Path;
        internal int Pid;
        internal bool Game;
        internal bool Tray;
        internal uint Icon;
        internal long Started;
        internal IntPtr Window;
        internal GameInfo Source;
    }

    // The only non-window target is the verified launcher's own notification icon.
    internal static class ExitWindows
    {
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        private const string ValorantBin = @"\live\ShooterGame\Binaries\Win64";
        private static readonly Regex ProtectedPath = new Regex(
            @"(?:^|\\)ACE[-_.\\]|SGuard|anti.?cheat|battleye",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex SharedPlatform = new Regex(
            @"steam|epicgames|wegame|riotclient|ubisoft|battle[.]net|galaxyclient|gamecenter|eaapp|eadesktop",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static void Add(List<ExitTarget> list, GameInfo source, string path, bool game, bool tray = false)
        {
            // Protected folders apply to the entire executable path. A signed
            // game can live under a platform's library, but never close the platform.
            if (String.IsNullOrEmpty(path) || ProtectedPath.IsMatch(path) ||
                SharedPlatform.IsMatch(game ? Path.GetFileName(path) : path)) return;
            list.Add(new ExitTarget { Name = source.Name, Path = path, Game = game, Tray = tray, Source = source });
        }

        // Deliberately narrow. A process somewhere below a game directory can
        // block switching, but that does not mean it is a game window.
        internal static List<ExitTarget> Candidates(List<GameInfo> games)
        {
            var list = new List<ExitTarget>();
            foreach (var game in games)
            {
                if (String.IsNullOrEmpty(game.Root) || String.IsNullOrEmpty(game.Evidence) ||
                    !game.Evidence.StartsWith(game.Root + "\\",StringComparison.OrdinalIgnoreCase)) continue;
                string marker = Path.GetDirectoryName(game.Evidence);
                if (game.IsValorant)
                {
                    string bin = game.Root + ValorantBin;
                    if (!Same.Equals(marker,bin + @"\AntiCheatExpert")) continue;
                    Add(list,game,game.Root + @"\live\VALORANT.exe",true);
                    Add(list,game,bin + @"\VALORANT-Win64-Shipping.exe",true);
                }
                else if (marker.EndsWith(@"\Binaries\Win64\AntiCheatExpert",StringComparison.OrdinalIgnoreCase))
                {
                    string bin = Path.GetDirectoryName(marker);
                    string project = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(bin)));
                    if (Regex.IsMatch(project,@"^[a-zA-Z0-9_]{2,64}$"))
                        Add(list,game,bin + "\\" + project + "-Win64-Shipping.exe",true);
                }
                if (!String.IsNullOrEmpty(game.SteamId) || String.IsNullOrEmpty(game.Launcher) ||
                    games.Any(g => g != game && Same.Equals(g.Launcher,game.Launcher))) continue;
                if (game.IsValorant ? Same.Equals(Path.GetFileName(game.Launcher),ClientInfo.ChinaExe) :
                    GameCatalog.Launcher(game.Root,game.Launcher) != null)
                {
                    Add(list,game,game.Launcher,false);
                    if (game.TrayLauncher != null) Add(list,game,game.TrayLauncher,false,true);
                }
            }
            return list.GroupBy(t => t.Path,Same).Where(g => g.Count() == 1).Select(g => g.First()).ToList();
        }

        private static bool Verified(ExitTarget item)
        {
            if (!Same.Equals(GameCatalog.Local(item.Path,false),item.Path)) return false;
            using (var file = File.Open(item.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!item.Game)
                {
                    if (item.Source.IsValorant)
                    {
                        string path = ClientInfo.InstalledPath();
                        if (!Same.Equals(path,item.Source.Launcher) || !ClientInfo.VerifyPublisher(file)) return false;
                        if (!item.Tray) return Same.Equals(path,item.Path);
                        return Same.Equals(item.Source.TrayLauncher,item.Path) &&
                            Same.Equals(GameCatalog.Local(path,false),path) && ClientInfo.VerifyPublisher(path) &&
                            Same.Equals(FileVersionInfo.GetVersionInfo(item.Path).ProductName,"无畏契约登录器");
                    }
                    string original = FileVersionInfo.GetVersionInfo(item.Path).OriginalFilename;
                    return (String.IsNullOrEmpty(original) || Same.Equals(original,Path.GetFileName(item.Path))) &&
                        GameEntry.Eligible(item.Source);
                }
                string signer = ClientInfo.VerifiedPublisher(file);
                if (String.IsNullOrWhiteSpace(signer)) return false;
                if (item.Source.IsValorant)
                    return Same.Equals(signer,"Riot Games, Inc.") || Same.Equals(signer,"Tencent Technology (Shenzhen) Company Limited");
                string product = FileVersionInfo.GetVersionInfo(item.Path).ProductName;
                return !String.IsNullOrWhiteSpace(product) && Same.Equals(product.Trim(),item.Name);
            }
        }

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr window);

        internal static bool SameAccount(string sid, int session, string owner, int ownerSession)
        {
            return !String.IsNullOrEmpty(sid) && session > 0 && session == ownerSession && sid == owner;
        }

        private static bool Owned(Process process)
        {
            using (var me = Process.GetCurrentProcess())
            using (var id = WindowsIdentity.GetCurrent())
            using (var instance = new ManagementObject("Win32_Process.Handle='" +
                process.Id.ToString(CultureInfo.InvariantCulture) + "'"))
            using (var result = instance.InvokeMethod("GetOwnerSid", null,
                new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(3) }))
                return (uint)result["ReturnValue"] == 0 &&
                    SameAccount(id.User.Value, me.SessionId, result["Sid"] as string, process.SessionId);
        }

        internal static bool SameWindow(ExitTarget expected, ExitTarget live)
        {
            return live != null && expected != null && expected.Pid > 0 && expected.Window != IntPtr.Zero &&
                expected.Started > 0 && expected.Pid == live.Pid && expected.Window == live.Window &&
                expected.Started == live.Started && Same.Equals(expected.Path,live.Path) &&
                expected.Name == live.Name && expected.Game == live.Game &&
                expected.Tray == live.Tray && expected.Icon == live.Icon && (!expected.Tray || (!expected.Game && expected.Icon != 0));
        }

        private static bool Visible(Process process, IntPtr window)
        {
            int pid;
            return window != IntPtr.Zero && IsWindowVisible(window) && IsWindowEnabled(window) &&
                GetWindowThreadProcessId(window,out pid) != 0 && pid == process.Id &&
                !String.IsNullOrWhiteSpace(process.MainWindowTitle);
        }

        private static ExitTarget Inspect(Process process, ExitTarget candidate)
        {
            uint icon = 0;
            IntPtr window = candidate.Tray ? LauncherTray.Host(process.Id,out icon) : IntPtr.Zero;
            bool tray = window != IntPtr.Zero;
            if (!tray)
            {
                // Never treat a renderer/helper of the multi-process login client as a launcher.
                if (candidate.Tray) return null;
                icon = 0;
                window = process.MainWindowHandle;
            }
            if (window == IntPtr.Zero || (!tray && !Visible(process,window)) ||
                !Same.Equals(process.MainModule.FileName,candidate.Path)) return null;
            long started = process.StartTime.ToUniversalTime().Ticks;
            if (!Owned(process) || !Verified(candidate)) return null;
            process.Refresh();
            if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != started) return null;
            if (tray)
            {
                if (!LauncherTray.Matches(process.Id,window,icon)) return null;
            }
            else if (window != process.MainWindowHandle || !Visible(process,window)) return null;
            return new ExitTarget { Pid = process.Id, Started = started, Window = window, Name = candidate.Name,
                Path = candidate.Path, Game = candidate.Game, Tray=tray, Icon=icon };
        }

        internal static List<ExitTarget> Find()
        {
            var result = new List<ExitTarget>();
            foreach (var candidate in Candidates(GameCatalog.Scan()))
            {
                Process[] matches = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(candidate.Path));
                try
                {
                    foreach (Process process in matches)
                    {
                        try
                        {
                            var target = Inspect(process,candidate);
                            if (target != null) result.Add(target);
                        }
                        catch (Exception) { /* Exited or could not verify. Never guess by name. */ }
                    }
                }
                finally { foreach (var match in matches) match.Dispose(); }
            }
            return DistinctLaunchers(result);
        }

        internal static List<ExitTarget> DistinctLaunchers(List<ExitTarget> targets)
        {
            // When the same client owns both a tray icon and visible auxiliary
            // windows, offer only the single verified icon owner. Ambiguity blocks it.
            return targets.Where(x => {
                if (x.Game) return true;
                int icons = targets.Count(y => y.Tray && Same.Equals(x.Path,y.Path));
                return icons == 0 || (icons == 1 && x.Tray);
            }).ToList();
        }

        internal static bool Request(ExitTarget item,System.Threading.CancellationToken stop)
        {
            try
            {
                if (item == null || item.Pid <= 0 || item.Window == IntPtr.Zero || stop.IsCancellationRequested) return false;
                var current = Candidates(GameCatalog.Scan()).SingleOrDefault(x => Same.Equals(item.Path,x.Path));
                if (current == null) return false;
                using (var process = Process.GetProcessById(item.Pid))
                {
                    if (!SameWindow(item,Inspect(process,current)) || stop.IsCancellationRequested) return false;
                    if (item.Tray)
                        return current.Tray && LauncherTray.Exit(item,stop,() => !process.HasExited &&
                            Find().Any(live => SameWindow(item,live)));
                    return process.CloseMainWindow();
                }
            }
            catch (Exception) { return false; }
        }
    }
}
