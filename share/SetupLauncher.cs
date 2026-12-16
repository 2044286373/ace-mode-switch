using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class SetupLauncher
{
    [DllImport("msi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MsiQueryProductStateW(string productCode);

    private static int Notice(string message,int code)
    {
        MessageBox.Show(message, "ACE 模式切换 " + PackageInfo.Version + " · 安装",
            MessageBoxButtons.OK,code == 0 || code == 3010 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        return code;
    }

    private static int Install(string path)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe"),SetupPackage.Command(path)) {
            WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false
        };
        using (var installer = Process.Start(start))
        {
            installer.WaitForExit();
            return installer.ExitCode;
        }
    }

    [STAThread]
    private static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            bool first;
            using (var gate = new Mutex(false,@"Local\AceModeSetup-" + PackageInfo.ProductCode,out first))
            {
                if (!first) return Notice("安装向导已经打开，请先完成当前安装。",1618);
                if (MsiQueryProductStateW(PackageInfo.ProductCode) == 5)
                    return Notice("这台电脑已经安装了 ACE 模式切换 " + PackageInfo.Version +
                        "。\r\n\r\n请从开始菜单搜索「ACE 模式切换」并打开，无需再次安装。",0);
                using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Setup.msi"))
                {
                    int result = SetupPackage.Run(resource,PackageInfo.Digest,Install);
                    switch (result)
                    {
                        case 0: case 1602: return result; // MSI already presented its result page.
                        case 3010: return Notice("安装成功。Windows 提示需要重启，请保存工作后自行重启。",result);
                        case 1618: return Notice("Windows 正在执行另一项安装，请等待结束后再试。",result);
                        case 1625: return Notice("当前电脑的系统策略限制了安装，请联系管理员。",result);
                        case 1638: return Notice("电脑中已有其他版本。请在「已安装的应用」中核对版本。",result);
                        default: return Notice("安装未完成。Windows Installer 返回代码 " + result +
                            "。\r\n请保留错误代码和向导中的诊断提示，方便排查。",result);
                    }
                }
            }
        }
        catch (InvalidDataException) { return Notice("安装包校验失败，请从更新站重新下载完整的 EXE 文件。",1620); }
        catch (Win32Exception e) { return Notice("无法启动 Windows Installer。系统错误 " + e.NativeErrorCode + "。",e.NativeErrorCode); }
        catch (Exception) { return Notice("无法准备安装文件。请检查本机临时目录的可用空间和读写权限。",1603); }
    }
}
