param(
    [string]$Version,
    [string]$Runtime = "win-x64",
    [string]$DistRoot = "dist",
    [switch]$NoZip
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if (-not ("System.IO.Compression.ZipArchiveMode" -as [type])) {
    Add-Type -AssemblyName System.IO.Compression
}
if (-not ("System.IO.Compression.ZipFile" -as [type])) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
}

function New-ReleaseZip([string]$SourceDirectory, [string]$Destination) {
    $stream = [System.IO.File]::Open($Destination, [System.IO.FileMode]::CreateNew)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive(
            $stream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            $prefixLength = $SourceDirectory.TrimEnd('\', '/').Length + 1
            foreach ($file in Get-ChildItem -LiteralPath $SourceDirectory -Recurse -File -Force) {
                $entryName = $file.FullName.Substring($prefixLength).Replace('\', '/')
                [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive, $file.FullName, $entryName,
                    [System.IO.Compression.CompressionLevel]::Optimal)
            }
        }
        finally {
            $archive.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$staging = $null
Push-Location $repoRoot
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw "dotnet was not found on PATH."
    }

    if ([string]::IsNullOrWhiteSpace($Version)) {
        [xml]$props = Get-Content (Join-Path $repoRoot "Directory.Build.props")
        $versionNode = $props.SelectSingleNode("//Version")
        if ($versionNode -isnot [System.Xml.XmlElement]) {
            throw "Could not determine the product version from Directory.Build.props. Pass -Version explicitly."
        }
        $Version = $versionNode.InnerText
    }
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Could not determine the product version from Directory.Build.props. Pass -Version explicitly."
    }

    $solution = Join-Path $repoRoot "UnityAssetExplorer.slnx"
    $appProject = Join-Path $repoRoot "src\UnityAssetExplorer.App\UnityAssetExplorer.App.csproj"
    $mapProject = Join-Path $repoRoot "src\UnityAssetExplorer.Map\UnityAssetExplorer.Map.csproj"
    $dist = Join-Path $repoRoot $DistRoot
    $name = "UnityAssetExplorer-$Version"
    $target = Join-Path $dist $name
    $zip = Join-Path $dist "$name-$Runtime.zip"
    $staging = Join-Path $dist ".publish-$Version-$([Guid]::NewGuid().ToString('N'))"

    New-Item -ItemType Directory -Force -Path $dist | Out-Null

    Write-Host "==> Version $Version ($Runtime)" -ForegroundColor Cyan
    Write-Host "==> Validate i18n sources" -ForegroundColor Cyan
    $checkI18n = Join-Path $repoRoot "tools\check-i18n.ps1"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $checkI18n
    if ($LASTEXITCODE -ne 0) { throw "i18n source validation failed." }

    Write-Host "==> Release build" -ForegroundColor Cyan
    & dotnet build $solution -c Release -warnaserror --nologo
    if ($LASTEXITCODE -ne 0) { throw "Release build failed." }

    Write-Host "==> Publish to staging" -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $staging | Out-Null
    $publishArgs = @(
        "publish", $appProject,
        "-c", "Release",
        "-r", $Runtime,
        "-o", $staging,
        "-p:SelfContained=false",
        "-p:PublishSingleFile=false",
        "-p:Version=$Version",
        "--nologo"
    )
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

    Write-Host "==> Publish Map to staging" -ForegroundColor Cyan
    $mapPublishArgs = @(
        "publish", $mapProject,
        "-c", "Release",
        "-r", $Runtime,
        "-o", $staging,
        "-p:SelfContained=false",
        "-p:PublishSingleFile=false",
        "-p:Version=$Version",
        "--nologo"
    )
    & dotnet @mapPublishArgs
    if ($LASTEXITCODE -ne 0) { throw "Map publish failed." }

    Write-Host "==> Generate language files" -ForegroundColor Cyan
    $i18nOutput = Join-Path $staging "storage\i18n"
    & (Join-Path $repoRoot "tools\build-i18n.ps1") -Configuration Release -OutputDirectory $i18nOutput

    # UAE is win-x64 only. The WebView2 package carries loader DLLs for other
    # architectures; remove those unrelated runtimes from the release.
    $runtimes = Join-Path $staging "runtimes"
    if (Test-Path $runtimes) {
        Get-ChildItem $runtimes -Directory |
            Where-Object { $_.Name -ne "win-x64" } |
            Remove-Item -Recurse -Force
        if (-not (Get-ChildItem $runtimes -Recurse -File -ErrorAction SilentlyContinue)) {
            Remove-Item -Recurse -Force $runtimes
        }
    }

    Copy-Item (Join-Path $repoRoot "README.md") $staging
    $keysSource = Join-Path $repoRoot "storage\cnkeys.json"
    if (-not (Test-Path $keysSource)) {
        throw "Published source does not contain storage\cnkeys.json."
    }
    $stagingStorage = Join-Path $staging "storage"
    New-Item -ItemType Directory -Force -Path $stagingStorage | Out-Null
    Copy-Item $keysSource (Join-Path $stagingStorage "cnkeys.json") -Force
    $licenses = Join-Path $staging "licenses"
    New-Item -ItemType Directory -Force -Path $licenses | Out-Null
    Copy-Item (Join-Path $repoRoot "LICENSE") (Join-Path $licenses "LICENSE")
    Copy-Item (Join-Path $repoRoot "licenses\THIRD-PARTY-NOTICES.md") (Join-Path $licenses "THIRD-PARTY-NOTICES.md")
    # Keep every non-program license/source artifact under licenses/ only.
    $staleNativeLicenses = Join-Path $staging "native\licenses"
    if (Test-Path $staleNativeLicenses) { Remove-Item -Recurse -Force $staleNativeLicenses }
    $staleNativeSource = Join-Path $staging "native\source"
    if (Test-Path $staleNativeSource) { Remove-Item -Recurse -Force $staleNativeSource }
    if (-not (Test-Path (Join-Path $licenses "THIRD-PARTY-NOTICES.md"))) {
        throw "Published output does not contain licenses/THIRD-PARTY-NOTICES.md."
    }

    $exe = Join-Path $staging "UnityAssetExplorer.exe"
    if (-not (Test-Path $exe)) { throw "Published output does not contain UnityAssetExplorer.exe." }
    $mapExe = Join-Path $staging "UnityAssetExplorer.Map.exe"
    if (-not (Test-Path $mapExe)) { throw "Published output does not contain UnityAssetExplorer.Map.exe." }
    foreach ($suffix in @("exe", "dll", "deps.json", "runtimeconfig.json")) {
        if (-not (Test-Path (Join-Path $staging "UnityAssetExplorer.AclWorker.$suffix"))) {
            throw "Published output does not contain UnityAssetExplorer.AclWorker.$suffix."
        }
    }
    if (-not (Test-Path (Join-Path $staging "native\win-x64"))) {
        throw "Published output does not contain native\win-x64."
    }
    if (-not (Test-Path (Join-Path $staging "storage\cnkeys.json"))) {
        throw "Published output does not contain storage\cnkeys.json."
    }
    $languagePath = Join-Path $staging "storage\i18n"
    if (-not (Test-Path $languagePath) -or
        -not (Get-ChildItem $languagePath -Filter "*.ulang" -File -ErrorAction SilentlyContinue)) {
        throw "Published output does not contain storage\i18n\*.ulang."
    }

    $backup = Join-Path $dist ".previous-$Version"
    if (Test-Path $backup) { Remove-Item -Recurse -Force $backup }
    if (Test-Path $target) { Rename-Item $target $backup }
    try {
        Move-Item $staging $target
        $staging = $null
        if (Test-Path $backup) { Remove-Item -Recurse -Force $backup -ErrorAction SilentlyContinue }
    }
    catch {
        if ((Test-Path $backup) -and -not (Test-Path $target)) {
            Rename-Item $backup $target
        }
        throw
    }

    if (-not $NoZip) {
        Write-Host "==> Zip" -ForegroundColor Cyan
        $tempZip = Join-Path $dist ".$name-$Runtime.zip.tmp.zip"
        if (Test-Path $tempZip) { Remove-Item -Force $tempZip }
        New-ReleaseZip $target $tempZip
        if (Test-Path $zip) { Remove-Item -Force $zip }
        Move-Item $tempZip $zip
    }

    $files = Get-ChildItem $target -Recurse -File
    $sizeMiB = [Math]::Round((($files | Measure-Object Length -Sum).Sum) / 1MB, 2)
    Write-Host ""
    Write-Host "Published $name" -ForegroundColor Green
    Write-Host "  folder: $target ($($files.Count) files, $sizeMiB MiB)"
    if (-not $NoZip) { Write-Host "  zip:    $zip" }
}
catch {
    if ($staging -and (Test-Path $staging)) {
        Remove-Item -Recurse -Force $staging -ErrorAction SilentlyContinue
    }
    throw
}
finally {
    Pop-Location
}
