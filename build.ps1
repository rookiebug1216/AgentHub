# 编译 AgentHub.exe 与 AgentHubMcp.exe
# 用法：powershell -ExecutionPolicy Bypass -File build.ps1
# 隔离验证：-OutputDir <目录>，不会结束正在运行的 AgentHub，也不覆盖仓库根目录的正式 exe。
# 只依赖系统自带的 .NET Framework 编译器，不需要 Visual Studio / dotnet SDK
param([string]$OutputDir = "")
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
Push-Location $here
try {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not (Test-Path $csc)) { throw "找不到 csc.exe（需要 .NET Framework 4.x）：$csc" }

    $isolatedBuild = -not [string]::IsNullOrWhiteSpace($OutputDir)
    if (-not $isolatedBuild) {
        # 正式构建需要覆盖正在运行的 exe；必须由用户明确执行正式构建。
        foreach ($n in @("AgentHub", "AgentHubMcp")) { Stop-Process -Name $n -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Seconds 1
        $OutputDir = $here
    } else {
        $OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
        New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
        Write-Host "隔离构建输出：$OutputDir（不会结束正在运行的实例）"
    }

    $gac = Join-Path $env:WINDIR "Microsoft.NET\assembly\GAC_MSIL"
    $refs = @(
        "System.dll", "System.Windows.Forms.dll", "System.Drawing.dll",
        "System.Web.Extensions.dll", "System.Core.dll",
        (Join-Path $gac "UIAutomationClient\v4.0_4.0.0.0__31bf3856ad364e35\UIAutomationClient.dll"),
        (Join-Path $gac "UIAutomationTypes\v4.0_4.0.0.0__31bf3856ad364e35\UIAutomationTypes.dll"),
        (Join-Path $gac "WindowsBase\v4.0_4.0.0.0__31bf3856ad364e35\WindowsBase.dll"),
        (Join-Path $here "lib\YamlDotNet.dll"),
        (Join-Path $here "lib\Cronos.dll")
    )
    $refArgs = @()
    foreach ($r in $refs) {
        # System.dll 等框架引用由 csc 解析；只有路径形式的第三方/GAC 依赖需要预先检查。
        if ($r -match '[\\/]' -and -not (Test-Path -LiteralPath $r)) { throw "缺少编译依赖：$r" }
        $refArgs += "/r:$r"
    }

    Write-Host "编译 AgentHub.exe …"
    $hostOut = Join-Path $OutputDir "AgentHub.exe"
    & $csc /nologo /codepage:65001 /target:winexe /optimize+ "/out:$hostOut" /win32manifest:app.manifest @refArgs AgentHub.cs ProjectCore.cs ProjectCenter.cs WorkflowCore.cs WorkflowEngine.cs WorkflowCenter.cs
    if ($LASTEXITCODE -ne 0) { throw "AgentHub.cs 编译失败（$LASTEXITCODE）" }

    Write-Host "编译 AgentHubMcp.exe …"
    # 把 skill 文本编进 exe：发布包即使漏掉 skills 目录，install.ps1 也能用 --skill 取出来安装
    $skill = Join-Path $here "skills\agenthub-bus\SKILL.md"
    if (-not (Test-Path $skill)) { throw "缺少 skills\agenthub-bus\SKILL.md，无法内嵌 skill" }
    $mcpOut = Join-Path $OutputDir "AgentHubMcp.exe"
    & $csc /nologo /codepage:65001 /target:exe "/out:$mcpOut" /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /r:System.Core.dll "/resource:$skill,AgentHubMcp.SKILL.md" AgentHubMcp.cs ProjectCore.cs
    if ($LASTEXITCODE -ne 0) { throw "AgentHubMcp.cs 编译失败（$LASTEXITCODE）" }

    # 第三方运行时依赖必须与 AgentHub.exe 同目录，否则干净电脑上启动会找不到类型。
    foreach ($dll in @('YamlDotNet.dll', 'Cronos.dll')) {
        $source = Join-Path $here "lib\$dll"
        if (-not (Test-Path -LiteralPath $source)) { throw "缺少运行依赖：$source" }
        Copy-Item -LiteralPath $source -Destination (Join-Path $OutputDir $dll) -Force
    }
    foreach ($license in @('YamlDotNet-LICENSE.txt', 'Cronos-LICENSE.txt')) {
        $source = Join-Path $here "lib\$license"
        if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $OutputDir $license) -Force }
    }

    Get-ChildItem (Join-Path $OutputDir "AgentHub.exe"), (Join-Path $OutputDir "AgentHubMcp.exe"), (Join-Path $OutputDir "YamlDotNet.dll"), (Join-Path $OutputDir "Cronos.dll") | ForEach-Object { Write-Host ("  {0}  {1} 字节" -f $_.Name, $_.Length) }
    Write-Host "完成。"
}
finally { Pop-Location }
