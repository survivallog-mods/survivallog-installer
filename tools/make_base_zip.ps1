param(
    [string]$GameDir = 'E:\SteamLibrary\steamapps\common\Survival Log'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = Split-Path $PSScriptRoot -Parent
$cacheDir = Join-Path $repoRoot 'cache'
$readmeSrc = Join-Path $repoRoot 'legacy-inno\tools\readme_base.md'
$outZip = Join-Path $cacheDir 'SurvivalLog.Base.zip'

$requiredPaths = @(
    (Join-Path $GameDir 'winhttp.dll'),
    (Join-Path $GameDir 'doorstop_config.ini'),
    (Join-Path $GameDir '.doorstop_version'),
    (Join-Path $GameDir 'dotnet'),
    (Join-Path $GameDir 'BepInEx\core'),
    (Join-Path $GameDir 'BepInEx\unity-libs'),
    (Join-Path $GameDir 'BepInEx\config\BepInEx.cfg'),
    $readmeSrc
)

foreach ($path in $requiredPaths) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "缺少基座必需源路径：$path"
    }
}

$stageDir = Join-Path ([System.IO.Path]::GetTempPath()) ('sl_base_stage_' + [Guid]::NewGuid().ToString('N'))
$tmpZip = $outZip + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'

try {
    New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $stageDir 'BepInEx\core') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $stageDir 'BepInEx\plugins') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $stageDir 'BepInEx\unity-libs') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $stageDir 'BepInEx\config') -Force | Out-Null

    Copy-Item -LiteralPath (Join-Path $GameDir 'winhttp.dll') -Destination $stageDir -Force
    Copy-Item -LiteralPath (Join-Path $GameDir 'doorstop_config.ini') -Destination $stageDir -Force
    Copy-Item -LiteralPath (Join-Path $GameDir '.doorstop_version') -Destination $stageDir -Force
    Copy-Item -LiteralPath (Join-Path $GameDir 'dotnet') -Destination $stageDir -Recurse -Force
    Copy-Item -Path (Join-Path $GameDir 'BepInEx\core\*') -Destination (Join-Path $stageDir 'BepInEx\core') -Recurse -Force
    Copy-Item -Path (Join-Path $GameDir 'BepInEx\unity-libs\*') -Destination (Join-Path $stageDir 'BepInEx\unity-libs') -Recurse -Force
    Copy-Item -LiteralPath $readmeSrc -Destination (Join-Path $stageDir 'README.md') -Force

    $cfgDst = Join-Path $stageDir 'BepInEx\config\BepInEx.cfg'
    $cfgText = [System.IO.File]::ReadAllText((Join-Path $GameDir 'BepInEx\config\BepInEx.cfg'), [System.Text.UTF8Encoding]::new($false))
    $sectionPattern = '(?sm)(\[Logging\.Disk\].*?)(?=\r?\n\[|\z)'
    $sectionMatch = [regex]::Match($cfgText, $sectionPattern)
    if (-not $sectionMatch.Success) {
        throw 'BepInEx.cfg 缺少 [Logging.Disk] 配置节。'
    }

    $sectionBody = $sectionMatch.Groups[1].Value
    $enabledRegex = [regex]::new('(?im)^(Enabled\s*=\s*)false\b')
    $updatedSection = $enabledRegex.Replace($sectionBody, '${1}true', 1)
    if ($updatedSection -notmatch '(?im)^Enabled\s*=\s*true\b') {
        throw '无法在 BepInEx.cfg [Logging.Disk] 中确认 Enabled = true。'
    }

    $cfgText = $cfgText.Substring(0, $sectionMatch.Index) + $updatedSection + $cfgText.Substring($sectionMatch.Index + $sectionMatch.Length)
    [System.IO.File]::WriteAllText($cfgDst, $cfgText, [System.Text.UTF8Encoding]::new($false))

    $unityLibsCount = (Get-ChildItem -LiteralPath (Join-Path $stageDir 'BepInEx\unity-libs') -Recurse -File -Force).Count
    if ($unityLibsCount -lt 70) {
        throw "BepInEx\unity-libs 文件数量不足：$unityLibsCount（要求 >= 70）。"
    }

    if (-not (Test-Path -LiteralPath $cacheDir)) {
        New-Item -ItemType Directory -Path $cacheDir -Force | Out-Null
    }

    $zipStream = [System.IO.File]::Open($tmpZip, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            $files = Get-ChildItem -LiteralPath $stageDir -Recurse -File -Force | Sort-Object FullName
            foreach ($file in $files) {
                $rel = $file.FullName.Substring($stageDir.Length + 1).Replace('\', '/')
                $entry = $archive.CreateEntry($rel, [System.IO.Compression.CompressionLevel]::Optimal)
                $inStream = [System.IO.File]::OpenRead($file.FullName)
                $outStream = $entry.Open()
                try {
                    $inStream.CopyTo($outStream)
                }
                finally {
                    $outStream.Dispose()
                    $inStream.Dispose()
                }
            }
        }
        finally {
            $archive.Dispose()
        }
    }
    finally {
        $zipStream.Dispose()
    }

    Move-Item -LiteralPath $tmpZip -Destination $outZip -Force
    $sizeMb = [math]::Round((Get-Item -LiteralPath $outZip).Length / 1MB, 2)
    Write-Host "=== Base 包完成: $outZip ($sizeMb MB, unity-libs=$unityLibsCount 个文件) ==="
}
finally {
    if (Test-Path -LiteralPath $tmpZip) { Remove-Item -LiteralPath $tmpZip -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue }
}
exit 0
