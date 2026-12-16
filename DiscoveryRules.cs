using System;
using System.Threading;

namespace LocalAceSwitch
{
    // Additional evidence for read-only discovery. Neither the mode planner nor
    // the login helper's control logic consumes this list.
    internal sealed class DiscoveryRules
    {
        internal readonly string[] Names, Prefixes, Folders;
        internal readonly int Revision;
        internal DiscoveryRules(int revision,string[] names,string[] prefixes,string[] folders)
        {
            Revision = revision;
            Names = (string[])names.Clone();
            Prefixes = (string[])prefixes.Clone();
            Folders = (string[])folders.Clone();
        }
        internal int Count { get { return Names.Length + Prefixes.Length + Folders.Length; } }
        private static DiscoveryRules current = new DiscoveryRules(0,new string[0],new string[0],new string[0]);
        internal static DiscoveryRules Active { get { return Volatile.Read(ref current); } }
        internal static void Publish(DiscoveryRules next)
        {
            if (next == null) throw new ArgumentNullException("next");
            Interlocked.Exchange(ref current,next);
        }
    }
}
