using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal static class ClientTests
    {
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Registration = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ACLOS";

        private sealed class TestStore : SystemStore
        {
            internal string Icon, Folder, StartupName, StartupValue;

            internal override string[] Names(RegistryHive hive, RegistryView view, string path)
            {
                return hive == RegistryHive.CurrentUser && path == Run && StartupName != null
                    ? new[] { StartupName } : new string[0];
            }

            internal override Setting Read(Slot slot)
            {
                if (slot.Hive == RegistryHive.CurrentUser && slot.Path == Run && slot.Name == StartupName)
                    return Setting.From(StartupValue);
                if (slot.Hive == RegistryHive.LocalMachine && slot.View == RegistryView.Registry32 && slot.Path == Registration)
                    return Setting.From(slot.Name == "DisplayIcon" ? Icon : Folder);
                return Setting.From(null);
            }

            internal override void Write(Slot slot, Setting value) { throw new Exception("Unexpected write"); }
        }

        private static void Require(bool ok, string check)
        {
            if (!ok) throw new InvalidOperationException(check);
            Console.WriteLine("PASS " + check);
        }

        private static Plan Build(TestStore store)
        {
            var plan = new Plan(store);
            LauncherPlan.Build(plan, Mode.Ace, true);
            return plan;
        }

        internal static int Main()
        {
            Require(ClientInfo.Normalize(@"..\aclos-launcher.exe") == null, "Reject relative path");
            Require(ClientInfo.Normalize(@"\\host\folder\aclos-launcher.exe") == null, "Reject network path");
            Require(ClientInfo.Normalize(@"D:\a\..\b\aclos-launcher.exe") == @"D:\b\aclos-launcher.exe", "Canonical local path");
            Require(ClientInfo.CommandPath("\"%SystemRoot%\\app.exe\",0") == Environment.GetEnvironmentVariable("SystemRoot") + "\\app.exe",
                "Expand display icon");
            var source = new TestStore { StartupName = "LocalAceSwitch.China", StartupValue = @"C:\Other.exe" };
            Plan plan = Build(source);
            Require(plan.Issues.Count != 0 && !plan.Edits.Any(e => e.Slot.Name == source.StartupName), "Preserve occupied helper name");
            source.StartupName = "ACLOS";
            source.StartupValue = @"D:\unrelated\aclos-launcher.exe";
            plan = Build(source);
            Require(plan.Issues.Count != 0 && !plan.Edits.Any(e => e.Slot.Name == source.StartupName), "Preserve unregistered vendor namesake");
            string installed = ClientInfo.InstalledPath();
            if (installed == null)
            {
                Console.WriteLine("SKIP installed launcher checks: ACLOS is not registered");
                return 0;
            }
            source.StartupValue = "\"" + installed + "\" /login";
            Require(Build(source).Issues.Count > 0, "An existing launcher in Run alone is insufficient");
            source.Icon = "\"" + installed + "\",0";
            Require(ClientInfo.InstalledPath(new Plan(source).Value) == installed, "Quoted DisplayIcon with index in 32-bit view");
            source.Icon = null;
            source.Folder = "\"" + Path.GetDirectoryName(installed) + "\\.\"";
            Require(ClientInfo.InstalledPath(new Plan(source).Value) == installed, "Normalize InstallLocation");
            plan = Build(source);
            Require(plan.Issues.Count == 0 && !plan.Edits.Any(e => e.Slot.Path == Run && e.Slot.Name == "ACLOS"),
                "Preserve vendor command");
            source.StartupValue = @"D:\unrelated\aclos-launcher.exe";
            plan = Build(source);
            Require(plan.Issues.Count != 0 && !plan.Edits.Any(e => e.Slot.Name == source.StartupName), "Reject conflicting vendor path");
            Require(ClientInfo.VerifyPublisher(installed), "Verify installed publisher");
            Require(!ClientInfo.VerifyPublisher(typeof(ClientTests).Assembly.Location), "Reject unsigned test executable");
            return 0;
        }
    }
}
