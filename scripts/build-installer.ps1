[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"

$RootDir = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$TestProject = Join-Path $RootDir "desktop\WnacgMangaApp.Tests\WnacgMangaApp.Tests.csproj"
$AppProject = Join-Path $RootDir "desktop\WnacgMangaApp.csproj"
$PublishDir = Join-Path $RootDir "publish\win-x64"
$IssFile = Join-Path $RootDir ".github\installer\WnacgDownloader.iss"
$ReleaseDir = Join-Path $RootDir "release"

Write-Host "==> Running tests..."
dotnet run --project $TestProject
if ($LASTEXITCODE -ne 0) {
    throw "Unit tests failed with exit code $LASTEXITCODE"
}

if (Test-Path $PublishDir) {
    Remove-Item $PublishDir -Recurse -Force
}
New-Item -ItemType Directory -Path $PublishDir -Force | Out-Null

Write-Host "==> Publishing self-contained win-x64 build..."
dotnet publish $AppProject -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $PublishDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Get-ChildItem $PublishDir -Include *.xml, *.pdb -File | Remove-Item -Force -ErrorAction SilentlyContinue

if (-not (Test-Path $ReleaseDir)) {
    New-Item -ItemType Directory -Path $ReleaseDir -Force | Out-Null
}

if (Test-Path $IssFile) {
    $IsccPath = $null
    $IsccCmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($IsccCmd) {
        $IsccPath = $IsccCmd.Source
    } else {
        $Candidates = @(
            (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
            (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
            (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
        )
        foreach ($candidate in $Candidates) {
            if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path $candidate)) {
                $IsccPath = $candidate
                break
            }
        }
    }

    if (-not $IsccPath) {
        throw "ISCC.exe (Inno Setup 6) not found. Please install Inno Setup 6 first."
    }

    Write-Host "==> Compiling installer using $IsccPath..."
    & $IsccPath $IssFile
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC failed with exit code $LASTEXITCODE"
    }

    $InstallerExe = Get-ChildItem $ReleaseDir -Filter "Wnacg-Downloader-Setup-*.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $InstallerExe) {
        throw "Installer executable not found in $ReleaseDir"
    }

    Write-Host "==> Built installer: $($InstallerExe.FullName) ($([Math]::Round($InstallerExe.Length / 1MB, 2)) MB)"
} else {
    $ZipPath = Join-Path $ReleaseDir "Wnacg-Downloader-win-x64.zip"
    if (Test-Path $ZipPath) {
        Remove-Item $ZipPath -Force
    }
    Compress-Archive -Path (Join-Path $PublishDir "*") -DestinationPath $ZipPath -CompressionLevel Optimal
    $ZipInfo = Get-Item $ZipPath
    Write-Host "==> Packed portable zip: $($ZipInfo.FullName) ($([Math]::Round($ZipInfo.Length / 1MB, 2)) MB)"
}
