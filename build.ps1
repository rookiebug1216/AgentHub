# 编译 AgentHub.exe 与 AgentHubMcp.exe
# 用法：powershell -ExecutionPolicy Bypass -File build.ps1
# 只依赖系统自带的 .NET Framework 编译器，不需要 Visual Studio / dotnet SDK
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
Push-Location $here
try {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    if (-not (Test-Path $csc)) { throw "找不到 csc.exe（需要 .NET Framework 4.x）：$csc" }

    # 编译前先关掉正在跑的实例，否则 exe 被占用会 CS0016
    foreach ($n in @("AgentHub", "AgentHubMcp")) { Stop-Process -Name $n -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 1

    $gac = Join-Path $env:WINDIR "Microsoft.NET\assembly\GAC_MSIL"
    $refs = @(
        "System.dll", "System.Windows.Forms.dll", "System.Drawing.dll",
        "System.Web.Extensions.dll", "System.Core.dll",
        (Join-Path $gac "UIAutomationClient\v4.0_4.0.0.0__31bf3856ad364e35\UIAutomationClient.dll"),
        (Join-Path $gac "UIAutomationTypes\v4.0_4.0.0.0__31bf3856ad364e35\UIAutomationTypes.dll"),
        (Join-Path $gac "WindowsBase\v4.0_4.0.0.0__31bf3856ad364e35\WindowsBase.dll")
    )
    $refArgs = @()
    foreach ($r in $refs) { $refArgs += "/r:$r" }

    Write-Host "编译 AgentHub.exe …"
    & $csc /nologo /target:winexe /optimize+ /out:AgentHub.exe /win32manifest:app.manifest @refArgs AgentHub.cs
    if ($LASTEXITCODE -ne 0) { throw "AgentHub.cs 编译失败（$LASTEXITCODE）" }

    Write-Host "编译 AgentHubMcp.exe …"
    # 把 skill 文本编进 exe：发布包即使漏掉 skills 目录，install.ps1 也能用 --skill 取出来安装
    $skill = Join-Path $here "skills\agenthub-bus\SKILL.md"
    if (-not (Test-Path $skill)) { throw "缺少 skills\agenthub-bus\SKILL.md，无法内嵌 skill" }
    & $csc /nologo /target:exe /out:AgentHubMcp.exe /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll "/resource:$skill,AgentHubMcp.SKILL.md" AgentHubMcp.cs
    if ($LASTEXITCODE -ne 0) { throw "AgentHubMcp.cs 编译失败（$LASTEXITCODE）" }

    Get-ChildItem AgentHub.exe, AgentHubMcp.exe | ForEach-Object { Write-Host ("  {0}  {1} 字节" -f $_.Name, $_.Length) }
    Write-Host "完成。"
}
finally { Pop-Location }
