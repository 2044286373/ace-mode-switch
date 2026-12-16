using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // Exercises the production backup format and DPAPI with an entirely synthetic
    // settings store. No real service or registry call is allowed in this suite.
    internal static class RecoveryTests
    {
        private const string Approval = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private static readonly Slot Tray = new Slot { Hive = RegistryHive.LocalMachine,
            View = RegistryView.Registry64, Path = Approval, Name = "ACE-Tray" };
        private static readonly Slot Login = new Slot { Hive = RegistryHive.CurrentUser,
            View = RegistryView.Registry64, Path = Approval, Name = "LocalAceSwitch.China" };

        private sealed class MemoryStore : SystemStore
        {
            private readonly Dictionary<string,Setting> values =
                new Dictionary<string,Setting>(StringComparer.OrdinalIgnoreCase);
            internal int Writes;
            internal Slot LastWrite;
            internal override string[] Names(RegistryHive hive, RegistryView view, string path)
            {
                throw new Exception("Unexpected enumeration");
            }
            internal override void CheckServiceAccess(string name) { throw new Exception("Unexpected service access"); }
            internal override Setting Read(Slot slot)
            {
                Setting value;
                return values.TryGetValue(slot.Id, out value) ? value : Setting.From(null);
            }
            internal override void Write(Slot slot, Setting value)
            {
                values[slot.Id] = value;
                LastWrite = slot;
                Writes++;
            }
        }

        private static void Require(bool ok, string detail)
        {
            if (!ok) throw new Exception(detail);
        }
        private static void Reject(Action action, string detail)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new Exception(detail);
        }
        private static byte[] Marker(byte state, byte stamp)
        {
            var result = new byte[12];
            result[0] = state;
            result[4] = stamp;
            return result;
        }
        private static Plan Change(MemoryStore store, Slot slot, byte[] value)
        {
            var plan = new Plan(store);
            plan.Set(slot.Hive, slot.View, slot.Path, slot.Name, value);
            Require(plan.Edits.Count == 1, "Fixture has no changes");
            return plan;
        }
        private static void Commit(MemoryStore store, Slot slot, byte[] value)
        {
            var plan = Change(store,slot,value);
            Baseline.CheckConflicts(store,plan);
            Require(plan.Issues.Count == 0, "Unexpected conflict in valid switch");
            Baseline.WithBackup(store,plan).Apply(delegate {});
        }

        private static void CheckConflictAndDiscard()
        {
            var store = new MemoryStore();
            Require(!Baseline.CreatedLocal(store).HasValue && Baseline.Discard(store).Issues.Count > 0, "Missing record");
            var before = Marker(3,9);
            var external = Marker(3,17);
            store.Write(Tray,Setting.From(before));
            Commit(store,Tray,Marker(2,0));
            var created = Baseline.CreatedLocal(store);
            Require(created.HasValue && created.Value.Kind == DateTimeKind.Local, "Missing local timestamp");
            store.Write(Tray,Setting.From(external));
            int writes = store.Writes;
            var preview = Change(store,Tray,Marker(2,0));
            Baseline.CheckConflicts(store,preview);
            Require(preview.Issues.Any(s => s.Contains(Tray.Label)) && preview.Issues.Any(s => s.Contains("放弃旧备份")),
                "Preview should name the conflicting item and resolution");
            // Simulate a change after preview by bypassing the UI check entirely.
            var blocked = Baseline.WithBackup(store,Change(store,Tray,Marker(2,0)));
            Require(blocked.Issues.Count > 0 && blocked.Edits.Count == 0, "Commit should independently block drift");
            Reject(() => blocked.Apply(delegate {}), "Conflict was silently accepted");
            Require(Baseline.Restore(store).Issues.Count > 0, "Restore should not overwrite drift");
            var discard = Baseline.Discard(store);
            Require(discard.BackupTime == created && discard.Issues.Count == 0 && discard.Edits.Count == 1 &&
                Baseline.IsRecord(discard.Edits[0]) && discard.Edits[0].After.Data == null &&
                discard.Matches(Baseline.Discard(store)), "Discard plan edits another setting");
            Require(store.Writes == writes, "Preview wrote data");
            discard.Apply(delegate {});
            Require(store.Writes == writes+1 && store.LastWrite.Id == discard.Edits[0].Slot.Id &&
                !Baseline.Exists(store) && store.Read(Tray).Same(Setting.From(external)), "Discard touched settings");
            Commit(store,Tray,Marker(2,0));
            Baseline.Restore(store).Apply(delegate {});
            Require(store.Read(Tray).Same(Setting.From(external)), "New backup lost the external setting");
            Console.WriteLine("PASS preview and commit conflicts, selective discard, new initial values");
        }

        private static void CheckRoundTrip()
        {
            var store = new MemoryStore();
            var original = Marker(3,7);
            var external = Marker(3,8);
            store.Write(Tray,Setting.From(original));
            Commit(store,Tray,Marker(2,0));
            var first = Baseline.CreatedLocal(store);
            Commit(store,Tray,original);
            Commit(store,Login,Marker(2,0));
            store.Write(Tray,Setting.From(external));
            var restore = Baseline.Restore(store);
            Require(restore.Issues.Count == 0 && restore.BackupTime == first &&
                restore.Edits.All(e => e.Slot.Id != Tray.Id), "An already reverted setting prevented recovery");
            restore.Apply(delegate {});
            Require(store.Read(Login).Data == null && !Baseline.Exists(store) &&
                store.Read(Tray).Same(Setting.From(external)), "Round-trip recovery affected unrelated settings");
            Console.WriteLine("PASS round-trip changes left alone, remaining settings restored");
        }

        private static void CheckOwnerAndStaleRecord()
        {
            var store = new MemoryStore();
            var vendor = new Slot { Hive = RegistryHive.CurrentUser, View = RegistryView.Registry64,
                Path = Run, Name = "ACLOS" };
            var permission = new Slot { Hive = vendor.Hive, View = vendor.View, Path = Approval, Name = vendor.Name };
            store.Write(vendor,Setting.From(@"C:\Client\aclos-launcher.exe"));
            Commit(store,permission,Marker(3,0));
            store.Write(vendor,Setting.From(@"C:\Other\aclos-launcher.exe"));
            var different = Change(store,permission,Marker(2,0));
            Baseline.CheckConflicts(store,different);
            Require(different.Issues.Count > 0, "Changed approval target was missed");
            var old = Baseline.Discard(store);
            Commit(store,Tray,Marker(2,0));
            var current = Baseline.Discard(store);
            Require(!old.Matches(current), "Discard should not match a newer record");
            Reject(() => old.Apply(delegate {}), "Stale discard succeeded");
            Require(current.Matches(Baseline.Discard(store)), "New backup was removed");
            Reject(() => current.Apply(() => { throw new Exception("Injected failure"); }), "Failure expected");
            Require(current.Matches(Baseline.Discard(store)), "Failed discard lost record");
            var edit = current.Edits.Single();
            var bytes = (byte[])((byte[])edit.Before.Data).Clone();
            bytes[bytes.Length / 2] ^= 1;
            store.Write(edit.Slot,Setting.From(bytes));
            int writes = store.Writes;
            Reject(() => Baseline.Discard(store), "Invalid backup was accepted for deletion");
            Reject(() => Baseline.CreatedLocal(store), "Invalid backup returned a creation time");
            Require(store.Writes == writes && Baseline.Exists(store), "Invalid backup was touched");
            Console.WriteLine("PASS approval target, stale discard, rollback and corrupted record");
        }

        private static void CheckLegacyFormat()
        {
            // Independent 3.2 wire-format fixture, encrypted for the current test account only.
            var store = new MemoryStore();
            Commit(store,Tray,Marker(2,0));
            var slot = Baseline.Discard(store).Edits.Single().Slot;
            var created = new DateTime(2026,1,10,12,34,56,DateTimeKind.Utc);
            using (var payload = new MemoryStream())
            using (var writer = new BinaryWriter(payload, Encoding.UTF8))
            {
                writer.Write(1); writer.Write(created.Ticks); writer.Write(1);
                writer.Write(true); writer.Write(Tray.Path); writer.Write(Tray.Name);
                writer.Write(false); writer.Write("");
                writer.Write((int)RegistryValueKind.None);
                writer.Write((int)RegistryValueKind.Binary); writer.Write(Marker(2,0));
                writer.Flush();
                byte[] protectedValue = ProtectedData.Protect(payload.ToArray(),
                    Encoding.ASCII.GetBytes("LocalAceSwitch.Profile.v1"),DataProtectionScope.CurrentUser);
                store.Write(slot,Setting.From(protectedValue));
            }
            Require(Baseline.CreatedLocal(store) == created.ToLocalTime(), "3.2 creation time mismatch");
            Baseline.Restore(store).Apply(delegate {});
            Require(store.Read(Tray).Data == null && !Baseline.Exists(store), "3.2 restore failed");
            Console.WriteLine("PASS 3.2 encrypted record compatibility");
        }

        internal static int Main()
        {
            try
            {
                CheckConflictAndDiscard();
                CheckRoundTrip();
                CheckOwnerAndStaleRecord();
                CheckLegacyFormat();
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}
