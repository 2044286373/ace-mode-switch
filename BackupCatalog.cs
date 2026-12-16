using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalAceSwitch
{
    internal enum BackupState { Pending, NoList, Verified, Missing, Unlisted, Mismatch, Invalid, Unreadable }

    internal sealed class BackupItem
    {
        internal string Root, Name, Title, Scope, Description;
        internal DateTime Time;
        internal int FileCount;
        // Set only while verifying a registration set. Keep the exact bytes
        // which were hashed so a later file replacement cannot change the plan.
        internal string ManifestDigest;
        internal byte[] RecordBytes;
        internal string[] RegistrationNames;
        internal BackupState State;
        internal bool IsRegistration { get { return Name.StartsWith("ACE-",StringComparison.OrdinalIgnoreCase); } }
        internal bool Warning { get { return State != BackupState.Pending && State != BackupState.NoList && State != BackupState.Verified; } }
        internal BackupItem Result(BackupState state, string description)
        {
            State = state;
            Description = description;
            return this;
        }
    }

    // The catalogue only reads files. No filename supplied by a manifest is ever
    // used to construct a path; all reads use the independently enumerated files.
    internal sealed class BackupCatalog
    {
        private const string Manifest = "SHA256.txt";
        private const int MaxItems = 100, MaxFiles = 128, MaxList = 64 * 1024;
        private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
        private static readonly Regex ProgramFolder = Pattern(@"Backup-\d{1,4}(?:\.\d{1,4}){1,3}");
        private static readonly Regex RegistrationFolder = Pattern(@"ACE-Registration-[0-9]{8}-[0-9]{4}(?:[0-9]{2})?");
        private static readonly Regex RegistrationFile = Pattern(@"(ACE[a-z0-9_-]{1,80})\.(?:reg|entry\.txt)");
        private static readonly Regex ShortcutFile = Pattern(@"[a-z0-9_-]{1,80}\.lnk\.bak");
        private static readonly Regex HashLine = Pattern(@"([0-9a-f]{64})  (.{1,100})");
        private static readonly string[] Programs = { "AceModeSwitch.exe.bak", "ModeLogin.exe.bak" };
        private static readonly string[] Records = { "records.json", "恢复说明.txt" };
        internal readonly List<BackupItem> Items = new List<BackupItem>();
        internal readonly List<string> Warnings = new List<string>();

        private static Regex Pattern(string pattern)
        {
            return new Regex(@"\A" + pattern + @"\z",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        private static bool Allowed(string name, bool registration)
        {
            return registration ? Records.Contains(name,IgnoreCase) || RegistrationFile.IsMatch(name)
                : Programs.Contains(name,IgnoreCase) || ShortcutFile.IsMatch(name);
        }
        internal static void CheckPath(string path, bool directory)
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0 || directory != ((attributes & FileAttributes.Directory) != 0))
                throw new InvalidDataException("文件或目录类型异常。");
        }
        internal static string AtRoot(string root)
        {
            if (String.IsNullOrEmpty(root) || root.Length < 4 || root[1] != ':' || root[2] != '\\' ||
                !IgnoreCase.Equals(root,Path.GetFullPath(root)) || new DriveInfo(root.Substring(0,3)).DriveType != DriveType.Fixed)
                throw new InvalidDataException("数据目录无效。");
            // Check from the drive down, before traversing any potentially linked child.
            var ancestors = new Stack<string>();
            for (var part = new DirectoryInfo(root); part != null; part = part.Parent) ancestors.Push(part.FullName);
            foreach (var path in ancestors) CheckPath(path,true);
            return Path.Combine(root,"Backups");
        }
        internal static BackupCatalog Read(params string[] roots)
        {
            var result = new BackupCatalog();
            foreach (var root in roots.Distinct(IgnoreCase))
            {
                try
                {
                    string folder = AtRoot(root);
                    try { CheckPath(folder,true); }
                    catch (FileNotFoundException) { continue; }
                    catch (DirectoryNotFoundException) { continue; }
                    int count = 0;
                    foreach (string path in Directory.EnumerateFileSystemEntries(folder))
                    {
                        if (++count > 256 || result.Items.Count == MaxItems)
                        {
                            result.Warnings.Add("备份目录中的项目过多，只展示部分记录。");
                            break;
                        }
                        string name = Path.GetFileName(path);
                        if (RegistrationFolder.IsMatch(name) || ProgramFolder.IsMatch(name))
                            result.Items.Add(Inspect(root,name,false));
                    }
                }
                catch (Exception)
                {
                    result.Warnings.Add("无法读取备份目录，请检查数据盘、访问权限及目录链接。");
                }
            }
            result.Items.Sort(delegate(BackupItem a, BackupItem b) {
                int order = b.Time.CompareTo(a.Time);
                return order == 0 ? IgnoreCase.Compare(b.Name,a.Name) : order;
            });
            return result;
        }

        internal static BackupItem Verify(BackupItem item)
        {
            return Inspect(item.Root,item.Name,true);
        }

        private static BackupItem Inspect(string root, string name, bool verify)
        {
            var item = new BackupItem { Root = root, Name = name, Title = "备份记录" };
            try
            {
                bool reg = RegistrationFolder.IsMatch(name);
                if (!reg && !ProgramFolder.IsMatch(name)) throw new InvalidDataException();
                item.Title = reg ? "ACE 登记备份" : "程序备份  ·  v" + name.Substring("Backup-".Length);
                string folder = Path.Combine(AtRoot(root),name);
                CheckPath(Path.GetDirectoryName(folder),true);
                CheckPath(folder,true);
                if (!reg || !DateTime.TryParseExact(name.Substring("ACE-Registration-".Length),
                    new[] { "yyyyMMdd-HHmm","yyyyMMdd-HHmmss" },CultureInfo.InvariantCulture,DateTimeStyles.None,out item.Time))
                    item.Time = Directory.GetCreationTime(folder);
                var files = new Dictionary<string,string>(IgnoreCase);
                string manifest = null;
                foreach (string path in Directory.EnumerateFileSystemEntries(folder))
                {
                    CheckPath(path,false);
                    string file = Path.GetFileName(path);
                    if (IgnoreCase.Equals(file,Manifest))
                    {
                        if (manifest != null) throw new InvalidDataException();
                        manifest = path;
                        continue;
                    }
                    if (files.Count == MaxFiles || !Allowed(file,reg) || files.ContainsKey(file)) throw new InvalidDataException();
                    files.Add(file,path);
                }
                item.FileCount = files.Count;
                if (reg)
                {
                    var names = files.Keys.Where(n => RegistrationFile.IsMatch(n)).OrderBy(n => n,IgnoreCase)
                        .Select(f => RegistrationFile.Match(f).Groups[1].Value).ToArray();
                    if (names.Length != names.Distinct(IgnoreCase).Count()) throw new InvalidDataException();
                    item.RegistrationNames = names;
                    item.Title += "  ·  " + names.Length + " 项";
                    if (names.Length == 0) return item.Result(BackupState.Missing,"缺少登记文件");
                    item.Scope = String.Join("、",names);
                }
                else item.Scope = "主程序、登录助手" + (files.Keys.Any(ShortcutFile.IsMatch) ? "和快捷方式" : "");
                string absent = (reg ? Records : Programs).FirstOrDefault(f => !files.ContainsKey(f));
                if (absent != null) return item.Result(BackupState.Missing,"缺少 " + absent);
                if (manifest == null) return item.Result(BackupState.NoList,"没有校验清单，无法核对内容");
                if (!verify) return item.Result(BackupState.Pending,"尚未校验");

                var hashes = Parse(manifest,reg,out item.ManifestDigest);
                string missing = hashes.Keys.FirstOrDefault(f => !files.ContainsKey(f));
                if (missing != null) return item.Result(BackupState.Missing,"缺少 " + missing);
                if (hashes.Count != files.Count) return item.Result(BackupState.Unlisted,"部分文件未列入校验清单");
                long total = 0;
                using (var sha = SHA256.Create())
                    foreach (var pair in files)
                    {
                        CheckPath(pair.Value,false);
                        using (var stream = File.Open(pair.Value,FileMode.Open,FileAccess.Read,FileShare.Read))
                        {
                            total += stream.Length;
                            if (stream.Length > 32 * 1024 * 1024 || total > 96 * 1024 * 1024)
                                return item.Result(BackupState.Invalid,"备份过大，已停止校验");
                            byte[] digest;
                            if (reg && IgnoreCase.Equals(pair.Key,"records.json"))
                            {
                                if (stream.Length > 256*1024) throw new InvalidDataException();
                                using (var buffer = new MemoryStream())
                                {
                                    stream.CopyTo(buffer);
                                    item.RecordBytes = buffer.ToArray();
                                    digest = sha.ComputeHash(item.RecordBytes);
                                }
                            }
                            else digest = sha.ComputeHash(stream);
                            string hash = BitConverter.ToString(digest).Replace("-","");
                            if (!IgnoreCase.Equals(hash,hashes[pair.Key]))
                                return item.Result(BackupState.Mismatch,"校验不符  ·  " + pair.Key);
                        }
                    }
                return item.Result(BackupState.Verified,files.Count + " 个文件均与清单一致");
            }
            catch (InvalidDataException) { return item.Result(BackupState.Invalid,"目录、文件或校验清单格式异常"); }
            catch (DecoderFallbackException) { return item.Result(BackupState.Invalid,"无法识别校验清单的编码"); }
            catch (FileNotFoundException) { return item.Result(BackupState.Missing,"备份文件已变动，请刷新"); }
            catch (DirectoryNotFoundException) { return item.Result(BackupState.Missing,"备份目录已变动，请刷新"); }
            catch (Exception) { return item.Result(BackupState.Unreadable,"读取失败，请检查权限或文件占用"); }
        }

        private static Dictionary<string,string> Parse(string manifest, bool reg, out string digest)
        {
            CheckPath(manifest,false);
            var hashes = new Dictionary<string,string>(IgnoreCase);
            using (var file = File.Open(manifest,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if (file.Length < 1 || file.Length > MaxList) throw new InvalidDataException();
                using (var sha = SHA256.Create()) digest = BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
                file.Position = 0;
                using (var reader = new StreamReader(file,new UTF8Encoding(false,true),false))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (hashes.Count == 0 && line.StartsWith("\uFEFF",StringComparison.Ordinal)) line = line.Substring(1);
                        var match = HashLine.Match(line);
                        string fileName = match.Groups[2].Value;
                        if (!match.Success || !Allowed(fileName,reg) || hashes.Count == MaxFiles || hashes.ContainsKey(fileName))
                            throw new InvalidDataException();
                        hashes.Add(fileName,match.Groups[1].Value);
                    }
                }
            }
            if (hashes.Count == 0) throw new InvalidDataException();
            return hashes;
        }
    }
}
