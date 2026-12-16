#Requires -Version 5.1
[CmdletBinding()]
param(
    [string] $InstallDir,
    [ValidateSet('Read', 'Write', 'RestoreDefault', 'Probe')]
    [string] $Action = 'Read',
    [ValidateRange(1, 100)]
    [int] $T1 = 85,
    [ValidateRange(1, 100)]
    [int] $T2 = 90,
    [switch] $Menu,
    [switch] $Elevated
)

$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $isAdmin = ([Security.Principal.WindowsPrincipal] $identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
} finally {
    $identity.Dispose()
}

if (-not $isAdmin) {
    if ($Elevated) { throw '未取得管理员权限。' }
    $scriptLiteral = $PSCommandPath.Replace("'", "''")
    $command = "& '$scriptLiteral' -Elevated -Action $Action -T1 $T1 -T2 $T2"
    if ($InstallDir) {
        $dirLiteral = $InstallDir.Replace("'", "''")
        $command += " -InstallDir '$dirLiteral'"
    }
    if ($Menu) { $command += ' -Menu' }
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $windowsPowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = '-NoLogo -NoProfile -ExecutionPolicy Bypass'
    if (-not $Menu) { $arguments += ' -NoExit' }
    Start-Process -FilePath $windowsPowerShell -Verb RunAs -ArgumentList "$arguments -EncodedCommand $encoded"
    return
}

function Test-LmInstall([string] $Directory) {
    return ((Test-Path -LiteralPath (Join-Path $Directory 'MROToolkit.Core.dll') -PathType Leaf) -and
            (Test-Path -LiteralPath (Join-Path $Directory 'MROToolkit.runtimeconfig.json') -PathType Leaf))
}

function Invoke-Pmc2Test([string] $Operation) {
    $originalEncoding = [Console]::OutputEncoding
    $originalErrorAction = $ErrorActionPreference
    try {
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
        $ErrorActionPreference = 'Continue'
        & $dotnetPath exec --runtimeconfig $runtimeConfig $helperPath $resolvedInstall $Operation $T1 $T2
        if ($LASTEXITCODE -ne 0) { throw "测试未完成（退出码 $LASTEXITCODE）。请保留上面的输出。" }
    } finally {
        [Console]::OutputEncoding = $originalEncoding
        $ErrorActionPreference = $originalErrorAction
    }
}

try {
    $programFiles64 = $env:ProgramW6432
    if (-not $programFiles64) { $programFiles64 = $env:ProgramFiles }
    if (-not $InstallDir) {
        if (Test-LmInstall $PSScriptRoot) {
            $InstallDir = $PSScriptRoot
        } else {
            $InstallDir = Join-Path $programFiles64 'L-Mechrevo'
            if ($Menu -and -not (Test-LmInstall $InstallDir)) {
                $InstallDir = (Read-Host '请输入 LM 的安装目录').Trim().Trim('"')
            }
        }
    }
    if (-not $InstallDir) { throw '请输入 LM 安装目录。' }
    $resolvedInstall = (Resolve-Path -LiteralPath $InstallDir).ProviderPath
    if (-not (Test-LmInstall $resolvedInstall)) { throw '所选目录缺少 LM Core 或运行时配置。' }
    $runtimeConfig = Join-Path $resolvedInstall 'MROToolkit.runtimeconfig.json'
    $dotnetPath = Join-Path $programFiles64 'dotnet\dotnet.exe'
    if (-not (Test-Path -LiteralPath $dotnetPath -PathType Leaf)) { throw '找不到 x64 .NET，请先安装 LM 所需的 .NET 10 桌面运行时。' }
    $helperPath = Join-Path $PSScriptRoot 'XingyaoPmc2Test.dll'
    if (-not (Test-Path -LiteralPath $helperPath -PathType Leaf)) { throw '测试辅助程序缺失，请完整解压更新包。' }

    if (-not $Menu) {
        $operation = switch ($Action) {
            'Write' { 'Write' }
            'RestoreDefault' { 'RestoreDefault' }
            'Probe' { 'Probe' }
            default { 'Read' }
        }
        Invoke-Pmc2Test $operation
        return
    }

    Write-Host '星耀 14 PMC2 限充测试'
    Write-Host "LM 安装目录  $resolvedInstall"
    Write-Host '请先从托盘退出 LM。'
    do {
        Write-Host ''
        Write-Host '1  读取当前状态和阈值'
        Write-Host "2  试写起充 $T1%、停充 $T2%，并回读"
        Write-Host '3  恢复默认并回读'
        Write-Host '4  检查 PawnIO 版本和 PMC2 模块加载'
        Write-Host '0  退出'
        $choice = Read-Host '选择操作'
        try {
            switch ($choice) {
                '1' { Invoke-Pmc2Test 'Read' }
                '4' { Invoke-Pmc2Test 'Probe' }
                '2' {
                    if ((Read-Host "确认写入 $T1%/$T2%？输入 Y 确认") -eq 'Y') { Invoke-Pmc2Test 'Write' }
                }
                '3' {
                    if ((Read-Host '确认恢复默认？输入 Y 确认') -eq 'Y') { Invoke-Pmc2Test 'RestoreDefault' }
                }
            }
        } catch {
            Write-Host $_.Exception.Message -ForegroundColor Red
        }
    } while ($null -ne $choice -and $choice -ne '0')
} catch {
    if (-not $Menu) { throw }
    Write-Host $_.Exception.Message -ForegroundColor Red
    $null = Read-Host '按回车关闭'
}
