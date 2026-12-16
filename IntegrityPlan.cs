using System;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal static partial class IntegrityPlan
    {
        // The sign-in helper has a compatibility check. Neither profile writes Windows security settings.
        internal static void CheckCompatibility(Plan plan)
        {
            const string key = @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity";
            object configured = plan.Value(RegistryHive.LocalMachine, RegistryView.Registry64, key, "Enabled");
            plan.Check(configured == null || Object.Equals(configured, 0),
                "当前内存完整性设置与国服登录检查不兼容。本工具会保留 Windows 设置。");
        }
    }
}
