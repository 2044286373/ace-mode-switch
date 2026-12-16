using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal static class PauseTests
    {
        private const string Service = "AntiCheatExpert Protection";
        private const string Driver = "ACE-ADVT";
        private static readonly string Images = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"AntiCheatExpert");
        private sealed class Fake : SystemStore
        {
            internal string Fail, Denied;
            internal bool Signed = true;
            internal readonly List<string> NamesList = new List<string>();
            private readonly Dictionary<string,Setting> values = new Dictionary<string,Setting>(StringComparer.OrdinalIgnoreCase);
            internal override void CheckServiceAccess(string name)
            {
                if (name == Denied) throw new UnauthorizedAccessException();
            }
            internal override string[] ComponentNames() { return NamesList.ToArray(); }
            internal override string[] Names(RegistryHive hive,RegistryView view,string path) { return new string[0]; }
            internal override bool TrustedComponent(string path) { return Signed; }
            internal override Setting Read(Slot slot)
            {
                Setting result;
                return values.TryGetValue(slot.Id,out result) ? result : Setting.From(null);
            }
            internal override void Write(Slot slot,Setting value)
            {
                if (slot.Service != null && slot.Service == Fail) { Fail = null; throw new IOException("simulated write failure"); }
                values[slot.Id] = value;
            }
            internal void Register(string name,int type,int start,string path)
            {
                if (!NamesList.Contains(name)) NamesList.Add(name);
                Write(Key(name,"Start"),Setting.From(start));
                Write(Key(name,"Type"),Setting.From(type));
                Write(Key(name,"ImagePath"),Setting.From(path));
            }
            internal int Start(string name) { return (int)Read(Key(name,"Start")).Data; }
            internal string Marker { get { return Read(PausePlan.Record).Data as string; } }
            internal Plan Make(Mode mode)
            {
                var plan = new Plan(this);
                PausePlan.Append(this,plan,mode);
                return plan;
            }
        }
        private static Slot Key(string name,string field)
        {
            return new Slot { Hive = RegistryHive.LocalMachine,View = RegistryView.Registry64,
                Name=field,Path=PausePlan.Services + name };
        }
        private static void Need(bool condition,string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }
        private static void Deny(Action operation)
        {
            try { operation(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Operation should have been rejected");
        }
        private static Fake Sample()
        {
            var f = new Fake();
            f.Register(Service,272,2,"\"" + Path.Combine(Images,"ACE-Service64.exe") + "\" -autorun");
            f.Register(Driver,1,3,@"\SystemRoot\System32\drivers\ACE-ADVT.sys");
            f.Register("ACE-GAME",1,4,Path.Combine(Images,"ACE-GAME.sys"));
            f.Register("ACE-OTHER",1,3,Path.Combine(Images,"ACE-OTHER.sys"));
            f.Register("ACE-CORE99",1,3,@"C:\test\ACE-CORE99.sys");
            f.Register("ACE-CORE100",16,3,Path.Combine(Images,"ACE-CORE100.sys"));
            f.Register("OtherService",16,2,Path.Combine(Images,"ACE-Service64.exe"));
            return f;
        }
        private static void Modes()
        {
            var f = Sample();
            var preview = f.Make(Mode.Daily);
            Need(preview.Edits.Count == 3 && preview.CoverageWarning && preview.Edits.First().Slot.Name == "PausedComponents","narrow scope");
            Need(f.Marker == null && f.Start(Driver) == 3 && f.Start(Service) == 2,"mutation in preview");
            var commit = Baseline.WithBackup(f,preview);
            Engine.ApplyReadBack(f,commit);
            Need(f.Marker != null && f.Start(Driver) == 4 && f.Start(Service) == 4,"pause failed");
            Need(f.Make(Mode.Daily).Edits.Count == 0 && f.Start("ACE-OTHER") == 3 && f.Start("OtherService") == 2,"extra mutation");
            var restore = f.Make(Mode.Ace);
            Need(restore.Edits.Last().Slot.Name == "PausedComponents","unsafe restore order");
            Engine.ApplyReadBack(f,restore);
            Need(f.Marker == null && f.Start(Driver) == 3 && f.Start(Service) == 2 && f.Start("ACE-GAME") == 4,"restoration");
            Need(f.Make(Mode.Ace).Edits.Count == 0 && !Baseline.Exists(f),"stray entries");
            Console.WriteLine("PASS original types, pre-disabled items, idempotence, unrelated services and paths");
        }
        private static void Conflicts()
        {
            var f = Sample();
            f.Signed = false;
            Need(f.Make(Mode.Daily).Edits.Count == 0,"untrusted identity");
            f.Signed = true;
            f.Denied = Service;
            Deny(()=>Engine.ApplyReadBack(f,f.Make(Mode.Daily)));
            Need(f.Marker == null && f.Start(Driver)==3,"denied preflight wrote");
            f.Denied = null;
            f.Fail = Service;
            Deny(()=>Engine.ApplyReadBack(f,f.Make(Mode.Daily)));
            Need(f.Marker == null && f.Start(Driver)==3,"write failure did not roll back");
            var stale = f.Make(Mode.Daily);
            f.Write(Key(Service,"Start"),Setting.From(3));
            Deny(()=>Engine.ApplyReadBack(f,stale));
            Need(f.Marker == null && f.Start(Driver)==3 && f.Start(Service)==3,"stale preview wrote");
            Engine.ApplyReadBack(f,f.Make(Mode.Daily));
            var marker = f.Marker;
            f.Fail = Service;
            Deny(()=>Engine.ApplyReadBack(f,f.Make(Mode.Ace)));
            Need(f.Marker == marker && f.Start(Driver)==4 && f.Start(Service)==4,"restore rollback");
            f.Write(Key(Service,"Start"),Setting.From(2));
            Deny(()=>Engine.ApplyReadBack(f,f.Make(Mode.Ace)));
            Need(f.Marker == marker && f.Start(Service)==2,"overrode external settings");
            f.Write(Key(Service,"Start"),Setting.From(4));
            f.Signed = false;
            Deny(()=>Engine.ApplyReadBack(f,f.Make(Mode.Ace)));
            f.Signed = true;
            f.Write(PausePlan.Record,Setting.From("OtherService|2|16|C:\\Windows\\other.exe"));
            Deny(()=>Engine.ApplyReadBack(f,f.Make(Mode.Ace)));
            Need(f.Start("OtherService")==2,"invalid recovery entry");
            Console.WriteLine("PASS unsigned, denied, interrupted switch and restore, stale data, tamper, external changes");
        }
        private static void Combined()
        {
            var store = Sample();
            store.Register("ACE-BOOT",1,3,Path.Combine(Images,"ACE-BOOT.sys"));
            var daily = Engine.Build(store,Mode.Daily);
            Need(daily.Issues.Count == 0,"legacy preview");
            var pause = Baseline.WithBackup(store,daily);
            Engine.ApplyReadBack(store,pause);
            Need(Baseline.Exists(store) && store.Marker != null && store.Start("ACE-BOOT")==4,"combined save");
            Need(Engine.Build(store,Mode.Daily).Edits.Count == 0,"second pause");
            Engine.ApplyReadBack(store,Engine.Recovery(store,false));
            Need(!Baseline.Exists(store) && store.Marker == null && store.Start("ACE-BOOT")==3 &&
                store.Start(Service)==2 && store.Start(Driver)==3,"combined recovery");
            foreach (var mode in new[] { Mode.Daily,Mode.Ace,Mode.Daily,Mode.Ace })
            {
                var preview = Engine.Build(store,mode);
                Baseline.CheckConflicts(store,preview);
                var changes = Baseline.WithBackup(store,preview);
                Engine.ApplyReadBack(store,changes);
                Need(Engine.Build(store,mode).Edits.Count == 0,"repeat switch");
                Need(store.Start("ACE-BOOT") == (mode==Mode.Ace ? 1 : 4) &&
                    store.Start(Service) == (mode==Mode.Ace ? 2 : 4) &&
                    store.Start(Driver) == (mode==Mode.Ace ? 3 : 4),"machine and per-account mismatch");
            }
            Engine.ApplyReadBack(store,Engine.Recovery(store,false));
            Need(store.Start("ACE-BOOT")==3 && store.Marker == null,"original 4.3 settings");
            Console.WriteLine("PASS combined user backup, machine record, repeated mode cycles, restore legacy configuration");
        }
        private static void Main(string[] args)
        {
            Modes(); Conflicts(); Combined();
            var check = new Plan(Sample());
            Engine.CheckIdle(check,new ComponentReport { Busy=true,CanPause=false });
            Need(check.Issues.Count == 1,"game guard");
            check = new Plan(Sample());
            Engine.CheckIdle(check,new ComponentReport { Unknown=true,CanPause=false });
            Need(check.Issues.Count == 1,"unknown status guard");
            if (args.Length == 1 && args[0]=="--inspect")
            {
                var state = Engine.Inspect();
                Console.WriteLine(state.Status + " / " + state.Components.Summary);
                Console.WriteLine(state.Components.Detail);
                Console.WriteLine("Idle check: " + state.Components.CanPause + " daily edits: " + state.Daily.Edits.Count);
                foreach (var issue in state.Daily.Issues) Console.WriteLine(issue);
            }
        }
    }
}
