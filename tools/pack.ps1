param(
    [switch]$RebuildBase,
    [switch]$SkipTest,
    [string]$ModsRoot = 'E:\Game\Mod\survivallog-mods',
    [string]$WorkshopModsRoot = 'E:\Game\Mod\survivallog-workshop-mods\mods',
    [string]$OutDir = '',
    [string]$DotnetExe = 'E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $repoRoot 'dist'
}

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$utf8Bom = [System.Text.UTF8Encoding]::new($true)
$catalogPath = Join-Path $repoRoot 'catalog\catalog.json'
$cacheBaseZip = Join-Path $repoRoot 'cache\SurvivalLog.Base.zip'
$fallbackBaseZip = Join-Path $ModsRoot 'suite\release\SurvivalLog.Base.zip'
$tplPath = Join-Path $PSScriptRoot 'install_notes.tpl.txt'
$csprojPath = Join-Path $repoRoot 'src\SurvivalLog.Installer.App\SurvivalLog.Installer.App.csproj'
$hostExePath = Join-Path $repoRoot 'src\SurvivalLog.Installer.App\bin\Release\net48\SurvivalLog.Installer.App.exe'

function Get-CeilKB([string]$Path) {
    return [int][math]::Ceiling((Get-Item -LiteralPath $Path).Length / 1024.0)
}

function Add-FileToZip($Archive, [string]$EntryName, [string]$SourcePath, $Level) {
    $entry = $Archive.CreateEntry($EntryName.Replace('\', '/'), $Level)
    $inStream = [System.IO.File]::OpenRead($SourcePath)
    $outStream = $entry.Open()
    try { $inStream.CopyTo($outStream) }
    finally { $outStream.Dispose(); $inStream.Dispose() }
}

function Test-OfficialRelativeAllowed([string]$RelPath) {
    $norm = $RelPath.Replace('\', '/')
    $segments = $norm.Split('/')
    foreach ($seg in $segments) {
        if ($seg.StartsWith('.') -or $seg -match '^(?i)(draft|草稿)$') { return $false }
    }
    $ext = [System.IO.Path]::GetExtension($norm).ToLowerInvariant()
    if ($ext -in @('.blend', '.blend1', '.psd', '.tmp', '.bak')) { return $false }
    if ($segments.Count -eq 1) { return ($norm -ieq 'mod.json' -or $norm -like 'preview.*') }
    $allowedDirs = @('data', 'icons', 'models', 'scripts', 'textures', 'audio')
    return ($allowedDirs -contains $segments[0].ToLowerInvariant())
}

function New-OfficialZip([string]$SourceDir, [string]$ExpectedId, [string]$DestZip) {
    if (-not (Test-Path -LiteralPath $SourceDir -PathType Container)) {
        throw "官方格式 MOD 源目录不存在：$SourceDir"
    }

    $modJsonPath = Join-Path $SourceDir 'mod.json'
    if (-not (Test-Path -LiteralPath $modJsonPath -PathType Leaf)) {
        throw "官方格式 MOD 缺少 mod.json：$modJsonPath"
    }

    $manifest = [System.IO.File]::ReadAllText($modJsonPath, $utf8NoBom) | ConvertFrom-Json
    if (-not $manifest.id -or [string]$manifest.id -ne $ExpectedId) {
        throw "官方格式 MOD id 不匹配：$modJsonPath 期望 '$ExpectedId'，实际 '$($manifest.id)'"
    }
    if (-not $manifest.version) {
        throw "官方格式 MOD 缺少 version：$modJsonPath"
    }

    $files = Get-ChildItem -LiteralPath $SourceDir -Recurse -File -Force | Sort-Object FullName
    $zipStream = [System.IO.File]::Open($DestZip, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            foreach ($file in $files) {
                if (($file.Attributes -band [System.IO.FileAttributes]::Hidden) -ne 0) {
                    continue
                }
                $rel = $file.FullName.Substring($SourceDir.Length + 1).Replace('\', '/')
                if (-not (Test-OfficialRelativeAllowed $rel)) {
                    continue
                }
                Add-FileToZip $archive $rel $file.FullName ([System.IO.Compression.CompressionLevel]::Optimal)
            }
        }
        finally {
            $archive.Dispose()
        }
    }
    finally {
        $zipStream.Dispose()
    }

    return [string]$manifest.version
}

function Build-ModListText($Catalog) {
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($cat in $Catalog.categories) {
        $lines.Add("  【$($cat.title)】")
        $catItems = @($Catalog.items | Where-Object { $_.category -eq $cat.id })
        foreach ($it in $catItems) {
            $tags = New-Object System.Collections.Generic.List[string]
            if ($it.format -eq 'official') { $tags.Add('官方格式 · 免基座') }
            elseif ($it.format -eq 'base') { $tags.Add('框架前置') }
            if ($it.riskLevel -eq 'high') { $tags.Add('高卸载风险') }
            elseif ($it.riskLevel -eq 'med') { $tags.Add('卸载注意') }
            $tagSuffix = if ($tags.Count -gt 0) { " [$($tags -join ' / ')]" } else { '' }
            $lines.Add("    · $($it.name) v$($it.version)$tagSuffix")
            if ($it.riskLevel -in @('high', 'med') -and $it.riskText) {
                $lines.Add("      ⚠ $($it.riskText)")
            }
        }
        $lines.Add('')
    }
    return ($lines -join "`r`n").TrimEnd("`r", "`n")
}

if (-not (Test-Path -LiteralPath $catalogPath)) { throw "缺少清单文件：$catalogPath" }
if (-not (Test-Path -LiteralPath $tplPath)) { throw "缺少安装说明模板：$tplPath" }
if (-not (Test-Path -LiteralPath $DotnetExe)) { throw "缺少便携 dotnet SDK：$DotnetExe" }

$catalog = [System.IO.File]::ReadAllText($catalogPath, $utf8NoBom) | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace($catalog.suiteVersion) -or [string]::IsNullOrWhiteSpace($catalog.baseVersion)) {
    throw 'catalog.json 缺少 suiteVersion 或 baseVersion。'
}

if ($RebuildBase) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'make_base_zip.ps1')
    if ($LASTEXITCODE -ne 0) { throw "make_base_zip.ps1 执行失败（exit=$LASTEXITCODE）。" }
}

$baseZip = if (Test-Path -LiteralPath $cacheBaseZip) { $cacheBaseZip } elseif (Test-Path -LiteralPath $fallbackBaseZip) { $fallbackBaseZip } else { $null }
if (-not $baseZip) {
    throw "未找到 Base 基座包：已查找 '$cacheBaseZip' 与 '$fallbackBaseZip'；请传 -RebuildBase 重建。"
}

$baseArchive = [System.IO.Compression.ZipFile]::OpenRead($baseZip)
try {
    $unityLibsEntries = @($baseArchive.Entries | Where-Object {
        $_.Name -ne '' -and $_.FullName.Replace('\', '/') -like 'BepInEx/unity-libs/*'
    })
    if ($unityLibsEntries.Count -lt 70) {
        throw "Base 基座包内 BepInEx/unity-libs 文件数不足：$($unityLibsEntries.Count)（$baseZip）。"
    }
    $bepCfgEntry = $baseArchive.Entries | Where-Object { $_.FullName.Replace('\', '/') -ieq 'BepInEx/config/BepInEx.cfg' } | Select-Object -First 1
    if (-not $bepCfgEntry) {
        throw "Base 基座包缺少 BepInEx/config/BepInEx.cfg（$baseZip）。"
    }
    $cfgReader = New-Object System.IO.StreamReader($bepCfgEntry.Open(), $utf8NoBom, $true)
    try { $bepCfgText = $cfgReader.ReadToEnd() } finally { $cfgReader.Dispose() }
    $diskMatch = [regex]::Match($bepCfgText, '(?sm)(^\[Logging\.Disk\]\r?\n.*?)(?=\r?\n\[|\z)')
    if (-not $diskMatch.Success -or $diskMatch.Groups[1].Value -notmatch '(?im)^Enabled\s*=\s*true\b') {
        throw "Base 基座包内 BepInEx/config/BepInEx.cfg 未启用 [Logging.Disk] Enabled = true（$baseZip）。"
    }
}
finally {
    $baseArchive.Dispose()
}

$stageDir = Join-Path ([System.IO.Path]::GetTempPath()) ('sl_pack_' + [Guid]::NewGuid().ToString('N'))
$tmpExe = $null

try {
    New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
    $payloadEntries = New-Object System.Collections.Generic.List[object]
    $missingZips = New-Object System.Collections.Generic.List[string]

    foreach ($item in $catalog.items) {
        if ($item.format -eq 'base') {
            $item.version = [string]$catalog.baseVersion
            $item.sizeKB = Get-CeilKB $baseZip
            $payloadEntries.Add(@{ Entry = [string]$item.payloadPath; File = $baseZip })
        }
        elseif ($item.format -eq 'bepinex') {
            $zipName = "SurvivalLog.$($item.id)_v$($item.version).zip"
            $zipPath = Join-Path $ModsRoot "$($item.id)\release\$zipName"
            if (-not (Test-Path -LiteralPath $zipPath -PathType Leaf)) {
                $missingZips.Add("$($item.id) v$($item.version): $zipPath (请在 $ModsRoot\$($item.id) 运行 .\release.ps1 -PackageOnly)")
                continue
            }
            $item.sizeKB = Get-CeilKB $zipPath
            $payloadEntries.Add(@{ Entry = [string]$item.payloadPath; File = $zipPath })
        }
        elseif ($item.format -eq 'official') {
            $srcDir = Join-Path $WorkshopModsRoot $item.folderName
            $officialZip = Join-Path $stageDir ("official_$($item.folderName).zip")
            $ver = New-OfficialZip $srcDir ([string]$item.officialId) $officialZip
            $item.version = $ver
            $item.sizeKB = Get-CeilKB $officialZip
            $payloadEntries.Add(@{ Entry = [string]$item.payloadPath; File = $officialZip })
        }
        else {
            throw "未知的 MOD 格式：$($item.format)（$($item.id)）"
        }
    }

    if ($missingZips.Count -gt 0) {
        $msg = "缺少 catalog.json 登记版本的 BepInEx release zip（ADR-013 严格闸门，拒绝跳过或抓最新版）：`n  - " + ($missingZips -join "`n  - ")
        throw $msg
    }

    $packedCatalogPath = Join-Path $stageDir 'catalog.json'
    $packedCatalogJson = $catalog | ConvertTo-Json -Depth 10
    [System.IO.File]::WriteAllText($packedCatalogPath, $packedCatalogJson, $utf8NoBom)

    $payloadZip = Join-Path $stageDir 'payload.zip'
    $payloadStream = [System.IO.File]::Open($payloadZip, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write)
    try {
        $payloadArchive = New-Object System.IO.Compression.ZipArchive($payloadStream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            Add-FileToZip $payloadArchive 'catalog.json' $packedCatalogPath ([System.IO.Compression.CompressionLevel]::NoCompression)
            foreach ($pe in $payloadEntries) {
                Add-FileToZip $payloadArchive $pe.Entry $pe.File ([System.IO.Compression.CompressionLevel]::NoCompression)
            }
        }
        finally {
            $payloadArchive.Dispose()
        }
    }
    finally {
        $payloadStream.Dispose()
    }

    Write-Host '=== 编译 Release 宿主程序 ==='
    & $DotnetExe build $csprojPath -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet build 失败（exit=$LASTEXITCODE）。" }
    if (-not (Test-Path -LiteralPath $hostExePath -PathType Leaf)) { throw "未找到编译输出宿主文件：$hostExePath" }
    if (-not (Test-Path -LiteralPath $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

    $outExe = Join-Path $OutDir "生存日志MOD安装器_v$($catalog.suiteVersion).exe"
    $tmpExe = $outExe + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    $hostFs = [System.IO.File]::OpenRead($hostExePath)
    $payloadFs = [System.IO.File]::OpenRead($payloadZip)
    $outFs = [System.IO.File]::Open($tmpExe, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write)
    $bw = New-Object System.IO.BinaryWriter($outFs)
    try {
        $hostFs.CopyTo($outFs)
        $payloadOffset = [uint64]$outFs.Position
        $payloadFs.CopyTo($outFs)
        $payloadLength = [uint64]$outFs.Position - $payloadOffset
        $bw.Write($payloadOffset)
        $bw.Write($payloadLength)
        $bw.Write([System.Text.Encoding]::ASCII.GetBytes('SLPK0001'))
        $bw.Flush()
    }
    finally {
        $bw.Dispose()
        $outFs.Dispose()
        $payloadFs.Dispose()
        $hostFs.Dispose()
    }

    Move-Item -LiteralPath $tmpExe -Destination $outExe -Force
    $tmpExe = $null

    $expectedSize = (Get-Item -LiteralPath $hostExePath).Length + (Get-Item -LiteralPath $payloadZip).Length + 24
    $actualSize = (Get-Item -LiteralPath $outExe).Length
    if ($actualSize -ne $expectedSize) {
        throw "输出 exe 体积校验失败：期望 $expectedSize 字节，实际 $actualSize 字节。"
    }

    $tpl = [System.IO.File]::ReadAllText($tplPath, $utf8Bom)
    if ($tpl -notmatch '\{V\}' -or $tpl -notmatch '\{MOD_LIST\}') {
        throw 'install_notes.tpl.txt 缺少 {V} 或 {MOD_LIST} 占位符。'
    }
    $notes = $tpl.Replace('{V}', [string]$catalog.suiteVersion).Replace('{MOD_LIST}', (Build-ModListText $catalog))
    $notes = $notes -replace "`r?`n", "`r`n"
    $outNotes = Join-Path $OutDir '【必读】安装说明.txt'
    [System.IO.File]::WriteAllText($outNotes, $notes, $utf8Bom)

    $hostMb = [math]::Round((Get-Item -LiteralPath $hostExePath).Length / 1MB, 2)
    $payloadMb = [math]::Round((Get-Item -LiteralPath $payloadZip).Length / 1MB, 2)
    $exeMb = [math]::Round($actualSize / 1MB, 2)
    Write-Host "=== 打包完成: $outExe ==="
    Write-Host "    条目数: $($catalog.items.Count) | Base源: $baseZip"
    Write-Host "    宿主: $hostMb MB | 载荷: $payloadMb MB | 单文件成品: $exeMb MB ($actualSize 字节)"
    Write-Host "    说明文档: $outNotes"

    if (-not $SkipTest) {
        Write-Host '=== 启动端到端沙箱回归闸门 ==='
        $testScript = Join-Path $PSScriptRoot 'test_installer.ps1'
        & powershell -NoProfile -ExecutionPolicy Bypass -File $testScript -InstallerExe $outExe
        if ($LASTEXITCODE -ne 0) {
            throw "端到端沙箱回归失败（exit=$LASTEXITCODE）。"
        }
    }
}
finally {
    if ($tmpExe -and (Test-Path -LiteralPath $tmpExe)) { Remove-Item -LiteralPath $tmpExe -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue }
}
