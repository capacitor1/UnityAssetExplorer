$ErrorActionPreference = "Stop"

$repo = Split-Path -Parent $PSScriptRoot
$sourceFiles = Get-ChildItem (Join-Path $repo "src\UnityAssetExplorer.App"), (Join-Path $repo "src\UnityAssetExplorer.Map") `
    -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '\\obj\\' }
$codeKeys = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($file in $sourceFiles) {
    $text = Get-Content $file.FullName -Raw
    foreach ($match in [regex]::Matches($text, '(?:AppI18n|MapI18n)\.T\("([^"]+)"')) {
        [void]$codeKeys.Add($match.Groups[1].Value)
    }
}

$languageDirectory = Join-Path $repo "storage\i18n"
$languageFiles = @()
if (Test-Path -LiteralPath $languageDirectory) {
    $languageFiles = @(Get-ChildItem -LiteralPath $languageDirectory -Filter "*.tsv" -File)
}
if ($languageFiles.Count -eq 0) {
    Write-Host "missing language sources: storage\i18n\*.tsv" -ForegroundColor Red
    exit 1
}

$failed = $false
$seenIds = @{}
$defaultFound = $false
foreach ($file in $languageFiles) {
    $fileKeys = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $id = $null
    $name = $null
    $version = $null
    $lineNumber = 0

    foreach ($line in [System.IO.File]::ReadLines($file.FullName)) {
        $lineNumber++
        if ($line.Length -eq 0) { continue }
        if ($line[0] -eq '#') {
            if ($line -match '^#\s*id\s*:\s*(.+)$') { $id = $Matches[1].Trim() }
            elseif ($line -match '^#\s*name\s*:\s*(.+)$') { $name = $Matches[1].Trim() }
            elseif ($line -match '^#\s*version\s*:\s*(.+)$') { $version = $Matches[1].Trim() }
            continue
        }

        $tab = $line.IndexOf("`t")
        if ($tab -le 0) {
            Write-Host "$($file.Name):$($lineNumber): expected key<TAB>value" -ForegroundColor Red
            $failed = $true
            continue
        }
        if ($line.IndexOf("`t", $tab + 1) -ge 0) {
            Write-Host "$($file.Name):$($lineNumber): raw tab in the value; escape it as \t" -ForegroundColor Red
            $failed = $true
        }

        $key = $line.Substring(0, $tab)
        if ($key -notmatch '^[\x20-\x7E]+$') {
            Write-Host "$($file.Name):$($lineNumber): key is not ASCII: $key" -ForegroundColor Red
            $failed = $true
        }
        if (-not $fileKeys.Add($key)) {
            Write-Host "$($file.Name):$($lineNumber): duplicate key: $key" -ForegroundColor Red
            $failed = $true
        }
    }

    $parsedId = [Guid]::Empty
    if ([string]::IsNullOrWhiteSpace($id) -or -not [Guid]::TryParse($id, [ref]$parsedId)) {
        Write-Host "$($file.Name): missing or invalid '# id:' metadata" -ForegroundColor Red
        $failed = $true
    }
    else {
        $normalized = $parsedId.ToString("D")
        if ($seenIds.ContainsKey($normalized)) {
            Write-Host "$($file.Name): duplicate language id $normalized (also in $($seenIds[$normalized]))" -ForegroundColor Red
            $failed = $true
        }
        else {
            $seenIds[$normalized] = $file.Name
        }
        if ($parsedId -eq [Guid]::Empty) { $defaultFound = $true }
    }

    if ([string]::IsNullOrWhiteSpace($name)) {
        Write-Host "$($file.Name): missing '# name:' metadata" -ForegroundColor Red
        $failed = $true
    }

    $parsedVersion = [Version]::new(0, 0, 0, 0)
    if ([string]::IsNullOrWhiteSpace($version) -or -not [Version]::TryParse($version, [ref]$parsedVersion)) {
        Write-Host "$($file.Name): missing or invalid '# version:' metadata" -ForegroundColor Red
        $failed = $true
    }

    $missing = @($codeKeys | Where-Object { -not $fileKeys.Contains($_) } | Sort-Object)
    $extra = @($fileKeys | Where-Object { -not $codeKeys.Contains($_) } | Sort-Object)
    if ($missing.Count -gt 0 -or $extra.Count -gt 0) {
        $failed = $true
        Write-Host "$($file.Name):" -ForegroundColor Yellow
        foreach ($key in $missing) { Write-Host "  missing $key" -ForegroundColor Red }
        foreach ($key in $extra) { Write-Host "  extra   $key" -ForegroundColor Yellow }
    }
}

if (-not $defaultFound) {
    Write-Host "missing the default English language file (id 00000000-0000-0000-0000-000000000000)" -ForegroundColor Red
    $failed = $true
}

if ($failed) { exit 1 }
Write-Host "i18n sources OK: $($codeKeys.Count) code keys in $($languageFiles.Count) .tsv file(s)." -ForegroundColor Green
