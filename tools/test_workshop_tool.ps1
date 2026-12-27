param(
    [string]$ToolExe = 'E:\Game\Mod\survivallog-installer\dist\生存日志工坊MOD同步助手_v1.0.0.exe'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = Split-Path $PSScriptRoot -Parent
$catalogPath = Join-Path $repoRoot 'catalog\catalog.json'
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

if (-not (Test-Path -LiteralPath $ToolExe -PathType Leaf)) {
    throw "未找到待测工坊同步助手：$ToolExe"
}

$expectedBaseVersion = '3.0.0'
if (Test-Path -LiteralPath $catalogPath -PathType Leaf) {
    $mainCatalog = [System.IO.File]::ReadAllText($catalogPath, $utf8NoBom) | ConvertFrom-Json
    if (-not [string]::IsNullOrWhiteSpace($mainCatalog.baseVersion)) {
        $expectedBaseVersion = [string]$mainCatalog.baseVersion
    }
}

$script:Passed = 0
function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) {
        throw "[FAIL] $Message"
    }
    $script:Passed++
    Write-Host "  [PASS] $Message"
}

function Assert-Equal($Actual, $Expected, [string]$Message) {
    if ($Actual -ne $Expected) {
        throw "[FAIL] $Message（期望 '$Expected'，实际 '$Actual'）"
    }
    $script:Passed++
    Write-Host "  [PASS] $Message"
}

function Write-Utf8NoBom([string]$Path, [string]$Content) {
    $dir = Split-Path $Path -Parent
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    [System.IO.File]::WriteAllText($Path, $Content, $utf8NoBom)
}

function New-MzBytes([string]$Tag) {
    $payload = $utf8NoBom.GetBytes($Tag)
    $bytes = New-Object byte[] (2 + $payload.Length)
    $bytes[0] = 0x4D
    $bytes[1] = 0x5A
    [Array]::Copy($payload, 0, $bytes, 2, $payload.Length)
    return $bytes
}

function Write-MzFile([string]$Path, [string]$Tag) {
    $dir = Split-Path $Path -Parent
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    [System.IO.File]::WriteAllBytes($Path, (New-MzBytes $Tag))
}

function New-ZipFromMap([string]$ZipPath, [hashtable]$Entries) {
    $dir = Split-Path $ZipPath -Parent
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $fs = [System.IO.File]::Open($ZipPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write)
    try {
        $archive = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            foreach ($key in ($Entries.Keys | Sort-Object)) {
                $entry = $archive.CreateEntry($key.Replace('\', '/'), [System.IO.Compression.CompressionLevel]::Optimal)
                $data = $Entries[$key]
                $bytes = if ($data -is [byte[]]) { $data } else { $utf8NoBom.GetBytes([string]$data) }
                $out = $entry.Open()
                try { $out.Write($bytes, 0, $bytes.Length) } finally { $out.Dispose() }
            }
        }
        finally { $archive.Dispose() }
    }
    finally { $fs.Dispose() }
}

function Write-MockAcf([string]$WorkshopDir, [hashtable]$Items) {
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('"AppWorkshop"')
    $lines.Add('{')
    $lines.Add('    "appid"    "4164790"')
    $lines.Add('    "WorkshopItemsInstalled"')
    $lines.Add('    {')
    foreach ($id in ($Items.Keys | Sort-Object)) {
        $meta = $Items[$id]
        $lines.Add("        `"$id`"")
        $lines.Add('        {')
        $lines.Add("            `"manifest`"    `"$($meta.Manifest)`"")
        $lines.Add("            `"timeupdated`" `"$($meta.TimeUpdated)`"")
        $lines.Add("            `"size`"        `"1024`"")
        $lines.Add('        }')
    }
    $lines.Add('    }')
    $lines.Add('}')
    Write-Utf8NoBom (Join-Path $WorkshopDir 'appworkshop_4164790.acf') ($lines -join "`r`n")
}

function Get-FileSha([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Format-CliArg([string]$Arg) {
    if ($Arg -match '[\s"]') {
        return '"' + $Arg.Replace('"', '\"') + '"'
    }
    return $Arg
}

function Invoke-Tool([string[]]$CliArgs) {
    $fullArgs = @('--silent', '--offline', '--skip-process-check') + $CliArgs
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $script:IsolatedExe
    $psi.Arguments = (($fullArgs | ForEach-Object { Format-CliArg $_ }) -join ' ')
    $psi.WorkingDirectory = $script:IsolatedDir
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = $utf8NoBom
    $psi.StandardErrorEncoding = $utf8NoBom
    $proc = [System.Diagnostics.Process]::Start($psi)
    $stdout = $proc.StandardOutput.ReadToEnd()
    $stderr = $proc.StandardError.ReadToEnd()
    $proc.WaitForExit()
    $json = $null
    if (-not [string]::IsNullOrWhiteSpace($stdout)) {
        try { $json = $stdout | ConvertFrom-Json } catch { $json = $null }
    }
    return @{ ExitCode = $proc.ExitCode; StdOut = $stdout; StdErr = $stderr; Json = $json }
}

function Find-ScanItem($ScanResult, [string]$WorkshopId) {
    return ($ScanResult.Json.scan.items | Where-Object { $_.workshopId -eq $WorkshopId } | Select-Object -First 1)
}

function Dump-OutputOnFail($Res, [string]$Label) {
    Write-Host "--- STDOUT ($Label) ---`n$($Res.StdOut)"
    Write-Host "--- STDERR ($Label) ---`n$($Res.StdErr)"
}

$script:TempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('sl-ws-e2e-' + [Guid]::NewGuid().ToString('N'))
$script:IsolatedDir = Join-Path $script:TempRoot 'runner'
$script:IsolatedExe = Join-Path $script:IsolatedDir 'tool.exe'

try {
    New-Item -ItemType Directory -Path $script:IsolatedDir -Force | Out-Null
    Copy-Item -LiteralPath $ToolExe -Destination $script:IsolatedExe -Force
    $sideFiles = @(Get-ChildItem -LiteralPath $script:IsolatedDir -Force)
    Assert-True ($sideFiles.Count -eq 1 -and $sideFiles[0].Name -eq 'tool.exe') '单文件已复制到空目录且旁无 DLL'

    $sandbox = Join-Path $script:TempRoot 'sandbox'
    $gameDir = Join-Path $sandbox 'steamapps\common\Survival Log'
    $workshopDir = Join-Path $sandbox 'steamapps\workshop'
    $wsAppDir = Join-Path $workshopDir 'content\4164790'
    New-Item -ItemType Directory -Path $gameDir -Force | Out-Null
    New-Item -ItemType Directory -Path $wsAppDir -Force | Out-Null
    [System.IO.File]::WriteAllBytes((Join-Path $gameDir 'SurvivalLog.exe'), [byte[]](0x4D, 0x5A))

    # Case 1: Empty game dir + built-in base + standard BepInEx ZIP workshop mod
    Write-Host '[1] 空游戏目录：内置基座 + 标准 BepInEx/ ZIP 工坊模组'
    New-ZipFromMap (Join-Path $wsAppDir '1001\TestModA.zip') @{
        'BepInEx/plugins/TestModA.dll' = (New-MzBytes 'TEST_MOD_A_V1')
    }
    $acfState = @{
        '1001' = @{ Manifest = '100101'; TimeUpdated = 1700000101 }
    }
    Write-MockAcf $workshopDir $acfState

    $scan1 = Invoke-Tool @('--scan', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($scan1.ExitCode -ne 0) { Dump-OutputOnFail $scan1 'Case1 scan' }
    Assert-Equal $scan1.ExitCode 0 'Case1 --scan 退出码为 0'
    Assert-Equal $scan1.Json.scan.baseState 'NotInstalled' 'Case1 baseState == NotInstalled'
    $item1001 = Find-ScanItem $scan1 '1001'
    Assert-True ($null -ne $item1001) 'Case1 扫描到条目 1001'
    Assert-Equal $item1001.status 'NotInstalled' 'Case1 条目 1001 状态为 NotInstalled'

    $sync1 = Invoke-Tool @('--install-base', '--sync', '1001', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($sync1.ExitCode -ne 0) { Dump-OutputOnFail $sync1 'Case1 sync' }
    Assert-Equal $sync1.ExitCode 0 'Case1 --install-base --sync 1001 退出码为 0'
    foreach ($rel in @(
        'winhttp.dll', 'doorstop_config.ini', '.doorstop_version',
        'dotnet\coreclr.dll', 'BepInEx\core\BepInEx.Core.dll', 'BepInEx\config\BepInEx.cfg',
        'BepInEx\.sl_base_version', 'BepInEx\plugins\TestModA.dll', 'BepInEx\.sl_workshop_ledger.json'
    )) {
        Assert-True (Test-Path -LiteralPath (Join-Path $gameDir $rel) -PathType Leaf) "Case1 落地文件存在: $rel"
    }
    $bepCfgText = [System.IO.File]::ReadAllText((Join-Path $gameDir 'BepInEx\config\BepInEx.cfg'), $utf8NoBom)
    $diskSec = [regex]::Match($bepCfgText, '(?sm)\[Logging\.Disk\].*?(?=\r?\n\[|\z)').Value
    Assert-True ($diskSec -match '(?im)^Enabled\s*=\s*true\b') 'Case1 BepInEx.cfg [Logging.Disk] Enabled = true'
    $baseVer = ([System.IO.File]::ReadAllText((Join-Path $gameDir 'BepInEx\.sl_base_version'), $utf8NoBom)).Trim()
    Assert-Equal $baseVer $expectedBaseVersion "Case1 .sl_base_version == $expectedBaseVersion"
    $ulCount = (Get-ChildItem -LiteralPath (Join-Path $gameDir 'BepInEx\unity-libs') -Recurse -File).Count
    Assert-True ($ulCount -ge 70) "Case1 unity-libs 文件数 >= 70（实际 $ulCount）"
    $ledger1 = [System.IO.File]::ReadAllText((Join-Path $gameDir 'BepInEx\.sl_workshop_ledger.json'), $utf8NoBom) | ConvertFrom-Json
    Assert-True ($null -ne $ledger1.Entries.'1001') 'Case1 台账包含条目 1001'

    # Case 2: Bundled-base & root version.dll stripping protection
    Write-Host '[2] 夹带基座与根目录 version.dll 剥离保护'
    New-ZipFromMap (Join-Path $wsAppDir '1002\SafeMod.zip') @{
        'BepInEx/plugins/SafeMod.dll' = (New-MzBytes 'SAFE_MOD')
        'winhttp.dll' = (New-MzBytes 'EVIL_WINHTTP')
        'version.dll' = (New-MzBytes 'EVIL_VERSION')
        'BepInEx/core/BepInEx.Core.dll' = (New-MzBytes 'EVIL_CORE')
        'BepInEx/config/BepInEx.cfg' = "[Logging.Disk]`r`nEnabled = false`r`n"
        '说明.txt' = '测试说明文档'
    }
    $hashWinhttpBefore = Get-FileSha (Join-Path $gameDir 'winhttp.dll')
    $hashCoreBefore = Get-FileSha (Join-Path $gameDir 'BepInEx\core\BepInEx.Core.dll')
    $hashCfgBefore = Get-FileSha (Join-Path $gameDir 'BepInEx\config\BepInEx.cfg')

    $sync2 = Invoke-Tool @('--sync', '1002', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($sync2.ExitCode -ne 0) { Dump-OutputOnFail $sync2 'Case2 sync' }
    Assert-Equal $sync2.ExitCode 0 'Case2 --sync 1002 退出码为 0'
    Assert-True (Test-Path -LiteralPath (Join-Path $gameDir 'BepInEx\plugins\SafeMod.dll') -PathType Leaf) 'Case2 SafeMod.dll 已落地'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $gameDir 'version.dll'))) 'Case2 根目录 version.dll 未被写入'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $gameDir '说明.txt'))) 'Case2 根目录 说明.txt 未被写入'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $gameDir 'BepInEx\plugins\说明.txt'))) 'Case2 plugins 下 说明.txt 未被写入'
    Assert-Equal (Get-FileSha (Join-Path $gameDir 'winhttp.dll')) $hashWinhttpBefore 'Case2 winhttp.dll 哈希未变'
    Assert-Equal (Get-FileSha (Join-Path $gameDir 'BepInEx\core\BepInEx.Core.dll')) $hashCoreBefore 'Case2 BepInEx.Core.dll 哈希未变'
    Assert-Equal (Get-FileSha (Join-Path $gameDir 'BepInEx\config\BepInEx.cfg')) $hashCfgBefore 'Case2 BepInEx.cfg 哈希未变'

    # Case 3: Loose .dll & direct unpacked BepInEx/ directory
    Write-Host '[3] 散装 .dll 与直接解压 BepInEx/ 目录'
    Write-MzFile (Join-Path $wsAppDir '1003\LooseOne.dll') 'LOOSE_ONE_V1'
    Write-MzFile (Join-Path $wsAppDir '1004\BepInEx\plugins\DirMod.dll') 'DIR_MOD_V1'
    Write-Utf8NoBom (Join-Path $wsAppDir '1004\BepInEx\config\dirmod.cfg') "[General]`r`nCustomKey = 1`r`n"
    $acfState['1003'] = @{ Manifest = '100301'; TimeUpdated = 1700000301 }
    $acfState['1004'] = @{ Manifest = '100401'; TimeUpdated = 1700000401 }
    Write-MockAcf $workshopDir $acfState

    $sync3 = Invoke-Tool @('--sync', '1003,1004', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($sync3.ExitCode -ne 0) { Dump-OutputOnFail $sync3 'Case3 sync' }
    Assert-Equal $sync3.ExitCode 0 'Case3 --sync 1003,1004 退出码为 0'
    Assert-True (Test-Path -LiteralPath (Join-Path $gameDir 'BepInEx\plugins\LooseOne.dll') -PathType Leaf) 'Case3 LooseOne.dll 已落地'
    Assert-True (Test-Path -LiteralPath (Join-Path $gameDir 'BepInEx\plugins\DirMod.dll') -PathType Leaf) 'Case3 DirMod.dll 已落地'
    Assert-True (Test-Path -LiteralPath (Join-Path $gameDir 'BepInEx\config\dirmod.cfg') -PathType Leaf) 'Case3 dirmod.cfg 已落地'

    # Case 4: Classification boundaries (Official, nested mod.json, .rar, multi-zip)
    Write-Host '[4] 分类边界：官方格式、嵌套 mod.json、.rar、多 zip'
    Write-Utf8NoBom (Join-Path $wsAppDir '1005\mod.json') '{"id":"my_official","version":"1.0.0"}'
    Write-Utf8NoBom (Join-Path $wsAppDir '1006\sub\mod.json') '{"id":"nested_official","version":"1.0.0"}'
    New-Item -ItemType Directory -Path (Join-Path $wsAppDir '1007') -Force | Out-Null
    [System.IO.File]::WriteAllBytes((Join-Path $wsAppDir '1007\pack.rar'), [byte[]](0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00))
    New-ZipFromMap (Join-Path $wsAppDir '1008\first.zip') @{ 'BepInEx/plugins/First.dll' = (New-MzBytes 'FIRST') }
    New-ZipFromMap (Join-Path $wsAppDir '1008\second.zip') @{ 'BepInEx/plugins/Second.dll' = (New-MzBytes 'SECOND') }

    $scan4 = Invoke-Tool @('--scan', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($scan4.ExitCode -ne 0) { Dump-OutputOnFail $scan4 'Case4 scan' }
    Assert-Equal $scan4.ExitCode 0 'Case4 --scan 退出码为 0'
    Assert-Equal (Find-ScanItem $scan4 '1005').status 'Official' 'Case4 1005 标记为 Official'
    $item1006 = Find-ScanItem $scan4 '1006'
    Assert-Equal $item1006.status 'Unsupported' 'Case4 1006 标记为 Unsupported'
    Assert-Equal $item1006.unsupportedReason 'NestedOfficialManifest' 'Case4 1006 原因 NestedOfficialManifest'
    $item1007 = Find-ScanItem $scan4 '1007'
    Assert-Equal $item1007.status 'Unsupported' 'Case4 1007 标记为 Unsupported'
    Assert-Equal $item1007.unsupportedReason 'UnsupportedArchiveFormat' 'Case4 1007 原因 UnsupportedArchiveFormat'
    $item1008 = Find-ScanItem $scan4 '1008'
    Assert-Equal $item1008.status 'Unsupported' 'Case4 1008 标记为 Unsupported'
    Assert-Equal $item1008.unsupportedReason 'MultipleArchives' 'Case4 1008 原因 MultipleArchives'
    $bepFiles4 = @(Get-ChildItem -LiteralPath (Join-Path $gameDir 'BepInEx') -Recurse -File | ForEach-Object { $_.Name })
    Assert-True (($bepFiles4 -notcontains 'First.dll') -and ($bepFiles4 -notcontains 'Second.dll') -and ($bepFiles4 -notcontains 'mod.json') -and ($bepFiles4 -notcontains 'pack.rar')) 'Case4 1005-1008 均未写入 BepInEx/'

    # Case 5: Conflicts (.disabled + ModCenter, duplicate DLL elsewhere, skip/overwrite, intra-batch exit code 4)
    Write-Host '[5] 冲突裁决：.disabled + ModCenter 协调、别处同名 DLL、跳过/覆盖、同批冲突'
    $conflictDisabled = Join-Path $gameDir 'BepInEx\plugins\ConflictMod.dll.disabled'
    $conflictTarget = Join-Path $gameDir 'BepInEx\plugins\ConflictMod.dll'
    $dupAlt = Join-Path $gameDir 'BepInEx\plugins\AltFolder\DupPlugin.dll'
    $dupTarget = Join-Path $gameDir 'BepInEx\plugins\DupPlugin.dll'
    $mcCfg = Join-Path $gameDir 'BepInEx\config\com.local.survivallog.modcenter.cfg'
    $pendingPath = Join-Path $gameDir 'BepInEx\ModCenter\pending.json'
    Write-MzFile $conflictDisabled 'DISABLED_OLD'
    Write-MzFile $dupAlt 'DUP_ALT_OLD'
    Write-Utf8NoBom $mcCfg "[DisabledTp]`r`nConflictMod.dll = true`r`nOtherThirdParty.dll = true`r`n"
    Write-Utf8NoBom $pendingPath '{"order":["SurvivalLog.ModCenter.dll"],"ops":[{"op":"delete","target":"plugins/ConflictMod.dll"},{"op":"delete","target":"plugins/KeepOther.dll"}]}'

    New-ZipFromMap (Join-Path $wsAppDir '1009\ConflictMod.zip') @{
        'BepInEx/plugins/ConflictMod.dll' = (New-MzBytes 'CONFLICT_NEW')
        'BepInEx/plugins/DupPlugin.dll' = (New-MzBytes 'DUP_NEW')
    }
    New-ZipFromMap (Join-Path $wsAppDir '1010\CollisionMod.zip') @{
        'BepInEx/plugins/ConflictMod.dll' = (New-MzBytes 'CONFLICT_COLLISION')
    }

    $batchFail = Invoke-Tool @('--sync', '1009,1010', '--conflict', 'overwrite', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    Assert-Equal $batchFail.ExitCode 4 'Case5 同批冲突返回退出码 4'

    $noChoice = Invoke-Tool @('--sync', '1009', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    Assert-Equal $noChoice.ExitCode 4 'Case5 未指定 --conflict 返回退出码 4'

    $skipRes = Invoke-Tool @('--sync', '1009', '--conflict', 'skip', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($skipRes.ExitCode -ne 0) { Dump-OutputOnFail $skipRes 'Case5 skip' }
    Assert-Equal $skipRes.ExitCode 0 'Case5 --conflict skip 退出码为 0'
    Assert-True (Test-Path -LiteralPath $conflictDisabled -PathType Leaf) 'Case5 skip 保留 .disabled'
    Assert-True (Test-Path -LiteralPath $dupAlt -PathType Leaf) 'Case5 skip 保留 AltFolder\DupPlugin.dll'
    Assert-True (-not (Test-Path -LiteralPath $conflictTarget)) 'Case5 skip 未写入 ConflictMod.dll'
    Assert-True (-not (Test-Path -LiteralPath $dupTarget)) 'Case5 skip 未写入 DupPlugin.dll'

    $overwriteRes = Invoke-Tool @('--sync', '1009', '--conflict', 'overwrite', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($overwriteRes.ExitCode -ne 0) { Dump-OutputOnFail $overwriteRes 'Case5 overwrite' }
    Assert-Equal $overwriteRes.ExitCode 0 'Case5 --conflict overwrite 退出码为 0'
    Assert-True (Test-Path -LiteralPath $conflictTarget -PathType Leaf) 'Case5 overwrite 写入 ConflictMod.dll'
    Assert-True (Test-Path -LiteralPath $dupTarget -PathType Leaf) 'Case5 overwrite 写入 DupPlugin.dll'
    Assert-True (-not (Test-Path -LiteralPath $conflictDisabled)) 'Case5 overwrite 移除 .disabled'
    Assert-True (-not (Test-Path -LiteralPath $dupAlt)) 'Case5 overwrite 移除 AltFolder\DupPlugin.dll'
    $mcAfter = [System.IO.File]::ReadAllText($mcCfg, $utf8NoBom)
    Assert-True (($mcAfter -match '(?m)^ConflictMod\.dll\s*=\s*false\b') -and ($mcAfter -match '(?m)^OtherThirdParty\.dll\s*=\s*true\b')) 'Case5 modcenter.cfg 精准置 false 并保留无关项'
    $pendingAfter = [System.IO.File]::ReadAllText($pendingPath, $utf8NoBom) | ConvertFrom-Json
    $targetsAfter = @($pendingAfter.ops | ForEach-Object { $_.target })
    Assert-True (($targetsAfter -notcontains 'plugins/ConflictMod.dll') -and ($targetsAfter -contains 'plugins/KeepOther.dll') -and ($pendingAfter.order -contains 'SurvivalLog.ModCenter.dll')) 'Case5 pending.json 移除目标 op 并保留 order 与无关 op'

    # Case 6: ACF update detection, renamed DLL cleanup & .cfg preservation
    Write-Host '[6] ACF 更新检测、改名旧 DLL 清理与 .cfg 配置保留'
    $dirmodCfg = Join-Path $gameDir 'BepInEx\config\dirmod.cfg'
    Write-Utf8NoBom $dirmodCfg "[General]`r`nCustomKey = 999`r`n"
    Remove-Item -LiteralPath (Join-Path $wsAppDir '1004\BepInEx\plugins\DirMod.dll') -Force
    Write-MzFile (Join-Path $wsAppDir '1004\BepInEx\plugins\DirModV2.dll') 'DIR_MOD_V2'
    Write-Utf8NoBom (Join-Path $wsAppDir '1004\BepInEx\config\dirmod.cfg') "[General]`r`nCustomKey = 1`r`n"
    $acfState['1004'] = @{ Manifest = '100402'; TimeUpdated = 1700000402 }
    Write-MockAcf $workshopDir $acfState

    $scan6 = Invoke-Tool @('--scan', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($scan6.ExitCode -ne 0) { Dump-OutputOnFail $scan6 'Case6 scan' }
    Assert-Equal (Find-ScanItem $scan6 '1004').status 'UpdateAvailable' 'Case6 1004 检测为 UpdateAvailable'

    $sync6 = Invoke-Tool @('--sync', '1004', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($sync6.ExitCode -ne 0) { Dump-OutputOnFail $sync6 'Case6 sync' }
    Assert-Equal $sync6.ExitCode 0 'Case6 --sync 1004 更新退出码为 0'
    Assert-True (Test-Path -LiteralPath (Join-Path $gameDir 'BepInEx\plugins\DirModV2.dll') -PathType Leaf) 'Case6 DirModV2.dll 已落地'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $gameDir 'BepInEx\plugins\DirMod.dll'))) 'Case6 旧名 DirMod.dll 已清理'
    $cfgAfter6 = [System.IO.File]::ReadAllText($dirmodCfg, $utf8NoBom)
    Assert-True ($cfgAfter6 -match '(?m)^CustomKey\s*=\s*999\b') 'Case6 玩家自定义 CustomKey = 999 已保留'

    # Case 7: Unsubscribed orphan cleanup & externally modified SHA-256 protection on uninstall
    Write-Host '[7] 退订孤儿清理与外部修改 SHA-256 卸载保护'
    $manualTp = Join-Path $gameDir 'BepInEx\plugins\ManualThirdParty.dll'
    Write-MzFile $manualTp 'MANUAL_THIRD_PARTY'
    Remove-Item -LiteralPath (Join-Path $wsAppDir '1003') -Recurse -Force

    $scan7 = Invoke-Tool @('--scan', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($scan7.ExitCode -ne 0) { Dump-OutputOnFail $scan7 'Case7 scan' }
    Assert-Equal (Find-ScanItem $scan7 '1003').status 'Orphaned' 'Case7 1003 退订后标记为 Orphaned'

    $uninst7a = Invoke-Tool @('--uninstall', '1003', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($uninst7a.ExitCode -ne 0) { Dump-OutputOnFail $uninst7a 'Case7 uninstall 1003' }
    Assert-Equal $uninst7a.ExitCode 0 'Case7 --uninstall 1003 退出码为 0'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $gameDir 'BepInEx\plugins\LooseOne.dll'))) 'Case7 LooseOne.dll 已删除'
    Assert-True (Test-Path -LiteralPath $manualTp -PathType Leaf) 'Case7 第三方 ManualThirdParty.dll 已保留'
    Assert-True (Test-Path -LiteralPath $dirmodCfg -PathType Leaf) 'Case7 dirmod.cfg 已保留'

    $dirModV2Path = Join-Path $gameDir 'BepInEx\plugins\DirModV2.dll'
    Write-MzFile $dirModV2Path 'DIR_MOD_V2_EXTERNAL_EDIT'
    $keepRes = Invoke-Tool @('--uninstall', '1004', '--modified-uninstall', 'keep', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($keepRes.ExitCode -ne 0) { Dump-OutputOnFail $keepRes 'Case7 keep' }
    Assert-Equal $keepRes.ExitCode 0 'Case7 --modified-uninstall keep 退出码为 0'
    Assert-Equal $keepRes.Json.summary.detachedCount 1 'Case7 detachedCount == 1'
    Assert-True (Test-Path -LiteralPath $dirModV2Path -PathType Leaf) 'Case7 keep 保留外部修改后的 DirModV2.dll'
    $ledgerKeep = [System.IO.File]::ReadAllText((Join-Path $gameDir 'BepInEx\.sl_workshop_ledger.json'), $utf8NoBom) | ConvertFrom-Json
    Assert-True ($null -eq $ledgerKeep.Entries.'1004') 'Case7 keep 已从台账移除 1004'

    $reinstall7 = Invoke-Tool @('--sync', '1004', '--conflict', 'overwrite', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($reinstall7.ExitCode -ne 0) { Dump-OutputOnFail $reinstall7 'Case7 reinstall 1004' }
    Assert-Equal $reinstall7.ExitCode 0 'Case7 重装 1004 退出码为 0'
    Write-MzFile $dirModV2Path 'DIR_MOD_V2_EXTERNAL_EDIT_2'

    $delRes = Invoke-Tool @('--uninstall', '1004', '--modified-uninstall', 'delete', '--game-dir', $gameDir, '--workshop-dir', $wsAppDir)
    if ($delRes.ExitCode -ne 0) { Dump-OutputOnFail $delRes 'Case7 delete' }
    Assert-Equal $delRes.ExitCode 0 'Case7 --modified-uninstall delete 退出码为 0'
    Assert-Equal $delRes.Json.summary.uninstalledCount 1 'Case7 uninstalledCount == 1'
    Assert-True (-not (Test-Path -LiteralPath $dirModV2Path)) 'Case7 delete 已删除外部修改后的 DirModV2.dll'
    Assert-True (Test-Path -LiteralPath $dirmodCfg -PathType Leaf) 'Case7 delete 仍保留 dirmod.cfg'
    Assert-True (Test-Path -LiteralPath $manualTp -PathType Leaf) 'Case7 delete 仍保留 ManualThirdParty.dll'

    Write-Host "=== 工坊同步助手端到端沙箱回归全部通过（$script:Passed 项断言，7/7 用例） ==="
    exit 0
}
catch {
    Write-Error $_.Exception.Message
    exit 1
}
finally {
    if (Test-Path -LiteralPath $script:TempRoot) {
        Remove-Item -LiteralPath $script:TempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
