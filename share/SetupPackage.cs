using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

internal static class SetupPackage
{
    internal static string Command(string path)
    {
        return "/i \"" + path + "\" /norestart";
    }

    private static DirectorySecurity PrivateDirectory()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true,false);
        using (var identity = WindowsIdentity.GetCurrent())
        foreach (var sid in new [] { identity.User, new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null) })
        {
            security.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        }
        return security;
    }

    internal static int Run(Stream payload, string digest, Func<string,int> start)
    {
        if (payload == null || payload.Length < 1 || payload.Length > 32*1024*1024) throw new InvalidDataException();
        string dir = Path.Combine(Path.GetTempPath(),"ACE-Setup-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir,"ACE-Mode-Switch.msi");
        Directory.CreateDirectory(dir,PrivateDirectory());
        bool created = false;
        try
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) throw new IOException();
            using (var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created = true;
                payload.CopyTo(file);
            }
            // Hold the verified file open for reading until Windows Installer has exited.
            using (var locked = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using (var sha = SHA256.Create())
            {
                string actual = BitConverter.ToString(sha.ComputeHash(locked)).Replace("-","");
                if (!String.Equals(actual,digest,StringComparison.Ordinal)) throw new InvalidDataException();
                return start(path);
            }
        }
        finally
        {
            // Never delete an entire tree or let a transient lock mask the installation result.
            try
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0)
                {
                    if (created) File.Delete(path);
                    Directory.Delete(dir,false);
                }
            }
            catch (IOException) {}
            catch (UnauthorizedAccessException) {}
        }
    }
}
