param(
    [string]$InstallerExe = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
$catalogPath = Join-Path $repoRoot 'catalog\catalog.json'
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

$catalog = [System.IO.File]::ReadAllText($catalogPath, $utf8NoBom) | ConvertFrom-Json
if ([string]::IsNullOrWhiteSpace($InstallerExe)) {
    $InstallerExe = Join-Path $repoRoot "dist\生存日志MOD安装器_v$($catalog.suiteVersion).exe"
}
if (-not (Test-Path -LiteralPath $InstallerExe -PathType Leaf)) {
    throw "未找到待测安装器：$InstallerExe"
}

$script:Passed = 0
function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) {
        throw "[FAIL] $Message"
    }
    $script:Passed++
    Write-Host "  [PASS] $Message"
}

function New-Sandbox([string]$Name) {
    $root = Join-Path $script:TempRoot $Name
    $gameDir = Join-Path $root 'steamapps\common\Survival Log'
    $wsAppDir = Join-Path $root 'steamapps\workshop\content\4164790'
    New-Item -ItemType Directory -Path $gameDir -Force | Out-Null
    New-Item -ItemType Directory -Path $wsAppDir -Force | Out-Null
    [System.IO.File]::WriteAllBytes((Join-Path $gameDir 'SurvivalLog.exe'), [byte[]](0x4D, 0x5A))
    return @{ Root = $root; GameDir = $gameDir; WsAppDir = $wsAppDir }
}

function Write-Utf8NoBom([string]$Path, [string]$Content) {
    $dir = Split-Path $Path -Parent
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    [System.IO.File]::WriteAllText($Path, $Content, $utf8NoBom)
}

function Format-CliArg([string]$Arg) {
    if ($Arg -match '[\s"]') {
        return '"' + $Arg.Replace('"', '\"') + '"'
    }
    return $Arg
}

function Invoke-InstallerExe([string[]]$CliArgs) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $script:IsolatedExe
    $psi.Arguments = (($CliArgs | ForEach-Object { Format-CliArg $_ }) -join ' ')
    $psi.WorkingDirectory = $script:IsolatedDir
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $proc = [System.Diagnostics.Process]::Start($psi)
    $stdout = $proc.StandardOutput.ReadToEnd()
    $stderr = $proc.StandardError.ReadToEnd()
    $proc.WaitForExit()
    return @{ ExitCode = $proc.ExitCode; StdOut = $stdout; StdErr = $stderr }
}

function Invoke-MustSucceed([string[]]$CliArgs, [string]$Label) {
    $res = Invoke-InstallerExe $CliArgs
    if ($res.ExitCode -ne 0) {
        Write-Host "--- STDOUT ($Label) ---`n$($res.StdOut)"
        Write-Host "--- STDERR ($Label) ---`n$($res.StdErr)"
        throw "[FAIL] $Label 退出码异常：$($res.ExitCode)"
    }
    Assert-True $true "$Label 退出码为 0"
}

function New-DummyVersionedDll([string]$OutPath, [string]$Version) {
    $dir = Split-Path $OutPath -Parent
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $src = @"
using System.Reflection;
[assembly: AssemblyVersion("$Version.0")]
[assembly: AssemblyFileVersion("$Version.0")]
[assembly: AssemblyInformationalVersion("$Version")]
namespace DummyMod { public static class Marker { public const string Ver = "$Version"; } }
"@
    Add-Type -TypeDefinition $src -OutputAssembly $OutPath -OutputType Library | Out-Null
}

function Get-NormalizedProductVersion([string]$DllPath) {
    $v = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($DllPath).ProductVersion
    if (-not $v) { $v = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($DllPath).FileVersion }
    if ($v -and $v.Contains('+')) { $v = $v.Substring(0, $v.IndexOf('+')) }
    return $v
}

$script:TempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('sl_e2e_' + [Guid]::NewGuid().ToString('N'))
$script:IsolatedDir = Join-Path $script:TempRoot 'isolated_bin'
$script:IsolatedExe = Join-Path $script:IsolatedDir 'installer.exe'

try {
    New-Item -ItemType Directory -Path $script:IsolatedDir -Force | Out-Null
    Copy-Item -LiteralPath $InstallerExe -Destination $script:IsolatedExe -Force
    $sideFiles = @(Get-ChildItem -LiteralPath $script:IsolatedDir -Force)
    Assert-True ($sideFiles.Count -eq 1 -and $sideFiles[0].Name -eq 'installer.exe') '单文件已复制到空目录且旁无 DLL'

    Write-Host '[1] 全新安装基座 + 精选插件 + 官方格式 MOD'
    $sb1 = New-Sandbox 'case1'
    $g1 = $sb1.GameDir
    Invoke-MustSucceed @('--silent', '--dir', $g1, '--skip-process-check', '--components', 'base,QuickAction,ModCenter,CabinetEverywhere,RedAlertTowers,lucky_slots', '--conflict', 'overwrite') '用例1 全新安装'
    foreach ($rel in @(
        'winhttp.dll', 'doorstop_config.ini', '.doorstop_version',
        'dotnet\coreclr.dll', 'BepInEx\core\BepInEx.Core.dll', 'BepInEx\config\BepInEx.cfg',
        'BepInEx\.sl_base_version', 'BepInEx\patchers\MCShell.dll', 'Mods\lucky_slots\mod.json',
        'BepInEx\plugins\SurvivalLog.QuickAction.dll', 'BepInEx\plugins\SurvivalLog.ModCenter.dll',
        'BepInEx\plugins\SurvivalLog.CabinetEverywhere.dll', 'BepInEx\plugins\SurvivalLog.RedAlertTowers.dll'
    )) {
        Assert-True (Test-Path -LiteralPath (Join-Path $g1 $rel) -PathType Leaf) "落地文件存在: $rel"
    }
    $ulCount = (Get-ChildItem -LiteralPath (Join-Path $g1 'BepInEx\unity-libs') -Recurse -File).Count
    Assert-True ($ulCount -ge 70) "unity-libs 文件数 >= 70（实际 $ulCount）"
    $baseMarker = ([System.IO.File]::ReadAllText((Join-Path $g1 'BepInEx\.sl_base_version'), $utf8NoBom)).Trim()
    Assert-True ($baseMarker -eq $catalog.baseVersion) ".sl_base_version 等于 $($catalog.baseVersion)"
    $bepCfg = [System.IO.File]::ReadAllText((Join-Path $g1 'BepInEx\config\BepInEx.cfg'), $utf8NoBom)
    $diskSec = [regex]::Match($bepCfg, '(?sm)\[Logging\.Disk\].*?(?=\r?\n\[|\z)').Value
    Assert-True ($diskSec -match '(?im)^Enabled\s*=\s*true\b') 'BepInEx.cfg [Logging.Disk] Enabled = true'

    Write-Host '[2-3] 第三方资产保留 + 退役旧件清理'
    $tpDll = Join-Path $g1 'BepInEx\plugins\SomeThirdPartyMod.dll'
    $tpCfg = Join-Path $g1 'BepInEx\config\com.thirdparty.someauthor.cfg'
    $tpModJson = Join-Path $g1 'Mods\thirdparty_official\mod.json'
    Write-Utf8NoBom $tpDll 'THIRD_PARTY_DLL'
    Write-Utf8NoBom $tpCfg 'keep=true'
    Write-Utf8NoBom $tpModJson '{"id":"com.thirdparty.official","version":"1.0.0"}'

    $legacyList = @(
        'BepInEx\plugins\SurvivalLog.BackpackExpand.dll',
        'BepInEx\plugins\SurvivalLog.CabinetTagFilter.dll',
        'BepInEx\config\com.local.survivallog.cabinettagfilter.cfg',
        'BepInEx\patchers\MCCleaner.dll',
        'BepInEx\ModCenter\selfupdate.flag',
        'BepInEx\config\quickaction.boot.ini'
    )
    foreach ($rel in $legacyList) { Write-Utf8NoBom (Join-Path $g1 $rel) 'LEGACY' }
    Invoke-MustSucceed @('--silent', '--dir', $g1, '--skip-process-check', '--components', 'base,QuickAction,ModCenter,CabinetEverywhere', '--conflict', 'overwrite') '用例2-3 覆盖安装并清理旧件'
    Assert-True ((Test-Path -LiteralPath $tpDll) -and ([System.IO.File]::ReadAllText($tpDll, $utf8NoBom) -eq 'THIRD_PARTY_DLL')) '第三方插件完好'
    Assert-True ((Test-Path -LiteralPath $tpCfg) -and ([System.IO.File]::ReadAllText($tpCfg, $utf8NoBom) -eq 'keep=true')) '第三方 cfg 完好'
    Assert-True (Test-Path -LiteralPath $tpModJson) '第三方官方 MOD 完好'
    foreach ($rel in $legacyList) {
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $g1 $rel))) "已清理退役旧件: $rel"
    }

    Write-Host '[4] 冲突分支：skip / remove-local / overwrite'
    $sb4 = New-Sandbox 'case4'
    $g4 = $sb4.GameDir
    $raDll = Join-Path $g4 'BepInEx\plugins\SurvivalLog.RedAlertTowers.dll'
    $localPactDir = Join-Path $g4 'Mods\my_custom_pact'
    $canonPactDir = Join-Path $g4 'Mods\challenge_pact'
    $wsPactDir = Join-Path $sb4.WsAppDir '3858738237'
    Invoke-MustSucceed @('--silent', '--dir', $g4, '--skip-process-check', '--components', 'base') '用例4 预装基座'
    New-DummyVersionedDll $raDll '9.9.9'
    Write-Utf8NoBom (Join-Path $localPactDir 'mod.json') '{"id":"com.local.survivallog.challenge_pact","version":"9.9.9"}'
    Write-Utf8NoBom (Join-Path $localPactDir 'local_marker.txt') 'LOCAL'
    Write-Utf8NoBom (Join-Path $wsPactDir 'mod.json') '{"id":"com.local.survivallog.challenge_pact","version":"1.2.0"}'

    Invoke-MustSucceed @('--silent', '--dir', $g4, '--skip-process-check', '--components', 'RedAlertTowers,challenge_pact', '--conflict', 'skip') '用例4a --conflict skip'
    Assert-True ((Get-NormalizedProductVersion $raDll) -eq '9.9.9') 'skip 保留高版本 RedAlertTowers (9.9.9)'
    Assert-True ((Test-Path -LiteralPath (Join-Path $localPactDir 'local_marker.txt')) -and -not (Test-Path -LiteralPath $canonPactDir)) 'skip 保留改名本地官方目录'

    Invoke-MustSucceed @('--silent', '--dir', $g4, '--skip-process-check', '--components', 'RedAlertTowers,challenge_pact', '--conflict', 'remove-local') '用例4b --conflict remove-local'
    Assert-True ((Get-NormalizedProductVersion $raDll) -eq '9.9.9') 'remove-local 对降级项默认跳过保留 9.9.9'
    Assert-True ((-not (Test-Path -LiteralPath $localPactDir)) -and (-not (Test-Path -LiteralPath $canonPactDir)) -and (Test-Path -LiteralPath (Join-Path $wsPactDir 'mod.json'))) 'remove-local 删除本地副本且不碰工坊目录'

    Write-Utf8NoBom (Join-Path $localPactDir 'mod.json') '{"id":"com.local.survivallog.challenge_pact","version":"9.9.9"}'
    Write-Utf8NoBom (Join-Path $localPactDir 'local_marker.txt') 'LOCAL'
    Invoke-MustSucceed @('--silent', '--dir', $g4, '--skip-process-check', '--components', 'RedAlertTowers,challenge_pact', '--conflict', 'overwrite') '用例4c --conflict overwrite'
    $raExpected = ($catalog.items | Where-Object { $_.id -eq 'RedAlertTowers' }).version
    $raActual = Get-NormalizedProductVersion $raDll
    Assert-True ($raActual -ne '9.9.9' -and $raActual -like "$raExpected*") "overwrite 替换 RedAlertTowers（实际 $raActual，期望 $raExpected）"
    Assert-True ((-not (Test-Path -LiteralPath $localPactDir)) -and (Test-Path -LiteralPath (Join-Path $canonPactDir 'mod.json'))) 'overwrite 删除改名旧目录并写入规范目录'
    Assert-True (Test-Path -LiteralPath (Join-Path $wsPactDir 'mod.json')) 'overwrite 不改动工坊目录'

    Write-Host '[5] QuickAction cfg 保护与精准改写'
    $sb5 = New-Sandbox 'case5'
    $g5 = $sb5.GameDir
    $qaCfg = Join-Path $g5 'BepInEx\config\com.local.survivallog.quickaction.cfg'
    $initialQa = "[分类修改]`r`n物品使用Ms = 200`r`n家具功能Ms = 500`r`n房屋维护Ms = 500`r`n杂项交互Ms = 500`r`n娱乐锻炼Ms = 500`r`n`r`n[其他]`r`nOverrides = 1001:150`r`n"
    Write-Utf8NoBom $qaCfg $initialQa
    Invoke-MustSucceed @('--silent', '--dir', $g5, '--skip-process-check', '--components', 'QuickAction', '--conflict', 'overwrite') '用例5a 无 --qa-subs 覆盖安装'
    $qaAfterA = [System.IO.File]::ReadAllText($qaCfg, $utf8NoBom)
    Assert-True (($qaAfterA -match '(?m)^物品使用Ms\s*=\s*200\b') -and ($qaAfterA -match '(?m)^Overrides\s*=\s*1001:150\b')) '未传 --qa-subs 时保留 200 与 Overrides'

    Invoke-MustSucceed @('--silent', '--dir', $g5, '--skip-process-check', '--components', 'QuickAction', '--conflict', 'overwrite', '--qa-subs', 'qa_item,qa_misc') '用例5b 传 --qa-subs 改写'
    $qaBytes = [System.IO.File]::ReadAllBytes($qaCfg)
    $hasBom = ($qaBytes.Length -ge 3 -and $qaBytes[0] -eq 0xEF -and $qaBytes[1] -eq 0xBB -and $qaBytes[2] -eq 0xBF)
    Assert-True (-not $hasBom) 'quickaction.cfg 无 UTF-8 BOM'
    $qaAfterB = [System.IO.File]::ReadAllText($qaCfg, $utf8NoBom)
    Assert-True (
        ($qaAfterB -match '(?m)^物品使用Ms\s*=\s*500\b') -and
        ($qaAfterB -match '(?m)^杂项交互Ms\s*=\s*500\b') -and
        ($qaAfterB -match '(?m)^家具功能Ms\s*=\s*0\b') -and
        ($qaAfterB -match '(?m)^房屋维护Ms\s*=\s*0\b') -and
        ($qaAfterB -match '(?m)^娱乐锻炼Ms\s*=\s*0\b') -and
        ($qaAfterB -match '(?m)^Overrides\s*=\s*1001:150\b')
    ) '传 --qa-subs 后 5 键精准写入 500/0 且保留 Overrides'

    Write-Host '[6] .disabled + ModCenter [DisabledTp] / pending.json 协调'
    $sb6 = New-Sandbox 'case6'
    $g6 = $sb6.GameDir
    $codexDisabled = Join-Path $g6 'BepInEx\plugins\SurvivalLog.CodexHint.dll.disabled'
    $codexDll = Join-Path $g6 'BepInEx\plugins\SurvivalLog.CodexHint.dll'
    $mcCfg = Join-Path $g6 'BepInEx\config\com.local.survivallog.modcenter.cfg'
    $pendingPath = Join-Path $g6 'BepInEx\ModCenter\pending.json'
    Write-Utf8NoBom $codexDisabled 'DISABLED_OLD'
    Write-Utf8NoBom $mcCfg "[DisabledTp]`r`nSurvivalLog.CodexHint.dll = true`r`nOtherThirdParty.dll = true`r`n"
    Write-Utf8NoBom $pendingPath '{"order":["SurvivalLog.ModCenter.dll"],"ops":[{"op":"delete","target":"plugins/SurvivalLog.CodexHint.dll"},{"op":"delete","target":"plugins/SomeThirdPartyMod.dll"}]}'
    Invoke-MustSucceed @('--silent', '--dir', $g6, '--skip-process-check', '--components', 'CodexHint', '--conflict', 'overwrite') '用例6 覆盖禁用插件'
    Assert-True ((-not (Test-Path -LiteralPath $codexDisabled)) -and (Test-Path -LiteralPath $codexDll)) '.disabled 移除且 .dll 落地'
    $mcAfter = [System.IO.File]::ReadAllText($mcCfg, $utf8NoBom)
    Assert-True (($mcAfter -match '(?m)^SurvivalLog\.CodexHint\.dll\s*=\s*false\b') -and ($mcAfter -match '(?m)^OtherThirdParty\.dll\s*=\s*true\b')) '[DisabledTp] 目标置 false 且保留其他项'
    $pendingObj = [System.IO.File]::ReadAllText($pendingPath, $utf8NoBom) | ConvertFrom-Json
    $targets = @($pendingObj.ops | ForEach-Object { $_.target })
    Assert-True (($targets -notcontains 'plugins/SurvivalLog.CodexHint.dll') -and ($targets -contains 'plugins/SomeThirdPartyMod.dll') -and ($pendingObj.order -contains 'SurvivalLog.ModCenter.dll')) 'pending.json 移除目标 op 且保留 order 与无关 op'

    Write-Host '[7] --uninstall-all 全量卸载与保护'
    $roleRetired = Join-Path $g1 'BepInEx\plugins\SurvivalLog.RoleUnlock.dll'
    $saveData = Join-Path $g1 'BepInEx\plugins-data\SaveMgr\backup.txt'
    Write-Utf8NoBom $roleRetired 'RETIRED_ROLE'
    Write-Utf8NoBom $saveData 'USER_BACKUP'
    Invoke-MustSucceed @('--silent', '--dir', $g1, '--skip-process-check', '--uninstall-all') '用例7 --uninstall-all'
    foreach ($rel in @(
        'winhttp.dll', 'doorstop_config.ini', '.doorstop_version', 'dotnet',
        'BepInEx\core', 'BepInEx\unity-libs', 'BepInEx\.sl_base_version', 'BepInEx\patchers\MCShell.dll',
        'BepInEx\plugins\SurvivalLog.QuickAction.dll', 'BepInEx\plugins\SurvivalLog.ModCenter.dll',
        'BepInEx\plugins\SurvivalLog.CabinetEverywhere.dll', 'BepInEx\plugins\SurvivalLog.RedAlertTowers.dll',
        'BepInEx\plugins\SurvivalLog.RoleUnlock.dll', 'Mods\lucky_slots'
    )) {
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $g1 $rel))) "卸载后已移除: $rel"
    }
    Assert-True (Test-Path -LiteralPath (Join-Path $g1 'BepInEx\config\BepInEx.cfg')) '保留 BepInEx\config\BepInEx.cfg'
    Assert-True (Test-Path -LiteralPath $tpCfg) '保留第三方 cfg'
    Assert-True (Test-Path -LiteralPath $saveData) '保留 plugins-data 数据'
    Assert-True (Test-Path -LiteralPath $tpDll) '保留第三方插件'
    Assert-True (Test-Path -LiteralPath $tpModJson) '保留第三方官方 MOD'

    Write-Host "=== 端到端沙箱回归全部通过（$script:Passed 项断言，7/7 用例） ==="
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
