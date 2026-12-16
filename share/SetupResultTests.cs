using System;
using System.IO;
using System.Security.Cryptography;
using LocalAceSetup;

internal static class SetupResultTests
{
    private static void Need(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }
    public static int Main()
    {
        Need(SetupResult.Explain("Error 1303. Other information\r\nMainEngineThread is returning 1603").Contains("1303"), "root cause before 1603");
        Need(SetupResult.Explain("错误 1925。").Contains("权限"),"Chinese error");
        Need(SetupResult.Explain("错误代码是 1307。安装成功或错误状态: 1603。").Contains("空间"),"localized log");
        Need(SetupResult.Explain("产品 -- 请在 64 位 Windows 10 或 Windows 11 上安装。").Contains("64 位"),"preflight");
        Need(SetupResult.Explain("Error 1714.").Contains("旧版"),"old version");
        Need(SetupResult.Explain("MainEngineThread is returning 1618").Contains("另一"),"busy");
        Need(SetupResult.Explain("Error 1302.").Contains("1302"),"unknown specific code");
        Need(SetupResult.Explain("ACE_LOCATION_FAILED").Contains("目录"),"folder validation");
        Need(SetupResult.Explain("Error 112.").Contains("空间"),"disk space");
        Need(!SetupResult.Explain("user file 1618, 1925, address").Contains("权限"),"no free text matching");
        Need(!SetupResult.Explain("MainEngineThread is returning 0").Contains("成功"),"unrelated success");
        Need(!SetupResult.Explain("Error 1234. D:\\private").Contains("private"),"no log details");
        Need(SetupResult.ReadLog(typeof(SetupResultTests).Assembly.Location) == "", "not an installer log");
        byte[] data = { 3, 4, 5 };
        string digest;
        using (var hash = SHA256.Create()) digest = BitConverter.ToString(hash.ComputeHash(data)).Replace("-","");
        Need(SetupResult.Matches(new MemoryStream(data),digest), "known payload");
        data[0]++;
        Need(!SetupResult.Matches(new MemoryStream(data),digest), "unexpected payload");
        Console.WriteLine("PASS setup messages, privacy, error codes, log boundary and launch digest");
        return 0;
    }
}
