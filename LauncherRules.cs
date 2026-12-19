using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace LocalAceSwitch
{
    // An adapter describes a particular signed product inside a known game directory.
    // No path, program arguments, menu IDs, coordinates or executable code come from a feed.
    internal sealed class LauncherRules
    {
        internal sealed class Entry
        {
            internal readonly string Game, File, Product, Publisher, Protocol, Label, Identity;
            internal readonly bool Shared;
            internal Entry(string line,string[] values)
            {
                Identity=line;
                Shared=values[0]=="platform";
                Game=values[1]; File=values[2]; Product=values[3]; Publisher=values[4];
                Protocol=values[5]; Label=values[6];
            }
        }
        private static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        private static readonly Regex UnsafeName=new Regex(
            @"anti[\W_]*cheat|battleye|sguard|(?:^|[\W_])ace(?:$|[\W_])|vanguard|service|helper|uninst|install|setup|repair|update|bootstrap|crash|卸载|安装|驱动|服务|反作弊|修复|更新",
            RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
        private static readonly Regex Platform=new Regex(
            @"steam|we[\W_]*game|epic[\W_]*games|riot[\W_]*client|ubisoft|battle[\W_]*net|galaxy[\W_]*client|game[\W_]*center|ea[\W_]*app|ea[\W_]*desktop|腾讯游戏平台",
            RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
        internal static readonly LauncherRules BuiltIn=new LauncherRules(0,new Entry[0]);
        private static LauncherRules active=BuiltIn;
        private readonly Entry[] items;
        internal readonly int Revision;
        internal int Count { get { return items.Length; } }
        internal static LauncherRules Active { get { return Volatile.Read(ref active); } }
        internal static void Publish(LauncherRules next)
        {
            if (next==null) throw new ArgumentNullException("next");
            Interlocked.Exchange(ref active,next);
        }
        private LauncherRules(int revision,Entry[] entries) { Revision=revision; items=entries; }
        private static void Require(bool ok)
        {
            if (!ok) throw new InvalidDataException("启动器适配规则格式不受支持，已保留现有规则。");
        }

        private static bool Valid(string value)
        {
            return value.Length>=2 && value.Length<=100 && value.Trim()==value &&
                !value.Contains("..") && !value.Contains("  ") &&
                Regex.IsMatch(value,@"\A[A-Za-z0-9\u3400-\u9fff][A-Za-z0-9\u3400-\u9fff ._(),（）·-]*\z",
                    RegexOptions.CultureInvariant);
        }

        // Exit vocabulary is part of the installed app. Even a signed feed cannot
        // select 'log out', 'play', arbitrary text, a submenu or an account action.
        private static bool ExitLabel(Entry e)
        {
            string label=e.Label;
            if (label=="退出" || label=="退出客户端" || label=="退出程序" || label=="Exit" || label=="Quit") return true;
            if (e.Shared) return label=="退出WeGame" || label=="退出 WeGame" || label=="退出平台" ||
                label=="退出 WeGame 客户端" || label=="退出WeGame客户端" || label=="Exit WeGame" || label=="Quit WeGame";
            if (label=="退出启动器" || label=="退出登录器" || label=="退出游戏启动器" ||
                label=="Exit Launcher" || label=="Quit Launcher") return true;
            return label=="退出"+e.Game+"启动器" || label=="退出"+e.Game+"登录器" ||
                label=="退出 "+e.Game+" 启动器" || label=="Exit "+e.Game+" Launcher" || label=="Quit "+e.Game+" Launcher";
        }

        internal static LauncherRules Parse(int revision,string[] entries)
        {
            Require(revision>0 && entries!=null && entries.Length>=1 && entries.Length<=96);
            if (entries.Length==1 && entries[0]=="builtin") return new LauncherRules(revision,new Entry[0]);
            var seen=new HashSet<string>(Same);
            var list=new List<Entry>();
            foreach (string line in entries)
            {
                Require(!String.IsNullOrWhiteSpace(line) && line.Length<=560);
                var parts=line.Split('|');
                Require(parts.Length==7 && (parts[0]=="client" || parts[0]=="platform") &&
                    parts.Skip(1).All(Valid) && seen.Add(String.Join("|",parts.Take(6))));
                var e=new Entry(line,parts);
                Require((e.Protocol=="electron" || e.Protocol=="qt" || e.Protocol=="native") &&
                    e.File.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
                    e.File.IndexOf(".exe",StringComparison.OrdinalIgnoreCase)==e.File.Length-4 && ExitLabel(e));
                if (e.Shared)
                {
                    Require(e.Game=="WeGame" && new[]{"WeGame.exe","WeGameLauncher.exe","WeGameApp.exe"}.Contains(e.File,Same) &&
                        e.Publisher=="Tencent Technology (Shenzhen) Company Limited" &&
                        new[]{"WeGame","Tencent WeGame","腾讯WeGame","腾讯 WeGame","WeGame客户端","WeGame 客户端",
                            "WeGame游戏平台","WeGame游戏大厅","WeGameLauncher","WeGame Launcher","WeGameApp","WeGame App"}.Contains(e.Product,Same));
                }
                else
                {
                    Require(!new[]{e.File,e.Game,e.Product}.Any(x=>UnsafeName.IsMatch(x) || Platform.IsMatch(x)) &&
                        !Regex.IsMatch(e.File,@"guard|aclos",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) &&
                        Regex.IsMatch(e.File,@"(?:launcher|starter|启动器|登录器)(?:[-_.]?(?:cn|global|x?64|x?86|win64|win32))?\.exe\z",
                            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant));
                }
                list.Add(e);
            }
            return new LauncherRules(revision,list.ToArray());
        }

        internal bool Candidate(string game,string file)
        {
            return items.Any(e=>!e.Shared && Same.Equals(e.Game,game) && Same.Equals(e.File,file));
        }
        internal Entry Match(bool shared,string game,string file,string product,string signer,string protocol)
        {
            return items.FirstOrDefault(e=>e.Shared==shared && Same.Equals(e.Game,game) &&
                Same.Equals(e.File,file) && Same.Equals(e.Product,product) && Same.Equals(e.Publisher,signer) &&
                Same.Equals(e.Protocol,protocol));
        }
        internal bool Contains(Entry entry)
        {
            return entry!=null && items.Any(e=>e.Identity==entry.Identity);
        }
    }
}
