using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LocalAceSwitch
{
    // No live restoration is invoked by this test program. The support verb
    // only binds a known historic export against an independently kept hash.
    internal static class RegistrationRecoveryTests
    {
        private static int checks;
        private static void Require(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            checks++;
        }
        private static RegistrationEntry Entry(int number)
        {
            string name = number%2 == 0 ? "ACE-CORE" + (1000 + number) : "ace-game-" + number;
            return new RegistrationEntry { Name=name, Values=new RegistrationEntry.Settings {
                Type=new RegistrationEntry.NumberValue { Type="DWord",Data=1 },
                Start=new RegistrationEntry.NumberValue { Type="DWord",Data=3 },
                ErrorControl=new RegistrationEntry.NumberValue { Type="DWord",Data=1 },
                DisplayName=new RegistrationEntry.TextValue { Type="String",Data=name },
                ImagePath=new RegistrationEntry.TextValue { Type="ExpandString",
                    Data=@"\SystemRoot\System32\drivers\" + name + ".sys" } } };
        }
        private sealed class Fake : IRegistrationSource
        {
            internal readonly List<RegistrationEntry> Files = new List<RegistrationEntry>();
            internal readonly HashSet<string> Present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal string Error, InUse;
            internal int Writes;
            public string[] Candidates() { return Files.Select(x=>x.Name).ToArray(); }
            public RegistrationEntry Capture(string name) { return Files.First(x=>x.Name == name); }
            public string Block() { return InUse; }
            public string Skip(RegistrationEntry r) { return Present.Contains(r.Name) ? "已有登记" : null; }
            public string Restore(RegistrationEntry r)
            {
                if (r.Name == Error) throw new UnauthorizedAccessException();
                if (Present.Add(r.Name)) { Writes++; return null; }
                return "已存在";
            }
        }
        private static void Run(string root)
        {
            var fake = new Fake();
            Func<BackupItem,RegistrationPlan> preview = entry => RegistrationRecovery.Plan(root,entry,fake);
            Require(preview(null).Count == 0,"no stale entries");
            fake.Files.Add(Entry(1));
            Require(preview(null).Count == 1,"single entry");
            for (int i=2;i<=7;i++) fake.Files.Add(Entry(i));
            var save = preview(null);
            Require(save.Count == 7,"different counts");
            string saved = RegistrationRecovery.Commit(save,preview(null),fake);
            Require(saved.Contains("7") && fake.Writes == 0,"capture must not change registrations");
            var item = BackupCatalog.Read(root).Items.Single();
            Require(BackupCatalog.Verify(item).State == BackupState.Verified,"archive verification");
            var original = preview(item);
            Require(original.Count==7 && fake.Writes == 0,"read only preview");
            fake.InUse="client running";
            Require(preview(item).Count==0,"busy");
            fake.InUse=null;
            fake.Present.Add(Entry(2).Name.ToLowerInvariant());
            var updated=preview(item);
            Require(updated.Count==6 && updated.Lines.Length==7,"case-insensitive skip");
            bool blocked=false;
            try { RegistrationRecovery.Commit(original,updated,fake); }
            catch (InvalidOperationException) { blocked=true; }
            Require(blocked && fake.Writes == 0,"confirmation invalidated");
            fake.Error=Entry(3).Name;
            string result=RegistrationRecovery.Commit(updated,preview(item),fake);
            Require(updated.HadErrors && result.Contains(fake.Error) && fake.Writes==5,"partial failure limited to its item");
            var retry = preview(item);
            string failed = RegistrationRecovery.Commit(retry,preview(item),fake);
            Require(retry.HadErrors && failed.Contains("没有确认恢复成功") && fake.Writes==5,"clear full failure");
            fake.Error=null;
            var remaining=preview(item);
            Require(remaining.Count==1,"resume at remaining item");
            RegistrationRecovery.Commit(remaining,preview(item),fake);
            Require(fake.Writes==6 && preview(item).Count==0,"idempotent");
            fake.Present.Clear();
            var approved=preview(item);
            fake.Present.Add(Entry(1).Name);
            RegistrationRecovery.Commit(approved,approved,fake);
            Require(fake.Writes==12,"per-item race guard");
            fake.Present.Clear();
            string proof=Path.Combine(root,"RegistrationProofs",item.Name+".bin");
            byte[] genuine=File.ReadAllBytes(proof),bad=(byte[])genuine.Clone();
            bad[bad.Length-5]^=1;
            File.WriteAllBytes(proof,bad);
            Require(preview(item).Count==0,"foreign credential");
            File.WriteAllBytes(proof,genuine);
            var copy=Path.Combine(root,"Other");
            Directory.CreateDirectory(copy);
            string source=Path.Combine(root,"Backups",item.Name);
            string dest=Path.Combine(copy,"Backups",item.Name);
            Directory.CreateDirectory(dest);
            foreach (string file in Directory.GetFiles(source)) File.Copy(file,Path.Combine(dest,Path.GetFileName(file)));
            var foreign = BackupCatalog.Read(copy).Items.Single();
            Require(RegistrationRecovery.Plan(copy,foreign,fake).Count==0,"backup without receipt");
            Require(RegistrationRecovery.Plan(root,foreign,fake).Count==0,"unregistered root");
            Require(preview(new BackupItem {Root=root,Name="Backup-4.6"}).Count==0,"program backup excluded");
            string json=Path.Combine(source,"records.json");
            File.AppendAllText(json," ");
            Require(preview(item).Count==0,"changed body");
            string manifest=Path.Combine(source,"SHA256.txt");
            var lines=File.ReadAllLines(manifest);
            File.WriteAllLines(manifest,lines.Select(s=>s.EndsWith("  records.json",StringComparison.Ordinal) ?
                RegistrationArchive.Hash(File.ReadAllBytes(json))+"  records.json" : s),new UTF8Encoding(false));
            Require(BackupCatalog.Verify(item).State == BackupState.Verified && preview(item).Count==0,"rehashed body still rejected");
            foreach(string value in new[]{"ACE-BOOT","ACE-OTHER","ABC",@"ACE-CORE11\sub","ACE-CORE14.sys","ACE-GAME-11x","ACE-CORE1\n"})
                Require(!RegistrationEntry.Candidate(value),"out of scope");
            var test=Entry(1);
            test.Values.Start.Data=1;
            Require(!test.Valid(),"boot or system start forbidden");
            test=Entry(1);
            test.Values.Type.Data=16;
            Require(!test.Valid(),"non-driver");
            test=Entry(1);
            test.Values.ImagePath.Data+= " --option";
            Require(!test.Valid(),"path arguments");
            test=Entry(1);
            test.Values.ImagePath.Data=@"\SystemRoot\System32\drivers\..\ace-game-1.sys";
            Require(!test.Valid(),"traversal");
            test=Entry(1);
            test.Values.ImagePath.Data=@"\\share\dir\ace-game-1.sys";
            Require(!test.Valid(),"remote path");
            test=Entry(1);
            test.Values.DisplayName.Data="something else";
            Require(!test.Valid(),"foreign name");
            Require(!RegistrationEntry.Candidate("ACE-CORE"),"generic name");
        }
        private static void Main(string[] args)
        {
            if (args.Length != 0)
            {
                Require(args.Length==4 && (args[0]=="--inspect" || args[0]=="--bind-known"),"invalid arguments");
                var backup = BackupCatalog.Read(args[1]).Items.Single(i=>i.Name==args[2] && i.IsRegistration);
                var checkedItem = BackupCatalog.Verify(backup);
                RegistrationArchive.CheckLocation(backup.Root,null);
                Require(checkedItem.State==BackupState.Verified && checkedItem.ManifestDigest==args[3],"prior digest mismatch");
                var decoded=RegistrationEntry.Decode(checkedItem);
                Console.WriteLine("PASS exact checksum and validated records: " + decoded.Length);
                var windows = new RegistrationWindows();
                foreach (var r in decoded)
                    Console.WriteLine(r.Name+" "+(windows.Skip(r) ?? "eligible"));
                if (args[0]=="--bind-known" && !RegistrationArchive.Bound(checkedItem))
                    RegistrationArchive.Bind(checkedItem,args[3]);
                var plan=RegistrationRecovery.Plan(backup.Root,backup,windows);
                if (plan.Count > 0) RegistrationArchive.CheckLocation(backup.Root,plan.Source);
                Console.WriteLine("Bound=" + RegistrationArchive.Bound(checkedItem)+" eligible="+plan.Count+" "+plan.Message);
                return;
            }
            var root = Path.Combine(Path.GetTempPath(),"AceRegistrationTest-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try { Run(root); Console.WriteLine("PASS " + checks + " isolated registration recovery checks"); }
            finally
            {
                if (Path.GetFullPath(root) == root && Path.GetFileName(root).StartsWith("AceRegistrationTest-",StringComparison.Ordinal)
                    && String.Equals(Path.GetDirectoryName(root),Path.GetTempPath().TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(root,true);
            }
        }
    }
}
