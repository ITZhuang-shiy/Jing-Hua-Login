param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [string]$Repo = "",
    [switch]$SkipFullZip
)

$ErrorActionPreference = "Stop"

if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') {
    throw "版本号格式应为 主版本.次版本.修订号，例如 1.0.1"
}
$asmVersion = if ($Version.Split('.').Count -eq 3) { "$Version.0" } else { $Version }

$srcDir = $PSScriptRoot
$outDir = "C:\Users\ZSY\Documents\Codex\2026-12-04\new-chat\outputs\MCC-Multi-SOCKS5"
$outputsRoot = Split-Path -Parent $outDir
$updaterCs = Join-Path $srcDir "AppUpdater.cs"

# 1. 更新 AppUpdater.cs 中的版本号（及可选的默认 GitHub 仓库）
$code = [System.IO.File]::ReadAllText($updaterCs, [System.Text.Encoding]::UTF8)
$code = [regex]::Replace($code, '\[assembly: AssemblyVersion\("[^"]+"\)\]', "[assembly: AssemblyVersion(`"$asmVersion`")]")
$code = [regex]::Replace($code, '\[assembly: AssemblyFileVersion\("[^"]+"\)\]', "[assembly: AssemblyFileVersion(`"$asmVersion`")]")
$code = [regex]::Replace($code, 'internal const string CurrentVersion = "[^"]+";', "internal const string CurrentVersion = `"$Version`";")
if (-not [string]::IsNullOrWhiteSpace($Repo)) {
    $cleanRepo = $Repo.Trim()
    $code = [regex]::Replace($code, 'internal const string DefaultGitHubRepo = "[^"]*";', "internal const string DefaultGitHubRepo = `"$cleanRepo`";")
    $repoFile = Join-Path $outDir "update-repo.txt"
    [System.IO.File]::WriteAllText($repoFile, "# GitHub Releases 更新仓库`r`n$cleanRepo`r`n", (New-Object System.Text.UTF8Encoding($false)))
}
[System.IO.File]::WriteAllText($updaterCs, $code, (New-Object System.Text.UTF8Encoding($false)))

# 2. 先编译到临时目录，避免本机正在运行主程序时无法覆盖导致打包失败
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$tempUpdate = Join-Path $env:TEMP ("MccUpdatePack-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempUpdate -Force | Out-Null
$stagedExe = Join-Path $tempUpdate "MCC-Multi-ProxyDiagnostics.exe"
$outExe = Join-Path $outDir "MCC-Multi-ProxyDiagnostics.exe"
$sources = @(
    "$srcDir\AccountManager.cs",
    "$srcDir\AccountWindow.cs",
    "$srcDir\AppUpdater.cs",
    "$srcDir\ChildProcessJob.cs",
    "$srcDir\CredentialStore.cs",
    "$srcDir\ProtectedSettingsFile.cs",
    "$srcDir\SessionListControl.cs",
    "$srcDir\WorkspaceTheme.cs"
)

try {
    & $csc /nologo /target:winexe /optimize+ /utf8output /out:$stagedExe `
        /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
        /r:System.Security.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
        $sources
    if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码：$LASTEXITCODE" }

    $copiedLocal = $false
    try {
        Copy-Item $stagedExe $outExe -Force
        $copiedLocal = $true
    } catch {
        Write-Host "提示：当前目录的 MCC-Multi-ProxyDiagnostics.exe 正在运行，跳过本地覆盖（可直接在软件里点「检查更新」升级）。"
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem

    # 3. 生成轻量增量更新包（仅含启动器与脚本，几十 KB，供老用户秒级自动更新）
    $updateZip = Join-Path $outputsRoot "MCC-Multi-Update-v$Version.zip"
    if (Test-Path $updateZip) { Remove-Item $updateZip -Force }
    foreach ($name in @("DragonCoreTransfer.cs", "ArchaeologyWalk.cs", "MailItems.cs", "CompressOre.cs", "使用说明.txt")) {
        $p = Join-Path $outDir $name
        if (Test-Path $p) { Copy-Item $p $tempUpdate -Force }
    }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($tempUpdate, $updateZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    Write-Host "增量更新包已生成: $updateZip ($([math]::Round((Get-Item $updateZip).Length / 1KB, 1)) KB)"

    # 4. 生成完整绿色便携包（给新电脑首次下载使用）
    if (-not $SkipFullZip) {
        $fullZip = Join-Path $outputsRoot "MCC-Multi-SOCKS5-Windows-x64.zip"
        if (Test-Path $fullZip) { Remove-Item $fullZip -Force }
        $tempFull = Join-Path $env:TEMP ("MccFullPack-" + [Guid]::NewGuid().ToString("N"))
        $tempFullInner = Join-Path $tempFull "MCC-Multi-SOCKS5"
        New-Item -ItemType Directory -Path $tempFullInner -Force | Out-Null
        try {
            Get-ChildItem -Path $outDir -File | Copy-Item -Destination $tempFullInner -Force
            Copy-Item $stagedExe (Join-Path $tempFullInner "MCC-Multi-ProxyDiagnostics.exe") -Force
            [System.IO.Compression.ZipFile]::CreateFromDirectory($tempFullInner, $fullZip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
            Write-Host "完整便携包已生成: $fullZip ($([math]::Round((Get-Item $fullZip).Length / 1MB, 2)) MB)"
        } finally {
            Remove-Item $tempFull -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
} finally {
    Remove-Item $tempUpdate -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "发布到 GitHub Releases 步骤："
Write-Host "  1. 在 GitHub 仓库创建 Release，Tag 填 v$Version"
Write-Host "  2. 填写更新日志（会直接显示在客户端更新弹窗中）"
Write-Host "  3. 上传 MCC-Multi-Update-v$Version.zip（老用户自动更新优先下载，速度快）"
Write-Host "     如需供新用户首次下载，也可同时上传 MCC-Multi-SOCKS5-Windows-x64.zip"
