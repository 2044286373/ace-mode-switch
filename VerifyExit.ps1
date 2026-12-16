#requires -Version 7.4
# Exercise a normal launch, native minimize, restore, and WM_CLOSE on our own
# process only. No tray argument, simulated clicks on settings, or forced exit.
[CmdletBinding()]
param([string]$Exe = (Join-Path $PSScriptRoot 'AceModeSwitch.exe'))
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$file = Get-Item -LiteralPath $Exe
if ($file.Name -ine 'AceModeSwitch.exe' -or $file.PSIsContainer) { throw 'Expected AceModeSwitch.exe.' }
if (![Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run from an elevated PowerShell session.' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
if (!('LocalModeExit.WindowProbe' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
namespace LocalModeExit {
    public static class WindowProbe {
        delegate bool Visitor(IntPtr hwnd, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumWindows(Visitor callback, IntPtr data);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder buf,int size);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder buf,int size);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint what);
        [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr hwnd,int index);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr hwnd,uint msg,IntPtr wp,IntPtr lp);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd,int cmd);

        public static IntPtr Find(uint pid) {
            IntPtr main = IntPtr.Zero;
            bool dialog = false;
            EnumWindows(delegate(IntPtr h, IntPtr unused) {
                uint owner;
                GetWindowThreadProcessId(h,out owner);
                if (owner != pid) return true;
                var text = new StringBuilder(256);
                GetClassName(h,text,text.Capacity);
                string name = text.ToString();
                if (name.StartsWith("HwndWrapper[",StringComparison.Ordinal)) {
                    GetWindowText(h,text,text.Capacity);
                    if (text.ToString() == "ACE 模式切换" && GetWindow(h,4) == IntPtr.Zero) {
                        if (main != IntPtr.Zero || !IsWindowEnabled(h)) dialog = true;
                        main = h;
                    } else if (IsWindowVisible(h)) dialog = true;
                } else if (name == "#32770" && IsWindowVisible(h)) dialog = true;
                return true;
            },IntPtr.Zero);
            if (dialog) throw new InvalidOperationException("Another dialog is open. No action was sent.");
            return main;
        }
        public static bool OnTaskbar(IntPtr h) {
            const int toolWindow = 0x80, noActivate = 0x08000000, appWindow = 0x40000;
            int exStyle = GetWindowLongW(h,-20);
            return IsWindowVisible(h) && (exStyle & toolWindow) == 0 &&
                ((exStyle & appWindow) != 0 || (GetWindow(h,4) == IntPtr.Zero && (exStyle & noActivate) == 0));
        }
        public static void Request(uint pid, IntPtr h, string action) {
            if (h == IntPtr.Zero || Find(pid) != h) throw new InvalidOperationException("Test window changed.");
            bool sent = action == "minimize" ? PostMessageW(h,0x0112,new IntPtr(0xF020),IntPtr.Zero) :
                        action == "restore" ? ShowWindowAsync(h,4) : // SW_SHOWNOACTIVATE
                        action == "close" && PostMessageW(h,0x0010,IntPtr.Zero,IntPtr.Zero);
            if (!sent) throw new InvalidOperationException("Could not send " + action);
        }
    }
}
'@
}

function Wait-AceExitState([string]$Step, [scriptblock]$Ready) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($child.HasExited) { throw "Test process exited before $Step." }
        $h = [LocalModeExit.WindowProbe]::Find($child.Id)
        if ($h -ne [IntPtr]::Zero -and (& $Ready $h)) { return $h }
        Start-Sleep -Milliseconds 100
    } while ($timer.Elapsed.TotalSeconds -lt 15)
    throw "Timeout waiting for $Step."
}

if (Get-Process -Name AceModeSwitch,ModeLogin -ErrorAction SilentlyContinue) {
    throw 'An existing application or login helper is running. No launch attempted.'
}
$child = Start-Process -FilePath $file.FullName -WorkingDirectory $file.DirectoryName -WindowStyle Hidden -PassThru
$main = [IntPtr]::Zero
$closing = $false
try {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'Refresh')
    $main = Wait-AceExitState 'normal startup' {
        param($h)
        if (![LocalModeExit.WindowProbe]::OnTaskbar($h) -or [LocalModeExit.WindowProbe]::IsIconic($h)) { return $false }
        $root = [Windows.Automation.AutomationElement]::FromHandle($h)
        $refresh = $root.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
        return $null -ne $refresh -and $refresh.Current.IsEnabled
    }
    "PASS normal startup, ready main window, PID $($child.Id)"
    [LocalModeExit.WindowProbe]::Request($child.Id,$main,'minimize')
    [void](Wait-AceExitState 'native minimize' {param($h) $h -eq $main -and [LocalModeExit.WindowProbe]::IsIconic($h)})
    Start-Sleep -Milliseconds 500
    if ($child.HasExited -or [LocalModeExit.WindowProbe]::Find($child.Id) -ne $main -or
        ![LocalModeExit.WindowProbe]::IsIconic($main) -or ![LocalModeExit.WindowProbe]::OnTaskbar($main)) {
        throw 'The minimized window was hidden or lost its taskbar style.'
    }
    'PASS minimized window remains visible with taskbar style'
    [LocalModeExit.WindowProbe]::Request($child.Id,$main,'restore')
    [void](Wait-AceExitState 'restore' {param($h) $h -eq $main -and ![LocalModeExit.WindowProbe]::IsIconic($h) -and [LocalModeExit.WindowProbe]::OnTaskbar($h)})
    'PASS restored the same window'
    [LocalModeExit.WindowProbe]::Request($child.Id,$main,'close')
    $closing = $true
    if (!$child.WaitForExit(10000) -or $child.ExitCode -ne 0) { throw 'The application did not exit cleanly after WM_CLOSE.' }
    Start-Sleep -Milliseconds 500
    if (Get-Process -Name AceModeSwitch,ModeLogin -ErrorAction SilentlyContinue) { throw 'An application or helper process is still present.' }
    'PASS WM_CLOSE exited with code 0, no application or helper remains'
} finally {
    if (!$closing -and !$child.HasExited -and $main -ne [IntPtr]::Zero) {
        try {
            [LocalModeExit.WindowProbe]::Request($child.Id,$main,'close')
            [void]$child.WaitForExit(5000)
        } catch { Write-Warning $_.Exception.Message }
    }
    if (!$child.HasExited) { Write-Warning "Left PID $($child.Id) untouched. Check for an open dialog." }
    $child.Dispose()
}
