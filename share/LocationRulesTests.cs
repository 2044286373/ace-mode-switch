using System;
using System.IO;
using System.Text;

namespace LocalAceSetup
{
    internal static class LocationRulesTests
    {
        private static int Main()
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            string root = Path.Combine(Path.GetTempPath(),"ACE Paths " + Guid.NewGuid().ToString("N"));
            string app = Path.Combine(root,"个人 工具");
            string data = Path.Combine(root,"备份 数据");
            try
            {
                Directory.CreateDirectory(root);
                LocationRules.Check(app,data);
                Directory.CreateDirectory(app);
                LocationRules.Check(app,data);
                int count = 0;
                foreach (var blocked in new [] { app, app.ToLowerInvariant() + "\\", Path.Combine(app,"Data"),
                    root, Environment.SystemDirectory, Path.GetPathRoot(root), @"\\example\folder",
                    @"C:data", @"C:\this\..\that", @"D:\temp\bad.", @"D:\NUL.txt",
                    @"D:\temp:a", @"D:\[ProgramFiles]", @"D:\bad%var%", @"D:\Program Files",
                    @"D:\Recovery\example", @"D:\." + new String('x',160) })
                {
                    try { LocationRules.Check(app,blocked); }
                    catch (IOException) { count++; continue; }
                    throw new Exception("Accepted: " + blocked);
                }
                File.WriteAllText(Path.Combine(app,"sentinel.txt"),"keep");
                try { LocationRules.Check(app,data); throw new Exception("Non-empty app was accepted"); }
                catch (IOException) { count++; }
                if (Directory.Exists(data) || File.ReadAllText(Path.Combine(app,"sentinel.txt")) != "keep")
                    throw new Exception("Validation changed files");
                Console.WriteLine("PASS installer path validation, Chinese and spaces, empty, " + count + " rejected choices, no writes");
                return 0;
            }
            finally
            {
                File.Delete(Path.Combine(app,"sentinel.txt"));
                Directory.Delete(app);
                Directory.Delete(root);
            }
        }
    }
}
