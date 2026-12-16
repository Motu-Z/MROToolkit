# 判定档位默认值来源的实验脚本（需要管理员）
#   用法: 右键“以管理员身份运行 PowerShell”后执行
#         pwsh -File exp-gcu-default.ps1
#   结果解读:
#     A) 关掉 UI 后文件仍被重建 => GCU 自己生成默认档位
#     B) 关掉 UI 后文件不再重建 => 默认档位由控制台 UI 下发
param([switch]$Force)

$base = "C:\Program Files\OEM\机械革命电竞控制台\AiStoneService\MyControlCenter"
$live = Join-Path $base "UserPofiles"
$exe  = Join-Path $base "GCUService.exe"
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$backup = "local-only\backup\exp-$stamp"

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if(-not $admin){ "需要管理员权限：请用管理员 PowerShell 重新运行"; exit 2 }

$ui = Get-Process -Name "GamingCenter3_Cross" -ErrorAction SilentlyContinue
if($ui -and -not $Force){
  "控制台 UI 还在运行 (pid=" + $ui.Id + ")。请先完全退出控制台（托盘右键退出），再重跑本脚本。";
  "确认已退出但进程仍在时可加 -Force"
  exit 3
}

"[1/5] 备份现有档案到 $backup"
New-Item -ItemType Directory -Force -Path $backup | Out-Null
Copy-Item (Join-Path $live "*.json") $backup -Force -ErrorAction SilentlyContinue
("    备份 " + (Get-ChildItem $backup -File).Count + " 个文件")

"[2/5] 删除现有档案"
Remove-Item (Join-Path $live "*.json") -Force -ErrorAction SilentlyContinue
("    剩余 " + (Get-ChildItem $live -File -ErrorAction SilentlyContinue).Count + " 个文件")

"[3/5] 重启 GCUService（不启动 UI）"
Get-Process -Name "GCUService" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 3
if(-not (Get-Process -Name "GCUService" -ErrorAction SilentlyContinue)){
  "    常驻服务未自动回来，直接拉起 $exe"
  Start-Process -FilePath $exe -WorkingDirectory $base
  Start-Sleep -Seconds 8
} else { "    GCUBridge 已自动拉起 GCUService" }

"[4/5] 等待 15 秒观察是否落盘"
Start-Sleep -Seconds 15

"[5/5] 结果"
$files = Get-ChildItem $live -File -ErrorAction SilentlyContinue
("    档案数: " + $files.Count)
if($files.Count -eq 0){
  "    结论 B：关掉 UI 后没有重建 => 默认档位由控制台 UI 下发"
} else {
  "    结论 A：关掉 UI 后仍重建 => GCU 自己生成默认档位"
  $f = Join-Path $live "Mode3_Profile1.json"
  if(Test-Path $f){
    $j = Get-Content $f -Raw | ConvertFrom-Json
    ("    Mode3: Core=" + $j.GPU.CoreClockOffset + " Mem=" + $j.GPU.MemoryClockOffset + " TGP=" + $j.GPU.ConfigurableTGPTarget)
  }
}
""
("备份保留在: " + $backup + "  (要还原: Copy-Item 该目录\*.json 回 " + $live + ")")