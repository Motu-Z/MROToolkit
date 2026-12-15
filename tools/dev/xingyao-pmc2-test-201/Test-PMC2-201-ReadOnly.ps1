#Requires -Version 5.1
[CmdletBinding()]
param(
    [string] $ModulePath,
    [switch] $Elevated
)

$ErrorActionPreference = 'Stop'
$ExpectedModuleHash = 'D3A4BA4F0DBB0F88C033A6782C12B4414569F7A7C02E3784AD9F604B9AF50FF2'
$ExpectedDriverHash = 'AC670293A260E48D4199A950EC6EAD52D0B6A6444B5F80920B6C27792FC69CD1'
$LoadIoctl = [uint32]2712805508
$ExecuteIoctl = [uint32]2712805636
$VersionIoctl = [uint32]2712805764
$ExitCode = 1
$Handle = $null
$PmcMutex = $null
$MutexHeld = $false

$Identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $IsAdmin = ([Security.Principal.WindowsPrincipal]$Identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
} finally { $Identity.Dispose() }
if (-not $IsAdmin) {
    if ($Elevated) { throw 'Administrator token was not granted.' }
    $ScriptLiteral = $PSCommandPath.Replace("'", "''")
    $Command = "& '$ScriptLiteral' -Elevated"
    if ($ModulePath) { $ModuleLiteral = $ModulePath.Replace("'", "''"); $Command += " -ModulePath '$ModuleLiteral'" }
    $Encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($Command))
    if ([Environment]::Is64BitOperatingSystem -and -not [Environment]::Is64BitProcess) { $PowerShell = Join-Path $env:WINDIR 'Sysnative\WindowsPowerShell\v1.0\powershell.exe' }
    else { $PowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe' }
    $Process = Start-Process -FilePath $PowerShell -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', $Encoded) -Wait -PassThru
    exit $Process.ExitCode
}

$TranscriptPath = Join-Path $PSScriptRoot ('PMC2-read-only-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
Start-Transcript -LiteralPath $TranscriptPath | Out-Null

$NativeSource = @'
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public sealed class PawnIoCallResult { public bool Success { get; set; } public int Win32Error { get; set; } public uint BytesReturned { get; set; } public byte[] Output { get; set; } }
public static class PawnIoReadOnlyNative {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)] public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", ExactSpelling=true, SetLastError=true)] private static extern bool DeviceIoControl(SafeFileHandle device, uint code, [In] byte[] input, uint inputLength, [Out] byte[] output, uint outputLength, out uint returned, IntPtr overlapped);
    public static PawnIoCallResult Control(SafeFileHandle device, uint code, byte[] input, byte[] output) { uint returned=0; bool ok=DeviceIoControl(device,code,input,(uint)(input==null?0:input.Length),output,(uint)(output==null?0:output.Length),out returned,IntPtr.Zero); return new PawnIoCallResult { Success=ok, Win32Error=ok?0:Marshal.GetLastWin32Error(), BytesReturned=returned, Output=output }; }
}
'@

function Invoke-PawnRead([string]$Name, [ulong[]]$Values, [int]$OutputCells) {
    $InputBytes = New-Object byte[] (32 + 8 * $Values.Length)
    $NameBytes = [Text.Encoding]::ASCII.GetBytes($Name)
    [Array]::Copy($NameBytes, 0, $InputBytes, 0, $NameBytes.Length)
    for ($Index = 0; $Index -lt $Values.Length; $Index++) {
        $CellBytes = [BitConverter]::GetBytes([ulong]$Values[$Index])
        [Array]::Copy($CellBytes, 0, $InputBytes, 32 + 8 * $Index, 8)
    }
    if ($OutputCells -gt 0) { $OutputBytes = New-Object byte[] (8 * $OutputCells) } else { $OutputBytes = $null }
    $Call = [PawnIoReadOnlyNative]::Control($script:Handle, $script:ExecuteIoctl, $InputBytes, $OutputBytes)
    if (-not $Call.Success) { Write-Host ($Name + '=failed Win32=' + $Call.Win32Error); return $null }
    if ($Call.BytesReturned -ne (8 * $OutputCells)) { Write-Host ($Name + '=failed unexpected-output-bytes=' + $Call.BytesReturned); return $null }
    $Results = New-Object ulong[] $OutputCells
    for ($Index = 0; $Index -lt $OutputCells; $Index++) { $Results[$Index] = [BitConverter]::ToUInt64($Call.Output, 8 * $Index) }
    return ,$Results
}

try {
    if (-not [Environment]::Is64BitOperatingSystem -or -not [Environment]::Is64BitProcess) { throw 'Run this test from 64-bit Windows PowerShell.' }
    if (-not $ModulePath) { $ModulePath = Join-Path $PSScriptRoot 'LMechrevo.XingyaoPmc2.bin' }
    $ModulePath = (Resolve-Path -LiteralPath $ModulePath).ProviderPath

    $Bios = Get-ItemProperty -LiteralPath 'HKLM:\HARDWARE\DESCRIPTION\System\BIOS'
    $Board = [string]$Bios.BaseBoardProduct
    $Manufacturer = [string]$Bios.SystemManufacturer
    $BiosVersion = [string]$Bios.BIOSVersion
    Write-Host ('BOARD=' + $Board)
    Write-Host ('MANUFACTURER=' + $Manufacturer)
    Write-Host ('BIOS=' + $BiosVersion)
    if ($Board -ine 'XINGYAO Series-P916F-PTL' -or $Manufacturer -ine 'MECHREVO' -or $BiosVersion -ne '1.00') {
        throw 'This read-only test is restricted to MECHREVO XINGYAO Series-P916F-PTL, BIOSVersion 1.00.'
    }

    $RunningLm = @(Get-Process -Name 'L-Mechrevo', 'LM' -ErrorAction SilentlyContinue)
    if ($RunningLm.Count -gt 0) {
        foreach ($ProcessItem in $RunningLm) { $ProcessItem.Dispose() }
        throw 'Exit LM from the tray before testing.'
    }

    $Driver = Get-CimInstance Win32_SystemDriver -Filter "Name='PawnIO'"
    if (-not $Driver -or $Driver.State -ne 'Running') { throw 'PawnIO service is not running.' }
    $DriverImage = ([string]$Driver.PathName).Trim('"')
    if ($DriverImage.StartsWith('\??\')) { $DriverImage = $DriverImage.Substring(4) }
    if ($DriverImage.StartsWith('\SystemRoot\', [StringComparison]::OrdinalIgnoreCase)) { $DriverImage = Join-Path $env:WINDIR $DriverImage.Substring(12) }
    if (-not (Test-Path -LiteralPath $DriverImage -PathType Leaf)) { throw ('Driver image not found: ' + $DriverImage) }
    $DriverHash = (Get-FileHash -LiteralPath $DriverImage -Algorithm SHA256).Hash
    Write-Host ('DRIVER_STATE=' + $Driver.State)
    Write-Host ('DRIVER_IMAGE=' + $DriverImage)
    Write-Host ('DRIVER_SHA256=' + $DriverHash)
    if ($DriverHash -ne $ExpectedDriverHash) { throw 'Running PawnIO image is not the verified 2.0.1 x64 developer build.' }

    $ModuleBytes = [IO.File]::ReadAllBytes($ModulePath)
    $ModuleHash = (Get-FileHash -LiteralPath $ModulePath -Algorithm SHA256).Hash
    if ($ModuleHash -ne $ExpectedModuleHash) { throw ('Unexpected PMC2 module SHA-256: ' + $ModuleHash) }
    if ($ModuleBytes.Length -lt 16) { throw 'PMC2 module is too short.' }
    $SignatureLength = [BitConverter]::ToUInt32($ModuleBytes, 0)
    if ($SignatureLength -ne 0) { throw ('Expected unsigned candidate; signature bytes=' + $SignatureLength) }
    $PayloadOffset = 4 + [int]$SignatureLength
    $PayloadLength = $ModuleBytes.Length - $PayloadOffset
    $DeclaredLength = [BitConverter]::ToInt32($ModuleBytes, $PayloadOffset)
    $Magic = [BitConverter]::ToUInt16($ModuleBytes, $PayloadOffset + 4)
    Write-Host ('MODULE=' + $ModulePath)
    Write-Host ('MODULE_BYTES=' + $ModuleBytes.Length + ' SIGNATURE_BYTES=' + $SignatureLength + ' SHA256=' + $ModuleHash)
    if ($Magic -ne 0xF1E1 -or $DeclaredLength -ne $PayloadLength) { throw 'AMX envelope is invalid.' }
    Write-Host ('AMX_MAGIC=0x{0:X4} AMX_BYTES={1}' -f $Magic, $PayloadLength)

    Add-Type -TypeDefinition $NativeSource -Language CSharp
    $Handle = [PawnIoReadOnlyNative]::CreateFileW('\\?\GLOBALROOT\Device\PawnIO', [uint32]3221225472, [uint32]3, [IntPtr]::Zero, [uint32]3, [uint32]0, [IntPtr]::Zero)
    if ($Handle.IsInvalid) { throw ('PawnIO device open failed. Win32=' + [Runtime.InteropServices.Marshal]::GetLastWin32Error()) }
    Write-Host 'DEVICE_OPEN=success'
    $VersionResult = [PawnIoReadOnlyNative]::Control($Handle, $VersionIoctl, ([byte[]]@()), (New-Object byte[] 4))
    if ($VersionResult.Success -and $VersionResult.BytesReturned -eq 4) {
        Write-Host ('DRIVER_VERSION={0}.{1}.{2}' -f $VersionResult.Output[2], $VersionResult.Output[1], $VersionResult.Output[0])
    } else {
        Write-Host ('DRIVER_VERSION_QUERY=unsupported Win32=' + $VersionResult.Win32Error + ' (non-fatal; image hash verified)')
    }

    $PmcMutex = [Threading.Mutex]::new($false, 'Global\Access_ISABUS.HTP.Method')
    try { $MutexHeld = $PmcMutex.WaitOne(500) } catch [Threading.AbandonedMutexException] { $MutexHeld = $true; throw 'PMC2 transaction mutex was abandoned; no hardware operation was attempted.' }
    if (-not $MutexHeld) { throw 'PMC2 channel is busy; no hardware operation was attempted.' }
    $LoadResult = [PawnIoReadOnlyNative]::Control($Handle, $LoadIoctl, $ModuleBytes, $null)
    if (-not $LoadResult.Success) { Write-Host ('MODULE_LOAD=failed Win32=' + $LoadResult.Win32Error); exit 1 }
    Write-Host 'MODULE_LOAD=success'

    $ReadFailures = 0
    foreach ($Item in @(@{Name='charge_enabled'; Code=0x12}, @{Name='charge_t1'; Code=0x13}, @{Name='charge_t2'; Code=0x14})) {
        $Value = Invoke-PawnRead 'ioctl_charge_get' ([ulong[]]@($Item.Code)) 1
        if ($null -eq $Value) { $ReadFailures++; continue }
        Write-Host ($Item.Name + '=' + $Value[0])
    }
    $Fans = Invoke-PawnRead 'ioctl_fan_read_rpm' ([ulong[]]@()) 2
    if ($null -eq $Fans) { $ReadFailures++ } else {
        Write-Host ('fan_main_rpm=' + $Fans[0])
        Write-Host ('fan_secondary_rpm=' + $Fans[1])
    }
    Write-Host 'WRITE_ACTIONS=none'
    if ($ReadFailures -gt 0) { Write-Host ('RESULT=module-loaded telemetry-read-failures=' + $ReadFailures); $ExitCode = 2 }
    else { Write-Host 'RESULT=module-loaded charge-and-fan-telemetry-read'; $ExitCode = 0 }
} catch {
    Write-Host ('TEST_ERROR=' + $_.Exception.Message)
    $ExitCode = 1
} finally {
    if ($MutexHeld -and $null -ne $PmcMutex) { $PmcMutex.ReleaseMutex() }
    if ($null -ne $PmcMutex) { $PmcMutex.Dispose() }
    if ($null -ne $Handle) { $Handle.Dispose() }
    Write-Host ('LOG=' + $TranscriptPath)
    Stop-Transcript | Out-Null
}
exit $ExitCode
