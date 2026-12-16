using System;
using System.IO;
using System.Threading;

namespace LocalAceSwitch
{
    // The login helper never fetches rules. Only the interactive program
    // loads a verified snapshot, and only discovery reads it.
    internal static class RuleClient
    {
        private static RuleDocument active;
        private static string Folder(string root) { return Path.Combine(root,UserData.Sid); }
        internal static string State
        {
            get
            {
                var rules=DiscoveryRules.Active;
                return rules.Revision==0 ? "内置规则" :
                    "R"+rules.Revision+"　·　"+rules.Count+" 条补充规则　·　签名已验证";
            }
        }

        private static void Activate(RuleDocument doc)
        {
            active=doc;
            DiscoveryRules.Publish(doc.Rules);
        }

        internal static string Initialize()
        {
            if (!InstallLocation.IsInstalled) return null;
            try
            {
                lock (AccountData.ProfileGate)
                {
                    string root=InstallLocation.DataFolder;
                    var cache=new RuleCache(Folder(root),FeedKey.Xml);
                    var doc=cache.Current;
                    if (doc==null && cache.Highest==0)
                    {
                        // A folder move keeps the old directory. Copy only
                        // authenticated rule bytes into the new account.
                        var previous=InstallLocation.PreviousDataFolder;
                        if (!String.IsNullOrEmpty(previous) &&
                            !String.Equals(root,previous,StringComparison.OrdinalIgnoreCase) &&
                            Directory.Exists(Folder(previous)))
                            cache.CopyPrior(new RuleCache(Folder(previous),FeedKey.Xml));
                        if (active!=null && active.Revision>cache.Highest)
                            cache.Save(active.Bytes,CancellationToken.None);
                        doc=cache.Current;
                    }
                    if (doc!=null && (active==null || doc.Revision>active.Revision)) Activate(doc);
                    return cache.Highest>(doc==null?0:doc.Revision) ?
                        "最新缓存未通过验证，已回退。可重新更新规则。" : null;
                }
            }
            catch (Exception) { return "无法读取规则缓存，已保留可用的识别规则。"; }
        }

        internal static bool Update(string localFile,CancellationToken token,IProgress<int> retry)
        {
            if (!InstallLocation.IsInstalled) throw new InvalidOperationException("请从已安装的主程序更新规则。");
            token.ThrowIfCancellationRequested();
            byte[] bytes=localFile==null ? UpdateClient.FetchRules(RuleDocument.Limit,token,retry) :
                RuleDocument.ReadSmall(localFile);
            var checkedDoc=RuleDocument.Verify(bytes,FeedKey.Xml);
            token.ThrowIfCancellationRequested();
            bool changed=false;
            // Do not hold the settings mutex during a network or file transfer.
            Engine.WithLock(delegate {
                lock (AccountData.ProfileGate)
                {
                    token.ThrowIfCancellationRequested();
                    if (active!=null && (checkedDoc.Revision<active.Revision ||
                        (checkedDoc.Revision==active.Revision && checkedDoc.Digest!=active.Digest)))
                        throw new InvalidDataException("规则版本过旧或同版本内容不一致，保留当前规则。");
                    var cache=new RuleCache(Folder(InstallLocation.DataFolder),FeedKey.Xml);
                    var saved=cache.Save(checkedDoc.Bytes,token);
                    changed=active==null || active.Digest!=saved.Digest;
                    Activate(saved);
                }
            });
            return changed;
        }
    }
}
