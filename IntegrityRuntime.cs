using System;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal static partial class IntegrityPlan
    {
        internal static string Runtime()
        {
            // Both sources report the running kernel, including before a pending restart.
            try
            {
                using (var search = new ManagementObjectSearcher(
                    @"root\Microsoft\Windows\DeviceGuard", "SELECT SecurityServicesRunning FROM Win32_DeviceGuard"))
                {
                    search.Options.Timeout = TimeSpan.FromSeconds(3);
                    using (var rows = search.Get())
                    {
                        foreach (ManagementObject row in rows)
                        {
                            using (row)
                            {
                                var services = row["SecurityServicesRunning"] as uint[];
                                if (services != null && services.Length > 0)
                                    return Array.IndexOf(services, 2U) >= 0 ? "已开启" : "已关闭";
                            }
                        }
                    }
                }
            }
            catch (ManagementException) { }
            catch (UnauthorizedAccessException) { }
            catch (COMException) { }
            try
            {
                using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CI\State"))
                {
                    object active = key == null ? null : key.GetValue("HVCIEnabled");
                    if (object.Equals(active, 1)) return "已开启";
                    if (object.Equals(active, 0)) return "已关闭";
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.IO.IOException) { }
            try { return KernelIntegrity(); }
            catch (DllNotFoundException) { return "未知"; }
            catch (EntryPointNotFoundException) { return "未知"; }
        }

        // Some ordinary users lack WMI access and HVCIEnabled can be absent when off.
        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int informationClass, ref CodeIntegrity data, int length, out int written);
        [StructLayout(LayoutKind.Sequential)]
        private struct CodeIntegrity { public int Length, Options; }

        private static string KernelIntegrity()
        {
            var info = new CodeIntegrity { Length = Marshal.SizeOf(typeof(CodeIntegrity)) };
            int written;
            if (NtQuerySystemInformation(103, ref info, info.Length, out written) != 0 || written < info.Length) return "未知";
            return (info.Options & 0x400) != 0 ? "已开启" : "已关闭";
        }
    }
}
