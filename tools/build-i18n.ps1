param(
    [string]$Configuration = "Debug",
    [string]$OutputDirectory,
    [string]$Editor,
    [switch]$NoBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo "tools\UnityAssetExplorer.LangEditor\UnityAssetExplorer.LangEditor.csproj"
if ([string]::IsNullOrWhiteSpace($Editor)) {
    $Editor = Join-Path $repo "tools\UnityAssetExplorer.LangEditor\bin\$Configuration\net10.0-windows\UnityAssetExplorer.LangEditor.exe"
}
else {
    $Editor = [System.IO.Path]::GetFullPath($Editor)
}

if (-not $NoBuild) {
    & dotnet build $project -c $Configuration -warnaserror --nologo
    if ($LASTEXITCODE -ne 0) { throw "LangEditor build failed." }
}
if (-not (Test-Path -LiteralPath $Editor)) {
    throw "LangEditor was not found: $Editor"
}

$source = Join-Path $repo "storage\i18n"
$sources = @(Get-ChildItem -LiteralPath $source -Filter "*.tsv" -File)
if ($sources.Count -eq 0) {
    throw "No TSV language sources were found in $source."
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $targets = @()
    foreach ($name in @("UnityAssetExplorer.App", "UnityAssetExplorer.Map")) {
        $bin = Join-Path $repo "src\$name\bin\$Configuration\net10.0-windows"
        if (Test-Path -LiteralPath $bin) {
            $targets += Join-Path $bin "storage\i18n"
        }
    }
    if ($targets.Count -eq 0) {
        throw "No $Configuration App/Map output was found. Build the solution first or pass -OutputDirectory."
    }
}
else {
    if ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
        $target = [System.IO.Path]::GetFullPath($OutputDirectory)
    }
    else {
        $target = [System.IO.Path]::GetFullPath((Join-Path $repo $OutputDirectory))
    }
    $targets = @($target)
}

foreach ($target in $targets) {
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    foreach ($file in $sources) {
        $output = Join-Path $target ($file.BaseName + ".ulang")
        & $Editor compile $file.FullName $output
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to compile $($file.Name)."
        }
    }
    Write-Host "i18n: $($sources.Count) language file(s) -> $target" -ForegroundColor Green
}
