<#
.SYNOPSIS
    Script biên dịch và đóng gói bộ cài đặt FtpSysPro.
.DESCRIPTION
    1. Chạy dotnet restore và build Release (.NET 8)
    2. Chạy bộ unit tests
    3. Publish self-contained win-x64 cho Service và Manager (không yêu cầu cài sẵn .NET)
    4. Đóng gói bộ cài đặt bằng Inno Setup (nếu có ISCC.exe)
#>

[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $ScriptDir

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

Write-Host "==========================================" -ForegroundColor Cyan
Write-Host "  FtpSysPro - Build & Packaging Script    " -ForegroundColor Cyan
Write-Host "==========================================" -ForegroundColor Cyan

# Read version from Directory.Build.props (single source of truth)
$propsPath = Join-Path $ScriptDir "Directory.Build.props"
$appVersion = "1.4.12"
if (Test-Path $propsPath) {
    [xml]$propsXml = Get-Content $propsPath -Raw
    $verNode = $propsXml.Project.PropertyGroup.Version | Select-Object -First 1
    if ($verNode) { $appVersion = $verNode.Trim() }
}

# 1. Clean, Restore & Build
Write-Host "`n[1/4] Cleaning, restoring packages and building solution v$appVersion (Release, .NET 8)..." -ForegroundColor Yellow
& $dotnet clean FtpSysPro.sln -c Release
if ($LASTEXITCODE -ne 0) {
    Write-Error "Clean failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

& $dotnet restore FtpSysPro.sln
if ($LASTEXITCODE -ne 0) {
    Write-Error "Restore failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

& $dotnet build FtpSysPro.sln -c Release --no-restore
if ($LASTEXITCODE -ne 0) {
    Write-Error "Build failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}
Write-Host "Build succeeded!" -ForegroundColor Green

# 2. Run Tests
if (-not $SkipTests) {
    Write-Host "`n[2/4] Running unit tests..." -ForegroundColor Yellow
    & $dotnet test tests\FtpSysPro.Core.Tests\FtpSysPro.Core.Tests.csproj -c Release --no-build --verbosity normal

    if ($LASTEXITCODE -ne 0) {
        Write-Error "Tests failed!"
        exit $LASTEXITCODE
    }
    Write-Host "All tests passed!" -ForegroundColor Green
} else {
    Write-Host "`n[2/4] Skipping tests." -ForegroundColor DarkGray
}

# 3. Publish Self-Contained (.NET 8 win-x64)
Write-Host "`n[3/4] Publishing self-contained .NET 8 (win-x64) binaries..." -ForegroundColor Yellow
$distDir = Join-Path $ScriptDir "dist"
$publishDir = Join-Path $distDir "publish\win-x64"
if (Test-Path $publishDir) {
    Remove-Item -Path $publishDir -Recurse -Force
}
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null

& $dotnet publish src\FtpSysPro.Service\FtpSysPro.Service.csproj -c Release -r win-x64 --self-contained true -o $publishDir
if ($LASTEXITCODE -ne 0) {
    Write-Error "Publish Service failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

& $dotnet publish src\FtpSysPro.Manager\FtpSysPro.Manager.csproj -c Release -r win-x64 --self-contained true -o $publishDir
if ($LASTEXITCODE -ne 0) {
    Write-Error "Publish Manager failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}
Write-Host "Self-contained publish succeeded: $publishDir" -ForegroundColor Green

# 4. Package with Inno Setup
if (-not $SkipInstaller) {
    Write-Host "`n[4/4] Packaging installer..." -ForegroundColor Yellow

    # Search for ISCC.exe
    $isccPaths = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
        "${env:LOCALAPPDATA}\Programs\Inno Setup 6\ISCC.exe",
        "$env:USERPROFILE\AppData\Local\Programs\Inno Setup 6\ISCC.exe"
    )

    $iscc = $null
    foreach ($p in $isccPaths) {
        if (Test-Path $p) {
            $iscc = $p
            break
        }
    }

    if ($null -eq $iscc) {
        $cmd = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
        if ($cmd) {
            $iscc = $cmd.Source
        }
    }

    if ($null -ne $iscc) {
        Write-Host "Found Inno Setup compiler: $iscc" -ForegroundColor Gray
        $issFile = Join-Path $ScriptDir "installer\FtpSysPro.iss"

        # Clean older installers to keep only the active release in dist/
        if (Test-Path $distDir) {
            Get-ChildItem -Path $distDir -Filter "*.exe" -ErrorAction SilentlyContinue |
                Remove-Item -Force -ErrorAction SilentlyContinue
        }

        & $iscc "/DMyAppVersion=$appVersion" "/DPublishDir=$publishDir" $issFile

        if ($LASTEXITCODE -ne 0) {
            Write-Error "Inno Setup compiler failed with exit code $LASTEXITCODE"
            exit $LASTEXITCODE
        }

        Write-Host "Installer package created successfully in .\dist\" -ForegroundColor Green
        Get-ChildItem -Path $distDir -Filter "*.exe" | ForEach-Object {
            Write-Host " -> $($_.FullName) ($([math]::Round($_.Length / 1MB, 2)) MB)" -ForegroundColor Cyan
        }
    } else {
        Write-Warning "Inno Setup 6 (ISCC.exe) was not found on this machine."
        Write-Host "To create the setup executable, please install Inno Setup 6:" -ForegroundColor Yellow
        Write-Host "  winget install JRSoftware.InnoSetup" -ForegroundColor White
        Write-Host "Then re-run this script." -ForegroundColor Yellow
        Write-Host "Self-contained binaries are ready at: $publishDir" -ForegroundColor Gray
    }
}

Write-Host "`nDone!" -ForegroundColor Green
