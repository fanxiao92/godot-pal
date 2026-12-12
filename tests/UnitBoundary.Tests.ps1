# Offline public-command regression; artificial UTF-8 projects only, no SDK/engine required.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$command = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../scripts/Test-UnitBoundary.ps1'))
$root = Join-Path ([IO.Path]::GetTempPath()) ('unit 边界 godot-pal ' + [guid]::NewGuid().ToString('N'))
$hostPath = (Get-Process -Id $PID).Path
$count = 0
function Put([string]$Relative, [string]$Text) {
    $path = Join-Path $root $Relative
    [IO.Directory]::CreateDirectory((Split-Path $path -Parent)) | Out-Null
    [IO.File]::WriteAllText($path, $Text, [Text.UTF8Encoding]::new($false))
}
function Reset-Fixture {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
    Put 'src/Pal.Core/Pal.Core.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>'
    Put 'tools/Pal.Extract/Pal.Extract.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>'
    Put 'tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include="../../src/Pal.Core/Pal.Core.csproj" /><PackageReference Include="coverlet.collector" Version="6.0.4" /></ItemGroup></Project>'
    Put 'tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include="../../tools/Pal.Extract/Pal.Extract.csproj" /><Compile Include="../Pal.Extract.Tests/Fixtures/Yj2TestData.cs" Link="Fixtures/Yj2TestData.cs" /></ItemGroup></Project>'
    Put 'tests/Pal.Core.UnitTests/人工 Tests.cs' 'using System.IO; class Pure { string 中文 = "File.ReadAllText 不是调用"; /* Directory.CreateDirectory */ }'
    Put 'tests/Pal.Extract.UnitTests/PngTests.cs' 'using System.IO; using System.IO.Compression; class Png { void Read() { using var m = new MemoryStream(); using var r = new BinaryReader(m); using var z = new ZLibStream(m, CompressionMode.Decompress); } }'
    Put 'tests/Pal.Extract.Tests/Fixtures/Yj2TestData.cs' 'class Yj2TestData { static byte[] Data() => new byte[] { 1, 2 }; }'
    Put 'tools/Pal.Extract/Program.cs' 'class Program { static void Main() { System.IO.File.ReadAllText("production I/O is not a unit fixture"); } }'
    Put 'NuGet.Config' '<configuration><packageSources><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>'
    Put 'pal.ps1' '# approved front-door entry'
    Put 'src/Pal.BattleSolver/Pal.BattleSolver.csproj' '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="../Pal.Core/Pal.Core.csproj" /><PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4" /><AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" /></ItemGroup></Project>'
    Put 'tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include="../../src/Pal.BattleSolver/Pal.BattleSolver.csproj" /><PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4" /><AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" /><Compile Include="../Fixtures/SolverBattleFixture.cs" Link="SolverBattleFixture.cs" /></ItemGroup></Project>'
    Put 'tests/Pal.BattleSolver.UnitTests/SolverTests.cs' 'class SolverTests { int Result = 1; }'
    Put 'tests/Fixtures/SolverBattleFixture.cs' 'class SolverBattleFixture { int[] State = new int[] { 1 }; }'
}
function Check([string]$Name, [int]$Exit, [string]$Diagnostic, [string[]]$Selection = @('core', 'cli-unit', 'solver')) {
    # -Command argument transport permits explicit empty arrays, unlike native -File string[] binding.
    $escapedCommand = $command.Replace("'", "''")
    $escapedRoot = $root.Replace("'", "''")
    $literal = (@($Selection | ForEach-Object { "'" + $_.Replace("'", "''") + "'" }) -join ',')
    $invocation = "& '$escapedCommand' -RepositoryRoot '$escapedRoot' -Project @($literal)"
    Push-Location ([IO.Path]::GetTempPath())
    try {
        $output = (& $hostPath -NoProfile -Command $invocation 2>&1 | Out-String)
        $actual = $LASTEXITCODE
    } finally { Pop-Location }
    if ($actual -ne $Exit -or $output -notmatch [regex]::Escape($Diagnostic)) {
        throw "${Name}: expected exit $Exit / $Diagnostic; got exit $actual / $output"
    }
    $script:count++
    Write-Host "PASS $Name (exit $actual; $Diagnostic)"
    Write-Host ($output.TrimEnd())
}
try {
    Reset-Fixture
    Check 'solver permits only Core and mounts the pure symbol table' 0 'PASS unit-boundary: solver' @('solver')
    $defaultOutput = (& $hostPath -NoProfile -NonInteractive -File $command -RepositoryRoot $root 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0 -or $defaultOutput -notmatch 'PASS unit-boundary: solver') { throw 'Default unit-boundary selection must include solver.' }
    $count++
    foreach ($bad in @('', '<ProjectReference Include="../Pal.Core/Pal.Core.csproj" /><ProjectReference Include="../Pal.Core/Pal.Core.csproj" />', '<ProjectReference Include="../Pal.Game/Pal.Game.csproj" />')) {
        Reset-Fixture
        Put 'src/Pal.BattleSolver/Pal.BattleSolver.csproj' "<Project Sdk=`"Microsoft.NET.Sdk`"><ItemGroup>$bad<PackageReference Include=`"Microsoft.CodeAnalysis.BannedApiAnalyzers`" Version=`"3.3.4`" /><AdditionalFiles Include=`"../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt`" /></ItemGroup></Project>"
        Check 'solver missing, duplicate or forbidden production reference rejected' 1 '[boundary:project-reference]' @('solver')
    }
    foreach ($relative in @('src/Pal.BattleSolver/Pal.BattleSolver.csproj', 'tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj')) {
        foreach ($remove in @('AdditionalFiles', 'PackageReference')) {
            Reset-Fixture
            $projectPath = Join-Path $root $relative
            [xml]$projectXml = Get-Content -Raw -LiteralPath $projectPath
            foreach ($node in @($projectXml.SelectNodes("//$remove"))) { [void]$node.ParentNode.RemoveChild($node) }
            $projectXml.Save($projectPath)
            Check "solver $relative missing $remove rejected" 1 '[boundary:pure-symbols]' @('solver')
        }
    }
    Reset-Fixture
    Put 'tests/Fixtures/SolverBattleFixture.cs' 'class SolverBattleFixture { string Leak = File.ReadAllText("fixture"); }'
    Check 'solver explicitly shared fixture is inspected' 1 '[boundary:source-forbidden]' @('solver')
    Reset-Fixture
    Put 'tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include="../../src/Pal.Core/Pal.Core.csproj" /><Compile Include="../Fixtures/BattleSessionTestDriver.cs" Link="BattleSessionTestDriver.cs" /></ItemGroup></Project>'
    Put 'tests/Fixtures/BattleSessionTestDriver.cs' 'class BattleSessionTestDriver { int[] State = new int[] { 1 }; }'
    Check 'pure battle session explicitly shared driver is accepted' 0 'PASS unit-boundary: core' @('core')
    Put 'tests/Fixtures/BattleSessionTestDriver.cs' 'class BattleSessionTestDriver { string Leak = File.ReadAllText("fixture"); }'
    Check 'battle session explicitly shared driver is inspected' 1 '[boundary:source-forbidden]' @('core')
    Reset-Fixture
    Check 'pure projects / Chinese and spaces / foreign cwd / production Exe I/O allowed' 0 'PASS unit-boundary: cli-unit'
    Put '.packages/gdunit/cached.nupkg' 'artificial cache bytes: File.ReadAllText is not a unit compilation source'
    Put '.artifacts/pal/run/run-summary.json' '{"status":"passed"}'
    $cachePath = Join-Path $root '.packages/gdunit/cached.nupkg'
    $cacheBefore = [Convert]::ToBase64String([IO.File]::ReadAllBytes($cachePath))
    Check 'approved local package cache coexists with pure projects' 0 'PASS unit-boundary: cli-unit'
    if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($cachePath)) -cne $cacheBefore) { throw 'Source inspection changed package cache bytes.' }
    Reset-Fixture
    Put '.packages' 'a file cannot impersonate the approved cache directory'
    Check 'package cache root-file spoof rejected' 1 '[boundary:root-files] Unexpected root file: .packages'
    Reset-Fixture
    Put '_pb2.py' '# one-off patch helper accidentally committed at the fixture root'
    Check 'unexpected root file rejected (stray helper script)' 1 "[boundary:root-files] Unexpected root file: _pb2.py"
    Reset-Fixture
    [IO.Directory]::CreateDirectory((Join-Path $root 'scratch')) | Out-Null
    Check 'unexpected root directory rejected' 1 '[boundary:root-files] Unexpected root directory: scratch'
    Reset-Fixture
    [IO.Directory]::CreateDirectory((Join-Path $root 'samples')) | Out-Null
    Check 'retired samples root directory rejected' 1 '[boundary:root-files] Unexpected root directory: samples'
    Reset-Fixture
    $caseFailures = [Collections.Generic.List[string]]::new()
    Put 'tests/forbidden.cs' 'class Forbidden { static string Leak = File.ReadAllText("outside unit sources"); }'
    Put 'tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include="../../src/Pal.Core/Pal.Core.csproj" /><compile Include="../forbidden.cs" Link="Leak.cs" /></ItemGroup></Project>'
    try { Check 'noncanonical compile cannot bypass explicit helper selection' 1 '[boundary:project-shape]' } catch { $caseFailures.Add($_.Exception.Message); Write-Host $_.Exception.Message }
    Reset-Fixture
    Put 'tools/Pal.Extract/Pal.Extract.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><projectreference Include="../../src/Pal.Game/Pal.Game.csproj" /></ItemGroup></Project>'
    try { Check 'noncanonical production projectreference cannot hide dependency' 1 '[boundary:project-shape]' } catch { $caseFailures.Add($_.Exception.Message); Write-Host $_.Exception.Message }
    if ($caseFailures.Count) { throw ($caseFailures -join "`n") }
    Reset-Fixture
    Put 'tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include="../Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj" /></ItemGroup></Project>'
    Check 'integration reference rejected' 1 '[boundary:project-reference]'
    foreach ($include in @('../Pal.Prepare.Tests/Pal.Prepare.Tests.csproj', '../../src/Pal.Game/Pal.Game.csproj')) {
        Reset-Fixture
        Put 'src/Pal.Core/Pal.Core.csproj' "<Project Sdk=`"Microsoft.NET.Sdk`"><ItemGroup><ProjectReference Include=`"$include`" /></ItemGroup></Project>"
        Check "transitive dependency $include rejected" 1 '[boundary:project-reference]'
    }
    foreach ($task in @('<Copy SourceFiles="a" DestinationFolder="cli" />', '<Exec Command="echo 部署" />')) {
        Reset-Fixture
        Put 'tools/Pal.Extract/Pal.Extract.csproj' "<Project Sdk=`"Microsoft.NET.Sdk`"><Target Name=`"Deploy`" AfterTargets=`"Build`">$task</Target></Project>"
        Check "transitive build deployment $task rejected" 1 '[boundary:build-target]'
    }
    foreach ($source in @(
        'class C { C() { File.ReadAllText("constructor"); } }',
        'class C { static string x = Directory.GetCurrentDirectory(); }',
        'class C { [CaseSensitiveFileSystemFact] void Test() {} }',
        'class C { static object Data => File.ReadAllBytes("provider"); }',
        'class C { static object Data() { return new ProcessStartInfo(); } }',
        'class C { CliProcess helper; }',
        'class C { DirectoryLinkFixture helper; }',
        'class C { MkfFixture helper; }'
    )) {
        Reset-Fixture
        Put 'tests/Pal.Core.UnitTests/人工 Tests.cs' $source
        Check "whole-source side effect rejected: $source" 1 '[boundary:source-forbidden]'
    }
    Reset-Fixture
    Put 'tests/Pal.Extract.Tests/Fixtures/Yj2TestData.cs' 'class Yj2TestData { static string Leak = File.ReadAllText("linked initializer"); }'
    Check 'explicit linked source inspected' 1 '[boundary:source-forbidden]'
    Reset-Fixture
    Check 'empty selection rejected' 1 '[boundary:selection]' @()
    Check 'unknown selection rejected' 1 '[boundary:selection]' @('integration')
    Check 'empty name rejected' 1 '[boundary:selection]' @('')
    Check 'duplicate selection rejected' 1 '[boundary:selection]' @('core', 'core')
    Remove-Item -LiteralPath (Join-Path $root 'tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj')
    Check 'missing applicable project rejected' 1 '[boundary:project-missing]'
    Reset-Fixture
    Remove-Item -LiteralPath (Join-Path $root 'tests/Pal.Core.UnitTests/人工 Tests.cs')
    Check 'empty source selection rejected' 1 '[boundary:source-selection]'
    Reset-Fixture
    Check 'normal invocation after deterministic failures remains clean' 0 'PASS unit-boundary: cli-unit'
    Check 'explicit single Core selection' 0 'PASS unit-boundary: core' @('core')
    foreach ($xml in @(
        '<Project Sdk="Godot.NET.Sdk/4.7.2" />',
        '<Project Sdk="Microsoft.NET.Sdk"><Import Project="heavy.targets" /></Project>',
        '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="gdUnit4.api" Version="1" /></ItemGroup></Project>',
        '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Reference Include="Pal.Extract.IntegrationTests" /></ItemGroup></Project>',
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><PostBuildEvent>echo 部署</PostBuildEvent></PropertyGroup></Project>',
        '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><None Include="cli.exe" CopyToOutputDirectory="Always" /></ItemGroup></Project>',
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup Condition="true"><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>'
    )) {
        Reset-Fixture
        Put 'tools/Pal.Extract/Pal.Extract.csproj' $xml
        Check "unsupported/heavy project shape rejected: $xml" 1 '[boundary:project-shape]'
    }
    Reset-Fixture
    Put 'Directory.Build.targets' '<Project><Target Name="Hidden"><Exec Command="echo deployment" /></Target></Project>'
    Check 'root-level build import rejected by the root allowlist' 1 '[boundary:root-files] Unexpected root file: Directory.Build.targets'
    Reset-Fixture
    Put 'src/Directory.Build.targets' '<Project><Target Name="Hidden"><Exec Command="echo deployment" /></Target></Project>'
    Check 'implicit repository build import rejected' 1 '[boundary:project-shape]'
    Reset-Fixture
    Put 'tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj' '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="../../src/Pal.Core/Pal.Core.csproj" /></ItemGroup></Project>'
    Check 'missing test identity rejected' 1 '[boundary:test-project]'
    Reset-Fixture
    Put 'tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include="../../tools/Pal.Extract/Pal.Extract.csproj" /><Compile Include="../Pal.Extract.Tests/**/*.cs" /></ItemGroup></Project>'
    Check 'wildcard shared source rejected' 1 '[boundary:source-selection]'
    Reset-Fixture
    Put 'tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include="../../tools/Pal.Extract/Pal.Extract.csproj" /><Compile Include="../Pal.Extract.IntegrationTests/CliProcess.cs" Link="Helper.cs" /></ItemGroup></Project>'
    Put 'tests/Pal.Extract.IntegrationTests/CliProcess.cs' '// Even an empty prohibited helper file must not be shared.'
    Check 'prohibited helper source link rejected' 1 '[boundary:source-selection]'
    Reset-Fixture
    Put 'tests/Pal.Core.UnitTests/人工 Tests.cs' 'class C { string Pure = """"safe""""; string Leak = File.ReadAllText("初始化"); }'
    Check 'raw-string delimiter must not hide subsequent initializer / UTF-8 diagnostic path' 1 '人工 Tests.cs:1 forbidden unit fixture token: File'
    foreach ($source in @(
        'using F = System.IO.File; class C { string Data = F.ReadAllText("alias"); }',
        'class C { string Data = $"{File.ReadAllText("interpolated")}"; }',
        'class C { string Data = @"verbatim ""File.ReadAllText"""; string Raw = """File.ReadAllText"""; }'
    )) {
        Reset-Fixture
        Put 'tests/Pal.Core.UnitTests/人工 Tests.cs' $source
        if ($source.StartsWith('class C { string Data = @')) {
            Check 'ordinary/verbatim/raw literal text is not I/O' 0 'PASS unit-boundary: core'
        } else { Check "recognizable alias/interpolation: $source" 1 '[boundary:source-forbidden]' }
    }
    Reset-Fixture
    Put 'tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj' '<Project Sdk="Microsoft.NET.Sdk"><Target Name="CopyCliForProcessTests"><Copy SourceFiles="cli" DestinationFolder="out" /></Target></Project>'
    Check 'unit deployment target rejected directly' 1 '[boundary:build-target]'
    Reset-Fixture
    Remove-Item -LiteralPath (Join-Path $root 'tests/Pal.Extract.Tests/Fixtures/Yj2TestData.cs')
    Check 'missing explicitly linked source rejected' 1 '[boundary:source-selection]'
    Reset-Fixture
    Put 'src/Pal.Core/Pal.Core.csproj' '<Project>'
    Check 'malformed project XML rejected' 1 '[boundary:project-read]'
    Reset-Fixture
    Put '.editorconfig' 'root = true'
    Put 'ARCHITECTURE.md' '# Architecture'
    [void][IO.Directory]::CreateDirectory((Join-Path $root '.agents'))
    [void][IO.Directory]::CreateDirectory((Join-Path $root '.claude'))
    Put 'src/Pal.Core/Pal.Core.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4" /><AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" /><ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" /></ItemGroup></Project>'
    Check 'Harness-4 allowlisted root entries, BannedApiAnalyzers, AdditionalFiles, and Pal.Analyzers reference accepted' 0 'PASS unit-boundary: core'
    Reset-Fixture
    Put 'src/Pal.Core/Pal.Core.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><AdditionalFiles Include="../../tools/Pal.Analyzers/Other.txt" /></ItemGroup></Project>'
    Check 'non-BannedSymbols AdditionalFiles rejected' 1 '[boundary:project-shape]'
    Reset-Fixture
    Put 'src/Pal.Core/Pal.Core.csproj' '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="../../tools/Pal.Extract/Pal.Extract.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" /></ItemGroup></Project>'
    Check 'non-Pal.Analyzers analyzer ProjectReference rejected' 1 '[boundary:project-shape]'
    Reset-Fixture
    Check 'final clean invocation after all failures' 0 'PASS unit-boundary: cli-unit'
} finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
Write-Host "PASS UnitBoundary public-command regression: $count cases; fixture cleaned."
