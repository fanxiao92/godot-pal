using System.Text;
using Pal.Build.Arch;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class ProjectGuardrailTests : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly string _root;

    public ProjectGuardrailTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"pal-guardrail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SeedValidRepository();
    }

    public void Dispose()
    {
        TestCleanupHelper.TryDeleteDirectory(_root);
    }

    private void Write(string relativePath, string content)
    {
        var fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content, Utf8NoBom);
    }

    private string Read(string relativePath)
    {
        var fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.ReadAllText(fullPath, Utf8NoBom);
    }

    private void ReplaceInFile(string relativePath, string oldValue, string newValue)
    {
        var content = Read(relativePath);
        Assert.Contains(oldValue, content, StringComparison.Ordinal);
        Write(relativePath, content.Replace(oldValue, newValue, StringComparison.Ordinal));
    }

    private void SeedValidRepository()
    {
        Write(".editorconfig", """
            root = true

            [*]
            charset = utf-8
            end_of_line = lf
            indent_style = space
            indent_size = 4

            [*.cs]
            dotnet_diagnostic.RS0030.severity = error
            dotnet_diagnostic.RS0031.severity = error
            dotnet_diagnostic.PAL0001.severity = error
            dotnet_diagnostic.PAL0002.severity = error
            dotnet_diagnostic.PAL0003.severity = error
            dotnet_diagnostic.PAL0015.severity = error
            dotnet_diagnostic.PAL0017.severity = error
            dotnet_diagnostic.CA2254.severity = error
            dotnet_diagnostic.RS2008.severity = none
            """);

        Write("tools/Pal.Analyzers/Pal.Analyzers.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        Write("tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "T:System.IO.File\n");
        Write("tools/Pal.Analyzers/BannedSymbols.TableData.txt", "M:System.IO.File.Delete(System.String)\n");
        Write("tools/Pal.Analyzers/BannedSymbols.Cli.txt", "T:System.Console\n");
        Write("tools/Pal.Analyzers/BannedSymbols.Game.txt", "T:System.Diagnostics.Process\n");

        Write("tests/Fixtures/BattleContextTestFixture.cs", "namespace Pal.Tests.Fixtures;\npublic sealed class BattleContextTestFixture { }\n");
        Write("tests/Fixtures/FakeLoggerFactory.cs", "namespace Pal.Tests.Fixtures;\npublic sealed class FakeLoggerFactory { }\n");
        Write("tests/Fixtures/SolverBattleFixture.cs", "namespace Pal.Tests.Fixtures;\npublic sealed class SolverBattleFixture { }\n");
        Write("tests/Pal.Extract.Tests/Fixtures/Yj2TestData.cs", "namespace Pal.Extract.Tests.Fixtures;\npublic static class Yj2TestData { }\n");

        Write("src/Pal.Core/Pal.Core.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <PackageReference Include="Microsoft.Extensions.Logging.Abstractions" Version="10.0.16" />
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <AssemblyAttribute Include="System.Runtime.CompilerServices.InternalsVisibleToAttribute">
                  <_Parameter1>Pal.Extract</_Parameter1>
                </AssemblyAttribute>
              </ItemGroup>
            </Project>
            """);

        Write("src/Pal.BattleSolver/Pal.BattleSolver.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Pal.Core/Pal.Core.csproj" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <PackageReference Include="Microsoft.Extensions.Logging.Abstractions" Version="10.0.16" />
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="YarnSpinner" Version="3.3.2" />
                <PackageReference Include="YarnSpinner.Compiler" Version="3.3.2" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.TableData.txt" Link="BannedSymbols.TableData.txt" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("tests/Pal.Gameplay.TableData.UnitTests/Pal.Gameplay.TableData.UnitTests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                <PackageReference Include="coverlet.collector" Version="6.0.4" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.TableData.txt" Link="BannedSymbols.TableData.txt" />
                <ProjectReference Include="../../src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("src/Pal.Rpg/Pal.Rpg.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("tests/Pal.Rpg.Tests/Pal.Rpg.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                <PackageReference Include="coverlet.collector" Version="6.0.4" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../src/Pal.Rpg/Pal.Rpg.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                <PackageReference Include="coverlet.collector" Version="6.0.4" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <PackageReference Include="Microsoft.Extensions.Logging.Abstractions" Version="10.0.16" />
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../src/Pal.Core/Pal.Core.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <Compile Include="../Fixtures/BattleContextTestFixture.cs" Link="BattleContextTestFixture.cs" />
                <Compile Include="../Fixtures/FakeLoggerFactory.cs" Link="FakeLoggerFactory.cs" />
              </ItemGroup>
            </Project>
            """);

        Write("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                <PackageReference Include="coverlet.collector" Version="6.0.4" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../tools/Pal.Extract/Pal.Extract.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <Compile Include="../Pal.Extract.Tests/Fixtures/Yj2TestData.cs" Link="Fixtures/Yj2TestData.cs" />
              </ItemGroup>
            </Project>
            """);

        Write("tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                <PackageReference Include="coverlet.collector" Version="6.0.4" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <PackageReference Include="Microsoft.Extensions.Logging.Abstractions" Version="10.0.16" />
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../src/Pal.BattleSolver/Pal.BattleSolver.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <Compile Include="../Fixtures/SolverBattleFixture.cs" Link="SolverBattleFixture.cs" />
              </ItemGroup>
            </Project>
            """);

        Write("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                <PackageReference Include="coverlet.collector" Version="6.0.4" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                <PackageReference Include="coverlet.collector" Version="6.0.4" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                <PackageReference Include="coverlet.collector" Version="6.0.4" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
                <PackageReference Include="coverlet.collector" Version="6.0.4" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt" Link="BannedSymbols.PureDotNet.txt" />
                <ProjectReference Include="../../src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);

        Write("tools/Pal.Extract/Pal.Extract.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Serilog" Version="4.4.2" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../Pal.Analyzers/BannedSymbols.Cli.txt" Link="BannedSymbols.Cli.txt" />
                <ProjectReference Include="../Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <ProjectReference Include="../../src/Pal.Core/Pal.Core.csproj" />
              </ItemGroup>
            </Project>
            """);

        Write("tools/Pal.Build/Pal.Build.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="System.CommandLine" Version="3.0.1" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../Pal.Analyzers/BannedSymbols.Cli.txt" Link="BannedSymbols.Cli.txt" />
                <ProjectReference Include="../Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <ProjectReference Include="../Pal.Extract/Pal.Extract.csproj" />
              </ItemGroup>
            </Project>
            """);

        Write("tools/Pal.BattleSolver.Cli/Pal.BattleSolver.Cli.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Serilog" Version="4.4.2" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../Pal.Analyzers/BannedSymbols.Cli.txt" Link="BannedSymbols.Cli.txt" />
                <ProjectReference Include="../Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <ProjectReference Include="../../src/Pal.BattleSolver/Pal.BattleSolver.csproj" />
              </ItemGroup>
            </Project>
            """);

        Write("src/Pal.Game/Pal.Game.csproj", """
            <Project Sdk="Godot.NET.Sdk/4.7.2">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EnableDynamicLoading>true</EnableDynamicLoading>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Serilog" Version="4.4.2" />
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.Game.txt" Link="BannedSymbols.Game.txt" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <ProjectReference Include="../Pal.Core/Pal.Core.csproj" SetConfiguration="Configuration=Debug" Condition="'$(Configuration)' == 'ExportDebug'" />
                <ProjectReference Include="../Pal.Core/Pal.Core.csproj" SetConfiguration="Configuration=Release" Condition="'$(Configuration)' == 'ExportRelease'" />
                <ProjectReference Include="../Pal.Core/Pal.Core.csproj" Condition="'$(Configuration)' != 'ExportDebug' and '$(Configuration)' != 'ExportRelease'" />
              </ItemGroup>
            </Project>
            """);

        Write("samples/Pal.Rpg.Demo/Pal.Rpg.Demo.csproj", """
            <Project Sdk="Godot.NET.Sdk/4.7.2">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EnableDynamicLoading>true</EnableDynamicLoading>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
                <AdditionalFiles Include="../../tools/Pal.Analyzers/BannedSymbols.Game.txt" Link="BannedSymbols.Game.txt" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <ProjectReference Include="../../src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj" />
                <ProjectReference Include="../../src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj" />
                <ProjectReference Include="../../src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj" />
                <ProjectReference Include="../../src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj" />
              </ItemGroup>
            </Project>
            """);

        Write("tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <ProjectReference Include="../../tools/Pal.Extract/Pal.Extract.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
              <Target Name="CopyCliForProcessTests" AfterTargets="Build">
                <ItemGroup>
                  <CliFiles Include="../../tools/Pal.Extract/bin/$(Configuration)/net10.0/**/*" />
                </ItemGroup>
                <Copy SourceFiles="@(CliFiles)" DestinationFolder="$(OutDir)cli/%(RecursiveDir)" SkipUnchangedFiles="true" />
              </Target>
            </Project>
            """);

        Write("tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <ProjectReference Include="../../tools/Pal.BattleSolver.Cli/Pal.BattleSolver.Cli.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
              <Target Name="CopyCliForProcessTests" AfterTargets="Build">
                <ItemGroup>
                  <CliFiles Include="../../tools/Pal.BattleSolver.Cli/bin/$(Configuration)/net10.0/**/*" />
                </ItemGroup>
                <Copy SourceFiles="@(CliFiles)" DestinationFolder="$(OutDir)cli/%(RecursiveDir)" SkipUnchangedFiles="true" />
              </Target>
            </Project>
            """);

        Write("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <ProjectReference Include="../../tools/Pal.Build/Pal.Build.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
              <Target Name="CopyCliForProcessTests" AfterTargets="Build">
                <ItemGroup>
                  <CliFiles Include="../../tools/Pal.Build/bin/$(Configuration)/net10.0/**/*" />
                </ItemGroup>
                <Copy SourceFiles="@(CliFiles)" DestinationFolder="$(OutDir)cli/%(RecursiveDir)" SkipUnchangedFiles="true" />
              </Target>
            </Project>
            """);

        Write("tests/Pal.Prepare.Tests/Pal.Prepare.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../../src/Pal.Game/Pal.Game.csproj" ReferenceOutputAssembly="false" Private="false" />
                <ProjectReference Include="../../tools/Pal.Build/Pal.Build.csproj" ReferenceOutputAssembly="false" Private="false" />
                <ProjectReference Include="../../tools/Pal.Extract/Pal.Extract.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
              </ItemGroup>
              <Target Name="CopyCliForProjectedChainTests" AfterTargets="Build">
                <ItemGroup>
                  <CliFiles Include="../../tools/Pal.Extract/bin/$(Configuration)/net10.0/**/*" />
                </ItemGroup>
                <Copy SourceFiles="@(CliFiles)" DestinationFolder="$(OutDir)cli/%(RecursiveDir)" SkipUnchangedFiles="true" />
              </Target>
            </Project>
            """);

        Write("tests/Pal.Game.Tests/Pal.Game.Tests.csproj", """
            <Project Sdk="Godot.NET.Sdk/4.7.2">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EnableDynamicLoading>true</EnableDynamicLoading>
                <Nullable>enable</Nullable>
                <IsTestProject>true</IsTestProject>
                <IsPackable>false</IsPackable>
                <NoWarn>$(NoWarn);NU1605</NoWarn>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../../src/Pal.Game/Pal.Game.csproj" />
                <ProjectReference Include="../../tools/Pal.Analyzers/Pal.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                <PackageReference Include="gdUnit4.api" Version="5.1.0-rc7" />
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.1" />
              </ItemGroup>
            </Project>
            """);
    }

    private ProjectGuardrailException AssertFailsWithCode(string expectedCode)
    {
        var ex = Assert.Throws<ProjectGuardrailException>(() => ProjectGuardrailChecker.Verify(_root));
        Assert.Equal(expectedCode, ex.Code);
        Assert.StartsWith($"[guardrail:{expectedCode}]", ex.Message, StringComparison.Ordinal);
        return ex;
    }

    [Fact]
    public void ValidSyntheticBaseline_PassesAllGuardrails()
    {
        using var writer = new StringWriter();
        ProjectGuardrailChecker.Verify(_root, writer);
        Assert.Contains("PASS project-guardrails:", writer.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("src/Pal.BattleSolver/Pal.BattleSolver.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "../Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tools/Pal.Build/Pal.Build.csproj", "../Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tools/Pal.BattleSolver.Cli/Pal.BattleSolver.Cli.csproj", "../Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("src/Pal.Game/Pal.Game.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tests/Pal.Prepare.Tests/Pal.Prepare.Tests.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    [InlineData("tests/Pal.Game.Tests/Pal.Game.Tests.csproj", "../../tools/Pal.Analyzers/Pal.Analyzers.csproj")]
    public void RemovingPalAnalyzers_FromAnyGovernedProject_Fails(string projectPath, string analyzerRef)
    {
        ReplaceInFile(
            projectPath,
            $"<ProjectReference Include=\"{analyzerRef}\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />",
            string.Empty);

        AssertFailsWithCode("analyzer-wiring");
    }

    [Theory]
    [InlineData("src/Pal.Core/Pal.Core.csproj")]
    [InlineData("src/Pal.BattleSolver/Pal.BattleSolver.csproj")]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj")]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj")]
    [InlineData("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj")]
    [InlineData("tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj")]
    [InlineData("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj")]
    [InlineData("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj")]
    [InlineData("tools/Pal.Build/Pal.Build.csproj")]
    [InlineData("tools/Pal.BattleSolver.Cli/Pal.BattleSolver.Cli.csproj")]
    [InlineData("src/Pal.Game/Pal.Game.csproj")]
    public void RemovingBannedApiAnalyzers_FromRequiredProject_Fails(string projectPath)
    {
        ReplaceInFile(
            projectPath,
            """
                <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4">
                  <PrivateAssets>all</PrivateAssets>
                  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
                </PackageReference>
            """,
            string.Empty);

        AssertFailsWithCode("analyzer-wiring");
    }

    [Theory]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "BannedSymbols.PureDotNet.txt")]
    [InlineData("src/Pal.BattleSolver/Pal.BattleSolver.csproj", "../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "BannedSymbols.PureDotNet.txt")]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "BannedSymbols.PureDotNet.txt")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "BannedSymbols.PureDotNet.txt")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "BannedSymbols.PureDotNet.txt")]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "BannedSymbols.PureDotNet.txt")]
    [InlineData("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", "../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "BannedSymbols.PureDotNet.txt")]
    [InlineData("tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", "../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "BannedSymbols.PureDotNet.txt")]
    [InlineData("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", "../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "BannedSymbols.PureDotNet.txt")]
    [InlineData("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj", "../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "BannedSymbols.PureDotNet.txt")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", "../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt", "BannedSymbols.PureDotNet.txt")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "../Pal.Analyzers/BannedSymbols.Cli.txt", "BannedSymbols.Cli.txt")]
    [InlineData("tools/Pal.Build/Pal.Build.csproj", "../Pal.Analyzers/BannedSymbols.Cli.txt", "BannedSymbols.Cli.txt")]
    [InlineData("tools/Pal.BattleSolver.Cli/Pal.BattleSolver.Cli.csproj", "../Pal.Analyzers/BannedSymbols.Cli.txt", "BannedSymbols.Cli.txt")]
    [InlineData("src/Pal.Game/Pal.Game.csproj", "../../tools/Pal.Analyzers/BannedSymbols.Game.txt", "BannedSymbols.Game.txt")]
    public void RemovingBannedSymbolsTable_FromRequiredProject_Fails(string projectPath, string include, string link)
    {
        ReplaceInFile(
            projectPath,
            $"<AdditionalFiles Include=\"{include}\" Link=\"{link}\" />",
            string.Empty);

        AssertFailsWithCode("analyzer-wiring");
    }

    [Fact]
    public void MountingWrongBannedSymbolsTable_OnPureProject_Fails()
    {
        ReplaceInFile(
            "src/Pal.Core/Pal.Core.csproj",
            "BannedSymbols.PureDotNet.txt",
            "BannedSymbols.Cli.txt");

        AssertFailsWithCode("analyzer-wiring");
    }

    [Fact]
    public void MountingPureDotNetSymbolsTable_OnNonPureTestProject_Fails()
    {
        ReplaceInFile(
            "tests/Pal.Build.Tests/Pal.Build.Tests.csproj",
            "<ProjectReference Include=\"../../tools/Pal.Analyzers/Pal.Analyzers.csproj\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />",
            "<ProjectReference Include=\"../../tools/Pal.Analyzers/Pal.Analyzers.csproj\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />\n    <AdditionalFiles Include=\"../../tools/Pal.Analyzers/BannedSymbols.PureDotNet.txt\" Link=\"BannedSymbols.PureDotNet.txt\" />");

        AssertFailsWithCode("analyzer-wiring");
    }

    [Fact]
    public void ExcludingAnalyzersOnBannedApiPackage_Fails()
    {
        ReplaceInFile(
            "src/Pal.Core/Pal.Core.csproj",
            "<IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>",
            "<ExcludeAssets>analyzers</ExcludeAssets>");

        AssertFailsWithCode("analyzer-wiring");
    }

    [Fact]
    public void GatingPalAnalyzersWithCondition_Fails()
    {
        ReplaceInFile(
            "src/Pal.Core/Pal.Core.csproj",
            "<ProjectReference Include=\"../../tools/Pal.Analyzers/Pal.Analyzers.csproj\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" />",
            "<ProjectReference Include=\"../../tools/Pal.Analyzers/Pal.Analyzers.csproj\" OutputItemType=\"Analyzer\" ReferenceOutputAssembly=\"false\" Condition=\"false\" />");

        AssertFailsWithCode("build-side-effect");
    }

    [Fact]
    public void PalExtract_AllowsNormalManagedNuGetPackage()
    {
        ReplaceInFile(
            "tools/Pal.Extract/Pal.Extract.csproj",
            "<PackageReference Include=\"Serilog\" Version=\"4.4.2\" />",
            "<PackageReference Include=\"Serilog\" Version=\"4.4.2\" />\n    <PackageReference Include=\"System.IO.Hashing\" Version=\"10.0.0\" />");

        ProjectGuardrailChecker.Verify(_root);
    }

    [Theory]
    [InlineData("src/Pal.Core/Pal.Core.csproj")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj")]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj")]
    public void PureOrCliProject_UsingGodotSdk_Fails(string projectPath)
    {
        ReplaceInFile(projectPath, "Sdk=\"Microsoft.NET.Sdk\"", "Sdk=\"Godot.NET.Sdk/4.7.2\"");

        AssertFailsWithCode("project-sdk");
    }

    [Fact]
    public void PureUnitTest_MissingIsTestProject_Fails()
    {
        ReplaceInFile(
            "tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj",
            "<IsTestProject>true</IsTestProject>",
            string.Empty);

        AssertFailsWithCode("test-project");
    }

    [Theory]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "<PackageReference Include=\"Microsoft.Extensions.Logging.Abstractions\" Version=\"10.0.16\" />", "<PackageReference Include=\"Microsoft.Extensions.Logging.Abstractions\" Version=\"10.0.16\" />\n    <ProjectReference Include=\"../Pal.Game/Pal.Game.csproj\" />")]
    [InlineData("src/Pal.BattleSolver/Pal.BattleSolver.csproj", "<ProjectReference Include=\"../Pal.Core/Pal.Core.csproj\" />", "")]
    [InlineData("src/Pal.BattleSolver/Pal.BattleSolver.csproj", "<ProjectReference Include=\"../Pal.Core/Pal.Core.csproj\" />", "<ProjectReference Include=\"../Pal.Core/Pal.Core.csproj\" />\n    <ProjectReference Include=\"../Pal.Core/Pal.Core.csproj\" />")]
    [InlineData("src/Pal.BattleSolver/Pal.BattleSolver.csproj", "<ProjectReference Include=\"../Pal.Core/Pal.Core.csproj\" />", "<ProjectReference Include=\"../Pal.Game/Pal.Game.csproj\" />")]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "<ProjectReference Include=\"../../src/Pal.Core/Pal.Core.csproj\" />", "<ProjectReference Include=\"../../src/Pal.Game/Pal.Game.csproj\" />")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "<ProjectReference Include=\"../../src/Pal.Core/Pal.Core.csproj\" />", "<ProjectReference Include=\"../../src/Pal.Core/Pal.Core.csproj\" />\n    <ProjectReference Include=\"../../src/Pal.Game/Pal.Game.csproj\" />")]
    public void UnauthorizedOrMissingProjectReference_Fails(string projectPath, string target, string replacement)
    {
        ReplaceInFile(projectPath, target, replacement);

        AssertFailsWithCode("project-reference");
    }

    [Theory]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "Serilog", "4.4.2")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "xunit", "2.9.3")]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "Serilog", "4.4.2")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "GodotSharp", "4.7.2")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "gdUnit4.api", "5.1.0-rc7")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "Microsoft.NET.Test.Sdk", "17.14.1")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "xunit", "2.9.3")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "NUnit", "4.2.2")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "MSTest.TestFramework", "3.6.0")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "coverlet.collector", "6.0.4")]
    [InlineData("src/Pal.Game/Pal.Game.csproj", "gdUnit4.api", "5.1.0-rc7")]
    public void ForbiddenPackageDependency_Fails(string projectPath, string packageId, string version)
    {
        ReplaceInFile(
            projectPath,
            "</ItemGroup>",
            $"  <PackageReference Include=\"{packageId}\" Version=\"{version}\" />\n  </ItemGroup>");

        AssertFailsWithCode("package-policy");
    }

    [Fact]
    public void UnauthorizedInternalsVisibleTo_Fails()
    {
        ReplaceInFile(
            "src/Pal.Core/Pal.Core.csproj",
            "<_Parameter1>Pal.Extract</_Parameter1>",
            "<_Parameter1>Pal.Game</_Parameter1>");

        AssertFailsWithCode("assembly-attribute");
    }

    [Fact]
    public void LegitimateMsBuildGovernanceProperties_AreAllowed()
    {
        ReplaceInFile(
            "src/Pal.Core/Pal.Core.csproj",
            "<Nullable>enable</Nullable>",
            """
                <Nullable>enable</Nullable>
                <LangVersion>13</LangVersion>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
                <Deterministic>true</Deterministic>
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
                <NoWarn>$(NoWarn);CS1591</NoWarn>
            """);

        ProjectGuardrailChecker.Verify(_root);
    }

    [Theory]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "<RunAnalyzers>false</RunAnalyzers>")]
    [InlineData("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", "<RunAnalyzersDuringBuild>false</RunAnalyzersDuringBuild>")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "<NoWarn>RS0030</NoWarn>")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "<NoWarn>$(NoWarn);RS0031</NoWarn>")]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "<NoWarn>$(NoWarn);PAL0017</NoWarn>")]
    [InlineData("src/Pal.Game/Pal.Game.csproj", "<NoWarn>NU1605, PAL0001</NoWarn>")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "<NoWarn>NU1605 RS0030</NoWarn>")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "<NoWarn>NU1605\nPAL0017</NoWarn>")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "<NoWarn>NU1605\tRS0031</NoWarn>")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "<NoWarn>$(CustomNoWarn)</NoWarn>")]
    public void AnalyzerSuppressionInProject_Fails(string projectPath, string propertyXml)
    {
        ReplaceInFile(
            projectPath,
            "<Nullable>enable</Nullable>",
            $"<Nullable>enable</Nullable>\n    {propertyXml}");

        AssertFailsWithCode("analyzer-suppression");
    }

    [Theory]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "</Project>", "  <Target Name=\"Custom\" AfterTargets=\"Build\" />\n</Project>")]
    [InlineData("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", "</Project>", "  <Target Name=\"SneakyTarget\" AfterTargets=\"Build\" />\n</Project>")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "</Project>", "  <Copy SourceFiles=\"a.txt\" DestinationFolder=\"out\" />\n</Project>")]
    [InlineData("tests/Pal.Build.Tests/Pal.Build.Tests.csproj", "<Copy SourceFiles=\"@(CliFiles)\" DestinationFolder=\"$(OutDir)cli/%(RecursiveDir)\" SkipUnchangedFiles=\"true\" />", "<Exec Command=\"echo pwn\" />")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "<Nullable>enable</Nullable>", "<Nullable>enable</Nullable>\n    <PreBuildEvent>echo hi</PreBuildEvent>")]
    [InlineData("tools/Pal.Extract/Pal.Extract.csproj", "<Nullable>enable</Nullable>", "<Nullable>enable</Nullable>\n    <PostBuildEvent>echo hi</PostBuildEvent>")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "</Project>", "  <UsingTask TaskName=\"Evil\" AssemblyFile=\"evil.dll\" />\n</Project>")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "</Project>", "  <Import Project=\"extra.props\" />\n</Project>")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "</Project>", "  <Choose><When Condition=\"true\"><PropertyGroup><Deterministic>true</Deterministic></PropertyGroup></When></Choose>\n</Project>")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "<PropertyGroup>", "<PropertyGroup Condition=\"'$(Configuration)' == 'Debug'\">")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "</ItemGroup>", "  <GlobalAnalyzerConfigFiles Include=\"override.globalconfig\" />\n  </ItemGroup>")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "</ItemGroup>", "  <EditorConfigFiles Include=\"override.editorconfig\" />\n  </ItemGroup>")]
    public void BuildSideEffectOrConditionBypass_Fails(string projectPath, string target, string replacement)
    {
        ReplaceInFile(projectPath, target, replacement);

        AssertFailsWithCode("build-side-effect");
    }

    [Theory]
    [InlineData("Directory.Build.props")]
    [InlineData("Directory.Build.targets")]
    [InlineData("Directory.Packages.props")]
    [InlineData("src/Directory.Build.props")]
    [InlineData("src/Pal.Core/Directory.Build.targets")]
    [InlineData("tests/sub/Directory.Build.props")]
    public void ImplicitMsBuildImportFile_Fails(string relativeFile)
    {
        Write(relativeFile, "<Project />\n");

        AssertFailsWithCode("implicit-import");
    }

    [Fact]
    public void PureUnitTest_AllowsNewSharedPureFixtureInApprovedDirectories()
    {
        Write("tests/Fixtures/BrandNewPureFixture.cs", "namespace Pal.Tests.Fixtures;\npublic sealed class BrandNewPureFixture { }\n");
        Write("tests/Pal.Extract.Tests/Fixtures/BrandNewExtractFixture.cs", "namespace Pal.Extract.Tests.Fixtures;\npublic static class BrandNewExtractFixture { }\n");

        ReplaceInFile(
            "tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj",
            "</ItemGroup>",
            "  <Compile Include=\"../Fixtures/BrandNewPureFixture.cs\" Link=\"BrandNewPureFixture.cs\" />\n  </ItemGroup>");
        ReplaceInFile(
            "tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj",
            "</ItemGroup>",
            "  <Compile Include=\"../Pal.Extract.Tests/Fixtures/BrandNewExtractFixture.cs\" Link=\"Fixtures/BrandNewExtractFixture.cs\" />\n  </ItemGroup>");

        ProjectGuardrailChecker.Verify(_root);
    }

    [Theory]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "../Fixtures/*.cs", null)]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "$(SharedDir)/FakeLoggerFactory.cs", null)]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "../Fixtures/DoesNotExist.cs", null)]
    [InlineData("tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", "../Pal.Extract.IntegrationTests/CliProcess.cs", "tests/Pal.Extract.IntegrationTests/CliProcess.cs")]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "../../src/Pal.Game/Main.cs", "src/Pal.Game/Main.cs")]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "../Pal.Game.Tests/SceneHelper.cs", "tests/Pal.Game.Tests/SceneHelper.cs")]
    [InlineData("tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", "../FixturesEvil/Sneaky.cs", "tests/FixturesEvil/Sneaky.cs")]
    public void PureUnitTest_ForbiddenOrInvalidCompileLink_Fails(string projectPath, string compileInclude, string? seedFilePath)
    {
        if (seedFilePath is not null)
        {
            Write(seedFilePath, "namespace Pal.Sneaky;\npublic sealed class Sneaky { }\n");
        }

        ReplaceInFile(
            projectPath,
            "</ItemGroup>",
            $"  <Compile Include=\"{compileInclude}\" />\n  </ItemGroup>");

        AssertFailsWithCode("compile-boundary");
    }

    [Fact]
    public void HarmlessSubdirectoryEditorConfig_AndPrunedReferenceEditorConfig_AreAllowed()
    {
        Write("src/Pal.Core/.editorconfig", "[*.cs]\nindent_size = 4\n");
        Write("reference/sdlpal/.editorconfig", "root = true\n[*.cs]\ndotnet_diagnostic.RS0030.severity = none\n");
        Write("src/Pal.Core/bin/.editorconfig", "root = true\n[*.cs]\ndotnet_diagnostic.PAL0017.severity = none\n");

        ProjectGuardrailChecker.Verify(_root);
    }

    [Fact]
    public void UnmanagedOrGitIgnoredRootDirectories_LikeNestedWorktrees_AreAllowed()
    {
        Write(".worktrees/wt1/.editorconfig", "root = true\n[*.cs]\ndotnet_diagnostic.RS0030.severity = none\n");
        Write(".worktrees/wt1/Directory.Build.props", "<Project />\n");
        Write(".worktrees/wt1/override.globalconfig", "is_global = true\ndotnet_diagnostic.RS0030.severity = none\n");
        Write("local-worktree/Directory.Packages.props", "<Project />\n");
        Write("src/Pal.Game/Assets/Directory.Build.props", "<Project />\n");
        Write("src/Pal.Game/node_modules/Directory.Build.props", "<Project />\n");
        Write("tests/Pal.Build.Tests/TestResults/Directory.Build.props", "<Project />\n");

        ProjectGuardrailChecker.Verify(_root);
    }

    [Theory]
    [InlineData(".globalconfig")]
    [InlineData("override.globalconfig")]
    [InlineData("src/override.globalconfig")]
    [InlineData("tools/Pal.Extract/extra.globalconfig")]
    [InlineData("tests/Pal.Core.UnitTests/disable.globalconfig")]
    public void GlobalConfigFileInRootOrGovernedSubdirectories_Fails(string relativePath)
    {
        Write(relativePath, "is_global = true\ndotnet_diagnostic.RS0030.severity = none\n");

        AssertFailsWithCode("globalconfig");
    }

    [Fact]
    public void MissingRootEditorConfig_Fails()
    {
        File.Delete(Path.Combine(_root, ".editorconfig"));

        AssertFailsWithCode("editorconfig");
    }

    [Theory]
    [InlineData("root = true", "")]
    [InlineData("dotnet_diagnostic.RS0030.severity = error", "")]
    [InlineData("dotnet_diagnostic.RS0031.severity = error", "")]
    [InlineData("dotnet_diagnostic.PAL0001.severity = error", "")]
    [InlineData("dotnet_diagnostic.PAL0002.severity = error", "")]
    [InlineData("dotnet_diagnostic.PAL0003.severity = error", "")]
    [InlineData("dotnet_diagnostic.PAL0015.severity = error", "")]
    [InlineData("dotnet_diagnostic.PAL0017.severity = error", "")]
    [InlineData("dotnet_diagnostic.RS0030.severity = error", "dotnet_diagnostic.RS0030.severity = warning")]
    [InlineData("dotnet_diagnostic.RS0031.severity = error", "dotnet_diagnostic.RS0031.severity = silent")]
    [InlineData("dotnet_diagnostic.PAL0017.severity = error", "dotnet_diagnostic.PAL0017.severity = none")]
    [InlineData("dotnet_diagnostic.RS2008.severity = none", "dotnet_diagnostic.RS2008.severity = none\ndotnet_diagnostic.PAL0007.severity = warning")]
    [InlineData("dotnet_diagnostic.RS2008.severity = none", "dotnet_diagnostic.RS2008.severity = none\ndotnet_analyzer_diagnostic.severity = warning")]
    public void RootEditorConfig_MissingOrDowngradedGuardrail_Fails(string target, string replacement)
    {
        ReplaceInFile(".editorconfig", target, replacement);

        AssertFailsWithCode("editorconfig");
    }

    [Theory]
    [InlineData("src/Pal.Core/.editorconfig", "root = true\n")]
    [InlineData("src/Pal.Core/.editorconfig", "[*.cs]\ndotnet_diagnostic.RS0030.severity = warning\n")]
    [InlineData("tools/Pal.Extract/.editorconfig", "[*.cs]\ndotnet_diagnostic.RS0031.severity = none\n")]
    [InlineData("tests/Pal.Core.UnitTests/.editorconfig", "[*.cs]\ndotnet_diagnostic.PAL0017.severity = silent\n")]
    [InlineData("tests/Pal.Build.Tests/.editorconfig", "[*.cs]\ndotnet_diagnostic.PAL0010.severity = suggestion\n")]
    [InlineData("src/Pal.Game/.editorconfig", "[*.cs]\ndotnet_analyzer_diagnostic.category-Architecture.severity = warning\n")]
    public void SubdirectoryEditorConfig_DowngradingOrResettingRoot_Fails(string relativePath, string content)
    {
        Write(relativePath, content);

        AssertFailsWithCode("editorconfig");
    }

    [Fact]
    public void RealRepository_PassesProjectGuardrails()
    {
        var realRepo = PalCliProcessRunner.FindRepositoryRoot();
        using var writer = new StringWriter();
        ProjectGuardrailChecker.Verify(realRepo, writer);

        Assert.Contains("PASS project-guardrails:", writer.ToString(), StringComparison.Ordinal);

        // Explicitly confirm one-way TableData -> GAS reference and zero reverse reference in real repo
        var tableDataCsproj = File.ReadAllText(Path.Combine(realRepo, "src", "Pal.Gameplay.TableData", "Pal.Gameplay.TableData.csproj"), Utf8NoBom);
        var gasCsproj = File.ReadAllText(Path.Combine(realRepo, "src", "Pal.Gameplay.GAS", "Pal.Gameplay.GAS.csproj"), Utf8NoBom);
        Assert.Contains("../Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", tableDataCsproj, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Gameplay.TableData", gasCsproj, StringComparison.Ordinal);

        // Explicitly confirm Pal.Rpg.Demo references GAS/Inventory/Interaction/TableData and zero Release 1.0 projects
        var demoCsproj = File.ReadAllText(Path.Combine(realRepo, "samples", "Pal.Rpg.Demo", "Pal.Rpg.Demo.csproj"), Utf8NoBom);
        Assert.Contains("../../src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", demoCsproj, StringComparison.Ordinal);
        Assert.Contains("../../src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", demoCsproj, StringComparison.Ordinal);
        Assert.Contains("../../src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", demoCsproj, StringComparison.Ordinal);
        Assert.Contains("../../src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj", demoCsproj, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Core.csproj", demoCsproj, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Game.csproj", demoCsproj, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.BattleSolver.csproj", demoCsproj, StringComparison.Ordinal);
        Assert.DoesNotContain("Pal.Extract.csproj", demoCsproj, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "../Pal.Core/Pal.Core.csproj")]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "../Pal.Game/Pal.Game.csproj")]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "../Pal.BattleSolver/Pal.BattleSolver.csproj")]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "../../tools/Pal.Extract/Pal.Extract.csproj")]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "../Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "../Pal.Core/Pal.Core.csproj")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "../Pal.Game/Pal.Game.csproj")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "../Pal.BattleSolver/Pal.BattleSolver.csproj")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "../../tools/Pal.Extract/Pal.Extract.csproj")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "../Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "../Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "../Pal.Core/Pal.Core.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "../Pal.Game/Pal.Game.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "../Pal.BattleSolver/Pal.BattleSolver.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "../../tools/Pal.Extract/Pal.Extract.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "../Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "../Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "../Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "../Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "../Pal.Core/Pal.Core.csproj")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "../Pal.Game/Pal.Game.csproj")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "../Pal.BattleSolver/Pal.BattleSolver.csproj")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "../../tools/Pal.Extract/Pal.Extract.csproj")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "../Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "../Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "../Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "../Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj")]
    public void StandaloneLibrary_ReferencingGameBusinessOrSiblingLibrary_Fails(string projectPath, string projectRef)
    {
        ReplaceInFile(
            projectPath,
            "</ItemGroup>",
            $"  <ProjectReference Include=\"{projectRef}\" />\n  </ItemGroup>");

        AssertFailsWithCode("project-reference");
    }

    [Theory]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj")]
    [InlineData("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj")]
    [InlineData("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj")]
    [InlineData("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj")]
    public void StandaloneLibraryAndUnitTest_UsingGodotSdk_Fails(string projectPath)
    {
        ReplaceInFile(projectPath, "Sdk=\"Microsoft.NET.Sdk\"", "Sdk=\"Godot.NET.Sdk/4.7.2\"");

        AssertFailsWithCode("project-sdk");
    }

    [Theory]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "GodotSharp", "4.7.2")]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "Serilog", "4.4.2")]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "xunit", "2.9.3")]
    [InlineData("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", "GodotSharp", "4.7.2")]
    [InlineData("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", "Serilog", "4.4.2")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "GodotSharp", "4.7.2")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "Serilog", "4.4.2")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "xunit", "2.9.3")]
    [InlineData("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj", "GodotSharp", "4.7.2")]
    [InlineData("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj", "Serilog", "4.4.2")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "GodotSharp", "4.7.2")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "Serilog", "4.4.2")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "xunit", "2.9.3")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "YarnSpinner", "3.3.2")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", "GodotSharp", "4.7.2")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", "Serilog", "4.4.2")]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "YarnSpinner", "3.3.2")]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "YarnSpinner.Compiler", "3.3.2")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "YarnSpinner", "3.3.2")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "YarnSpinner.Compiler", "3.3.2")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "YarnSpinner", "3.3.2")]
    [InlineData("src/Pal.Core/Pal.Core.csproj", "YarnSpinner.Compiler", "3.3.2")]
    [InlineData("src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj", "YarnSpinner", "3.3.2")]
    [InlineData("src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj", "YarnSpinner.Compiler", "3.3.2")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "GodotSharp", "4.7.2")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "Serilog", "4.4.2")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "xunit", "2.9.3")]
    [InlineData("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj", "GodotSharp", "4.7.2")]
    [InlineData("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj", "Serilog", "4.4.2")]
    [InlineData("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj", "YarnSpinner", "3.3.2")]
    public void StandaloneLibraryAndUnitTest_NonWhitelistedPackage_Fails(string projectPath, string packageId, string version)
    {
        ReplaceInFile(
            projectPath,
            "</ItemGroup>",
            $"  <PackageReference Include=\"{packageId}\" Version=\"{version}\" />\n  </ItemGroup>");

        AssertFailsWithCode("package-policy");
    }

    [Theory]
    [InlineData("YarnSpinner", "3.3.1")]
    [InlineData("YarnSpinner", "3.4.0")]
    [InlineData("YarnSpinner", "3.*")]
    [InlineData("YarnSpinner", "$(YarnVersion)")]
    [InlineData("YarnSpinner.Compiler", "3.3.1")]
    [InlineData("YarnSpinner.Compiler", "3.3.2-preview.1")]
    [InlineData("YarnSpinner.Compiler", "[3.3.2]")]
    public void NarrativeLibrary_UnpinnedOrDriftedYarnPackageVersion_Fails(string packageId, string invalidVersion)
    {
        ReplaceInFile(
            "src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj",
            $"<PackageReference Include=\"{packageId}\" Version=\"3.3.2\" />",
            $"<PackageReference Include=\"{packageId}\" Version=\"{invalidVersion}\" />");

        AssertFailsWithCode("package-policy");
    }

    [Theory]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj", "Pal.Gameplay.GAS.UnitTests")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj", "Pal.Gameplay.Inventory.UnitTests")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj", "Pal.Gameplay.Interaction.UnitTests")]
    [InlineData("src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj", "Pal.Gameplay.Narrative.UnitTests")]
    public void StandaloneLibrary_WithInternalsVisibleTo_Fails(string projectPath, string friendAssembly)
    {
        ReplaceInFile(
            projectPath,
            "</ItemGroup>",
            $$"""
                <AssemblyAttribute Include="System.Runtime.CompilerServices.InternalsVisibleToAttribute">
                  <_Parameter1>{{friendAssembly}}</_Parameter1>
                </AssemblyAttribute>
              </ItemGroup>
            """);

        AssertFailsWithCode("assembly-attribute");
    }

    [Theory]
    [InlineData("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj")]
    [InlineData("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj")]
    [InlineData("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj")]
    public void StandaloneLibraryUnitTest_MissingIsTestProject_Fails(string projectPath)
    {
        ReplaceInFile(
            projectPath,
            "<IsTestProject>true</IsTestProject>",
            string.Empty);

        AssertFailsWithCode("test-project");
    }

    [Theory]
    [InlineData("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", "../../src/Pal.Core/Pal.Core.csproj")]
    [InlineData("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj", "../../src/Pal.Core/Pal.Core.csproj")]
    [InlineData("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj", "../../src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", "../../src/Pal.Core/Pal.Core.csproj")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", "../../src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", "../../src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj", "../../src/Pal.Gameplay.Narrative/Pal.Gameplay.Narrative.csproj")]
    [InlineData("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj", "../../src/Pal.Core/Pal.Core.csproj")]
    [InlineData("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj", "../../src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj")]
    [InlineData("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj", "../../src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj")]
    [InlineData("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj", "../../src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj")]
    public void StandaloneLibraryUnitTest_ReferencingUnauthorizedProject_Fails(string projectPath, string unauthorizedRef)
    {
        ReplaceInFile(
            projectPath,
            "</ItemGroup>",
            $"  <ProjectReference Include=\"{unauthorizedRef}\" />\n  </ItemGroup>");

        AssertFailsWithCode("project-reference");
    }

    [Theory]
    [InlineData("tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj")]
    [InlineData("tests/Pal.Gameplay.Inventory.UnitTests/Pal.Gameplay.Inventory.UnitTests.csproj")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/Pal.Gameplay.Interaction.UnitTests.csproj")]
    [InlineData("tests/Pal.Gameplay.Narrative.UnitTests/Pal.Gameplay.Narrative.UnitTests.csproj")]
    public void StandaloneLibraryUnitTest_ExplicitCompileLinkToSharedFixtures_Fails(string projectPath)
    {
        ReplaceInFile(
            projectPath,
            "</ItemGroup>",
            "  <Compile Include=\"../Fixtures/FakeLoggerFactory.cs\" Link=\"FakeLoggerFactory.cs\" />\n  </ItemGroup>");

        AssertFailsWithCode("compile-boundary");
    }

    [Fact]
    public void TableDataLibrary_AllowsOneWayReferenceToStandaloneCoreLibrary()
    {
        ReplaceInFile(
            "src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj",
            "</ItemGroup>",
            "  <ProjectReference Include=\"../Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj\" />\n  </ItemGroup>");

        ProjectGuardrailChecker.Verify(_root);
    }

    [Theory]
    [InlineData("tests/Pal.Gameplay.GAS.UnitTests/DynamicTests.cs", "public class DynamicTests { [Theory, MemberData(nameof(Data))] public void Check(int x) {} }")]
    [InlineData("tests/Pal.Gameplay.Inventory.UnitTests/DynamicTests.cs", "public class DynamicTests { [Theory][Xunit.ClassData(typeof(object))] public void Check(int x) {} }")]
    [InlineData("tests/Pal.Gameplay.Interaction.UnitTests/DynamicTests.cs", "public class DynamicTests { [Theory][Xunit.MemberData(nameof(Data))] public void Check(int x) {} }")]
    [InlineData("tests/Pal.Game.Tests/Tests/DynamicTests.cs", "public class DynamicTests { [TestCase][DataPoint(nameof(Data))] public void Check(int x) {} }")]
    [InlineData("tests/Pal.Game.Tests/addons/DynamicTests.cs", "public class DynamicTests { [TestCase][DataPoint(nameof(Data))] public void Check(int x) {} }")]
    public void CiTestDeclarationGuardrail_DynamicTestDataAttributes_FailPreflight(string relativePath, string content)
    {
        Write(relativePath, content);

        AssertFailsWithCode("ci-test-declaration");
    }

    [Fact]
    public void CiTestDeclarationGuardrail_CommentsAndStringLiteralsMentioningAttributes_Pass()
    {
        Write(
            "tests/Pal.Gameplay.GAS.UnitTests/CommentAndLiteralTests.cs",
            "// Do not use [MemberData] or [ClassData]\npublic sealed class CommentAndLiteralTests { private const string Doc = \"[MemberData(nameof(X))]\"; [Fact] public void Ok() {} }\n");

        ProjectGuardrailChecker.Verify(_root);
    }

    [Theory]
    [InlineData("../Pal.Core/Pal.Core.csproj")]
    [InlineData("../Pal.Game/Pal.Game.csproj")]
    [InlineData("../Pal.BattleSolver/Pal.BattleSolver.csproj")]
    [InlineData("../../tools/Pal.Extract/Pal.Extract.csproj")]
    public void TableDataLibrary_ReferencingGameBusinessProject_Fails(string refPath)
    {
        ReplaceInFile(
            "src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj",
            "</ItemGroup>",
            $"  <ProjectReference Include=\"{refPath}\" />\n  </ItemGroup>");

        AssertFailsWithCode("project-reference");
    }

    [Fact]
    public void StandaloneCoreLibrary_ReverseReferencingTableData_Fails()
    {
        ReplaceInFile(
            "src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj",
            "</ItemGroup>",
            "  <ProjectReference Include=\"../Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj\" />\n  </ItemGroup>");

        AssertFailsWithCode("project-reference");
    }

    [Theory]
    [InlineData("src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj", "GodotSharp", "4.7.2")]
    [InlineData("src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj", "Newtonsoft.Json", "13.0.3")]
    [InlineData("tests/Pal.Gameplay.TableData.UnitTests/Pal.Gameplay.TableData.UnitTests.csproj", "GodotSharp", "4.7.2")]
    public void TableDataTier_NonWhitelistedPackage_Fails(string projectPath, string packageId, string version)
    {
        ReplaceInFile(
            projectPath,
            "</ItemGroup>",
            $"  <PackageReference Include=\"{packageId}\" Version=\"{version}\" />\n  </ItemGroup>");

        AssertFailsWithCode("package-policy");
    }

    [Fact]
    public void TableDataLibrary_UsingPureDotNetOrMissingBannedSymbols_Fails()
    {
        ReplaceInFile(
            "src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj",
            "BannedSymbols.TableData.txt",
            "BannedSymbols.PureDotNet.txt");

        AssertFailsWithCode("analyzer-wiring");
    }

    [Fact]
    public void TableDataUnitTest_ExplicitCompileLinkToSharedFixtures_Fails()
    {
        ReplaceInFile(
            "tests/Pal.Gameplay.TableData.UnitTests/Pal.Gameplay.TableData.UnitTests.csproj",
            "</ItemGroup>",
            "  <Compile Include=\"../Fixtures/FakeLoggerFactory.cs\" Link=\"FakeLoggerFactory.cs\" />\n  </ItemGroup>");

        AssertFailsWithCode("compile-boundary");
    }

    [Fact]
    public void ConsumerCoreLibrary_AllowsOneWayReferencesToStandaloneCoreAndTableData()
    {
        ReplaceInFile(
            "src/Pal.Rpg/Pal.Rpg.csproj",
            "</ItemGroup>",
            """
              <ProjectReference Include="../Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj" />
                <ProjectReference Include="../Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj" />
                <ProjectReference Include="../Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj" />
                <ProjectReference Include="../Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj" />
              </ItemGroup>
            """);

        ProjectGuardrailChecker.Verify(_root);
    }

    [Theory]
    [InlineData("../Pal.Core/Pal.Core.csproj")]
    [InlineData("../Pal.Game/Pal.Game.csproj")]
    [InlineData("../Pal.BattleSolver/Pal.BattleSolver.csproj")]
    [InlineData("../../tools/Pal.Extract/Pal.Extract.csproj")]
    public void ConsumerCoreLibrary_ReferencingRelease1OrEngineProject_Fails(string refPath)
    {
        ReplaceInFile(
            "src/Pal.Rpg/Pal.Rpg.csproj",
            "</ItemGroup>",
            $"  <ProjectReference Include=\"{refPath}\" />\n  </ItemGroup>");

        AssertFailsWithCode("project-reference");
    }

    [Theory]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj")]
    [InlineData("src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj")]
    public void StandaloneCoreAndTableData_ReverseReferencingConsumerCore_Fails(string libraryPath)
    {
        ReplaceInFile(
            libraryPath,
            "</ItemGroup>",
            "  <ProjectReference Include=\"../Pal.Rpg/Pal.Rpg.csproj\" />\n  </ItemGroup>");

        AssertFailsWithCode("project-reference");
    }

    [Theory]
    [InlineData("src/Pal.Rpg/Pal.Rpg.csproj", "GodotSharp", "4.7.2")]
    [InlineData("src/Pal.Rpg/Pal.Rpg.csproj", "Newtonsoft.Json", "13.0.3")]
    [InlineData("tests/Pal.Rpg.Tests/Pal.Rpg.Tests.csproj", "GodotSharp", "4.7.2")]
    public void ConsumerCoreTier_NonWhitelistedPackage_Fails(string projectPath, string packageId, string version)
    {
        ReplaceInFile(
            projectPath,
            "</ItemGroup>",
            $"  <PackageReference Include=\"{packageId}\" Version=\"{version}\" />\n  </ItemGroup>");

        AssertFailsWithCode("package-policy");
    }

    [Fact]
    public void ConsumerCoreLibrary_UsingWrongBannedSymbols_Fails()
    {
        ReplaceInFile(
            "src/Pal.Rpg/Pal.Rpg.csproj",
            "BannedSymbols.PureDotNet.txt",
            "BannedSymbols.TableData.txt");

        AssertFailsWithCode("analyzer-wiring");
    }

    [Fact]
    public void ConsumerCoreUnitTest_ExplicitCompileLinkToSharedFixtures_Fails()
    {
        ReplaceInFile(
            "tests/Pal.Rpg.Tests/Pal.Rpg.Tests.csproj",
            "</ItemGroup>",
            "  <Compile Include=\"../Fixtures/FakeLoggerFactory.cs\" Link=\"FakeLoggerFactory.cs\" />\n  </ItemGroup>");

        AssertFailsWithCode("compile-boundary");
    }

    [Fact]
    public void ConsumerCoreLibrary_InternalsVisibleTo_Fails()
    {
        ReplaceInFile(
            "src/Pal.Rpg/Pal.Rpg.csproj",
            "</ItemGroup>",
            "  <AssemblyAttribute Include=\"System.Runtime.CompilerServices.InternalsVisibleToAttribute\"><_Parameter1>Pal.Rpg.Tests</_Parameter1></AssemblyAttribute>\n  </ItemGroup>");

        AssertFailsWithCode("assembly-attribute");
    }

    [Fact]
    public void MultiLibrarySample_AllowsOneWayReferencesToStandaloneCoreAndTableData()
    {
        ProjectGuardrailChecker.Verify(_root);
    }

    [Theory]
    [InlineData("../../src/Pal.Core/Pal.Core.csproj")]
    [InlineData("../../src/Pal.Game/Pal.Game.csproj")]
    [InlineData("../../src/Pal.BattleSolver/Pal.BattleSolver.csproj")]
    [InlineData("../../tools/Pal.Extract/Pal.Extract.csproj")]
    [InlineData("../../src/Pal.Rpg/Pal.Rpg.csproj")]
    public void MultiLibrarySample_ReferencingRelease1OrConsumerProject_Fails(string refPath)
    {
        ReplaceInFile(
            "samples/Pal.Rpg.Demo/Pal.Rpg.Demo.csproj",
            "</ItemGroup>",
            $"  <ProjectReference Include=\"{refPath}\" />\n  </ItemGroup>");

        AssertFailsWithCode("project-reference");
    }

    [Theory]
    [InlineData("src/Pal.Gameplay.GAS/Pal.Gameplay.GAS.csproj")]
    [InlineData("src/Pal.Gameplay.Inventory/Pal.Gameplay.Inventory.csproj")]
    [InlineData("src/Pal.Gameplay.Interaction/Pal.Gameplay.Interaction.csproj")]
    [InlineData("src/Pal.Gameplay.TableData/Pal.Gameplay.TableData.csproj")]
    public void StandaloneCoreAndTableData_ReverseReferencingMultiLibrarySample_Fails(string libraryPath)
    {
        ReplaceInFile(
            libraryPath,
            "</ItemGroup>",
            "  <ProjectReference Include=\"../../samples/Pal.Rpg.Demo/Pal.Rpg.Demo.csproj\" />\n  </ItemGroup>");

        AssertFailsWithCode("project-reference");
    }

    [Fact]
    public void MultiLibrarySample_NonGodotSdk_Fails()
    {
        ReplaceInFile(
            "samples/Pal.Rpg.Demo/Pal.Rpg.Demo.csproj",
            "Sdk=\"Godot.NET.Sdk/4.7.2\"",
            "Sdk=\"Microsoft.NET.Sdk\"");

        AssertFailsWithCode("project-sdk");
    }

    [Theory]
    [InlineData("xunit", "2.9.3")]
    [InlineData("gdUnit4.api", "5.0.0")]
    [InlineData("Microsoft.NET.Test.Sdk", "17.14.1")]
    public void MultiLibrarySample_ForbiddenTestPackage_Fails(string packageId, string version)
    {
        ReplaceInFile(
            "samples/Pal.Rpg.Demo/Pal.Rpg.Demo.csproj",
            "</ItemGroup>",
            $"  <PackageReference Include=\"{packageId}\" Version=\"{version}\" />\n  </ItemGroup>");

        AssertFailsWithCode("package-policy");
    }

    [Fact]
    public void MultiLibrarySample_UsingWrongBannedSymbols_Fails()
    {
        ReplaceInFile(
            "samples/Pal.Rpg.Demo/Pal.Rpg.Demo.csproj",
            "BannedSymbols.Game.txt",
            "BannedSymbols.PureDotNet.txt");

        AssertFailsWithCode("analyzer-wiring");
    }

    [Fact]
    public void MultiLibrarySample_InternalsVisibleTo_Fails()
    {
        ReplaceInFile(
            "samples/Pal.Rpg.Demo/Pal.Rpg.Demo.csproj",
            "</ItemGroup>",
            "  <AssemblyAttribute Include=\"System.Runtime.CompilerServices.InternalsVisibleToAttribute\"><_Parameter1>Pal.Build.Tests</_Parameter1></AssemblyAttribute>\n  </ItemGroup>");

        AssertFailsWithCode("assembly-attribute");
    }

    [Theory]
    [InlineData("samples/Pal.Rpg.Demo/Scripts/BadLoader.cs", "namespace Pal.Rpg.Demo; class BadLoader { void M() { Godot.ProjectSettings.LoadResourcePack(\"x\"); } }\n")]
    [InlineData("samples/Pal.Rpg.Demo/Scripts/BadPath.cs", "namespace Pal.Rpg.Demo; class BadPath { const string Pack = \"res://external_assets.pck\"; }\n")]
    [InlineData("samples/Pal.Rpg.Demo/Scenes/BadScene.tscn", "[gd_scene format=3]\n[node name=\"Root\" type=\"Node\"]\npack_path = \"user://retail.pck\"\n")]
    [InlineData("samples/Pal.Rpg.Demo/project.godot", "[application]\nconfig/name=\"Pal.Rpg.Demo\"\nconfig/pack=\"pal.pck\"\n")]
    public void MultiLibrarySample_MountingExternalPck_Fails(string relativePath, string content)
    {
        Write(relativePath, content);

        AssertFailsWithCode("sample-no-external-pck");
    }

    [Fact]
    public async Task CiPreflight_ReportsForbiddenDependencyBeforeAnyTestOrBuild()
    {
        ReplaceInFile("src/Pal.BattleSolver/Pal.BattleSolver.csproj",
            "<ProjectReference Include=\"../Pal.Core/Pal.Core.csproj\" />",
            "<ProjectReference Include=\"../Pal.Game/Pal.Game.csproj\" />");
        using var processes = new FakeRepoFixture();
        processes.WriteFakeDotnet();
        var output = processes.CreateArtifactDir();
        var result = await PalCliProcessRunner.RunInProcessAsync(["ci", "preflight", "--repo-root", _root, "--out", output],
            environmentOverrides: processes.CreateIsolatedEnv());

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("[guardrail:project-reference]", result.StdErr, StringComparison.Ordinal);
        using var summary = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        Assert.Equal("ci preflight", summary.RootElement.GetProperty("command").GetString());
        Assert.Contains("[guardrail:project-reference]", summary.RootElement.GetProperty("errorMsg").GetString(), StringComparison.Ordinal);
        Assert.Empty(summary.RootElement.GetProperty("trxFiles").EnumerateArray());
        Assert.False(File.Exists(processes.CallsLogPath));
    }
}
