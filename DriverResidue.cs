using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalAceSwitch
{
    // Evidence for a registration left outside the service manager. This
    // observation is local to a single inspection and never authorizes edits.
    internal static class DriverResidue
    {
        private static readonly Regex Numbered = new Regex(@"\AACE-(?:CORE[0-9]{1,8}|GAME-[0-9]{1,3})\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private const int ServiceDoesNotExist = 1060;
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

        internal static bool ConfirmedMissing(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return false;
            try { File.GetAttributes(path); return false; }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (Exception) { return false; }
        }

        internal static bool MissingInPlace(string path)
        {
            try
            {
                for (var parent = Directory.GetParent(path); parent != null; parent = parent.Parent)
                    if ((File.GetAttributes(parent.FullName) & (FileAttributes.Directory | FileAttributes.ReparsePoint))
                        != FileAttributes.Directory) return false;
                return ConfirmedMissing(path);
            }
            catch (Exception) { return false; }
        }

        internal static bool Check(string name, int type, int start, string image, Exception error,
            Func<string,bool> missing, Func<HashSet<string>> loaded)
        {
            var native = (error is InvalidOperationException ? error.InnerException : error) as Win32Exception;
            if (native == null || native.NativeErrorCode != ServiceDoesNotExist ||
                type != 1 || start != 3 || String.IsNullOrEmpty(name) || !Numbered.IsMatch(name) ||
                String.IsNullOrEmpty(image)) return false;
            try
            {
                string file = name + ".sys";
                string system = Path.Combine(Environment.SystemDirectory, "drivers", file);
                string vendor = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "AntiCheatExpert", file);
                if (image.Length > 2 && image[0] == '"' && image[image.Length-1] == '"')
                    image = image.Substring(1,image.Length-2);
                if (image.StartsWith(@"\??\",StringComparison.Ordinal)) image = image.Substring(4);
                else if (Same.Equals(image,@"\SystemRoot\System32\drivers\" + file)) image = system;
                if ((!Same.Equals(image,system) && !Same.Equals(image,vendor)) || !missing(image)) return false;
                var names = loaded();
                if (names == null || names.Count == 0) return false;
                foreach (string item in names)
                    if (String.IsNullOrWhiteSpace(item) || Same.Equals(item,file)) return false;
                return true;
            }
            catch (Exception) { return false; }
        }

        [DllImport("kernel32.dll", ExactSpelling=true)]
        private static extern bool K32EnumDeviceDrivers([Out] IntPtr[] images, int size, out int needed);
        [DllImport("kernel32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
        private static extern uint K32GetDeviceDriverBaseNameW(IntPtr image, StringBuilder name, int capacity);

        internal static HashSet<string> LoadedNames()
        {
            // The API can succeed with withheld addresses. Reject the whole
            // sample on a null entry, truncation, or any unreadable name.
            var images = new IntPtr[4096];
            int capacity = images.Length * IntPtr.Size, bytes;
            if (!K32EnumDeviceDrivers(images,capacity,out bytes) || bytes <= 0 ||
                bytes >= capacity || bytes % IntPtr.Size != 0) return null;
            var result = new HashSet<string>(Same);
            var buffer = new StringBuilder(512);
            for (int i=0; i<bytes / IntPtr.Size; i++)
            {
                if (images[i] == IntPtr.Zero) return null;
                buffer.Clear();
                uint count = K32GetDeviceDriverBaseNameW(images[i],buffer,buffer.Capacity);
                if (count == 0 || count >= buffer.Capacity-1 || count != buffer.Length) return null;
                result.Add(buffer.ToString());
            }
            return result;
        }
    }
}
