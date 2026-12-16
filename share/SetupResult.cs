using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalAceSetup
{
    internal static class SetupResult
    {
        internal static bool Matches(Stream input, string expected)
        {
            using (var hash = SHA256.Create())
                return String.Equals(BitConverter.ToString(hash.ComputeHash(input)).Replace("-",""),
                    expected,StringComparison.OrdinalIgnoreCase);
        }

        // Read only Windows Installer's own temporary log. A user-supplied /L
        // path can be anywhere, including a network share. Never follow it.
        internal static string ReadLog(string path)
        {
            try
            {
                if (String.IsNullOrEmpty(path) || path.Length < 8 || path[1] != ':' || path[2] != '\\' ||
                    !Regex.IsMatch(Path.GetFileName(path),@"\AMSI[0-9A-Za-z]+\.log\z",RegexOptions.IgnoreCase) ||
                    !String.Equals(Path.GetDirectoryName(Path.GetFullPath(path)).TrimEnd('\\'),
                        Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase) ||
                    (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return "";
                using (var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length > 4*1024*1024) return "";
                    using (var text = new StreamReader(stream,Encoding.Default,true))
                        return text.ReadToEnd();
                }
            }
            catch (Exception) { return ""; }
        }

        internal static string Explain(string log)
        {
            if (log.Contains("仅供只读打包检查，测试包无法安装。")) return "此测试包禁止安装，请使用正式安装包。";
            if (log.Contains("需要 Microsoft .NET Framework 4.8")) return "需要 Microsoft .NET Framework 4.8 或更高版本，请先检查 Windows 更新。";
            if (log.Contains("请在 64 位 Windows 10 或 Windows 11 上安装")) return "此安装包适用于 64 位 Windows 10 或 11。";
            if (log.Contains("电脑上已安装相同或更高版本")) return "已安装相同或更高版本。请在开始菜单搜索「ACE 模式切换」。";
            if (log.Contains("ACE_LOCATION_FAILED"))
                return "无法使用所选目录。请确认两个位置分开、磁盘可用且目录可写。也可以选择两个新的空目录。";
            if (log.Contains("ACE_PICKER_FAILED"))
                return "无法打开位置选择窗口。请确认系统已安装 .NET Framework 4.8 或更高版本。";
            string code = "";
            foreach (Match m in Regex.Matches(log,@"(?:\bError|错误(?:代码是|状态)?|MainEngineThread is returning)\s*[:：]?\s*(\d{3,4})(?!\d)",RegexOptions.IgnoreCase))
            {
                string n = m.Groups[1].Value;
                if (code == "" || n != "1603") code = n;
            }
            string hint;
            switch (code)
            {
                case "112": case "1307": hint = "磁盘空间不足。请检查系统盘和目标盘的剩余空间。"; break;
                case "1303": case "1304": case "1310": case "1321": case "1402": case "1406": case "1925":
                    hint = "请检查目标位置的读写权限和 Windows 的管理员授权。"; break;
                case "1602": hint = "安装已取消。准备好后重新打开安装包。"; break;
                case "1618": hint = "另一项安装正在运行。请等它结束后再试。"; break;
                case "1619": case "1620": case "1335": case "1308":
                    hint = "无法读取安装文件。请完整解压离线包，或重新下载后再试。"; break;
                case "1625": hint = "系统策略限制了安装。请联系电脑管理员。"; break;
                case "1633": hint = "安装包与当前系统不兼容。请使用 64 位 Windows 10 或 11。"; break;
                case "1638": hint = "已安装其他版本。请在已安装的应用中查看版本。"; break;
                case "1714": hint = "Windows 无法移除旧版。请保留原数据并检查旧版的安装记录。"; break;
                case "": return "暂时无法确定原因。请记录刚才的提示或查看 Windows 事件查看器中 MsiInstaller 的应用程序记录。";
                default: hint = "这个代码无法单独说明原因。请查看安装日志中更早的错误记录。"; break;
            }
            return "安装错误 " + code + "\r\n\r\n" + hint;
        }
    }
}
