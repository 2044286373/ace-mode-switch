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
                if (args.Length != 2 || (args[0] != "--online" && args[0] != "--verify"))
                    throw new ArgumentException("Use --verify or --online and the local signed file.");
                var bytes = RuleDocument.ReadSmall(Path.GetFullPath(args[1]));
                if (args[0]=="--online")
                {
                    var remote = UpdateClient.FetchRules(RuleDocument.Limit,CancellationToken.None,null);
                    if (!remote.SequenceEqual(bytes)) throw new InvalidDataException("Live rules differ from the signed file.");
                    bytes=remote;
                }
                var doc = RuleDocument.Verify(bytes,FeedKey.Xml);
                Console.WriteLine("PASS rules R{0} entries={1} SHA256={2}",doc.Revision,doc.Rules.Count,doc.Digest);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        }
    }
}
