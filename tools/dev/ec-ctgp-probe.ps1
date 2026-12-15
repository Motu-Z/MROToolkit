param(
  [switch]$Apply,
  [switch]$Revert,
  [int]$Offset = 25,
  [int]$Total = -1,
  [switch]$Ctrl,
  [switch]$DbOnTest,
  [switch]$Hold,
  [switch]$Zero,
  [string]$OutFile = ''
)

if ($OutFile -and $OutFile.Length -gt 0) { Start-Transcript -Path $OutFile -Force | Out-Null }

# cTGP probe. Read-only by default.
# -Apply  : writes ONLY 0x744 = Offset, then restores the original value.
#           add -Ctrl to also set bit2 (0x04) on 0x743 in a second step.
# -Revert : restores the DB path (0x745=0xFF 0x743=0x07 0x744=0x00 0x746=0x19).

$src2 = @"
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class EcIo2 {
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
  static extern SafeFileHandle CreateFileW(string n, uint a, uint s, IntPtr sec, uint c, uint f, IntPtr t);
  [DllImport("kernel32.dll", SetLastError=true)]
  static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inB, uint inS, byte[] outB, uint outS, out uint ret, IntPtr ov);
  static SafeFileHandle Open() {
    return CreateFileW("\\\\.\\ACPIDriver", 0x80000000u | 0x40000000u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
  }
  public static int Read(int addr, out int err) {
    err = 0;
    SafeFileHandle h = Open();
    if (h.IsInvalid) { err = Marshal.GetLastWin32Error(); return -1; }
    byte[] inp = BitConverter.GetBytes((uint)addr);
    byte[] outp = new byte[4];
    uint br;
    bool ok = DeviceIoControl(h, 0x9C40A488u, inp, 4u, outp, 4u, out br, IntPtr.Zero);
    if (!ok) { err = Marshal.GetLastWin32Error(); h.Dispose(); return -1; }
    int v = (int)(BitConverter.ToUInt32(outp, 0) & 0xFFu);
    h.Dispose();
    return v;
  }
  public static bool Write(int addr, int value, out int err) {
    err = 0;
    SafeFileHandle h = Open();
    if (h.IsInvalid) { err = Marshal.GetLastWin32Error(); return false; }
    byte[] inp = new byte[8];
    BitConverter.GetBytes((uint)addr).CopyTo(inp, 0);
    BitConverter.GetBytes((uint)value).CopyTo(inp, 4);
    byte[] outp = new byte[4];
    uint br;
    bool ok = DeviceIoControl(h, 0x9C40A48Cu, inp, 8u, outp, 4u, out br, IntPtr.Zero);
    if (!ok) { err = Marshal.GetLastWin32Error(); }
    h.Dispose();
    return ok;
  }
}
"@
Add-Type -TypeDefinition $src2 -Language CSharp

function EcR([int]$a) {
  $e = 0
  $v = [EcIo2]::Read($a, [ref]$e)
  if ($v -lt 0) { return $null }
  return $v
}
function EcW([int]$a, [int]$v) {
  $e = 0
  $ok = [EcIo2]::Write($a, $v, [ref]$e)
  if (-not $ok) { "  !! write 0x{0:X3}=0x{1:X2} failed (Win32 {2})" -f $a, $v, $e }
  return $ok
}
function NvQ {
  $x = & nvidia-smi --query-gpu=pstate,power.draw,power.limit,enforced.power.limit,power.default_limit,power.max_limit --format=csv,noheader 2>$null
  if ($LASTEXITCODE -ne 0) { return "nvidia-smi failed" }
  return ($x -join ' | ')
}

$probe = EcR 0x770
if ($null -eq $probe) { "cannot open ACPIDriver (need administrator)"; if ($OutFile) { Stop-Transcript | Out-Null }; exit 1 }

$labels = @{ 0x741 = 'AP bit'; 0x743 = 'DB_CTRL'; 0x744 = 'cTGP offset / ConfigTGP'; 0x745 = 'DB flag / DB total'; 0x746 = 'DB watts code'; 0x751 = 'fan boost clamp'; 0x788 = 'CTWA actual cTGP'; 0x7D4 = 'DB target copy2'; 0x7D5 = 'DB max copy2' }
$addrs = @(0x741, 0x743, 0x744, 0x745, 0x746, 0x751, 0x788, 0x7D4, 0x7D5)

"EC cTGP probe   $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
"GPU: $(NvQ)"
""
foreach ($a in $addrs) {
  $vals = @()
  for ($i = 0; $i -lt 10; $i++) { $v = EcR $a; if ($null -ne $v) { $vals += $v }; Start-Sleep -Milliseconds 70 }
  if ($vals.Count -eq 0) { "  0x{0:X3}  unreadable" -f $a; continue }
  $mn = ($vals | Measure-Object -Minimum).Minimum
  $mx = ($vals | Measure-Object -Maximum).Maximum
  $line = "  0x" + ([int]$a).ToString("X3") + "  " + $labels[$a].PadRight(24) + " last=0x" + ([int]$vals[-1]).ToString("X2") + " min=0x" + ([int]$mn).ToString("X2") + " max=0x" + ([int]$mx).ToString("X2") + "  dec=" + [int]$vals[-1]
  $line
}
""

if ($Revert) {
  "restore DB path: 0x745=0xFF 0x743=0x07 0x744=0x00 0x746=0x19"
  EcW 0x745 0xFF | Out-Null
  EcW 0x743 0x07 | Out-Null
  EcW 0x744 0x00 | Out-Null
  EcW 0x746 0x19 | Out-Null
  Start-Sleep -Milliseconds 1500
  foreach ($a in @(0x743, 0x744, 0x745, 0x746, 0x788)) { "  0x{0:X3} = 0x{1:X2}" -f $a, (EcR $a) }
  "GPU: $(NvQ)"
  if ($OutFile) { Stop-Transcript | Out-Null }
  exit 0
}

if ($Zero) {
  EcW 0x744 0x00 | Out-Null
  Start-Sleep -Milliseconds 800
  foreach ($a in @(0x743, 0x744, 0x745, 0x746, 0x788)) { "  0x{0:X3} = 0x{1:X2}" -f $a, (EcR $a) }
  "GPU: $(NvQ)"
  if ($OutFile) { Stop-Transcript | Out-Null }
  exit 0
}

if ($DbOnTest) {
  $o = @{}
  foreach ($a in @(0x743, 0x744, 0x745, 0x746, 0x7D5)) { $o[$a] = EcR $a }
  "original: " + (($o.Keys | Sort-Object | ForEach-Object { "0x{0:X3}=0x{1:X2}" -f $_, $o[$_] }) -join '  ')
  "db-on: 0x746=0x19 0x7D5=0x19 0x743=0x07"
  EcW 0x746 0x19 | Out-Null
  EcW 0x7D5 0x19 | Out-Null
  EcW 0x743 0x07 | Out-Null
  Start-Sleep -Milliseconds 2000
  foreach ($a in @(0x743, 0x744, 0x745, 0x746, 0x788, 0x7D4, 0x7D5)) { "  0x{0:X3} = 0x{1:X2}" -f $a, (EcR $a) }
  "GPU: $(NvQ)"
  ""
  "restore"
  foreach ($a in @(0x743, 0x746, 0x7D5)) { EcW $a $o[$a] | Out-Null }
  Start-Sleep -Milliseconds 2000
  foreach ($a in @(0x743, 0x744, 0x745, 0x746, 0x788, 0x7D4, 0x7D5)) { "  0x{0:X3} = 0x{1:X2}" -f $a, (EcR $a) }
  "GPU: $(NvQ)"
  if ($OutFile) { Stop-Transcript | Out-Null }
  exit 0
}

if ($Apply) {
  $orig = @{}
  foreach ($a in @(0x743, 0x744, 0x745, 0x746)) { $orig[$a] = EcR $a }
  "original: " + (($orig.Keys | Sort-Object | ForEach-Object { "0x{0:X3}=0x{1:X2}" -f $_, $orig[$_] }) -join '  ')
  ""
  "step 1: write 0x744 = {0}" -f $Offset
  EcW 0x744 $Offset | Out-Null
  if ($Total -ge 0) { "        write 0x745 = {0}" -f $Total; EcW 0x745 $Total | Out-Null }
  Start-Sleep -Milliseconds 1500
  foreach ($a in @(0x743, 0x744, 0x745, 0x746, 0x788, 0x7D4, 0x7D5)) { "  0x{0:X3} = 0x{1:X2}" -f $a, (EcR $a) }
  "GPU: $(NvQ)"
  ""
  if ($Ctrl) {
    $c = EcR 0x743
    if ($null -eq $c) { "  cannot read 0x743, skip ctrl step" }
    else {
      $new = ($c -bor 0x04) -band 0xFF
      "step 2: 0x743 0x{0:X2} -> 0x{1:X2} (set bit2)" -f $c, $new
      EcW 0x743 $new | Out-Null
      Start-Sleep -Milliseconds 1500
      foreach ($a in @(0x743, 0x744, 0x745, 0x746, 0x788, 0x7D4, 0x7D5)) { "  0x{0:X3} = 0x{1:X2}" -f $a, (EcR $a) }
      "GPU: $(NvQ)"
      ""
    }
  }
  if ($Hold) {
    "holding values (no restore). use -Zero to clear 0x744, -Revert for DB path"
    if ($OutFile) { Stop-Transcript | Out-Null }
    exit 0
  }
  "restoring original values"
  EcW 0x744 $orig[0x744] | Out-Null
  if ($Total -ge 0) { EcW 0x745 $orig[0x745] | Out-Null }
  if ($Ctrl) { EcW 0x743 $orig[0x743] | Out-Null }
  Start-Sleep -Milliseconds 1500
  "restored:"
  foreach ($a in @(0x743, 0x744, 0x745, 0x746, 0x788)) { "  0x{0:X3} = 0x{1:X2}" -f $a, (EcR $a) }
  "GPU: $(NvQ)"
}

if ($OutFile) { Stop-Transcript | Out-Null }
