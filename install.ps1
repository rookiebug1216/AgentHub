# AgentHub 一键安装（不写死任何绝对路径，全部按本脚本所在目录推算）
# 用法：  powershell -ExecutionPolicy Bypass -File install.ps1
# 可选：  -SkipPath 不加 PATH
param(
    [switch]$SkipPath
)

$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$hub  = Join-Path $here "AgentHub.exe"

if (-not (Test-Path $hub)) {
    throw "这个目录里没有 AgentHub.exe。如果你是从仓库 clone 的，先跑 build.ps1 编译；如果是压缩包，确认整个目录都解压出来了。"
}
Write-Host "AgentHub 目录：$here"

# 0) 首次安装：没有 agents.json 就用示例配置（里面只有进程名，不含任何绝对路径）
$cfgPath = Join-Path $here "agents.json"
$example = Join-Path $here "agents.example.json"
if (-not (Test-Path $cfgPath) -and (Test-Path $example)) {
    Copy-Item $example $cfgPath -Force
    Write-Host "[0/2] 已按 agents.example.json 生成 agents.json（exe 留空，按进程名自动认窗口）"
}

# ---------------------------------------------------------------- 1) PATH
if (-not $SkipPath) {
    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    if ($null -eq $userPath) { $userPath = "" }
    $parts = $userPath.Split(';') | Where-Object { $_ -ne "" }
    if ($parts -contains $here) {
        Write-Host "[1/2] PATH 里已经有了，跳过"
    } else {
        $newPath = if ($userPath.Trim().Length -eq 0) { $here } else { $userPath.TrimEnd(';') + ";" + $here }
        [Environment]::SetEnvironmentVariable("Path", $newPath, "User")
        $env:Path = $env:Path + ";" + $here
        Write-Host "[1/2] 已把 $here 加入用户 PATH（重开终端生效）"
    }
} else { Write-Host "[1/2] 跳过 PATH" }

# ---------------------------------------------------------------- 2) 自检
Write-Host "[2/2] 自检："
if (Test-Path $cfgPath) { Write-Host "      配置文件就绪：$cfgPath" }
Write-Host ""
Write-Host "装好了。接下来："
Write-Host "  1. 双击 AgentHub.exe（第一次打开点右上角设置里的「添加 Agent」，或者直接点标签上的「接上窗口」）"
Write-Host "  2. 打开客户端，点标签让宿主接上窗口"
