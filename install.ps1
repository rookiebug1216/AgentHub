# AgentHub 一键安装（不写死任何绝对路径，全部按本脚本所在目录推算）
# 用法：  powershell -ExecutionPolicy Bypass -File install.ps1
# 可选：  -SkipPath 不加 PATH     -SkipSkill 不装 skill     -SkipTrae 不改 Trae 的 mcp.json
#         -SkillTarget Doubao|WorkBuddy|All|None 只处理指定客户端的 Skill（默认 All）
param(
    [switch]$SkipPath,
    [switch]$SkipSkill,
    [switch]$SkipTrae,
    # 协同中心按客户端安装 Skill；默认 All 保持原有命令行行为
    [ValidateSet("All", "Doubao", "WorkBuddy", "None")]
    [string]$SkillTarget = "All"
)

$ErrorActionPreference = "Stop"
if ($SkipSkill) { $SkillTarget = "None" }
$here = $PSScriptRoot
$mcp  = Join-Path $here "AgentHubMcp.exe"
$hub  = Join-Path $here "AgentHub.exe"

if (-not (Test-Path $mcp)) {
    throw "这个目录里没有 AgentHubMcp.exe。如果你是从仓库 clone 的，先跑 build.ps1 编译；如果是压缩包，确认整个目录都解压出来了。"
}
Write-Host "AgentHub 目录：$here"

# 0) 首次安装：没有 agents.json 就用示例配置（里面只有进程名，不含任何绝对路径）
$cfgPath = Join-Path $here "agents.json"
$example = Join-Path $here "agents.example.json"
if (-not (Test-Path $cfgPath) -and (Test-Path $example)) {
    Copy-Item $example $cfgPath -Force
    Write-Host "[0/4] 已按 agents.example.json 生成 agents.json（exe 留空，按进程名自动认窗口）"
}

# ---------------------------------------------------------------- 1) PATH
if (-not $SkipPath) {
    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    if ($null -eq $userPath) { $userPath = "" }
    $parts = $userPath.Split(';') | Where-Object { $_ -ne "" }
    if ($parts -contains $here) {
        Write-Host "[1/4] PATH 里已经有了，跳过"
    } else {
        $newPath = if ($userPath.Trim().Length -eq 0) { $here } else { $userPath.TrimEnd(';') + ";" + $here }
        [Environment]::SetEnvironmentVariable("Path", $newPath, "User")
        $env:Path = $env:Path + ";" + $here
        Write-Host "[1/4] 已把 $here 加入用户 PATH（重开终端生效）"
    }
    # 顺便给 skill 一个稳定的入口变量
    [Environment]::SetEnvironmentVariable("AGENTHUB_HOME", $here, "User")
    $env:AGENTHUB_HOME = $here
    Write-Host "      已设置 AGENTHUB_HOME=$here"
} else { Write-Host "[1/4] 跳过 PATH" }

# ---------------------------------------------------------------- 2) skill
# 每个客户端只在自己目录已经存在时才装，不新建一堆没人用的目录
if ($SkillTarget -ne "None") {
    $src = Join-Path $here "skills\agenthub-bus"
    if (-not (Test-Path (Join-Path $src "SKILL.md"))) { Write-Host "[2/4] 没找到 skills\agenthub-bus\SKILL.md，跳过" }
    else {
        $targets = @()
        $doubao = Join-Path $env:LOCALAPPDATA "Doubao\User Data\Default\.doubao\agent_mode\workspace\.user_skills"
        if (($SkillTarget -eq "All" -or $SkillTarget -eq "Doubao") -and (Test-Path (Split-Path $doubao -Parent))) {
            $targets += @{ path = (Join-Path $doubao "agenthub-bus"); wb = $false }
        }
        $wb = Join-Path $env:USERPROFILE ".workbuddy\skills"
        if (($SkillTarget -eq "All" -or $SkillTarget -eq "WorkBuddy") -and (Test-Path $wb)) {
            $targets += @{ path = (Join-Path $wb "agenthub-bus"); wb = $true }
        }
        if ($targets.Count -eq 0) { Write-Host "[2/4] 所选客户端没有可写的技能目录，跳过（可手动拷 skills\agenthub-bus）" }
        foreach ($t in $targets) {
            New-Item -ItemType Directory -Force -Path $t.path | Out-Null
            Copy-Item (Join-Path $src "SKILL.md") (Join-Path $t.path "SKILL.md") -Force
            if ($t.wb) {
                $meta = @{
                    display_name   = "AgentHub 总线"
                    description_zh = "在本机多个 AI 客户端之间交接任务、结论和文件路径"
                    description_en = "Hand off tasks and results between local AI clients"
                } | ConvertTo-Json
                [System.IO.File]::WriteAllText((Join-Path $t.path "_skillhub_meta.json"), $meta, (New-Object System.Text.UTF8Encoding($false)))
            }
            Write-Host ("[2/4] skill 已更新：" + $t.path)
        }
    }
} else { Write-Host "[2/4] 跳过 skill" }

# ---------------------------------------------------------------- 3) Trae MCP
if (-not $SkipTrae) {
    $mcpJson = Join-Path $env:APPDATA "Trae CN\User\mcp.json"
    if (-not (Test-Path (Split-Path $mcpJson -Parent))) { Write-Host "[3/4] 没装 Trae CN，跳过" }
    else {
        $cfg = $null
        if (Test-Path $mcpJson) {
            Copy-Item $mcpJson ($mcpJson + ".bak") -Force
            try { $cfg = Get-Content $mcpJson -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $cfg = $null }
        }
        if ($null -eq $cfg) { $cfg = [pscustomobject]@{} }
        if (-not ($cfg.PSObject.Properties.Name -contains "mcpServers")) { $cfg | Add-Member -NotePropertyName mcpServers -NotePropertyValue ([pscustomobject]@{}) -Force }
        $entry = [pscustomobject]@{
            command = $mcp
            args    = @()
            env     = [pscustomobject]@{ AGENTHUB_AGENT = "trae" }
        }
        $existing = @($cfg.mcpServers.PSObject.Properties.Name)
        if ($existing -contains "agenthub") { $cfg.mcpServers.agenthub = $entry }
        else { $cfg.mcpServers | Add-Member -NotePropertyName agenthub -NotePropertyValue $entry -Force }
        ($cfg | ConvertTo-Json -Depth 10) | Set-Content $mcpJson -Encoding UTF8
        Write-Host "[3/4] 已写入 Trae MCP 配置（重开 Trae 生效，原文件备份为 mcp.json.bak）"
    }
} else { Write-Host "[3/4] 跳过 Trae MCP" }

# ---------------------------------------------------------------- 4) 自检
Write-Host "[4/4] 自检："
& $mcp --cli agents
Write-Host ""
Write-Host "装好了。接下来："
Write-Host "  1. 双击 AgentHub.exe（第一次打开点「+」添加客户端，或者直接点标签上的「接上窗口」）"
Write-Host "  2. 右键标签 →「协同」→ 勾上「自动投递」，对方新消息就会自己弹进去"
Write-Host "  3. Trae 重开一次，让它加载 MCP"
Write-Host "  4. WorkBuddy 里要打开「允许完全访问」，否则它跑不了 --cli，回执链路会断"
