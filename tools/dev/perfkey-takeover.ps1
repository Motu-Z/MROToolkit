<#
.SYNOPSIS
  Read or change the performance-key takeover bit.

.DESCRIPTION
  On Uniwill / Tongfang boards the firmware keeps the performance key (Fn+Q or a
  dedicated key) for itself unless EC logical address 1857 (0x741) bit0 is set.
  Bit0 = 1 -> the firmware reports the key as an ACPI event and the toolkit handles it.
  Bit0 = 0 -> the firmware swallows the key and nothing reaches Windows.

  This script flips that single bit through the \\.\ACPIDriver EC window channel
  (the same channel the toolkit uses). No port I/O, no EC scan, one address only.

.PARAMETER Mode
  Query     read the current bit (default)
  Takeover  set bit0 = 1 (toolkit takes the key)
  Release   clear bit0 = 0 (firmware keeps the key)
  On/Off    aliases for Takeover/Release

.PARAMETER Persist
  Also write "hotkey_ap_notify" into %APPDATA%\MROToolkit\config.json so the toolkit
  keeps the same state on the next start. Close the toolkit before using this switch,
  otherwise the running instance overwrites the file from memory.

.PARAMETER Force
  Skip the Uniwill/Tongfang driver check.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File perfkey-takeover.ps1 -Mode Query

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File perfkey-takeover.ps1 -Mode Release -Persist
#>
[CmdletBinding()]
param(
    [ValidateSet('Query', 'Takeover', 'Release', 'On', 'Off')]
    [string]$Mode = 'Query',
    [switch]$Persist,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

# EC logical address of the AP / hotkey-notify byte and the bit that matters.
$EcAddress = 1857
$EcBit = 1

function Write-Fail([string]$message) {
    Write-Host "[FAIL] $message" -ForegroundColor Red
    exit 1
}

function Write-Warn([string]$message) {
    Write-Host "[WARN] $message" -ForegroundColor Yellow
}

if ($Mode -eq 'On') { $Mode = 'Takeover' }
if ($Mode -eq 'Off') { $Mode = 'Release' }

# The ACPIDriver device is only reachable with administrator rights.
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Fail 'Administrator rights required. Right-click PowerShell -> Run as administrator.'
}

$source = @'
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class EcAp
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint creation, uint flags, IntPtr tmpl);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] inBuf, uint inSize, byte[] outBuf, uint outSize, out uint returned, IntPtr overlapped);

    const uint GenericRead = 0x80000000u;
    const uint GenericWrite = 0x40000000u;
    const uint OpenExisting = 3u;
    const uint ShareReadWrite = 3u;

    static SafeFileHandle Open(out int err)
    {
        err = 0;
        SafeFileHandle h = CreateFileW("\\\\.\\ACPIDriver", GenericRead | GenericWrite, ShareReadWrite, IntPtr.Zero, OpenExisting, 0u, IntPtr.Zero);
        if (h.IsInvalid) { err = Marshal.GetLastWin32Error(); }
        return h;
    }

    public static int Read(int address, out int err)
    {
        err = 0;
        SafeFileHandle h = Open(out err);
        if (h.IsInvalid) { return -1; }
        try
        {
            byte[] input = BitConverter.GetBytes((uint)address);
            byte[] output = new byte[4];
            uint returned;
            if (!DeviceIoControl(h, 0x9C40A488u, input, 4u, output, 4u, out returned, IntPtr.Zero) || returned < 1u)
            {
                err = Marshal.GetLastWin32Error();
                return -1;
            }
            return (int)BitConverter.ToUInt32(output, 0);
        }
        finally { h.Dispose(); }
    }

    public static bool Write(int address, int value, out int err)
    {
        err = 0;
        SafeFileHandle h = Open(out err);
        if (h.IsInvalid) { return false; }
        try
        {
            byte[] input = new byte[8];
            BitConverter.GetBytes((uint)address).CopyTo(input, 0);
            BitConverter.GetBytes((uint)value).CopyTo(input, 4);
            byte[] output = new byte[4];
            uint returned;
            bool ok = DeviceIoControl(h, 0x9C40A48Cu, input, 8u, output, 4u, out returned, IntPtr.Zero);
            if (!ok) { err = Marshal.GetLastWin32Error(); }
            return ok;
        }
        finally { h.Dispose(); }
    }
}
'@

Add-Type -TypeDefinition $source -Language CSharp

$driverFile = Join-Path $env:SystemRoot 'System32\drivers\UWACPIDriver.sys'
$driverService = Get-Service -Name 'UWACPIDriver' -ErrorAction SilentlyContinue
if (-not $Force -and -not $driverService -and -not (Test-Path -LiteralPath $driverFile)) {
    Write-Fail 'UWACPIDriver not installed - this is not a Uniwill/Tongfang layout. Use -Force only if you are sure.'
}

$err = 0
$raw = [EcAp]::Read($EcAddress, [ref]$err)
if ($raw -lt 0) {
    Write-Fail ("cannot read EC 0x{0:X3} (Win32 {1}). Is UWACPIDriver loaded and running as administrator?" -f $EcAddress, $err)
}
$current = $raw -band 0xFF

function Get-ConfigValue {
    $candidates = @(
        (Join-Path $env:APPDATA 'MROToolkit\config.json'),
        (Join-Path $env:ProgramData 'MROToolkit\config.json')
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            $text = Get-Content -Raw -LiteralPath $candidate
            $match = [regex]::Match($text, '"hotkey_ap_notify"\s*:\s*(-?\d+|true|false)')
            if ($match.Success) { return "$($match.Groups[1].Value)  ($candidate)" }
            return "absent  ($candidate)"
        }
    }
    return 'config.json not found'
}

function Set-ConfigValue([int]$value) {
    $candidates = @(
        (Join-Path $env:APPDATA 'MROToolkit\config.json'),
        (Join-Path $env:ProgramData 'MROToolkit\config.json')
    )
    $path = $null
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) { $path = $candidate; break }
    }
    if (-not $path) {
        Write-Warn 'config.json not found - start the toolkit once, then re-run with -Persist.'
        return
    }
    Copy-Item -LiteralPath $path -Destination "$path.bak-perfkey" -Force
    $text = Get-Content -Raw -LiteralPath $path
    $pattern = '"hotkey_ap_notify"\s*:\s*(?:-?\d+|true|false)'
    if ([regex]::IsMatch($text, $pattern)) {
        $text = [regex]::Replace($text, $pattern, '"hotkey_ap_notify": ' + $value)
    }
    else {
        $end = $text.LastIndexOf('}')
        if ($end -lt 0) {
            Write-Warn 'config.json looks truncated - skipped.'
            return
        }
        $head = $text.Substring(0, $end).TrimEnd()
        $separator = ''
        if (-not $head.EndsWith('{')) { $separator = ',' }
        $text = $text.Substring(0, $end) + $separator + '"hotkey_ap_notify": ' + $value + $text.Substring($end)
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($path, $text, $utf8NoBom)
    Write-Host ("[OK] config: {0} -> hotkey_ap_notify = {1}" -f $path, $value)
}

Write-Host ("EC 0x{0:X3} = 0x{1:X2}  (bit0 = {2})" -f $EcAddress, $current, (($current -band $EcBit) -ne 0))
Write-Host ("state : {0}" -f $(if (($current -band $EcBit) -ne 0) { 'TAKEOVER - key events reach Windows' } else { 'RELEASE  - firmware keeps the key' }))
Write-Host ("config: hotkey_ap_notify = {0}" -f (Get-ConfigValue))

if ($Mode -eq 'Query') { exit 0 }

$target = $current
if ($Mode -eq 'Takeover') { $target = $current -bor $EcBit } else { $target = $current -band (-bnot $EcBit) }

if ($target -eq $current) {
    Write-Host ("[OK] already in the requested state, nothing written.")
}
else {
    if (-not [EcAp]::Write($EcAddress, $target, [ref]$err)) {
        Write-Fail ("write EC 0x{0:X3} = 0x{1:X2} failed (Win32 {2})." -f $EcAddress, $target, $err)
    }
    Start-Sleep -Milliseconds 120
    $back = [EcAp]::Read($EcAddress, [ref]$err)
    if ($back -lt 0) { Write-Fail 'read back failed.' }
    $back = $back -band 0xFF
    Write-Host ("[OK] EC 0x{0:X3}: 0x{1:X2} -> 0x{2:X2}  (read back 0x{3:X2})" -f $EcAddress, $current, $target, $back)
    if ((($back -band $EcBit) -ne 0) -ne ($target -band $EcBit -ne 0)) {
        Write-Warn 'the bit did not stick - the firmware probably rewrites it on boot or on mode change.'
    }
}

$configValue = if ($Mode -eq 'Takeover') { 1 } else { 0 }
if ($Persist) {
    Set-ConfigValue $configValue
}
else {
    Write-Host ("[HINT] to keep this after restart: re-run with -Persist (writes hotkey_ap_notify = {0})" -f $configValue)
}
