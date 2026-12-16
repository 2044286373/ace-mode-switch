using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace LocalAceSwitch
{
    // Two generations of signed data in the current account's protected directory.
    // Versioned filenames retain the revision floor even if a file is truncated.
    internal sealed class RuleCache
    {
        private const string Stem = "ace-rules-";
        private static readonly Regex FileName = new Regex(@"\Aace-rules-([0-9]{10})\.txt\z",RegexOptions.CultureInvariant);
        private readonly string folder, key;
        internal int Highest { get; private set; }
        internal RuleDocument Current { get; private set; }
        private readonly List<int> good = new List<int>();

        private static void CheckFolder(string folder)
        {
            if (String.IsNullOrEmpty(folder) || folder.Length<4 || folder[1]!=':' || folder[2]!='\\' ||
                !String.Equals(folder,Path.GetFullPath(folder),StringComparison.OrdinalIgnoreCase) ||
                new DriveInfo(folder.Substring(0,3)).DriveType != DriveType.Fixed)
                throw new IOException("规则缓存必须在本机的账户数据目录内。");
            var chain = new Stack<string>();
            for (var part = new DirectoryInfo(folder);part != null; part=part.Parent) chain.Push(part.FullName);
            foreach (string next in chain)
            {
                var flags=File.GetAttributes(next);
                if ((flags & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                    throw new IOException("规则目录存在异常链接，已停止写入。");
            }
        }
        private string PathFor(int revision)
        {
            return Path.Combine(folder,Stem+revision.ToString("D10",CultureInfo.InvariantCulture)+".txt");
        }
        internal RuleCache(string directory,string publicKey)
        {
            folder=directory; key=publicKey;
            Reload();
        }
        private void Reload()
        {
            CheckFolder(folder);
            good.Clear();
            Highest=0;
            try
            {
                byte[] floor=RuleDocument.ReadSmall(Path.Combine(folder,"ace-rules.floor"));
                if (floor.Length!=4 || BitConverter.ToInt32(floor,0)<1)
                    throw new InvalidDataException("规则迁移记录有误。");
                Highest=BitConverter.ToInt32(floor,0);
            }
            catch (FileNotFoundException) { }
            Current=null;
            int scanned=0;
            foreach (var file in Directory.EnumerateFiles(folder,Stem+"*.txt",SearchOption.TopDirectoryOnly))
            {
                if (++scanned>64) throw new IOException("规则缓存文件过多，请检查数据目录。");
                var match=FileName.Match(Path.GetFileName(file));
                int n;
                if (!match.Success || !Int32.TryParse(match.Groups[1].Value,NumberStyles.None,
                    CultureInfo.InvariantCulture,out n) || n<1) continue;
                Highest=Math.Max(n,Highest);
                try
                {
                    var doc=RuleDocument.Verify(RuleDocument.ReadSmall(file),key);
                    if (doc.Revision!=n) continue;
                    good.Add(n);
                    if (Current==null || n>Current.Revision) Current=doc;
                }
                catch (Exception) { /* Never interpret an unauthenticated cache file. */ }
            }
        }
        // A new account folder inherits both usable copies, never the damaged
        // bytes. Preserve the revision floor when the newest copy was corrupt.
        internal void CopyPrior(RuleCache old)
        {
            if (Highest!=0) return;
            foreach (int n in old.good.OrderByDescending(x=>x).Take(2).Reverse())
            {
                byte[] bytes=RuleDocument.ReadSmall(old.PathFor(n));
                if (RuleDocument.Verify(bytes,key).Revision!=n) throw new InvalidDataException();
                Save(bytes,CancellationToken.None);
            }
            if (old.Highest>Highest)
            {
                CheckFolder(folder);
                using (var stream=new FileStream(Path.Combine(folder,"ace-rules.floor"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    byte[] floor=BitConverter.GetBytes(old.Highest);
                    stream.Write(floor,0,floor.Length);
                    stream.Flush(true);
                }
                Reload();
            }
        }
        internal RuleDocument Save(byte[] bytes,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var doc=RuleDocument.Verify(bytes,key);
            Reload();
            if (doc.Revision<Highest) throw new InvalidDataException("规则版本倒退，已保留本机版本。");
            if (Current!=null && doc.Revision==Current.Revision)
            {
                if (doc.Digest!=Current.Digest) throw new InvalidDataException("同一规则版本内容不一致，已保留原文件。");
                return Current;
            }
            string target=PathFor(doc.Revision);
            string temp=Path.Combine(folder,".rules-"+Guid.NewGuid().ToString("N")+".tmp");
            bool created=false;
            try
            {
                using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    stream.Write(doc.Bytes,0,doc.Bytes.Length);
                    stream.Flush(true);
                }
                if (RuleDocument.Verify(RuleDocument.ReadSmall(temp),key).Digest!=doc.Digest)
                    throw new IOException("新规则写入校验失败，已保留原文件。");
                CheckFolder(folder);
                cancel.ThrowIfCancellationRequested();
                if (doc.Revision==Highest && File.Exists(target))
                {
                    // Only repair a broken copy of this same revision, never a valid list.
                    if ((File.GetAttributes(target) & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                        throw new IOException("当前规则文件类型异常。");
                    File.Replace(temp,target,null);
                }
                else File.Move(temp,target);
                created=false;
                Reload();
                if (Current==null || Current.Digest!=doc.Digest) throw new IOException("规则回读失败。");
                // Confined to older signed copies with matching canonical names.
                foreach (int n in good.OrderByDescending(x=>x).Skip(2))
                {
                    try
                    {
                        string old=PathFor(n);
                        CheckFolder(folder);
                        if (RuleDocument.Verify(RuleDocument.ReadSmall(old),key).Revision==n) File.Delete(old);
                    }
                    catch (Exception) { /* Retention never invalidates a newly verified file. */ }
                }
                return Current;
            }
            finally { if (created) try { File.Delete(temp); } catch (IOException) { } }
        }
    }
}
