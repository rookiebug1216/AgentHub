# 编译 AgentHub.exe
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
        Stop-Process -Name "AgentHub" -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 1
        $OutputDir = $here
    } else {
        $OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
        New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
        Write-Host "隔离构建输出：$OutputDir（不会结束正在运行的实例）"
    }

    $refs = @(
        "System.dll", "System.Windows.Forms.dll", "System.Drawing.dll",
        "System.Web.Extensions.dll", "System.Core.dll"
    )
    $refArgs = @()
    foreach ($r in $refs) { $refArgs += "/r:$r" }

    Write-Host "编译 AgentHub.exe …"
    $hostOut = Join-Path $OutputDir "AgentHub.exe"
    & $csc /nologo /codepage:65001 /target:winexe /optimize+ "/out:$hostOut" /win32manifest:app.manifest @refArgs AgentHub.cs
    if ($LASTEXITCODE -ne 0) { throw "AgentHub.cs 编译失败（$LASTEXITCODE）" }

    $built = Get-Item (Join-Path $OutputDir "AgentHub.exe")
    Write-Host ("  {0}  {1} 字节" -f $built.Name, $built.Length)
    Write-Host "完成。"
}
finally { Pop-Location }
