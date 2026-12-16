using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static class SetupPackageTests
{
    [DllImport("msi.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern uint MsiOpenDatabaseW(string file,IntPtr readOnly,out uint database);
    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(uint handle);
    static void Need(bool value) { if (!value) throw new Exception("Setup package check failed."); }
    static int Main(string[] args)
    {
        string expected;
        byte[] package = File.ReadAllBytes(args[0]);
        using (var sha = SHA256.Create()) expected = BitConverter.ToString(sha.ComputeHash(package)).Replace("-","");
        foreach (int result in new [] {0,1602,1603,1618,3010})
        {
            string cached = null;
            int code = SetupPackage.Run(new MemoryStream(package),expected,delegate(string path) {
                cached = path;
                Need(File.Exists(path) && Path.GetExtension(path) == ".msi");
                Need(new FileInfo(path).Length == package.Length);
                Need(SetupPackage.Command(path) == "/i \"" + path + "\" /norestart");
                uint database;
                uint open = MsiOpenDatabaseW(path, IntPtr.Zero, out database);
                if (open != 0) throw new Exception("Windows Installer failed to read cached MSI, code " + open);
                Need(MsiCloseHandle(database) == 0);
                return result;
            });
            Need(code == result && cached != null && !File.Exists(cached) && !Directory.Exists(Path.GetDirectoryName(cached)));
        }
        Need(SetupPackage.Command(@"D:\新 文件夹\安装包.msi") == "/i \"D:\\新 文件夹\\安装包.msi\" /norestart");
        byte[] changed = (byte[])package.Clone();
        changed[changed.Length-1] ^= 1;
        bool blocked = false;
        try { SetupPackage.Run(new MemoryStream(changed),expected,delegate { throw new Exception("Unexpected launch"); }); }
        catch (InvalidDataException) { blocked=true; }
        Need(blocked);
        Console.WriteLine("PASS Windows Installer read the locked file, cancel/error/restart codes, no leftovers, spaces and Unicode, changed package rejected.");
        return 0;
    }
}
