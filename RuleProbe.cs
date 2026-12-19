using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace LocalAceSwitch
{
    internal static class RuleProbe
    {
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length != 2) throw new ArgumentException("Expected an operation and a file.");
                bool launchers=args[0]=="--online-launchers" || args[0]=="--verify-launchers";
                if (!launchers && args[0]!="--online" && args[0]!="--verify" && args[0]!="--validate-launchers")
                    throw new ArgumentException("Use --verify, --online, --verify-launchers, --online-launchers or --validate-launchers.");
                var bytes = RuleDocument.ReadSmall(Path.GetFullPath(args[1]));
                if (args[0]=="--validate-launchers")
                {
                    string text=RuleDocument.LauncherText(bytes).Replace("\r\n","\n");
                    if (text.EndsWith("\n",StringComparison.Ordinal)) text=text.Substring(0,text.Length-1);
                    if (text.IndexOf('\r')>=0) throw new InvalidDataException("Invalid source line endings.");
                    var parsed=LauncherRules.Parse(1,text.Split('\n'));
                    Console.WriteLine("VALID UNSIGNED launcher source entries={0} (syntax only, not activated)",parsed.Count);
                    return 0;
                }
                if (args[0]=="--online" || args[0]=="--online-launchers")
                {
                    var remote = launchers ? UpdateClient.FetchLaunchers(RuleDocument.Limit,CancellationToken.None,null) :
                        UpdateClient.FetchRules(RuleDocument.Limit,CancellationToken.None,null);
                    if (!remote.SequenceEqual(bytes)) throw new InvalidDataException("Live rules differ from the signed file.");
                    bytes=remote;
                }
                var doc = launchers ? RuleDocument.VerifyLaunchers(bytes,FeedKey.Xml) : RuleDocument.Verify(bytes,FeedKey.Xml);
                Console.WriteLine(launchers ? "PASS launchers L{0} entries={1} SHA256={2}" : "PASS rules R{0} entries={1} SHA256={2}",
                    doc.Revision,launchers ? doc.Launchers.Count : doc.Rules.Count,doc.Digest);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        }
    }
}
