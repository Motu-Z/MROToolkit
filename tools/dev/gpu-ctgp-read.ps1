<#
.SYNOPSIS
  Read-only GPU power readout: nvidia-smi limits plus the EC cTGP offset bytes.

.DESCRIPTION
  cTGP (configurable TGP) has two readable sides:

    1. nvidia-smi / NVML - the authoritative numbers in watts:
         power.default_limit   base TGP
         power.max_limit       upper bound the firmware allows
         power.limit           requested limit
         enforced.power.limit  limit actually in force right now
         power.draw            live draw

    2. EC offset bytes - what the firmware stores (administrator only):
         0x788  cTGP offset, watts above the base TGP (0 = base)
         0x744  the same offset in the 30-series layout
         0x743  DB control byte (bit2 = configurable-TGP enable)
         0x745  dynamic-boost total target (0xFF = unused)
         0x746  dynamic-boost max TGP code (0x00/0x05/0x0F/0x19)
         0x7D4/0x7D5  second copies of the two dynamic-boost fields

  Nothing is written. The EC part is skipped automatically when the shell is not
  elevated, so the nvidia-smi part always works.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File gpu-ctgp-read.ps1
#>
[CmdletBinding()]
param(
    [string]$SmiPath = 'C:\Windows\System32\nvidia-smi.exe'
)

$ErrorActionPreference = 'Continue'

function Get-SmiPower {
    if (-not (Test-Path -LiteralPath $SmiPath)) {
        Write-Host '[WARN] nvidia-smi not found - install the NVIDIA driver or pass -SmiPath.' -ForegroundColor Yellow
        return $null
    }
    $raw = & $SmiPath --query-gpu=name,pstate,power.default_limit,power.max_limit,power.limit,enforced.power.limit,power.draw --format=csv,noheader 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $raw) {
        Write-Host '[WARN] nvidia-smi query failed.' -ForegroundColor Yellow
        return $null
    }
    $p = @($raw | Select-Object -First 1) -split ',' | ForEach-Object { $_.Trim() }
    return [pscustomobject]@{
        Name     = $p[0]
        PState   = $p[1]
        Default  = $p[2]
        Max      = $p[3]
        Limit    = $p[4]
        Enforced = $p[5]
        Draw     = $p[6]
    }
}

function ConvertTo-Watts([string]$text) {
    $clean = ($text -replace '[^0-9\.]', '')
    if ($clean.Length -eq 0) { return $null }
    return [double]::Parse($clean, [System.Globalization.CultureInfo]::InvariantCulture)
}

$smi = Get-SmiPower
if ($smi) {
    Write-Host 'GPU power limits (nvidia-smi)'
    Write-Host ("  device        : {0}" -f $smi.Name)
    Write-Host ("  pstate        : {0}" -f $smi.PState)
    Write-Host ("  base TGP      : {0}" -f $smi.Default)
    Write-Host ("  max TGP       : {0}" -f $smi.Max)
    Write-Host ("  requested     : {0}" -f $smi.Limit)
    Write-Host ("  enforced cTGP : {0}   <- cTGP in force right now" -f $smi.Enforced)
    Write-Host ("  live draw     : {0}" -f $smi.Draw)
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
$elevated = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $elevated) {
    Write-Host ''
    Write-Host '[SKIP] EC bytes need an elevated shell - run this script as administrator to see the cTGP offset.' -ForegroundColor Yellow
    exit 0
}

$source = @'
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class EcReadCtg
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint creation, uint flags, IntPtr tmpl);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] inBuf, uint inSize, byte[] outBuf, uint outSize, out uint returned, IntPtr overlapped);

    static SafeFileHandle Open(out int err)
    {
        err = 0;
        SafeFileHandle h = CreateFileW("\\\\.\\ACPIDriver", 0x80000000u | 0x40000000u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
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
            return (int)(BitConverter.ToUInt32(output, 0) & 0xFFu);
        }
        finally { h.Dispose(); }
    }
}
'@

Add-Type -TypeDefinition $source -Language CSharp

$labels = [ordered]@{
    0x741 = 'AP bit (bit0 = hotkey takeover)'
    0x743 = 'DB control (bit2 = cTGP enable)'
    0x744 = 'cTGP offset (30-series layout)'
    0x745 = 'DB total target (0xFF = off)'
    0x746 = 'DB max TGP code'
    0x751 = 'fan boost clamp'
    0x788 = 'cTGP offset (actual)'
    0x7D4 = 'DB total target (copy 2)'
    0x7D5 = 'DB max TGP code (copy 2)'
}

$err = 0
$probe = [EcReadCtg]::Read(0x770, [ref]$err)
if ($probe -lt 0) {
    Write-Host ("[FAIL] cannot open ACPIDriver (Win32 {0}) - is UWACPIDriver loaded?" -f $err) -ForegroundColor Red
    exit 1
}

Write-Host ''
Write-Host 'EC cTGP / dynamic-boost bytes (read only)'
foreach ($addr in $labels.Keys) {
    $value = [EcReadCtg]::Read($addr, [ref]$err)
    if ($value -lt 0) {
        Write-Host ("  0x{0:X3}  {1,-34} unreadable" -f $addr, $labels[$addr])
        continue
    }
    Write-Host ("  0x{0:X3}  {1,-34} 0x{2:X2}  ({2})" -f $addr, $labels[$addr], $value)
}

$offset = [EcReadCtg]::Read(0x788, [ref]$err)
if ($offset -ge 0 -and $smi) {
    $base = ConvertTo-Watts $smi.Default
    $live = ConvertTo-Watts $smi.Enforced
    if ($null -ne $base) {
        $predicted = $base + $offset
        Write-Host ''
        Write-Host ("offset view  : base {0} W + 0x788 offset {1} W = {2} W" -f $base, $offset, $predicted)
        if ($null -ne $live) {
            Write-Host ("smi view     : enforced {0} W" -f $live)
            if ([math]::Abs($predicted - $live) -le 1) {
                Write-Host 'match        : EC offset and nvidia-smi agree' -ForegroundColor Green
            }
            else {
                Write-Host 'mismatch     : EC offset and nvidia-smi differ (mode not latched yet?)' -ForegroundColor Yellow
            }
        }
    }
}
