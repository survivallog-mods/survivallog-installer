param(
    [switch]$RebuildBase,
    [switch]$SkipTest,
    [string]$ToolVersion = '1.0.0',
    [string]$BaseVersion = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = Split-Path $PSScriptRoot -Parent
$dotnetExe = 'E:\Game\Mod\survivallog-mods\sdk\dotnet\dotnet.exe'
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$mainCatalogPath = Join-Path $repoRoot 'catalog\catalog.json'
$baseZip = Join-Path $repoRoot 'cache\SurvivalLog.Base.zip'
$csprojPath = Join-Path $repoRoot 'src\SurvivalLog.WorkshopTool.App\SurvivalLog.WorkshopTool.App.csproj'
$hostExePath = Join-Path $repoRoot 'src\SurvivalLog.WorkshopTool.App\bin\Release\net48\SurvivalLog.WorkshopTool.App.exe'
$outDir = Join-Path $repoRoot 'dist'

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

function Test-BaseZip([string]$ZipPath) {
    $requiredFiles = @(
        'winhttp.dll',
        'doorstop_config.ini',
        'dotnet/coreclr.dll',
        'BepInEx/core/BepInEx.Core.dll',
        'BepInEx/config/BepInEx.cfg'
    )
    $archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $entryMap = @{}
        $unityLibsCount = 0
        foreach ($entry in $archive.Entries) {
            if ($entry.Name -eq '') { continue }
            $norm = $entry.FullName.Replace('\', '/')
            $entryMap[$norm.ToLowerInvariant()] = $entry
            if ($norm -like 'BepInEx/unity-libs/*') { $unityLibsCount++ }
        }
        foreach ($req in $requiredFiles) {
            if (-not $entryMap.ContainsKey($req.ToLowerInvariant())) {
                throw "Base 基座包缺少必需文件：$req（$ZipPath）。"
            }
        }
        if ($unityLibsCount -lt 70) {
            throw "Base 基座包内 BepInEx/unity-libs 文件数不足：$unityLibsCount（要求 >= 70，$ZipPath）。"
        }
        $cfgEntry = $entryMap['bepinex/config/bepinex.cfg']
        $reader = New-Object System.IO.StreamReader($cfgEntry.Open(), $utf8NoBom, $true)
        try { $cfgText = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $diskMatch = [regex]::Match($cfgText, '(?sm)(^\[Logging\.Disk\]\r?\n.*?)(?=\r?\n\[|\z)')
        if (-not $diskMatch.Success -or $diskMatch.Groups[1].Value -notmatch '(?im)^Enabled\s*=\s*true\b') {
            throw "Base 基座包内 BepInEx/config/BepInEx.cfg 未启用 [Logging.Disk] Enabled = true（$ZipPath）。"
        }
    }
    finally {
        $archive.Dispose()
    }
}

if (-not (Test-Path -LiteralPath $dotnetExe -PathType Leaf)) {
    throw "缺少便携 dotnet SDK：$dotnetExe"
}

$gameAppId = '4164790'
$douyinUrl = 'https://v.douyin.com/z99n5ZQfkyw/'
if (Test-Path -LiteralPath $mainCatalogPath -PathType Leaf) {
    $mainCatalog = [System.IO.File]::ReadAllText($mainCatalogPath, $utf8NoBom) | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace($BaseVersion) -and -not [string]::IsNullOrWhiteSpace($mainCatalog.baseVersion)) {
        $BaseVersion = [string]$mainCatalog.baseVersion
    }
    if (-not [string]::IsNullOrWhiteSpace($mainCatalog.gameAppId)) {
        $gameAppId = [string]$mainCatalog.gameAppId
    }
    if (-not [string]::IsNullOrWhiteSpace($mainCatalog.douyinUrl)) {
        $douyinUrl = [string]$mainCatalog.douyinUrl
    }
}
if ([string]::IsNullOrWhiteSpace($BaseVersion)) {
    $BaseVersion = '3.0.0'
}

if ($RebuildBase -or -not (Test-Path -LiteralPath $baseZip -PathType Leaf)) {
    Write-Host '=== 构建 BepInEx 基座缓存包 ==='
    $makeBaseScript = Join-Path $PSScriptRoot 'make_base_zip.ps1'
    & powershell -NoProfile -ExecutionPolicy Bypass -File $makeBaseScript
    if ($LASTEXITCODE -ne 0) {
        throw "make_base_zip.ps1 执行失败（exit=$LASTEXITCODE）。"
    }
}
if (-not (Test-Path -LiteralPath $baseZip -PathType Leaf)) {
    throw "未找到 Base 基座包：$baseZip"
}
Test-BaseZip $baseZip

Write-Host '=== 编译 Release 宿主程序 ==='
& $dotnetExe build $csprojPath -c Release --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build 失败（exit=$LASTEXITCODE）。"
}
if (-not (Test-Path -LiteralPath $hostExePath -PathType Leaf)) {
    throw "未找到编译输出宿主文件：$hostExePath"
}

$stageDir = Join-Path ([System.IO.Path]::GetTempPath()) ('sl_ws_pack_' + [Guid]::NewGuid().ToString('N'))
$tmpExe = $null

try {
    New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

    $miniCatalog = [ordered]@{
        suiteVersion = $ToolVersion
        baseVersion = $BaseVersion
        gameAppId = $gameAppId
        douyinUrl = $douyinUrl
        retiredSuiteFiles = @()
        categories = @(
            [ordered]@{
                id = 'core'
                title = '1. 核心前置'
                shortTitle = '核心前置'
                description = 'BepInEx 插件运行所需的框架基座。'
            }
        )
        presets = @()
        items = @(
            [ordered]@{
                id = 'base'
                category = 'core'
                format = 'base'
                name = 'BepInEx 框架基座'
                version = $BaseVersion
                sizeKB = Get-CeilKB $baseZip
                payloadPath = 'payload/base/SurvivalLog.Base.zip'
                badges = @()
                desc = '所有 BepInEx 插件的运行底座，已内置离线 unity-libs 与磁盘日志配置。'
                riskLevel = 'none'
                presets = @()
                defaultChecked = $true
                legacyCleanup = @()
            }
        )
    }

    $packedCatalogPath = Join-Path $stageDir 'catalog.json'
    [System.IO.File]::WriteAllText($packedCatalogPath, ($miniCatalog | ConvertTo-Json -Depth 10), $utf8NoBom)

    $payloadZip = Join-Path $stageDir 'payload.zip'
    $payloadStream = [System.IO.File]::Open($payloadZip, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write)
    try {
        $payloadArchive = New-Object System.IO.Compression.ZipArchive($payloadStream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            Add-FileToZip $payloadArchive 'catalog.json' $packedCatalogPath ([System.IO.Compression.CompressionLevel]::NoCompression)
            Add-FileToZip $payloadArchive 'payload/base/SurvivalLog.Base.zip' $baseZip ([System.IO.Compression.CompressionLevel]::NoCompression)
        }
        finally {
            $payloadArchive.Dispose()
        }
    }
    finally {
        $payloadStream.Dispose()
    }

    if (-not (Test-Path -LiteralPath $outDir -PathType Container)) {
        New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    }

    $outExe = Join-Path $outDir "生存日志工坊MOD同步助手_v${ToolVersion}.exe"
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

    $hostLen = (Get-Item -LiteralPath $hostExePath).Length
    $baseLen = (Get-Item -LiteralPath $baseZip).Length
    $payloadLen = (Get-Item -LiteralPath $payloadZip).Length
    $actualSize = (Get-Item -LiteralPath $outExe).Length
    $expectedSize = $hostLen + $payloadLen + 24
    if ($actualSize -ne $expectedSize) {
        throw "输出 exe 体积校验失败：期望 $expectedSize 字节，实际 $actualSize 字节。"
    }

    $hostMb = [math]::Round($hostLen / 1MB, 2)
    $baseMb = [math]::Round($baseLen / 1MB, 2)
    $exeMb = [math]::Round($actualSize / 1MB, 2)
    Write-Host "=== 打包完成: $outExe ==="
    Write-Host "    基座版本: $BaseVersion | 工具版本: $ToolVersion | Base源: $baseZip"
    Write-Host "    宿主: $hostMb MB | 基座载荷: $baseMb MB | 单文件成品: $exeMb MB ($actualSize 字节)"

    if (-not $SkipTest) {
        Write-Host '=== 启动工坊同步助手端到端沙箱回归 ==='
        $testScript = Join-Path $PSScriptRoot 'test_workshop_tool.ps1'
        & powershell -NoProfile -ExecutionPolicy Bypass -File $testScript -ToolExe $outExe
        if ($LASTEXITCODE -ne 0) {
            throw "端到端沙箱回归失败（exit=$LASTEXITCODE）。"
        }
    }
}
finally {
    if ($tmpExe -and (Test-Path -LiteralPath $tmpExe)) { Remove-Item -LiteralPath $tmpExe -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue }
}
exit 0
