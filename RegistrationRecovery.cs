using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;

namespace LocalAceSwitch
{
    internal interface IRegistrationSource
    {
        string[] Candidates();
        RegistrationEntry Capture(string name);
        string Block();
        string Skip(RegistrationEntry record);
        string Restore(RegistrationEntry record);
    }

    internal sealed class RegistrationPlan
    {
        internal BackupItem Source;
        internal RegistrationEntry[] Records = new RegistrationEntry[0];
        internal string Message, Root, Fingerprint;
        internal bool HadErrors { get; set; }
        internal string[] Lines = new string[0];
        internal int Count { get { return Records.Length; } }
    }
    internal static class RegistrationRecovery
    {
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        private static RegistrationPlan Empty(string message, BackupItem item)
        {
            return new RegistrationPlan { Message=message,Source=item };
        }
        internal static RegistrationPlan Preview(BackupItem item)
        {
            if (!InstallLocation.IsInstalled)
                return Empty("请使用已安装的主程序查看本机备份。",item);
            string root = InstallLocation.SharedDataFolder;
            if (item != null && !Same.Equals(root,item.Root))
                return Empty("个人数据目录中的历史备份只能查看。仅可恢复本机安装数据目录中的登记备份。",item);
            RegistrationArchive.CheckLocation(root,null);
            var plan = Plan(root,item,new RegistrationWindows());
            if (plan.Count > 0 && plan.Source != null) RegistrationArchive.CheckLocation(root,plan.Source);
            return plan;
        }

        internal static RegistrationPlan Plan(string root, BackupItem item, IRegistrationSource source)
        {
            var list = new List<RegistrationEntry>();
            var lines = new List<string>();
            string message;
            if (item == null)
            {
                BackupCatalog.AtRoot(root);
                string[] names = source.Candidates();
                if (names.Length > 256) return Empty("待检查项过多，请先核对游戏安装。",null);
                foreach (var name in names)
                {
                    RegistrationEntry record = null;
                    try { record = source.Capture(name); }
                    catch (Exception) { }
                    if (record == null || !record.Valid() || !Same.Equals(record.Name,name))
                    {
                        lines.Add(name + "　跳过，文件存在、仍在使用或配置不符合条件");
                        continue;
                    }
                    lines.Add(name + "　可备份，文件缺失且已停止");
                    list.Add(record);
                }
                if (list.Count > 64) return Empty("可备份的登记超过上限，请先核对安装。",null);
                message = list.Count == 0 ? "本机没有需要备份的旧登记，这是正常情况。已被清理的项目需要原电脑之前保存的备份。" :
                    "将保存到安装时选择的数据目录。原登记和其他备份都会保留。";
            }
            else
            {
                if (String.IsNullOrEmpty(item.Name) || !item.IsRegistration || !Same.Equals(item.Root,root))
                    return Empty("这份备份无法用于登记恢复。",item);
                var verified = BackupCatalog.Verify(item);
                if (verified.State != BackupState.Verified) return Empty("备份未通过校验。" + verified.Description,item);
                if (!RegistrationArchive.Bound(verified))
                    return Empty("没有匹配的本机凭证。外来备份、其他账户的备份和未核实的旧备份只能查看。请用游戏官方客户端修复。",item);
                RegistrationEntry[] records;
                try { records = RegistrationEntry.Decode(verified); }
                catch (Exception) { return Empty("登记内容不完整或不在支持范围内，已停止恢复。",item); }
                item = verified;
                string block = source.Block();
                if (block != null) return Empty(block,item);
                foreach (var record in records)
                {
                    string skip;
                    try { skip = source.Skip(record); }
                    catch (Exception) { skip = "无法确认配置或访问权限"; }
                    if (skip == null) list.Add(record);
                    lines.Add(record.Name + (skip == null ? "　可恢复，登记和驱动文件均缺失" : "　跳过，" + skip));
                }
                message = list.Count == 0 ? "没有需要恢复或能安全恢复的登记，已保留现有配置。" :
                    "共 " + records.Length + " 项，将跳过 " + (records.Length-list.Count) + " 项。仅补回旧登记。若显示名重复，Windows 将使用各自的登记名。";
            }
            var accepted = list.ToArray();
            return new RegistrationPlan { Source=item, Root=root, Records=accepted, Lines=lines.ToArray(), Message=message,
                Fingerprint=RegistrationArchive.Hash(RegistrationEntry.Encode(accepted)) };
        }

        internal static string Apply(RegistrationPlan approved)
        {
            string result = null;
            Engine.WithLock(delegate {
                var fresh = Preview(approved.Source);
                var source = new RegistrationWindows();
                result = Commit(approved,fresh,source);
            });
            return result;
        }
        internal static string Commit(RegistrationPlan approved, RegistrationPlan fresh, IRegistrationSource source)
        {
            if (approved.Count == 0 || fresh.Count == 0 || !Same.Equals(approved.Root,fresh.Root) ||
                approved.Fingerprint != fresh.Fingerprint || (approved.Source == null) != (fresh.Source == null) ||
                (approved.Source != null && (approved.Source.Name != fresh.Source.Name ||
                 approved.Source.ManifestDigest != fresh.Source.ManifestDigest)))
                throw new InvalidOperationException("备份或本机状态已发生变化，请重新预览。未执行本次操作。");
            if (fresh.Source == null)
            {
                var saved = RegistrationArchive.Capture(fresh.Root,fresh.Records,DateTime.Now);
                return "已备份 " + saved.RegistrationNames.Length + " 项并通过校验，原登记保持不变。";
            }
            int done = 0;
            var problems = new List<string>();
            foreach (var r in fresh.Records)
            {
                string result;
                try { result = source.Restore(r); }
                catch (Win32Exception e) { result = "Windows 返回错误 " + e.NativeErrorCode; }
                catch (Exception) { result = "未能确认恢复结果，请刷新后核对"; }
                if (result == null) done++;
                else problems.Add(r.Name + "　" + result);
            }
            approved.HadErrors = problems.Count > 0;
            string status = (done == 0 ? "本次没有确认恢复成功的项目。" :
                problems.Count == 0 ? "恢复完成。" : "部分项目未能恢复或核实，已补回的登记保留。") +
                "已核对成功 " + done + " 项，预览时跳过 " +
                (fresh.Lines.Length - fresh.Count) + " 项。";
            if (problems.Count != 0) status += "\n" + String.Join("\n",problems);
            return status + "\n备份已保留。恢复登记不会补齐驱动文件，游戏仍有问题时请用官方客户端修复。";
        }
    }
}
