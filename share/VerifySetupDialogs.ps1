#requires -Version 7.4
# Database preview only. No MSI install session, actions, events or simulated clicks.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Msi,
    [ValidateSet('Progress','ConfirmCancel','Finish','Canceled','Failed')]
    [string[]]$Dialog = @('Progress','ConfirmCancel','Finish','Canceled','Failed')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$package = Get-Item -LiteralPath $Msi
if ($package.PSIsContainer -or $package.Extension -ine '.msi') { throw 'Expected an MSI file.' }
$output = Split-Path -Parent $PSScriptRoot
Add-Type -AssemblyName System.Drawing.Common
if (!('LocalAceSetup.PreviewDialog' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace LocalAceSetup {
    public sealed class PreviewDialog {
        [DllImport("msi.dll", CharSet=CharSet.Unicode)]
        static extern uint MsiOpenDatabase(string path, IntPtr persistence, out uint db);
        [DllImport("msi.dll")] static extern uint MsiEnableUIPreview(uint db, out uint preview);
        [DllImport("msi.dll", CharSet=CharSet.Unicode)]
        static extern uint MsiPreviewDialog(uint preview, string dialog);
        [DllImport("msi.dll")] static extern uint MsiCloseHandle(uint handle);

        delegate bool Visitor(IntPtr window, IntPtr state);
        [DllImport("user32.dll")] static extern bool EnumWindows(Visitor visit, IntPtr state);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, Visitor visit, IntPtr state);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)]
        static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)]
        static extern int GetClassName(IntPtr window, StringBuilder name, int length);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after,
            int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

        public string Caption;
        public List<string> Buttons = new List<string>();
        public List<string> Labels = new List<string>();
        public bool HasProgress;

        static void Check(uint code, string step) {
            if (code != 0) throw new InvalidOperationException(step + " returned " + code);
        }
        static string Text(IntPtr h, bool className) {
            var s = new StringBuilder(2048);
            if (className) GetClassName(h,s,s.Capacity); else GetWindowText(h,s,s.Capacity);
            return s.ToString();
        }
        static List<IntPtr> OwnDialogs() {
            var handles = new List<IntPtr>();
            EnumWindows((w,unused) => {
                int pid;
                GetWindowThreadProcessId(w,out pid);
                if (pid == Environment.ProcessId && Text(w,true).StartsWith("MsiDialog",StringComparison.Ordinal))
                    handles.Add(w);
                return true;
            },IntPtr.Zero);
            return handles;
        }

        public static PreviewDialog Read(string package, string dialog, Action<IntPtr,int,int> capture) {
            uint db, preview;
            // MSIDBOPEN_READONLY. Keep creation and disposal of every handle on this thread.
            Check(MsiOpenDatabase(package,IntPtr.Zero,out db),"MsiOpenDatabase");
            try {
                Check(MsiEnableUIPreview(db,out preview),"MsiEnableUIPreview");
                try {
                    var existing = OwnDialogs();
                    Check(MsiPreviewDialog(preview,dialog),"MsiPreviewDialog " + dialog);
                    try {
                        var windows = OwnDialogs();
                        windows.RemoveAll(existing.Contains);
                        if (windows.Count != 1) throw new InvalidOperationException("Expected one new MSI preview window.");
                        var h = windows[0];
                        // Preserve size, Z order and focus. Capture just our preview, never the desktop.
                        if (!SetWindowPos(h,IntPtr.Zero,-22000,-22000,0,0,0x15))
                            throw new InvalidOperationException("Cannot move preview off screen.");
                        var result = new PreviewDialog { Caption = Text(h,false) };
                        EnumChildWindows(h,(child,unused) => {
                            if (!IsWindowVisible(child)) return true;
                            string cls = Text(child,true);
                            if (cls == "Static") result.Labels.Add(Text(child,false));
                            if (cls == "Button") result.Buttons.Add(Text(child,false));
                            if (cls == "msctls_progress32") result.HasProgress = true;
                            return true;
                        },IntPtr.Zero);
                        Rect rect;
                        if (!GetWindowRect(h,out rect)) throw new InvalidOperationException("Cannot read preview size.");
                        capture(h,rect.Right-rect.Left,rect.Bottom-rect.Top);
                        return result;
                    } finally {
                        Check(MsiPreviewDialog(preview,String.Empty),"Close preview");
                    }
                } finally { MsiCloseHandle(preview); }
            } finally { MsiCloseHandle(db); }
        }
    }
}
'@
}
foreach ($name in $Dialog) {
    $path = Join-Path $output "setup-$name.png"
    $info = [LocalAceSetup.PreviewDialog]::Read($package.FullName,$name,{
        param($handle,$width,$height)
        $bmp = [Drawing.Bitmap]::new($width,$height,[Drawing.Imaging.PixelFormat]::Format24bppRgb)
        try {
            $graphics = [Drawing.Graphics]::FromImage($bmp)
            try {
                $dc = $graphics.GetHdc()
                try {
                    if (![LocalAceSetup.PreviewDialog]::PrintWindow($handle,$dc,2)) { throw "PrintWindow failed for $name" }
                } finally { $graphics.ReleaseHdc($dc) }
            } finally { $graphics.Dispose() }
            $bmp.Save($path,[Drawing.Imaging.ImageFormat]::Png)
        } finally { $bmp.Dispose() }
    })
    $title = $info.Labels -join ' '
    $buttons = $info.Buttons -join ' / '
    $heading = @{
        Progress='安装中'; ConfirmCancel='要取消安装吗？'; Finish='安装完成'; Canceled='安装已取消'; Failed='安装未完成'
    }[$name]
    $expected = @{
        Progress=@('取消'); ConfirmCancel=@('继续安装','取消安装'); Finish=@('打开软件','完成')
        Canceled=@('关闭'); Failed=@('查看原因','关闭')
    }[$name]
    $actual = @($info.Buttons | ForEach-Object { ($_ -replace '\s*\(&[a-z]\)$','').Trim() })
    if (!$info.Caption.Contains('ACE 模式切换') -or !$info.Labels.Contains($heading) -or
        $actual.Count -ne $expected.Count -or (Compare-Object $expected $actual)) {
        throw "Unexpected $name preview [$($info.Caption)] [$title] [$buttons]"
    }
    if ($name -eq 'Progress' -and !$info.HasProgress) { throw "No native progress bar in $name" }
    "PASS $name [$($info.Caption)] [$heading] [$buttons] $path"
}
