using System;
using System.IO;
using System.Threading;

namespace LocalAceSwitch
{
    // The login helper never fetches rules. Signed discovery records and
    // tray adapters have separate revisions, destinations and consumers.
    internal static class RuleClient
    {
        private static RuleDocument discovery, adapters;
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

        internal static string LauncherState
        {
            get
            {
                var rules=LauncherRules.Active;
                return rules.Revision==0 ? "内置适配" :
                    "L"+rules.Revision+"　·　"+rules.Count+" 条适配规则　·　签名已验证";
            }
        }
        internal static string LauncherWarning { get; private set; }

        private static void Activate(RuleDocument doc)
        {
            if (doc.Launchers!=null)
            {
                adapters=doc;
                LauncherRules.Publish(doc.Launchers);
            }
            else
            {
                discovery=doc;
                DiscoveryRules.Publish(doc.Rules);
            }
        }

        internal static string Initialize()
        {
            if (!InstallLocation.IsInstalled) { LauncherWarning=null; return null; }
            lock (AccountData.ProfileGate)
            {
                LauncherWarning=Load(true);
                return Load(false);
            }
        }

        private static string Load(bool launchers)
        {
            try
            {
                var active=launchers ? adapters : discovery;
                string root=InstallLocation.DataFolder;
                var cache=new RuleCache(Folder(root),FeedKey.Xml,launchers);
                if (cache.Current==null && cache.Highest==0)
                {
                    // Only authenticated bytes and the matching channel's revision floor migrate.
                    var previous=InstallLocation.PreviousDataFolder;
                    if (!String.IsNullOrEmpty(previous) &&
                        !String.Equals(root,previous,StringComparison.OrdinalIgnoreCase) &&
                        Directory.Exists(Folder(previous)))
                        cache.CopyPrior(new RuleCache(Folder(previous),FeedKey.Xml,launchers));
                }
                if (active!=null && active.Revision>cache.Highest) cache.Save(active.Bytes,CancellationToken.None);
                var doc=cache.Current;
                if (launchers && doc==null && cache.Highest>0)
                {
                    if (active==null || active.Revision<cache.Highest) LauncherRules.Publish(LauncherRules.BuiltIn);
                    return "最新启动器规则缓存未通过验证。请重新更新规则。";
                }
                if (doc!=null && (active==null || doc.Revision>active.Revision ||
                    (launchers && doc.Revision==active.Revision && doc.Digest==active.Digest))) Activate(doc);
                return cache.Highest>(doc==null?0:doc.Revision) ?
                    "最新缓存未通过验证，已回退。可重新更新规则。" : null;
            }
            catch (Exception)
            {
                if (!launchers) return "无法读取规则缓存，已保留可用的识别规则。";
                LauncherRules.Publish(LauncherRules.BuiltIn);
                return "无法读取启动器规则缓存，使用内置适配。";
            }
        }

        internal static bool Update(string localFile,CancellationToken token,IProgress<int> retry)
        {
            return UpdateChannel(localFile,token,retry,false);
        }
        internal static bool UpdateLaunchers(string localFile,CancellationToken token,IProgress<int> retry)
        {
            return UpdateChannel(localFile,token,retry,true);
        }
        private static bool UpdateChannel(string localFile,CancellationToken token,IProgress<int> retry,bool launchers)
        {
            if (!InstallLocation.IsInstalled) throw new InvalidOperationException("请从已安装的主程序更新规则。");
            token.ThrowIfCancellationRequested();
            byte[] bytes=localFile!=null ? RuleDocument.ReadSmall(localFile) :
                launchers ? UpdateClient.FetchLaunchers(RuleDocument.Limit,token,retry) :
                    UpdateClient.FetchRules(RuleDocument.Limit,token,retry);
            var checkedDoc=launchers ? RuleDocument.VerifyLaunchers(bytes,FeedKey.Xml) : RuleDocument.Verify(bytes,FeedKey.Xml);
            token.ThrowIfCancellationRequested();
            bool changed=false;
            // Do not hold the settings mutex during a network or file transfer.
            Engine.WithLock(delegate {
                lock (AccountData.ProfileGate)
                {
                    token.ThrowIfCancellationRequested();
                    var active=launchers ? adapters : discovery;
                    if (active!=null && (checkedDoc.Revision<active.Revision ||
                        (checkedDoc.Revision==active.Revision && checkedDoc.Digest!=active.Digest)))
                        throw new InvalidDataException("规则版本过旧或同版本内容不一致，保留当前规则。");
                    var cache=new RuleCache(Folder(InstallLocation.DataFolder),FeedKey.Xml,launchers);
                    var saved=cache.Save(checkedDoc.Bytes,token);
                    changed=active==null || active.Digest!=saved.Digest ||
                        (launchers && LauncherRules.Active.Revision!=saved.Revision);
                    Activate(saved);
                    if (launchers) LauncherWarning=null;
                }
            });
            return changed;
        }
    }
}
