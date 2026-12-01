# Explicit offline extract-world -> Godot native world resources (fixed 3-process batch pipeline).
# Process 1: validate bundle & copy deduplicated PNGs.
# Process 2: single `godot --headless --editor --import`.
# Process 3: single batch write of deduplicated .tres resources + WorldManifest.tres (zero .tscn / .json).
# Manual argument parsing keeps all argument errors non-interactive and consistently exit 2.
$ErrorActionPreference = 'Stop'
$options = @{}
for ($i = 0; $i -lt $args.Count; $i += 2) {
    $key = [string]$args[$i]
    if ($key -notin @('-InputPath', '-OutputPath', '-EventsPath', '-GodotPath', '-TimeoutSeconds') -or
        $options.ContainsKey($key) -or $i + 1 -ge $args.Count -or [string]::IsNullOrWhiteSpace([string]$args[$i + 1]) -or
        ([string]$args[$i + 1]).StartsWith('-')) {
        [Console]::Error.WriteLine('Prepare-World argument error: expected unique -InputPath/-OutputPath and optional -EventsPath/-GodotPath/-TimeoutSeconds, each with a value.')
        exit 2
    }
    $options[$key] = [string]$args[$i + 1]
}
if (-not $options.ContainsKey('-InputPath') -or -not $options.ContainsKey('-OutputPath')) {
    [Console]::Error.WriteLine('Prepare-World argument error: -InputPath and -OutputPath are required.')
    exit 2
}
$timeout = 120
if ($options.ContainsKey('-TimeoutSeconds') -and (-not [int]::TryParse($options['-TimeoutSeconds'], [ref]$timeout) -or $timeout -lt 1 -or $timeout -gt 3600)) {
    [Console]::Error.WriteLine('Prepare-World argument error: -TimeoutSeconds must be 1..3600.')
    exit 2
}
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../src/Pal.Game'))
$comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
function Test-Inside([string]$Child, [string]$Parent) {
    return $Child.Equals($Parent, $comparison) -or $Child.StartsWith($Parent.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar, $comparison)
}
function Assert-NoLink([string]$Path) {
    $cursor = $Path
    while ($cursor) {
        try { $attributes = [IO.File]::GetAttributes($cursor) }
        catch [IO.FileNotFoundException] { $attributes = 0 }
        catch [IO.DirectoryNotFoundException] { $attributes = 0 }
        if ($attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Link/reparse point is not allowed: $cursor" }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
}
function Assert-TreeNoLink([string]$Directory) {
    foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($Directory)) {
        $attributes = [IO.File]::GetAttributes($entry)
        if ($attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Package contains a link/reparse point: $entry" }
        if ($attributes -band [IO.FileAttributes]::Directory) { Assert-TreeNoLink $entry }
    }
}
function Invoke-Checked([string]$File, [string[]]$Arguments, [string]$Marker) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $File; $info.WorkingDirectory = $project; $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $info.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::new(); $process.StartInfo = $info
    try {
        $null = $process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($timeout * 1000)) {
            $process.Kill($true); $process.WaitForExit()
            throw "Preparation process timed out after $timeout seconds (process tree killed)."
        }
        $text = $stdout.GetAwaiter().GetResult() + "`n" + $stderr.GetAwaiter().GetResult()
        $plain = $text -replace '\x1B\[[0-?]*[ -/]*[@-~]', ''
        if ($process.ExitCode -ne 0 -or $plain -match '(?im)^\s*(ERROR:|SCRIPT ERROR:|Unhandled exception|.*\berror (MSB|NU|CS)\d+)') {
            throw "Preparation process failed (exit $($process.ExitCode)):`n$plain"
        }
        if ($Marker -and -not $plain.Contains($Marker)) {
            throw "Preparation process did not confirm $Marker`n$plain"
        }
    } finally { $process.Dispose() }
}
try {
    $inputRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($options['-InputPath']))
    $outputRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($options['-OutputPath']))
    $assets = [IO.Path]::GetFullPath((Join-Path $project 'Assets'))
    if (-not (Test-Inside $outputRoot $assets)) { throw 'OutputPath must be the project Assets directory or a directory inside it.' }
    if ((Test-Inside $outputRoot $inputRoot) -or (Test-Inside $inputRoot $outputRoot)) { throw 'InputPath and OutputPath must not overlap in either direction.' }
    if (Test-Inside $inputRoot $project) { throw 'InputPath must be outside src/Pal.Game; Godot project import must not modify the source package.' }
    Assert-NoLink $inputRoot; Assert-NoLink $outputRoot
    if (-not [IO.Directory]::Exists($inputRoot)) { throw 'InputPath must be an existing complete world package directory.' }
    Assert-TreeNoLink $inputRoot
    if ([IO.File]::Exists($outputRoot)) { throw 'OutputPath is an existing file.' }
    if ([IO.Directory]::Exists($outputRoot) -and @([IO.Directory]::EnumerateFileSystemEntries($outputRoot)).Count -ne 0) {
        throw 'OutputPath must be new or empty; no overwrite is supported.'
    }
    $eventsRoot = $null
    if ($options.ContainsKey('-EventsPath')) {
        $eventsRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($options['-EventsPath']))
        if (Test-Inside $eventsRoot $project) { throw 'EventsPath must be outside src/Pal.Game.' }
        if ((Test-Inside $eventsRoot $outputRoot) -or (Test-Inside $outputRoot $eventsRoot) -or
            (Test-Inside $eventsRoot $inputRoot) -or (Test-Inside $inputRoot $eventsRoot)) {
            throw 'EventsPath must not overlap InputPath or OutputPath.'
        }
        Assert-NoLink $eventsRoot
        if (-not [IO.Directory]::Exists($eventsRoot)) { throw 'EventsPath must be an existing modern events directory.' }
        Assert-TreeNoLink $eventsRoot
    }
    $processes = @(Get-Process -Name 'godot*' -ErrorAction SilentlyContinue | Select-Object Id, ProcessName)
    if ($processes.Count) {
        $processes | Format-Table | Out-String | Write-Host
        throw 'Godot process already exists; stop and confirm ownership.'
    }
    $godot = $options['-GodotPath']
    if (-not $godot) { $godot = $env:GODOT_BIN }
    if (-not $godot) { $godot = (Get-Command godot -ErrorAction Stop).Source }
    $godot = (Get-Command $godot -ErrorAction Stop).Source
    Invoke-Checked $godot @('--version') '4.7.2.stable.mono.official.ed1daf0bf'
    if ($env:PAL_PREPARE_SKIP_BUILD -ne '1') {
        Invoke-Checked 'dotnet' @('build', (Join-Path $project 'Pal.Game.csproj'), '--disable-build-servers', '--nologo', '--verbosity', 'quiet') ''
    }
    $common = @('--headless', '--path', $project, 'res://Editor/PrepareWorld.tscn', '--', '--world-input', $inputRoot, '--world-output', $outputRoot)
    if ($null -ne $eventsRoot) { $common += @('--world-events', $eventsRoot) }
    # Process 1: validate bundle and copy deduplicated PNGs.
    Invoke-Checked $godot ($common + @('--world-phase', 'textures')) 'PAL_PREPARE_WORLD_TEXTURES'
    # Process 2: single Godot headless editor import pass for all copied PNGs.
    Invoke-Checked $godot @('--headless', '--path', $project, '--editor', '--import') ''
    Assert-NoLink $inputRoot; Assert-NoLink $outputRoot; Assert-TreeNoLink $inputRoot; Assert-TreeNoLink $outputRoot
    if ($null -ne $eventsRoot) { Assert-NoLink $eventsRoot; Assert-TreeNoLink $eventsRoot }
    # Process 3: single batch write of all native .tres resources + WorldManifest.tres.
    Invoke-Checked $godot ($common + @('--world-phase', 'resources')) 'PAL_PREPARE_WORLD_NATIVE'
    Write-Host 'Prepared native Godot world: WorldManifest.tres'
    exit 0
} catch {
    [Console]::Error.WriteLine("Prepare-World failed: $($_.Exception.Message)`nA failed import may leave incomplete output; it is not automatically cleared or rolled back.")
    exit 1
}
