# Read-only local canonical .pck world/script/map inspector with global engine serial lock & hard timeout.
# Usage:
#   pwsh -NoProfile -NonInteractive -File ./scripts/Inspect-PalWorld.ps1 -Scene 4
#   pwsh -NoProfile -NonInteractive -File ./scripts/Inspect-PalWorld.ps1 -Script 2499 -Count 40
#   pwsh -NoProfile -NonInteractive -File ./scripts/Inspect-PalWorld.ps1 -Map 10 -From "1056,1664" -To "1472,1520"
#   pwsh -NoProfile -NonInteractive -File ./scripts/Inspect-PalWorld.ps1 -Team 19
#   pwsh -NoProfile -NonInteractive -File ./scripts/Inspect-PalWorld.ps1 -Magic 297
[CmdletBinding()]
param(
    [int]$Scene = 0,
    [int]$Script = 0,
    [int]$Count = 30,
    [switch]$IncludeDialog,
    [int]$Map = 0,
    [string]$From = '',
    [string]$To = '',
    [int]$Team = -1,
    [int]$Magic = 0,
    [int]$TimeoutSeconds = 30,
    [string]$GodotPath = '',
    [string]$AssetsPckDir = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Import-Module (Join-Path $repoRoot 'scripts/pal/PalCommon.psm1') -Force

if ($Scene -le 0 -and $Script -le 0 -and $Map -le 0 -and $Team -lt 0 -and $Magic -le 0) {
    throw 'Specify at least one of -Scene <id>, -Script <entry>, -Map <id> -From "x,y" -To "x,y", -Team <id>, or -Magic <objId>.'
}

# Unified 3-tier external .pck discovery priority (fail-closed, zero cross-tier fallback):
# 1) -AssetsPckDir  2) PAL_ASSETS_PACK_DIR  3) <repoRoot>/.artifacts/asset-packs
$packSource = 'default-worktree'
$resolvedPackDir = Join-Path $repoRoot '.artifacts/asset-packs'
if (-not [string]::IsNullOrWhiteSpace($AssetsPckDir)) {
    $packSource = '-AssetsPckDir'
    $resolvedPackDir = $AssetsPckDir
} elseif (-not [string]::IsNullOrWhiteSpace($env:PAL_ASSETS_PACK_DIR)) {
    $packSource = 'PAL_ASSETS_PACK_DIR'
    $resolvedPackDir = $env:PAL_ASSETS_PACK_DIR
}
$resolvedPackDir = [IO.Path]::GetFullPath($resolvedPackDir)
$assetsPackPath = Join-Path $resolvedPackDir 'pal-assets.pck'
if (-not (Test-Path -LiteralPath $assetsPackPath -PathType Leaf)) {
    throw "External asset pack not found via ${packSource}: $assetsPackPath. Run './pal.ps1 assets pack' (with PAL_RAW_DATA_DIR set) or pass -AssetsPckDir <dir>."
}
$audioPackPath = Join-Path $resolvedPackDir 'pal-audio.pck'
$escapedAssetsPackPath = $assetsPackPath.Replace('\', '/').Replace("'", "\'")
$escapedAudioPackPath = $audioPackPath.Replace('\', '/').Replace("'", "\'")

$gdLines = [Collections.Generic.List[string]]::new()
$gdLines.Add('extends SceneTree')
$gdLines.Add('func _is_blk(cells, px, py):')
$gdLines.Add('    var x = int(px / 32); var y = int(py / 16); var h = 0')
$gdLines.Add('    var xr = px % 32; var yr = py % 16')
$gdLines.Add('    if xr + yr * 2 >= 16:')
$gdLines.Add('        if xr + yr * 2 >= 48: x += 1; y += 1')
$gdLines.Add('        elif 32 - xr + yr * 2 < 16: x += 1')
$gdLines.Add('        elif 32 - xr + yr * 2 < 48: h = 1')
$gdLines.Add('        else: y += 1')
$gdLines.Add('    if x < 0 or x >= 64 or y < 0 or y >= 128: return true')
$gdLines.Add('    return (cells[(y * 64 + x) * 2 + h] & 0x2000) != 0')
$gdLines.Add('func _init():')
$gdLines.Add("    if not ProjectSettings.load_resource_pack('$escapedAssetsPackPath', true):")
$gdLines.Add("        push_error('Failed to mount external asset pack: $escapedAssetsPackPath'); quit(1); return")
if (Test-Path -LiteralPath $audioPackPath -PathType Leaf) {
    $gdLines.Add("    if not ProjectSettings.load_resource_pack('$escapedAudioPackPath', true):")
    $gdLines.Add("        push_error('Failed to mount external audio pack: $escapedAudioPackPath'); quit(1); return")
}

if ($Scene -gt 0) {
    $gdLines.Add("    var s = ResourceLoader.load('res://Assets/Pal/World/Scenes/Scene-$Scene.res')")
    $gdLines.Add('    if s == null: push_error("Scene resource not found"); quit(1); return')
    $gdLines.Add("    print('=== SCENE $Scene (objects=', s.get('Objects').size(), ') ===')")
    $gdLines.Add("    for o in s.get('Objects'):")
    $gdLines.Add("        print('id=', o.get('Id'), ' (', o.get('X'), ',', o.get('Y'), ') state=', o.get('SState'), ' mode=', o.get('WTriggerMode'), ' trig=', o.get('WTriggerScript'), ' auto=', o.get('WAutoScript'))")
}

if ($Script -gt 0) {
    $incDlg = if ($IncludeDialog) { 'true' } else { 'false' }
    $gdLines.Add("    var ea = ResourceLoader.load('res://Assets/Pal/World/EventArchive.res')")
    $gdLines.Add('    if ea == null: push_error("EventArchive not found"); quit(1); return')
    $gdLines.Add("    var shared = JSON.parse_string(str(ea.get('EventFiles')['shared']))")
    $gdLines.Add("    var cmds = shared['commands']")
    $gdLines.Add("    print('=== SCRIPT $Script..', min($Script + $Count, cmds.size()) - 1, ' ===')")
    $gdLines.Add("    for i in range($Script, min($Script + $Count, cmds.size())):")
    $gdLines.Add('        var c = cmds[i]')
    $gdLines.Add("        var op = str(c.get('op', ''))")
    $gdLines.Add("        if (not $incDlg) and (op == 'showDialog' or op == 'setDialog'): continue")
    $gdLines.Add("        print(i, ': ', op, ' ', JSON.stringify(c))")
}

if ($Map -gt 0) {
    $fParts = $From -split ','
    $tParts = $To -split ','
    if ($fParts.Count -ne 2 -or $tParts.Count -ne 2) {
        throw '-Map requires -From "x,y" and -To "x,y".'
    }
    $fx = [int]$fParts[0].Trim(); $fy = [int]$fParts[1].Trim()
    $tx = [int]$tParts[0].Trim(); $ty = [int]$tParts[1].Trim()
    $gdLines.Add("    var m = ResourceLoader.load('res://Assets/Pal/World/Maps/Map-$Map.res')")
    $gdLines.Add('    if m == null: push_error("Map resource not found"); quit(1); return')
    $gdLines.Add("    var cells = m.get('RawCells')")
    $gdLines.Add("    var start = Vector2i($fx, $fy); var goal = Vector2i($tx, $ty)")
    $gdLines.Add("    print('=== MAP $Map ', start, ' (blk=', _is_blk(cells, start.x, start.y), ') -> ', goal, ' (blk=', _is_blk(cells, goal.x, goal.y), ') ===')")
    $gdLines.Add('    var q = [start]; var parent = {start: start}; var dirs = [Vector2i(-16,8), Vector2i(-16,-8), Vector2i(16,-8), Vector2i(16,8)]')
    $gdLines.Add('    var found = false; var reached = start')
    $gdLines.Add('    while q.size() > 0 and parent.size() < 16384:')
    $gdLines.Add('        var cur = q.pop_front()')
    $gdLines.Add('        if abs(cur.x - goal.x) <= 16 and abs(cur.y - goal.y) <= 8: found = true; reached = cur; break')
    $gdLines.Add('        for d in dirs:')
    $gdLines.Add('            var nxt = cur + d')
    $gdLines.Add('            if parent.has(nxt) or _is_blk(cells, nxt.x, nxt.y): continue')
    $gdLines.Add('            parent[nxt] = cur; q.append(nxt)')
    $gdLines.Add("    print('found=', found, ' visited=', parent.size(), ' reached=', reached)")
    $gdLines.Add('    if found:')
    $gdLines.Add('        var path = []; var c = reached')
    $gdLines.Add('        while c != start: path.append(c); c = parent[c]')
    $gdLines.Add('        path.append(start); path.reverse()')
    $gdLines.Add('        for idx in range(path.size()):')
    $gdLines.Add('            if idx % 8 == 0 or idx == path.size() - 1: print("  step ", idx, ": ", path[idx])')
}

if ($Team -ge 0) {
    $gdLines.Add("    var cd = ResourceLoader.load('res://Assets/Pal/CampaignData/PalCampaignData.tres')")
    $gdLines.Add('    if cd == null: push_error("PalCampaignData not found"); quit(1); return')
    $gdLines.Add('    var obj_by_id = {}; for o in cd.get("Objects"): obj_by_id[o.get("ObjectId")] = o')
    $gdLines.Add('    var enemy_by_id = {}; for e in cd.get("Enemies"): enemy_by_id[e.get("EnemyId")] = e')
    $gdLines.Add("    for t in cd.get('EnemyTeams'):")
    $gdLines.Add("        if t.get('TeamId') == ${Team}:")
    $gdLines.Add("            var ids = t.get('Enemies'); print('=== TEAM $Team (enemies=', ids, ') ===')")
    $gdLines.Add('            for oid in ids:')
    $gdLines.Add('                if oid == 65535 or oid == 0: continue')
    $gdLines.Add('                var o = obj_by_id.get(oid); if o == null: print("  obj=", oid, " (missing)"); continue')
    $gdLines.Add('                var rw = o.get("RawWords"); var eid = rw[0] if rw.size() > 0 else -1')
    $gdLines.Add('                var e = enemy_by_id.get(eid)')
    $gdLines.Add('                if e == null: print("  obj=", oid, " enemyId=", eid, " raw=", rw); continue')
    $gdLines.Add('                print("  obj=", oid, " enemyId=", eid, " hp=", e.get("Health"), " lv=", e.get("Level"), " atk=", e.get("AttackStrength"), " dual=", e.get("DualMove"), " magic=", e.get("MagicId"), " rate=", e.get("MagicRate"), " physRes=", e.get("PhysicalResistance"), " elemRes=", e.get("ElementalResistance"), " raw=", rw)')
}

if ($Magic -gt 0) {
    $gdLines.Add("    var cdm = ResourceLoader.load('res://Assets/Pal/CampaignData/PalCampaignData.tres')")
    $gdLines.Add('    if cdm == null: push_error("PalCampaignData not found"); quit(1); return')
    $gdLines.Add('    var m_by_id = {}; for m in cdm.get("Magics"): m_by_id[m.get("MagicId")] = m')
    $gdLines.Add("    for o in cdm.get('Objects'):")
    $gdLines.Add("        if o.get('ObjectId') == ${Magic}:")
    $gdLines.Add('            var rw = o.get("RawWords"); var mid = rw[0] if rw.size() > 0 else -1; var succ = rw[2] if rw.size() > 2 else 0; var use_s = rw[5] if rw.size() > 5 else 0; var flg = rw[6] if rw.size() > 6 else 0')
    $gdLines.Add('            var m = m_by_id.get(mid)')
    $gdLines.Add('            var raw_dmg = int(m.get("BaseDamage")) if m != null else 0')
    $gdLines.Add('            var signed_dmg = raw_dmg - 65536 if raw_dmg >= 32768 else raw_dmg')
    $gdLines.Add("            print('=== MAGIC obj=$Magic magicId=', mid, ' type=', (m.get('Type') if m != null else -1), ' costMp=', (m.get('CostMp') if m != null else -1), ' baseDmg=', raw_dmg, ' (signed=', signed_dmg, ') elem=', (m.get('Elemental') if m != null else -1), ' succ=', succ, ' use=', use_s, ' flags=', flg, ' ===')")
    $gdLines.Add('            if succ > 0:')
    $gdLines.Add("                var eam = ResourceLoader.load('res://Assets/Pal/World/EventArchive.res')")
    $gdLines.Add('                if eam != null:')
    $gdLines.Add('                    var cmds_m = JSON.parse_string(str(eam.get("EventFiles")["shared"]))["commands"]')
    $gdLines.Add('                    for k in range(succ, min(succ + 6, cmds_m.size())):')
    $gdLines.Add('                        var cm = cmds_m[k]; print("  succ[", k, "]: ", cm.get("op", ""), " ", JSON.stringify(cm))')
    $gdLines.Add('                        if str(cm.get("op", "")) == "end": break')
}

$gdLines.Add('    quit(0)')

$tmpScript = Join-Path ([IO.Path]::GetTempPath()) ("pal-inspect-" + [guid]::NewGuid().ToString('N') + '.gd')
[IO.File]::WriteAllText($tmpScript, (($gdLines -join "`n") + "`n"), [Text.UTF8Encoding]::new($false))

try {
    Invoke-WithPalEngineSerialLock -OwnerLabel 'inspect-pal-world' -RepositoryRoot $repoRoot -ScriptBlock {
        $godot = Resolve-ReadyGodotBinary -ExplicitPath $GodotPath
        $isoEnv = Get-PalIsolatedUserEnv -RepositoryRoot $repoRoot -GodotExe $godot
        $psi = [Diagnostics.ProcessStartInfo]::new()
        $psi.FileName = $godot
        $psi.WorkingDirectory = $repoRoot
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        Set-ProcessStartInfoEnvironment -StartInfo $psi -EnvMap $isoEnv
        foreach ($arg in @('--headless', '--quit', '--path', (Join-Path $repoRoot 'src/Pal.Game'), '--script', $tmpScript)) {
            [void]$psi.ArgumentList.Add($arg)
        }
        $proc = [Diagnostics.Process]::Start($psi)
        try {
            $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
            $stderrTask = $proc.StandardError.ReadToEndAsync()
            if (-not $proc.WaitForExit([Math]::Max(5, $TimeoutSeconds) * 1000)) {
                try { $proc.Kill($true) } catch {}
                throw "Inspect-PalWorld.ps1 timed out after ${TimeoutSeconds}s (Godot process killed)."
            }
            $outText = $stdoutTask.GetAwaiter().GetResult()
            $errText = $stderrTask.GetAwaiter().GetResult()
            if ($outText) { Write-Output $outText.TrimEnd() }
            if ($errText) { [Console]::Error.WriteLine($errText.TrimEnd()) }
            if ($proc.ExitCode -ne 0) {
                throw "Inspect-PalWorld.ps1 Godot exited with code $($proc.ExitCode)."
            }
        } finally {
            $proc.Dispose()
        }
    }
} finally {
    if (Test-Path -LiteralPath $tmpScript) {
        Remove-Item -LiteralPath $tmpScript -Force -ErrorAction SilentlyContinue
    }
}
