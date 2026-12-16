using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // Additional game components are machine-wide. Keep the pre-pause settings
    // independently of any one user's encrypted configuration history.
    internal static class PausePlan
    {
        internal const string Root = @"SOFTWARE\LocalAceSwitch";
        internal const string Services = @"SYSTEM\CurrentControlSet\Services\";
        internal static readonly Slot Record = new Slot { Hive = RegistryHive.LocalMachine, View = RegistryView.Registry64,
            Path = Root, Name = "PausedComponents", MachinePause = true };
        private static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"AntiCheatExpert");
        private static readonly string Drivers = Path.Combine(Environment.SystemDirectory,"drivers");
        private static readonly StringComparer Eq = StringComparer.OrdinalIgnoreCase;
        private const int Disabled = 4;
        private static readonly Regex Driver = new Regex(@"^ACE-(BASE|ADVT|CORE[0-9]{1,8}|GAME(-[0-9]{1,3})?|SSC-DRV64)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        internal static bool Related(string name)
        {
            return name.StartsWith("ACE-",StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("AntiCheatExpert",StringComparison.OrdinalIgnoreCase);
        }
        private static bool Allowed(string name)
        {
            return Eq.Equals(name,"AntiCheatExpert Service") || Eq.Equals(name,"AntiCheatExpert Protection") ||
                Driver.IsMatch(name);
        }
        internal static string Resolve(string name, int type, string image)
        {
            if (String.IsNullOrWhiteSpace(image)) return null;
            string file = image.Trim();
            if (file.StartsWith("\"",StringComparison.Ordinal))
            {
                int end = file.IndexOf('"',1);
                if (end < 2) return null;
                string args = file.Substring(end+1).Trim();
                if (args.Length > 0 && (type == 1 || !Eq.Equals(args,"-autorun"))) return null;
                file = file.Substring(1,end-1);
            }
            if (file.StartsWith(@"\??\",StringComparison.Ordinal)) file = file.Substring(4);
            if (file.StartsWith(@"\SystemRoot\",StringComparison.OrdinalIgnoreCase))
                file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),file.Substring(12));
            if (Driver.IsMatch(name) && type == 1)
            {
                if (Eq.Equals(name,"ACE-SSC-DRV64"))
                    return Eq.Equals(file,Path.Combine(Home,@"SGuard\x64\plugins\ACE-SSC-DRV64.sys")) ? file : null;
                return Eq.Equals(file,Path.Combine(Drivers,name+".sys")) || Eq.Equals(file,Path.Combine(Home,name+".sys"))
                    ? file : null;
            }
            if (type != 16 && type != 272) return null;
            if (Eq.Equals(name,"AntiCheatExpert Protection"))
                return Eq.Equals(file,Path.Combine(Home,"ACE-Service64.exe")) ||
                    Eq.Equals(file,Path.Combine(Home,"ACE-Service.exe")) ? file : null;
            if (Eq.Equals(name,"AntiCheatExpert Service"))
                return Eq.Equals(file,Path.Combine(Home,@"SGuard\x64\SGuardSvc64.exe")) ||
                    Eq.Equals(file,Path.Combine(Home,@"SGuard\x86\SGuardSvc.exe")) ||
                    Eq.Equals(file,Path.Combine(Home,"ACE-Service64.exe")) ? file : null;
            return null;
        }

        internal static SortedDictionary<string,string> Load(Setting record)
        {
            var originals = new SortedDictionary<string,string>(Eq);
            if (record.Data == null) return originals;
            string value = record.Data as string;
            if (record.Kind != RegistryValueKind.String || String.IsNullOrEmpty(value) || value.Length > 16384)
                throw new InvalidDataException();
            foreach (string row in value.Split('\n'))
            {
                string[] cols = row.Split('|');
                int start, type;
                if (cols.Length != 4 || !Allowed(cols[0]) || !Int32.TryParse(cols[1],out start) ||
                    !Int32.TryParse(cols[2],out type) || !ValidStart(type,start) ||
                    Resolve(cols[0],type,cols[3]) == null || originals.ContainsKey(cols[0]) || originals.Count >= 64)
                    throw new InvalidDataException();
                originals.Add(cols[0],row);
            }
            return originals;
        }
        private static bool ValidStart(int type, int start)
        {
            return start == 3 || (type == 1 ? start == 1 : start == 2);
        }
        internal static bool Verified(SystemStore store,string file)
        {
            try { return store.TrustedComponent(file); }
            catch { return false; }
        }

        // File.Exists also returns false on access failures. Only a confirmed
        // absence is eligible for the neutral, stopped-registration notice.
        internal static bool ConfirmedMissing(string path)
        {
            return DriverResidue.ConfirmedMissing(path);
        }

        internal static void DescribeCoverage(Plan plan, ComponentReport observation)
        {
            var inactive = new List<string>();
            var residual = new List<string>();
            var unresolved = new List<string>();
            foreach (var name in plan.MissingFiles)
            {
                if (observation != null && observation.ConfirmedStopped(name)) inactive.Add(name);
                else if (observation != null && observation.ConfirmedResidue(name)) residual.Add(name);
                else unresolved.Add(name);
            }
            plan.InactiveMissing = inactive.ToArray();
            plan.ResidualMissing = residual.ToArray();
            var warnings = new List<string>();
            if (unresolved.Count > 0)
                warnings.Add("文件缺失，组件仍在运行或无法确认已停止　" + String.Join("、",unresolved));
            if (plan.Unverified.Length > 0)
                warnings.Add("无法核实文件、身份或启动设置　" + String.Join("、",plan.Unverified));
            plan.WarningDetail = String.Join("\n",warnings);
            plan.CoverageWarning = warnings.Count > 0;
        }

        internal static void Append(SystemStore store, Plan plan, Mode mode)
        {
            var record = store.Read(Record);
            if (mode == Mode.Ace && record.Data == null) return;
            SortedDictionary<string,string> originals;
            try { originals = Load(record); }
            catch (InvalidDataException)
            {
                plan.Check(false,"组件原启动记录未通过校验，已保留设置，请先核对安装。");
                return;
            }
            var names = new SortedSet<string>(store.ComponentNames().Where(n=>Related(n) && !Eq.Equals(n,"ACE-BOOT")),Eq);
            var missing = new List<string>();
            var skipped = new List<string>();
            int verified = 0;
            foreach (var name in names)
            {
                string previous;
                bool owned = originals.TryGetValue(name,out previous);
                if (!owned && mode == Mode.Ace) continue;
                if (!Allowed(name)) { skipped.Add("其他登记"); continue; }
                string key = Services + name;
                object typeRaw = plan.Value(RegistryHive.LocalMachine,RegistryView.Registry64,key,"Type");
                int type = typeRaw is int ? (int)typeRaw : -1;
                string path = Resolve(name,type,plan.Value(RegistryHive.LocalMachine,RegistryView.Registry64,key,"ImagePath") as string);
                object raw = plan.Value(RegistryHive.LocalMachine,RegistryView.Registry64,key,"Start");
                int start = raw is int ? (int)raw : -1;
                if (path == null || (!ValidStart(type,start) && start != Disabled) || !Verified(store,path))
                {
                    if (owned) plan.Check(false,name + " 的安装或签名有变，已保留原设置。请先使用官方客户端修复。");
                    if (!owned && (ValidStart(type,start) || start == Disabled) && ConfirmedMissing(path))
                        missing.Add(name);
                    else skipped.Add(name);
                    continue;
                }
                verified++;
                if (owned)
                {
                    string[] fields = previous.Split('|');
                    int before = Int32.Parse(fields[1]);
                    if (!Eq.Equals(path,fields[3]) || type != Int32.Parse(fields[2]) || (start != Disabled && start != before))
                    {
                        plan.Check(false,name + " 的配置已由其他程序更改，未覆盖。");
                        continue;
                    }
                    if (mode == Mode.Ace)
                    {
                        plan.Service(name,before,true);
                        originals.Remove(name);
                        continue;
                    }
                }
                // Do not assume ownership of a service already disabled by another application.
                if (start == Disabled) continue;
                if (!owned) originals.Add(name,String.Join("|",name,start.ToString(),type.ToString(),path));
                plan.Service(name,Disabled,true);
            }
            foreach (string name in originals.Keys)
                if (!names.Contains(name)) plan.Check(false,name + " 登记已变化，原值已保留，请先核对官方安装。");
            var after = Setting.From(originals.Count == 0 ? null : String.Join("\n",originals.Values));
            if (originals.Count > 64 || (after.Data != null && ((string)after.Data).Length > 16384))
                plan.Check(false,"检测到的组件数量异常，未写入。");
            if (!after.Same(record))
            {
                var change = new Edit { Slot = Record, Before = record, After = after };
                if (mode == Mode.Daily) plan.Edits.Insert(0,change);
                else plan.Edits.Add(change);
            }
            plan.MissingFiles = missing.ToArray();
            plan.Unverified = skipped.ToArray();
            plan.ComponentNote = "除预启动驱动外，已核验 " + verified + " 项。";
            DescribeCoverage(plan,null);
        }
    }
}
