param([switch]$All)

$src = @"
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class EcNvram {
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
  static extern SafeFileHandle CreateFileW(string n, uint a, uint s, IntPtr sec, uint c, uint f, IntPtr t);
  [DllImport("kernel32.dll", SetLastError=true)]
  static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inB, uint inS, byte[] outB, uint outS, out uint ret, IntPtr ov);
  public static int Read(string dev, int addr, out int err) {
    err = 0;
    SafeFileHandle h = CreateFileW(dev, 0x80000000u | 0x40000000u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
    if (h.IsInvalid) { err = Marshal.GetLastWin32Error(); return -1; }
    byte[] inp = BitConverter.GetBytes((uint)addr);
    byte[] outp = new byte[4];
    uint br;
    bool ok = DeviceIoControl(h, 0x9C40A488u, inp, 4u, outp, 4u, out br, IntPtr.Zero);
    if (!ok) { err = Marshal.GetLastWin32Error(); h.Dispose(); return -1; }
    int v = (int)BitConverter.ToUInt32(outp, 0);
    h.Dispose();
    return v;
  }
}
"@
Add-Type -TypeDefinition $src -Language CSharp

$dev = '\\.\ACPIDriver'
$err = 0
$probe = [EcNvram]::Read($dev, 0x770, [ref]$err)
if($probe -lt 0){ "打不开 $dev (Win32 $err)"; exit 1 }

"EC 配置区（只读）  $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
""
$core = @(); $vlo = @(); $vhi = @()
for($i=0; $i -lt 3; $i++){
  $core += [EcNvram]::Read($dev, 0xD4B, [ref]$err)
  $vlo  += [EcNvram]::Read($dev, 0xD4C, [ref]$err)
  $vhi  += [EcNvram]::Read($dev, 0xD4D, [ref]$err)
  Start-Sleep -Milliseconds 30
}

if($core[0] -eq 255){ "[核心偏移] 0xD4B = 0xFF  未设置" } else { "[核心偏移] 0xD4B = $($core[0])" }
$vram = ($vhi[0] * 256) + $vlo[0]
if($vram -eq 65535){ "[显存偏移] 0xD4C/D = 0xFFFF  未设置" }
else { $sv = if($vram -gt 32767){ $vram - 65536 } else { $vram }; "[显存偏移] 0xD4C/D = $sv  (0x{0:X4})" -f $vram }
""
"稳定性: 核心=$($core -join ",")  显存lo=$($vlo -join ",")  显存hi=$($vhi -join ",")"
""
"相关项:"
$model = [EcNvram]::Read($dev, 0xD41, [ref]$err)
$adp   = [EcNvram]::Read($dev, 0xD42, [ref]$err)
$nb    = [EcNvram]::Read($dev, 0xD43, [ref]$err)
$turbo = [EcNvram]::Read($dev, 0xD44, [ref]$err)
$occ   = [EcNvram]::Read($dev, 0xD48, [ref]$err)
$db    = [EcNvram]::Read($dev, 0xD49, [ref]$err)
"  机种代号 0xD41 = $model"
"  适配器功率 0xD42 = $adp"
"  主板类型 0xD43 = $nb"
"  狂暴模式 0xD44 = $turbo"
"  超频能力 0xD48 = $occ"
"  动态加速 0xD49 = $db"

if($All){
  ""
  "0xD41-0xD5F 全表:"
  for($a=0xD41; $a -le 0xD5F; $a++){
    $v = [EcNvram]::Read($dev, $a, [ref]$err)
    "  0x{0:X4} = 0x{1:X2}" -f $a, $v
    Start-Sleep -Milliseconds 15
  }
}