using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace LocalAceSwitch
{
    // Synthetic registration, process and menu inputs. Never open a live tray menu here.
    internal static class LauncherTrayTests
    {
        private static void Check(bool ok,string reason)
        {
            if (!ok) { Console.Error.WriteLine("FAIL " + reason); Environment.Exit(1); }
        }
        private static ExitTarget Owner(string path)
        {
            return new ExitTarget { Name="无畏契约",Pid=43,Path=path,Started=100,Window=new IntPtr(42),Tray=true,Icon=3 };
        }
        internal static int Main()
        {
            var game = new GameInfo { IsValorant=true, Name="无畏契约", Root=@"E:\朋友的游戏\Valorant",
                Launcher=@"F:\国服 登录器\ACLOS\aclos-launcher.exe",
                Evidence=@"E:\朋友的游戏\Valorant\live\ShooterGame\Binaries\Win64\AntiCheatExpert\ACE-Setup64.exe" };
            string file=@"F:\国服 登录器\ACLOS\Launcher\无畏契约登录器.exe";
            Check(game.TrayLauncher==file && ExitWindows.Candidates(new List<GameInfo>{game}).Single(x=>x.Tray).Path==file,
                "separate game and client disks");
            var inventory = new ComponentReport.Inventory();
            inventory.Game(game);
            inventory.Process("无畏契约登录器.exe",@"F:\Other\Launcher\无畏契约登录器.exe");
            inventory.Process("ACE-Tray.exe",null);
            Check(!inventory.Report().GameActive && inventory.Report().CanPause,"same filename elsewhere or ACE tray");
            for(int i=0;i<7;i++) inventory.Process("无畏契约登录器.exe",file);
            var occupied=inventory.Report();
            Check(occupied.GameActive && !occupied.CanPause && occupied.TrayClientProcesses==7 &&
                !occupied.Detail.Contains(file),"bootstrap gone, client still blocks, no path disclosure");
            var target=Owner(file);
            foreach(Action<ExitTarget> mutate in new Action<ExitTarget>[] { x=>x.Icon=4,x=>x.Tray=false,x=>x.Window=IntPtr.Zero,
                x=>x.Pid++,x=>x.Game=true,x=>x.Started++,x=>x.Path=@"F:\Other\Launcher\无畏契约登录器.exe" })
            {
                var changed=Owner(file);
                mutate(changed);
                Check(!ExitWindows.SameWindow(target,changed),"reject changed icon/identity");
            }
            var helper=new ExitTarget { Pid=50, Path=file };
            Check(ExitWindows.DistinctLaunchers(new List<ExitTarget>{target,helper}).Single()==target,"one client");
            var second=Owner(file);
            second.Pid++;
            Check(ExitWindows.DistinctLaunchers(new List<ExitTarget>{target,second,helper}).Count==0,"ambiguous client");
            Check(LauncherTray.IsExitName("退出") && LauncherTray.IsExitName("退出启动器"),"normal quit");
            foreach(var label in new[]{null,"退出登录","退出账号","注销","切换账号","退出游戏","进入游戏","退出并清理","Exit account","退出…"})
                Check(!LauncherTray.IsExitName(label),"unsafe menu item");
            Check(!ExitWindows.Request(target,new CancellationToken(true)),"cancel before request");
            int calls=0,scans=0;
            var idle=new ComponentReport.Inventory().Report();
            var result=ExitAssist.Run(Mode.Daily,new[]{target},CancellationToken.None,()=>++scans<3 ? occupied : idle,
                t=> {calls++;return true;},delegate {},2000,2);
            Check(result==ExitResult.Ready && calls==1 && scans==3,"wait for all client processes, do not repeat");
            string message="";
            result=ExitAssist.Run(Mode.Daily,new[]{target},CancellationToken.None,()=>occupied,
                t=>false,text=>message=text,70,2);
            Check(result==ExitResult.TimedOut && message.Contains("托盘菜单"),"unavailable menu blocks");
            var other = new ComponentReport.Inventory();
            other.Game(game);
            other.Process("VALORANT.exe",game.Root+@"\live\VALORANT.exe");
            scans=0;
            result=ExitAssist.Run(Mode.Daily,new[]{target},CancellationToken.None,()=>++scans==1 ? occupied : other.Report(),
                t=>false,text=>message=text,100,2);
            Check(result==ExitResult.TimedOut && message.Contains("游戏相关") && !message.Contains("托盘菜单"),"manual tray exit");
            game.Launcher=@"F:\Other\Steam.exe";
            Check(game.TrayLauncher==null,"platform");
            game.Launcher=null;
            Check(game.TrayLauncher==null,"not installed");
            Console.WriteLine("PASS tray client paths, identity changes, duplicates, menu labels, cancellation, refusal and release");
            return 0;
        }
    }
}
