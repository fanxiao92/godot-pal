# Lightweight offline repository hygiene guard (#276, context-audit upgraded):
# 1. Verifies .gdignore-isolated directories under Godot projects contain zero stray .uid files.
# 2. Verifies relative Markdown links AND #anchor fragments across all non-reference .md files.
# 3. Verifies active docs reachability (zero orphan docs from root entrypoints when docs/ exists).
# 4. Verifies literal script references in pal.ps1 and scripts/*.ps1|*.psm1 resolve to existing files.
# 5. Verifies tests creating symbolic links do not use unguarded Directory.Delete (breaks on Linux).
# 6. Verifies .cs scripts under Godot project roots (outside .godot/bin/obj/Assets/.gdignore) have paired .cs.uid files.
# 7. Verifies zero tracked copyright/raw/extracted/Assets artifacts and zero personal user home paths.
# 8. Verifies reference/sdlpal/ is unmodified, free of build outputs, and never compiled/executed by repo projects/CI.
# 9. Verifies PowerShell scripts respect Godot process privacy (PID/Name only; no Win32_Process / CommandLine scraping).
# 10. Verifies standalone Godot .tscn observers mount Pal.Game, [TestSuite] classes declare [TestCategory],
#     export_presets.cfg & *.runsettings invariants hold, and retired legacy scripts do not return.
[CmdletBinding()]
param(
    [string]$RepositoryRoot = (Split-Path $PSScriptRoot -Parent),
    [switch]$AllDocs
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($RepositoryRoot)
$failures = [Collections.Generic.List[string]]::new()

function ConvertTo-GitHubHeadingSlug([string]$HeadingText) {
    $s = $HeadingText.Trim()
    $s = [regex]::Replace($s, '\s+#+\s*$', '')
    $s = [regex]::Replace($s, '\[([^\]]+)\]\([^)]+\)', '$1')
    $s = $s -replace '[`*_~]', ''
    $s = $s.ToLowerInvariant()
    $sb = [Text.StringBuilder]::new($s.Length)
    foreach ($ch in $s.ToCharArray()) {
        if ($ch -eq ' ') { [void]$sb.Append('-') }
        elseif ($ch -eq '-' -or $ch -eq '_' -or [char]::IsLetterOrDigit($ch)) { [void]$sb.Append($ch) }
    }
    return $sb.ToString()
}

function Get-UnfencedLines([string[]]$Lines) {
    $out = [Collections.Generic.List[string]]::new($Lines.Count)
    $inFence = $false
    $fenceChar = ''
    foreach ($line in $Lines) {
        $trimmed = $line.TrimStart()
        if ($trimmed -match '^(`{3,}|~{3,})') {
            $fc = $Matches[1][0]
            if (-not $inFence) { $inFence = $true; $fenceChar = $fc }
            elseif ($fc -eq $fenceChar) { $inFence = $false; $fenceChar = '' }
            $out.Add('')
            continue
        }
        $out.Add($(if ($inFence) { '' } else { $line }))
    }
    return $out
}

$script:HeadingSlugCache = @{}
function Get-MarkdownHeadingSlugs([string]$FilePath) {
    $key = [IO.Path]::GetFullPath($FilePath)
    if ($script:HeadingSlugCache.ContainsKey($key)) { return $script:HeadingSlugCache[$key] }
    $slugs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $counts = @{}
    foreach ($line in (Get-UnfencedLines ([IO.File]::ReadAllLines($key, [Text.Encoding]::UTF8)))) {
        if ($line -match '^\s{0,3}#{1,6}\s+(.+?)\s*$') {
            $base = ConvertTo-GitHubHeadingSlug $Matches[1]
            if ([string]::IsNullOrEmpty($base)) { continue }
            if ($counts.ContainsKey($base)) {
                $n = $counts[$base]
                $counts[$base] = $n + 1
                [void]$slugs.Add("$base-$n")
            } else {
                $counts[$base] = 1
                [void]$slugs.Add($base)
            }
        }
        foreach ($am in [regex]::Matches($line, '<a\s+(?:id|name)="([^"]+)"')) {
            [void]$slugs.Add($am.Groups[1].Value.ToLowerInvariant())
        }
    }
    $script:HeadingSlugCache[$key] = $slugs
    return $slugs
}

function Strip-FencedCodeBlocks([string]$Text) {
    return ((Get-UnfencedLines ($Text -split "\r?\n")) -join "`n")
}

# 1. No stray .uid files inside .gdignore-isolated directories under Godot projects.
foreach ($godotDir in @('src/Pal.Game', 'tests/Pal.Game.Tests')) {
    $projectRoot = Join-Path $root $godotDir
    if (-not [IO.Directory]::Exists($projectRoot)) { continue }
    foreach ($ignore in @(Get-ChildItem -LiteralPath $projectRoot -Recurse -File -Filter '.gdignore' -Force)) {
        $isolated = Split-Path $ignore.FullName -Parent
        foreach ($uid in @(Get-ChildItem -LiteralPath $isolated -Recurse -File -Filter '*.uid' -Force)) {
            $rel = [IO.Path]::GetRelativePath($root, $uid.FullName).Replace('\', '/')
            $failures.Add("[hygiene:stray-uid] Stray .uid inside .gdignore directory: $rel")
        }
    }
}

# 2. Relative Markdown links and #anchor fragments resolve across all non-reference .md files.
$docFiles = [Collections.Generic.List[string]]::new()
$reachabilityPool = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($top in @('AGENTS.md', 'ARCHITECTURE.md', 'CODING_STANDARDS.md', 'GLOSSARY.md', 'README.md', 'docs/README.md')) {
    $p = Join-Path $root $top
    if ([IO.File]::Exists($p)) {
        $full = [IO.Path]::GetFullPath($p)
        if ($full -notin $docFiles) { $docFiles.Add($full) }
        [void]$reachabilityPool.Add($full)
    }
}
if ($AllDocs) {
    $docsRoot = Join-Path $root 'docs'
    if ([IO.Directory]::Exists($docsRoot)) {
        foreach ($f in @(Get-ChildItem -LiteralPath $docsRoot -Recurse -Filter '*.md' -File)) {
            $full = [IO.Path]::GetFullPath($f.FullName)
            if ($full -notin $docFiles) { $docFiles.Add($full) }
            [void]$reachabilityPool.Add($full)
        }
    }
    $excludedDirNames = @('.git', '.godot', '.packages', '.artifacts', '.claude', 'bin', 'obj', 'node_modules', 'TestResults')
    $stack = [Collections.Generic.Stack[string]]::new()
    $stack.Push($root)
    while ($stack.Count -gt 0) {
        $curDir = $stack.Pop()
        foreach ($child in @(Get-ChildItem -LiteralPath $curDir -Force)) {
            if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
            $relChild = [IO.Path]::GetRelativePath($root, $child.FullName).Replace('\', '/')
            if ($relChild -eq 'reference/sdlpal' -or $relChild.StartsWith('reference/sdlpal/', [StringComparison]::OrdinalIgnoreCase)) { continue }
            if ($child.PSIsContainer) {
                if ($child.Name -notin $excludedDirNames) { $stack.Push($child.FullName) }
            } elseif ($child.Extension -ieq '.md') {
                $full = [IO.Path]::GetFullPath($child.FullName)
                if ($full -notin $docFiles) { $docFiles.Add($full) }
            }
        }
    }
} else {
    foreach ($sub in @('docs/agents', 'docs/adr', 'docs/testing', 'docs/design')) {
        $subDir = Join-Path $root $sub
        if ([IO.Directory]::Exists($subDir)) {
            foreach ($f in @(Get-ChildItem -LiteralPath $subDir -Filter '*.md' -File)) {
                $full = [IO.Path]::GetFullPath($f.FullName)
                if ($full -notin $docFiles) { $docFiles.Add($full) }
                [void]$reachabilityPool.Add($full)
            }
        }
    }
}

$privatePathRegex = [regex]::new('(?:[A-Za-z]:[/\\]Users[/\\](?!explicit-user\b|Public\b|<)[A-Za-z0-9._-]+|(?<![A-Za-z0-9_:])/(?:Users|home)/(?!runner\b|ubuntu\b|user\b|<)[A-Za-z0-9._-]+/)', [Text.RegularExpressions.RegexOptions]::Compiled)

$adjacency = @{}
foreach ($doc in $docFiles) {
    $dir = Split-Path $doc -Parent
    $relDoc = [IO.Path]::GetRelativePath($root, $doc).Replace('\', '/')
    $rawText = [IO.File]::ReadAllText($doc, [Text.Encoding]::UTF8)

    $privMatch = $privatePathRegex.Match($rawText)
    if ($privMatch.Success) {
        $failures.Add("[hygiene:private-path] $relDoc contains machine-specific user path '$($privMatch.Value)'")
    }

    $text = Strip-FencedCodeBlocks $rawText
    $edges = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $adjacency[$doc] = $edges

    foreach ($m in [regex]::Matches($text, '\[[^\]]+\]\(([^)\s]+)\)')) {
        $rawTarget = $m.Groups[1].Value
        if ($rawTarget -match '^(https?:|mailto:|file:|conversation:)') { continue }

        $hashIdx = $rawTarget.IndexOf('#')
        $filePart = if ($hashIdx -ge 0) { $rawTarget.Substring(0, $hashIdx) } else { $rawTarget }
        $anchorPart = if ($hashIdx -ge 0) { $rawTarget.Substring($hashIdx + 1) } else { '' }

        $resolved = $null
        if ([string]::IsNullOrEmpty($filePart)) {
            $resolved = $doc
        } else {
            $resolved = [IO.Path]::GetFullPath((Join-Path $dir $filePart))
            if (-not (Test-Path -LiteralPath $resolved)) {
                $failures.Add("[hygiene:broken-link] $relDoc -> $rawTarget")
                continue
            }
            if ([IO.File]::Exists($resolved) -and $resolved.EndsWith('.md', [StringComparison]::OrdinalIgnoreCase)) {
                [void]$edges.Add($resolved)
            }
        }

        if (-not [string]::IsNullOrEmpty($anchorPart) -and [IO.File]::Exists($resolved) -and $resolved.EndsWith('.md', [StringComparison]::OrdinalIgnoreCase)) {
            $decodedAnchor = [Uri]::UnescapeDataString($anchorPart).ToLowerInvariant()
            $slugs = Get-MarkdownHeadingSlugs $resolved
            if (-not $slugs.Contains($decodedAnchor)) {
                $failures.Add("[hygiene:broken-anchor] $relDoc -> $rawTarget (anchor '#$anchorPart' not found)")
            }
        }
    }

    if ($relDoc -ieq 'AGENTS.md') {
        foreach ($bm in [regex]::Matches($text, '`((?:docs/[^`\s]+\.md|CODING_STANDARDS\.md|ARCHITECTURE\.md|GLOSSARY\.md))`')) {
            $targetPath = $bm.Groups[1].Value
            $resolvedBacktick = [IO.Path]::GetFullPath((Join-Path $dir $targetPath))
            if (-not (Test-Path -LiteralPath $resolvedBacktick)) {
                $failures.Add("[hygiene:broken-pointer] $relDoc references missing file '$targetPath'")
            }
        }
    }
}

# 3. Orphan document reachability check (active root/docs markdown must be reachable from root entrypoints).
if ($AllDocs) {
    $visited = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $queue = [Collections.Generic.Queue[string]]::new()
    foreach ($entryRel in @('AGENTS.md', 'README.md', 'ARCHITECTURE.md', 'docs/README.md')) {
        $entryFull = [IO.Path]::GetFullPath((Join-Path $root $entryRel))
        if ([IO.File]::Exists($entryFull) -and $visited.Add($entryFull)) {
            $queue.Enqueue($entryFull)
        }
    }
    while ($queue.Count -gt 0) {
        $curr = $queue.Dequeue()
        if ($adjacency.ContainsKey($curr)) {
            foreach ($next in $adjacency[$curr]) {
                if ($visited.Add($next)) { $queue.Enqueue($next) }
            }
        }
    }

    foreach ($doc in $reachabilityPool) {
        if ($visited.Contains($doc)) { continue }
        $rel = [IO.Path]::GetRelativePath($root, $doc).Replace('\', '/')
        if ($rel -match '^docs/archive/.+/.+\.md$') { continue }
        if ($rel -match '^docs/generated/.+\.md$' -and $rel -ne 'docs/generated/capabilities-ledger.md') { continue }
        $failures.Add("[hygiene:orphan-doc] Unreachable active markdown document: $rel (link it from AGENTS.md, README.md, ARCHITECTURE.md, or docs/README.md)")
    }
}

# 4. Literal script references in pal.ps1 and scripts/*.ps1|*.psm1 resolve to existing files + process privacy + no retired scripts.
$psFiles = [Collections.Generic.List[string]]::new()
$palFile = Join-Path $root 'pal.ps1'
if ([IO.File]::Exists($palFile)) { $psFiles.Add($palFile) }
$scriptsDir = Join-Path $root 'scripts'
if ([IO.Directory]::Exists($scriptsDir)) {
    foreach ($retired in @(
        'Test-M0.ps1', 'Test-Unit.ps1', 'Test-Range.ps1', 'GameTestBatches.ps1',
        'Prepare-BattleContext.ps1', 'Prepare-BattleData.ps1', 'Prepare-GameScene.ps1', 'Prepare-StoryPackage.ps1'
    )) {
        if ([IO.File]::Exists((Join-Path $scriptsDir $retired))) {
            $failures.Add("[hygiene:retired-script] Retired script must not reappear in scripts/: $retired")
        }
    }
    foreach ($f in @(Get-ChildItem -LiteralPath $scriptsDir -Recurse -File | Where-Object { $_.Extension -in '.ps1', '.psm1' })) {
        $psFiles.Add($f.FullName)
    }
}
foreach ($psFile in $psFiles) {
    $psDir = Split-Path $psFile -Parent
    $relPs = [IO.Path]::GetRelativePath($root, $psFile).Replace('\', '/')
    $psLines = [IO.File]::ReadAllLines($psFile, [Text.Encoding]::UTF8)
    foreach ($line in $psLines) {
        if ($line.TrimStart().StartsWith('#')) { continue }
        foreach ($m in [regex]::Matches($line, "Join-Path\s+\`$PSScriptRoot\s+'([^'\$\*]+?\.(?:ps1|psm1))'")) {
            $target = $m.Groups[1].Value
            $resolved = [IO.Path]::GetFullPath((Join-Path $psDir $target))
            if (-not [IO.File]::Exists($resolved)) {
                $failures.Add("[hygiene:missing-script-ref] $relPs -> `$PSScriptRoot/$target")
            }
        }
        foreach ($m in [regex]::Matches($line, "'(scripts/[^'\$\*]+?\.(?:ps1|psm1))'")) {
            $target = $m.Groups[1].Value
            $resolved = [IO.Path]::GetFullPath((Join-Path $root $target))
            if (-not [IO.File]::Exists($resolved)) {
                $failures.Add("[hygiene:missing-script-ref] $relPs -> $target")
            }
        }
        if ($relPs -ne 'scripts/Test-RepoHygiene.ps1' -and $line -match '\b(?:Win32_Process|wmic)\b|\.\s*(?:CommandLine|ParentProcessId)\b') {
            $failures.Add("[hygiene:process-privacy] $relPs inspects external process CommandLine/ParentProcessId/Win32_Process; Godot checks may inspect PID/Name only.")
        }
    }
}

# 5. Cross-platform symlink cleanup guard.
$testsDir = Join-Path $root 'tests'
if ([IO.Directory]::Exists($testsDir)) {
    foreach ($cs in @(Get-ChildItem -LiteralPath $testsDir -Recurse -File -Filter '*.cs')) {
        if ($cs.Name -eq 'GameProjectMount.cs') { continue }
        $content = [IO.File]::ReadAllText($cs.FullName, [Text.Encoding]::UTF8)
        if ($content -match 'CreateSymbolicLink' -and $content -match 'Directory\.Delete\s*\(' -and $content -notmatch 'OperatingSystem\.IsWindows\s*\(') {
            $relCs = [IO.Path]::GetRelativePath($root, $cs.FullName).Replace('\', '/')
            $failures.Add("[hygiene:unsafe-symlink-delete] $relCs creates a symbolic link and calls Directory.Delete without OperatingSystem.IsWindows() guard; use GameProjectMount.DeleteDirectoryLink instead.")
        }
    }
}

# 6. Godot C# script .cs.uid pairing guard (outside .godot/bin/obj/Assets and .gdignore-isolated dirs).
foreach ($godotDir in @('src/Pal.Game', 'tests/Pal.Game.Tests')) {
    $projectRoot = Join-Path $root $godotDir
    if (-not [IO.Directory]::Exists($projectRoot)) { continue }
    $ignoredDirs = @(Get-ChildItem -LiteralPath $projectRoot -Recurse -File -Filter '.gdignore' -Force | ForEach-Object {
        (Split-Path $_.FullName -Parent).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    })
    foreach ($cs in @(Get-ChildItem -LiteralPath $projectRoot -Recurse -File -Filter '*.cs')) {
        $full = $cs.FullName
        if ($full -match '(?:\\|/)(?:\.godot|bin|obj|Assets)(?:\\|/)') { continue }
        $inIgnored = $false
        foreach ($ign in $ignoredDirs) {
            if ($full.StartsWith($ign, [StringComparison]::OrdinalIgnoreCase)) { $inIgnored = $true; break }
        }
        if ($inIgnored) { continue }
        if (-not [IO.File]::Exists($full + '.uid')) {
            $rel = [IO.Path]::GetRelativePath($root, $full).Replace('\', '/')
            $failures.Add("[hygiene:missing-cs-uid] Missing paired .cs.uid for Godot script: $rel (run ./pal.ps1 godot import to generate)")
        }
    }
}

# 7 & 8. Git tracked-asset isolation, private-path scan across non-test source files, and reference/sdlpal read-only isolation.
$sdlpalDir = Join-Path $root 'reference/sdlpal'
if ([IO.Directory]::Exists($sdlpalDir)) {
    foreach ($artifact in @(Get-ChildItem -LiteralPath $sdlpalDir -Recurse -File -Force | Where-Object {
        $_.Extension -in @('.o', '.obj', '.a', '.lib', '.dll', '.exe', '.so', '.dylib') -or $_.Name -ieq 'CMakeCache.txt'
    })) {
        $relArt = [IO.Path]::GetRelativePath($root, $artifact.FullName).Replace('\', '/')
        $failures.Add("[hygiene:reference-readonly] Build artifact found inside read-only reference/sdlpal: $relArt")
    }
}
if (Test-Path -LiteralPath (Join-Path $root '.git')) {
    $trackedFiles = @(& git -C $root ls-files)
    if ($LASTEXITCODE -eq 0) {
        foreach ($trk in $trackedFiles) {
            if ($trk -match '^data/raw/(?!README\.md$|\.gitkeep$).+' -or
                $trk -match '^data/extracted/' -or
                $trk -match '^src/Pal\.Game/Assets/' -or
                $trk -match '(?i)\.(?:mkf|slf|rpg|avi|ogv|pck|dmp)$' -or
                $trk -match '(?i)(?:^|/)(?:m\.msg|word\.dat)$' -or
                $trk -match '(?i)^[^/]+\.(?:png|jpg|jpeg)$') {
                $failures.Add("[hygiene:forbidden-tracked-asset] Forbidden copyright/derived/screenshot asset tracked in Git: $trk")
            }
            if ($trk -notlike 'reference/sdlpal/*' -and $trk -notmatch '\.md$' -and $trk -notlike 'tests/*' -and
                $trk -match '\.(?:cs|ps1|psm1|psd1|json|cfg|yml|yaml|ts|mjs|csproj|sln)$') {
                $fullTrk = Join-Path $root $trk
                if ([IO.File]::Exists($fullTrk)) {
                    $pm = $privatePathRegex.Match([IO.File]::ReadAllText($fullTrk, [Text.Encoding]::UTF8))
                    if ($pm.Success) {
                        $failures.Add("[hygiene:private-path] $trk contains machine-specific user path '$($pm.Value)'")
                    }
                }
            }
        }
    }
    if ([IO.Directory]::Exists($sdlpalDir)) {
        $refDirty = @(& git -C $root status --porcelain --ignored -- reference/sdlpal)
        if ($LASTEXITCODE -eq 0 -and $refDirty.Count -gt 0) {
            $failures.Add("[hygiene:reference-readonly] reference/sdlpal must remain strictly unmodified and clean: $($refDirty[0])")
        }
    }
}

foreach ($scanDir in @('src', '.github/workflows')) {
    $absScan = Join-Path $root $scanDir
    if (-not [IO.Directory]::Exists($absScan)) { continue }
    foreach ($f in @(Get-ChildItem -LiteralPath $absScan -Recurse -File | Where-Object { $_.FullName -notmatch '(?:\\|/)(?:bin|obj|\.godot)(?:\\|/)' -and $_.Extension -in @('.cs', '.csproj', '.yml', '.yaml') })) {
        $relF = [IO.Path]::GetRelativePath($root, $f.FullName).Replace('\', '/')
        $txt = [IO.File]::ReadAllText($f.FullName, [Text.Encoding]::UTF8)
        if ($f.Extension -eq '.csproj' -and $txt -match 'reference[/\\]sdlpal') {
            $failures.Add("[hygiene:reference-readonly] Project $relF must never reference reference/sdlpal")
        }
        if ($scanDir -eq '.github/workflows' -and $txt -match 'Compare-ReferenceOracle\.ps1|reference[/\\]sdlpal') {
            $failures.Add("[hygiene:reference-readonly] Workflow $relF must never invoke Compare-ReferenceOracle.ps1 or reference/sdlpal")
        }
    }
}

# 9 & 10. Standalone observer mount, [TestSuite] category, project purity, export_presets.cfg, and *.runsettings guards.
$gameProjFile = Join-Path $root 'src/Pal.Game/Pal.Game.csproj'
if ([IO.File]::Exists($gameProjFile)) {
    $gpText = [IO.File]::ReadAllText($gameProjFile, [Text.Encoding]::UTF8)
    if ($gpText -match '(?i)gdUnit4|Microsoft\.NET\.Test\.Sdk|\bxunit\b') {
        $failures.Add("[hygiene:project-purity] src/Pal.Game/Pal.Game.csproj must not reference test SDKs or GdUnit4/xUnit")
    }
}
$gameTestsRoot = Join-Path $root 'tests/Pal.Game.Tests'
if ([IO.Directory]::Exists($gameTestsRoot)) {
    $gtProj = Join-Path $gameTestsRoot 'Pal.Game.Tests.csproj'
    if ([IO.File]::Exists($gtProj)) {
        $gtText = [IO.File]::ReadAllText($gtProj, [Text.Encoding]::UTF8)
        if ($gtText -match '(?i)PackageReference\s+Include="(?:OpenAI|Anthropic|Azure\.AI|Google\.GenAI)') {
            $failures.Add("[hygiene:project-purity] tests/Pal.Game.Tests/Pal.Game.Tests.csproj must not couple cloud AI SDK packages")
        }
    }
    foreach ($tscn in @(Get-ChildItem -LiteralPath $gameTestsRoot -Recurse -File -Filter '*.tscn' | Where-Object { $_.FullName -notmatch '(?:\\|/)(?:\.godot|bin|obj|Assets)(?:\\|/)' })) {
        $tscnText = [IO.File]::ReadAllText($tscn.FullName, [Text.Encoding]::UTF8)
        if ($tscnText -match '\[ext_resource\s+type="Script"\s+path="res://(Tests/[^"]+\.cs)"\s+id="1"\]') {
            $scriptRel = $Matches[1]
            $scriptFull = Join-Path $gameTestsRoot ($scriptRel.Replace('/', [IO.Path]::DirectorySeparatorChar))
            if (-not [IO.File]::Exists($scriptFull) -or ([IO.File]::ReadAllText($scriptFull, [Text.Encoding]::UTF8)) -notmatch 'GameProjectMount\.EnsureMounted\s*\(') {
                $relTscn = [IO.Path]::GetRelativePath($root, $tscn.FullName).Replace('\', '/')
                $failures.Add("[hygiene:observer-mount] Standalone observer scene $relTscn ($scriptRel) must call GameProjectMount.EnsureMounted()")
            }
        }
    }
    $suitesDir = Join-Path $gameTestsRoot 'Tests'
    if ([IO.Directory]::Exists($suitesDir)) {
        foreach ($suiteCs in @(Get-ChildItem -LiteralPath $suitesDir -Recurse -File -Filter '*Tests.cs')) {
            $sTxt = [IO.File]::ReadAllText($suiteCs.FullName, [Text.Encoding]::UTF8)
            if ($sTxt -match '\[TestSuite\b' -and $sTxt -notmatch '\[TestCategory\s*\(') {
                $relSuite = [IO.Path]::GetRelativePath($root, $suiteCs.FullName).Replace('\', '/')
                $failures.Add("[hygiene:game-test-category] [TestSuite] file $relSuite must declare an explicit [TestCategory(...)]")
            }
        }
    }
}

$exportCfg = Join-Path $root 'src/Pal.Game/export_presets.cfg'
if ([IO.File]::Exists($exportCfg)) {
    $cfgTxt = [IO.File]::ReadAllText($exportCfg, [Text.Encoding]::UTF8)
    if ($cfgTxt -notmatch 'export_path=""' -or
        $cfgTxt -notmatch 'binary_format/embed_pck=false' -or
        $cfgTxt -notmatch 'codesign/enable=false' -or
        $cfgTxt -notmatch 'exclude_filter="Assets/\*, Editor/\*, Samples/\*, gdunit4_testadapter_v5/\*"' -or
        $cfgTxt -match '[A-Za-z]:[/\\]') {
        $failures.Add('[hygiene:export-presets] src/Pal.Game/export_presets.cfg violated shell-only export preset or zero-local-path invariant')
    }
}

foreach ($rsRel in @('tests/unit.runsettings', 'tests/Pal.Game.Tests/game.runsettings', 'tests/Pal.Game.Tests/e2e-gpu.runsettings')) {
    $rsFull = Join-Path $root $rsRel
    if (-not [IO.File]::Exists($rsFull)) { continue }
    $rsTxt = [IO.File]::ReadAllText($rsFull, [Text.Encoding]::UTF8)
    if ($rsTxt -notmatch '<TreatNoTestsAsError>\s*true\s*</TreatNoTestsAsError>') {
        $failures.Add("[hygiene:runsettings-strict] $rsRel must keep <TreatNoTestsAsError>true</TreatNoTestsAsError>")
    }
    if ($rsRel -eq 'tests/unit.runsettings' -and $rsTxt -notmatch '<FailSkips>\s*true\s*</FailSkips>') {
        $failures.Add("[hygiene:runsettings-strict] $rsRel must keep <FailSkips>true</FailSkips>")
    }
}

# 11. Zero UTF-8 BOM on tracked source/script/config/doc files outside reference/sdlpal/.
$bomTrackedFiles = @(git -C $root ls-files 2>$null)
if ($LASTEXITCODE -eq 0) {
    foreach ($relPath in $bomTrackedFiles) {
        if ($relPath -match '^reference/sdlpal/') { continue }
        if ($relPath -notmatch '\.(cs|ps1|psm1|ts|mjs|json|md)$') { continue }
        $fullPath = Join-Path $root ($relPath.Replace('/', [IO.Path]::DirectorySeparatorChar))
        if (-not [IO.File]::Exists($fullPath)) { continue }
        $bytes = [IO.File]::ReadAllBytes($fullPath)
        if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
            $failures.Add("[hygiene:utf8-no-bom] UTF-8 BOM is forbidden on tracked text file: $relPath")
        }
    }
}

# 12. E2E YAML contract & LF guard (prevents CRLF drift, schema typos, and silent ContinueGame/Lost stalls).
$e2eScenariosDir = Join-Path $root 'tests/Pal.Game.Tests/E2E/Scenarios'
if ([IO.Directory]::Exists($e2eScenariosDir)) {
    foreach ($yaml in @(Get-ChildItem -LiteralPath $e2eScenariosDir -File -Filter '*.yaml')) {
        $relYaml = [IO.Path]::GetRelativePath($root, $yaml.FullName).Replace('\', '/')
        $rawBytes = [IO.File]::ReadAllBytes($yaml.FullName)
        if ($rawBytes -contains 13) {
            $failures.Add("[hygiene:e2e-yaml-crlf] $relYaml contains CRLF line endings; normalize to LF per .editorconfig.")
        }
        $lines = [IO.File]::ReadAllLines($yaml.FullName, [Text.Encoding]::UTF8)
        $stepAction = $null
        $stepLine = 0
        $stepIndent = -1
        $stepBattleGoal = $null
        $stepHasWonCondition = $false
        $stepHasBattleActiveCondition = $false
        $stepAutoBattle = $false
        $flushStep = {
            if ($null -eq $stepAction) { return }
            if ($stepAction -ieq 'solver_battle') {
                $failures.Add("[hygiene:e2e-yaml-schema] ${relYaml}:$stepLine unknown action 'solver_battle'; use 'world_battle_rounds'.")
            }
            if (($stepAction -ieq 'world_battle_rounds' -or $stepAction -ieq 'battle_attack_rounds') -and
                $stepHasWonCondition -and ($stepBattleGoal -ine 'win')) {
                $goalText = if ([string]::IsNullOrWhiteSpace($stepBattleGoal)) { '<default>' } else { $stepBattleGoal }
                $failures.Add("[hygiene:e2e-battle-goal] ${relYaml}:$stepLine '$stepAction' requires lastOutcome == Won without 'battleGoal: win' (got '$goalText').")
            }
            if ($stepAction -ieq 'walk_to' -and $stepAutoBattle -and [string]::IsNullOrWhiteSpace($stepBattleGoal)) {
                $failures.Add("[hygiene:e2e-battle-goal] ${relYaml}:$stepLine 'walk_to' sets 'autoBattleOnEncounter: true' without an explicit 'battleGoal' (e.g. 'win-or-escape').")
            }
            if ($stepAction -ieq 'walk_to' -and $stepAutoBattle -and $stepHasBattleActiveCondition) {
                $failures.Add("[hygiene:e2e-walk-battle-deadlock] ${relYaml}:$stepLine 'walk_to' sets 'autoBattleOnEncounter: true' with 'worldBattle.active'/'battle.active' in condition (skips auto-battle solver and deadlocks).")
            }
        }
        for ($li = 0; $li -lt $lines.Count; $li++) {
            $raw = $lines[$li]
            if ($raw -match '^\s*#' -or [string]::IsNullOrWhiteSpace($raw)) { continue }
            if ($raw -match '\bparty\.memberCount\b') {
                $failures.Add("[hygiene:e2e-yaml-schema] ${relYaml}:$($li + 1) uses 'party.memberCount'; use 'party.count'.")
            }
            if ($raw -match '^(\s*)-\s+action:\s*([A-Za-z0-9_]+)\s*$') {
                & $flushStep
                $stepIndent = $Matches[1].Length
                $stepAction = $Matches[2]
                $stepLine = $li + 1
                $stepBattleGoal = $null
                $stepHasWonCondition = $false
                $stepHasBattleActiveCondition = $false
                $stepAutoBattle = $false
                continue
            }
            if ($null -ne $stepAction) {
                $currIndent = ($raw -replace '^(\s*).*$', '$1').Length
                if ($currIndent -le $stepIndent) {
                    & $flushStep
                    $stepAction = $null
                    continue
                }
                if ($raw -match '^\s*battleGoal:\s*"?([A-Za-z0-9_-]+)"?\s*(?:#.*)?$') {
                    $stepBattleGoal = $Matches[1]
                } elseif ($raw -match '^\s*condition:\s*.*\b(?:worldBattle|battle)\.lastOutcome\s*==\s*Won\b') {
                    $stepHasWonCondition = $true
                } elseif ($raw -match '^\s*condition:\s*.*\b(?:worldBattle|battle)\.active\b') {
                    $stepHasBattleActiveCondition = $true
                } elseif ($raw -match '^\s*autoBattleOnEncounter:\s*true\b') {
                    $stepAutoBattle = $true
                }
            }
        }
        & $flushStep
    }
}

# 13. Retired legacy directories and retired contract literals must never return (M15-5 #458).
foreach ($retiredDir in @('samples', 'src/Pal.Game/Samples', 'src/Pal.Core/Legacy', 'tests/Pal.Game.Tests/Tests/Fixtures')) {
    $retiredFull = Join-Path $root ($retiredDir.Replace('/', [IO.Path]::DirectorySeparatorChar))
    if ([IO.Directory]::Exists($retiredFull) -or [IO.File]::Exists($retiredFull)) {
        $failures.Add("[hygiene:retired-dir] Retired directory must not reappear: $retiredDir")
    }
}

$retiredLiterals = @('Assets/T3Real', 'IncludeLegacySlices', 'MountNativeImports', '--story-profile', '--dynamic-profile', '--world-manifest', 'assets prepare')
$retiredLiteralRegex = [regex]::new((($retiredLiterals | ForEach-Object { [regex]::Escape($_) }) -join '|'), [Text.RegularExpressions.RegexOptions]::Compiled)
$literalScanExts = @('.cs', '.ps1', '.psm1', '.psd1', '.yaml', '.yml', '.json', '.gd', '.tscn', '.tres', '.cfg', '.csproj', '.md')
$literalScanFiles = [Collections.Generic.List[string]]::new()
if ([IO.File]::Exists($palFile)) { $literalScanFiles.Add($palFile) }
foreach ($scanRootRel in @('src', 'tests', 'scripts', 'tools', '.agents/skills')) {
    $scanRootAbs = Join-Path $root $scanRootRel
    if (-not [IO.Directory]::Exists($scanRootAbs)) { continue }
    foreach ($f in @(Get-ChildItem -LiteralPath $scanRootAbs -Recurse -File | Where-Object {
        $_.Extension -in $literalScanExts -and $_.FullName -notmatch '(?:\\|/)(?:bin|obj|\.godot|\.artifacts|TestResults)(?:\\|/)'
    })) {
        $literalScanFiles.Add($f.FullName)
    }
}
foreach ($litFile in $literalScanFiles) {
    $relLit = [IO.Path]::GetRelativePath($root, $litFile).Replace('\', '/')
    if ($relLit -in @('scripts/Test-RepoHygiene.ps1', 'tests/RepoHygiene.Tests.ps1')) { continue }
    $litText = [IO.File]::ReadAllText($litFile, [Text.Encoding]::UTF8)
    foreach ($lm in $retiredLiteralRegex.Matches($litText)) {
        if ($relLit -eq 'tests/PalFrontDoor.Tests.ps1' -and $lm.Value -eq 'assets prepare') { continue }
        $failures.Add("[hygiene:retired-literal] $relLit references retired M15 contract literal '$($lm.Value)'")
        break
    }
}

if ($failures.Count -gt 0) {
    foreach ($line in $failures) { [Console]::Error.WriteLine($line) }
    exit 1
}

Write-Output "PASS repo-hygiene: checked $($docFiles.Count) markdown files, $($psFiles.Count) script files, Godot .cs.uid pairs, and all .gdignore/asset/privacy/config guards."
exit 0
