using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LocalAceSwitch
{
    // No registry access, live process inspection or UI interaction.
    internal static class WeGameTests
    {
        private const string Signer = "Tencent Technology (Shenzhen) Company Limited";
        private static void Check(bool condition,string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }

        internal static int Main()
        {
            const string folder = @"F:\游戏 空间\腾讯平台";
            const string file = folder + @"\WeGame.exe";
            foreach (string name in new[] { "WeGame.exe", "wegameLauncher.exe", "WeGameApp.exe" })
                Check(WeGameRegistration.Matches(Path.Combine(folder,name),"WeGame",name,Signer),"verified client");
            foreach (string name in new[] { "WeGameHelper.exe", "Uninstall.exe", "WeGameService.exe",
                "WeGame.exe.bak", "GameLauncher.exe", "ACE-Tray.exe", "WeGameUpdate.exe" })
                Check(!WeGameRegistration.Matches(Path.Combine(folder,name),"WeGame",name,Signer),"other executable");
            foreach (string path in new[] { null, "", "WeGame.exe", @"F:\WeGame.exe", @"\\server\app\WeGame.exe",
                @"F:\Tools\..\WeGame.exe", @"F:\ACE-Tray\WeGame.exe", @"F:\AntiCheatExpert\WeGame.exe",
                @"F:\SGuard\WeGame.exe", @"F:\WeGame\Service\WeGame.exe", @"F:\WeGameApps\Game\WeGame.exe" })
                Check(!WeGameRegistration.Matches(path,"WeGame","WeGame.exe",Signer),"unexpected path");
            foreach (string signer in new[] { null, "", "Tencent", Signer+" extra" })
                Check(!WeGameRegistration.Matches(file,"WeGame","WeGame.exe",signer),"wrong signer");
            foreach (string title in new[] { null, "", "Tencent", "Game", "WeGame Service", "WeGame Helper" })
                Check(!WeGameRegistration.Matches(file,title,"WeGame.exe",Signer),"wrong product");
            foreach (string original in new[] { null, "", "WeGameApp.exe", "Other.exe", "WeGameHelper.exe" })
                Check(!WeGameRegistration.Matches(file,"WeGame",original,Signer),"renamed file");

            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string icon in new[] { null, @"D:\Other\Uninstall.exe", @"""D:\Other\WeGame.exe"" --run",
                @"D:\Other\WeGame.exe:bad", @"\\server\WeGame\WeGame.exe", @"D:\Other\..\WeGame.exe" })
                WeGameRegistration.Add(folders,icon,true);
            Check(folders.Count == 0,"ignored unrelated icons");
            WeGameRegistration.Add(folders,"\""+file+"\",-1",true);
            Check(folders.SetEquals(new[]{folder}),"quoted icon and index");
            WeGameRegistration.Add(folders,folder.ToUpperInvariant()+"\\",false);
            WeGameRegistration.Add(folders,@"D:\OldInstall",false);
            Check(WeGameRegistration.Resolve(folders,p=>p==file).Single()==file,"duplicate registrations and stale path");
            Check(!WeGameRegistration.Resolve(folders,p=>true).Any(),"conflicting live installations");
            Check(!WeGameRegistration.Resolve(folders,p=>false).Any(),"no local file");
            Console.WriteLine("PASS WeGame local records, identity, platform paths, exclusions and conflicts");
            return 0;
        }
    }
}
