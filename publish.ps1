<#
.SYNOPSIS
    Script tự động biên dịch, khởi tạo Git, commit và đẩy mã nguồn lên GitHub:
    https://github.com/0xAndyNew/FTPSys-Pro.git
#>

[CmdletBinding()]
param(
    [string]$RemoteUrl = "https://github.com/0xAndyNew/FTPSys-Pro.git",
    [string]$Version = "",
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $ScriptDir

function Assert-LastExitCode([string]$StepName) {
    if ($LASTEXITCODE -ne 0) {
        throw "$StepName failed with exit code $LASTEXITCODE."
    }
}

function Resolve-DotNet {
    $cmd = Get-Command "dotnet" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $candidates = @(
        "$env:ProgramFiles\dotnet\dotnet.exe",
        "$env:USERPROFILE\.dotnet\dotnet.exe",
        "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
    )
    foreach ($p in $candidates) {
        if (Test-Path $p) { return $p }
    }
    throw "Khong tim thay .NET 8 SDK (dotnet.exe). Vui long cai dat .NET 8 SDK."
}

$dotnet = Resolve-DotNet

# Resolve version from Directory.Build.props when not explicitly provided
$propsPath = Join-Path $ScriptDir "Directory.Build.props"
$appVersion = "1.4.12"
if (Test-Path $propsPath) {
    [xml]$propsXml = Get-Content $propsPath -Raw
    $verNode = $propsXml.Project.PropertyGroup.Version | Select-Object -First 1
    if ($verNode) { $appVersion = $verNode.Trim() }
}
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = "v$appVersion"
}

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "  FTPSys Pro: Build, Package & Push to GitHub ($Version)  " -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan

# 1. Clean, Restore, Build, Test & Self-Contained Publish
Write-Host "`n[1/4] Bien dich solution (.NET 8), chay test va publish self-contained..." -ForegroundColor Yellow
& $dotnet clean FtpSysPro.sln -c Release
Assert-LastExitCode "dotnet clean"

& $dotnet restore FtpSysPro.sln
Assert-LastExitCode "dotnet restore"

& $dotnet build FtpSysPro.sln -c Release --no-restore
Assert-LastExitCode "dotnet build"

& $dotnet test tests\FtpSysPro.Core.Tests\FtpSysPro.Core.Tests.csproj -c Release --no-build --verbosity normal
Assert-LastExitCode "dotnet test"

$distDir = Join-Path $ScriptDir "dist"
$publishDir = Join-Path $distDir "publish\win-x64"
if (Test-Path $publishDir) {
    Remove-Item -Path $publishDir -Recurse -Force
}
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null

& $dotnet publish src\FtpSysPro.Service\FtpSysPro.Service.csproj -c Release -r win-x64 --self-contained true -o $publishDir
Assert-LastExitCode "dotnet publish Service"

& $dotnet publish src\FtpSysPro.Manager\FtpSysPro.Manager.csproj -c Release -r win-x64 --self-contained true -o $publishDir
Assert-LastExitCode "dotnet publish Manager"
Write-Host "Build, Test & Publish Self-Contained thanh cong!" -ForegroundColor Green

# 2. Build Inno Setup Installer
if (-not $SkipInstaller) {
    Write-Host "`n[2/4] Kiem tra dong goi bo cai dat Inno Setup..." -ForegroundColor Yellow
    $iscc = $null
    $cmd = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($cmd) {
        $iscc = $cmd.Source
    }
    if (-not $iscc) {
        $paths = @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
            "${env:LOCALAPPDATA}\Programs\Inno Setup 6\ISCC.exe",
            "$env:USERPROFILE\AppData\Local\Programs\Inno Setup 6\ISCC.exe"
        )
        foreach ($p in $paths) {
            if (Test-Path $p) { $iscc = $p; break }
        }
    }

    if (-not $iscc) {
        throw "Chua tim thay Inno Setup 6 (ISCC.exe) tren may. Hay cai dat Inno Setup 6 hoac truyen -SkipInstaller."
    }

    Write-Host "Tim thay Inno Setup: $iscc" -ForegroundColor Gray
    if (Test-Path $distDir) {
        Get-ChildItem -Path $distDir -Filter "*.exe" -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    }

    & $iscc "/DMyAppVersion=$appVersion" "/DPublishDir=$publishDir" "installer\FtpSysPro.iss"
    Assert-LastExitCode "Inno Setup (ISCC.exe)"

    Write-Host "Da tao bo cai dat thanh cong trong dist\:" -ForegroundColor Green
    Get-ChildItem -Path $distDir -Filter "*.exe" | ForEach-Object {
        Write-Host " -> $($_.FullName) ($([math]::Round($_.Length / 1MB, 2)) MB)" -ForegroundColor Cyan
    }
} else {
    Write-Host "`n[2/4] Bo qua dong goi Inno Setup (-SkipInstaller)." -ForegroundColor DarkGray
}

# 3. Verify Git & Commit source changes (dist/ is excluded by .gitignore; CI publishes releases)
Write-Host "`n[3/4] Kiem tra Git va commit..." -ForegroundColor Yellow
if (-not (Test-Path ".git")) {
    git init -b main
    Assert-LastExitCode "git init"
}

$existingRemote = git remote get-url origin 2>$null
if (-not $existingRemote) {
    git remote add origin $RemoteUrl
    Assert-LastExitCode "git remote add"
}

$status = git status --porcelain
if ($status) {
    git add -- .
    Assert-LastExitCode "git add"

    git commit -m "release: $Version"
    Assert-LastExitCode "git commit"
    Write-Host "Da commit thay doi thanh cong!" -ForegroundColor Green
} else {
    Write-Host "Khong co thay doi moi can commit." -ForegroundColor Gray
}

# Tag version
$existingTag = git tag -l $Version
if (-not $existingTag) {
    git tag -a $Version -m "Release FTPSys Pro $Version"
    Assert-LastExitCode "git tag"
    Write-Host "Da tao Git tag $Version" -ForegroundColor Green
}

# 4. Push to GitHub
Write-Host "`n[4/4] Day ma nguon va tag len GitHub..." -ForegroundColor Yellow
git push -u origin HEAD
Assert-LastExitCode "git push"

git push origin $Version
Assert-LastExitCode "git push tag"

Write-Host "`nHoan tat! Ma nguon va tag $Version da duoc day len remote." -ForegroundColor Green
Write-Host "GitHub Actions se tu dong build va tao Release dinh kem bo cai dat tai:" -ForegroundColor Cyan
Write-Host "  https://github.com/0xAndyNew/FTPSys-Pro/releases" -ForegroundColor Cyan
