using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal static class ClientInfo
    {
        internal const string ChinaExe = "aclos-launcher.exe";
        private const string Tencent = "Tencent Technology (Shenzhen) Company Limited";
        private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ACLOS";
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        internal static string InstalledPath()
        {
            return InstalledPath(Read);
        }

        private static object Read(RegistryHive hive, RegistryView view, string path, string name)
        {
            using (var root = RegistryKey.OpenBaseKey(hive, view))
            using (var key = root.OpenSubKey(path))
                return key == null ? null : key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }

        internal static string InstalledPath(Func<RegistryHive, RegistryView, string, string, object> read)
        {
            // Prefer machine registration. Startup commands alone are not proof of installation.
            var views = Environment.Is64BitOperatingSystem
                ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                : new[] { RegistryView.Registry32 };
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (var view in views)
                {
                    string icon = read(hive, view, Uninstall, "DisplayIcon") as string;
                    string path = Normalize(CommandPath(icon));
                    if (path != null && File.Exists(path)) return path;
                    string folder = read(hive, view, Uninstall, "InstallLocation") as string;
                    if (String.IsNullOrWhiteSpace(folder)) continue;
                    folder = Environment.ExpandEnvironmentVariables(folder.Trim().Trim('"'));
                    path = Normalize(folder.TrimEnd('\\', '/') + "\\" + ChinaExe);
                    if (path != null && File.Exists(path)) return path;
                }
            return null;
        }

        internal static string Normalize(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length < 3 || !Char.IsLetter(path[0]) ||
                path[1] != ':' || (path[2] != '\\' && path[2] != '/') || path.IndexOf(':', 2) >= 0)
                return null;
            try
            {
                string full = Path.GetFullPath(path);
                return Names.Equals(Path.GetFileName(full), ChinaExe) ? full : null;
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (PathTooLongException) { return null; }
        }

        internal static string CommandPath(string command)
        {
            if (String.IsNullOrWhiteSpace(command)) return null;
            string value = Environment.ExpandEnvironmentVariables(command.Trim());
            if (value.StartsWith("\"", StringComparison.Ordinal))
            {
                int close = value.IndexOf('"', 1);
                if (close < 2) return null;
                if (close + 1 < value.Length && !Char.IsWhiteSpace(value[close + 1]) && value[close + 1] != ',') return null;
                return value.Substring(1, close - 1);
            }
            // Unquoted DisplayIcon values can contain spaces and a final icon index.
            int end = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            while (end >= 0)
            {
                end += 4;
                if (end == value.Length || Char.IsWhiteSpace(value[end]) || value[end] == ',')
                    return value.Substring(0, end);
                end = value.IndexOf(".exe", end, StringComparison.OrdinalIgnoreCase);
            }
            return null;
        }

        internal static bool VerifyPublisher(string path)
        {
            if (String.IsNullOrEmpty(path)) return false;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return VerifyPublisher(file);
        }

        internal static bool InSession(params string[] names)
        {
            int session;
            using (var self = Process.GetCurrentProcess()) session = self.SessionId;
            foreach (string name in names)
            {
                Process[] matches = Process.GetProcessesByName(name);
                try
                {
                    foreach (Process match in matches)
                    {
                        try { if (match.SessionId == session) return true; }
                        catch (InvalidOperationException) { } // The process just exited.
                    }
                }
                finally { foreach (Process match in matches) match.Dispose(); }
            }
            return false;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TrustFile { public int Size; public string Path; public IntPtr Handle, KnownSubject; }
        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            public int Size;
            public IntPtr PolicyCallback, ClientData;
            public int UiChoice, Revocation, UnionChoice;
            public IntPtr File;
            public int Action;
            public IntPtr State, Url;
            public int Flags, Context;
            public IntPtr SignatureSettings;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct TrustCert { public uint Size; public IntPtr Context; }
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern int WinVerifyTrust(IntPtr window, ref Guid policy, ref TrustData data);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, uint index, bool counterSigner, uint counterIndex);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);

        internal static bool VerifyPublisher(FileStream stream)
        {
            return Names.Equals(Tencent, VerifiedPublisher(stream));
        }
        internal static string VerifiedPublisher(FileStream stream)
        {
            var file = new TrustFile { Size = Marshal.SizeOf(typeof(TrustFile)), Path = stream.Name, Handle = stream.SafeFileHandle.DangerousGetHandle() };
            var verify = new TrustData { Size = Marshal.SizeOf(typeof(TrustData)), UiChoice = 2, UnionChoice = 1, Action = 1 };
            var policy = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            verify.File = Marshal.AllocHGlobal(file.Size);
            Marshal.StructureToPtr(file, verify.File, false);
            try
            {
                if (WinVerifyTrust(new IntPtr(-1), ref policy, ref verify) != 0) return null;
                IntPtr data = WTHelperProvDataFromStateData(verify.State);
                if (data == IntPtr.Zero) return null;
                IntPtr signer = WTHelperGetProvSignerFromChain(data, 0, false, 0);
                if (signer == IntPtr.Zero) return null;
                IntPtr cert = WTHelperGetProvCertFromChain(signer, 0);
                if (cert == IntPtr.Zero) return null;
                var entry = (TrustCert)Marshal.PtrToStructure(cert, typeof(TrustCert));
                if (entry.Context == IntPtr.Zero) return null;
                using (var x509 = new X509Certificate2(entry.Context))
                    return x509.GetNameInfo(X509NameType.SimpleName, false);
            }
            finally
            {
                verify.Action = 2;
                WinVerifyTrust(new IntPtr(-1), ref policy, ref verify);
                Marshal.DestroyStructure(verify.File, typeof(TrustFile));
                Marshal.FreeHGlobal(verify.File);
                GC.KeepAlive(stream);
            }
        }
    }
}
