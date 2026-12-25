using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Pal.Analyzers.Tests;

public sealed class ReliabilityGuardAnalyzerTests
{
    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string assemblyName, params string[] sources) =>
        AnalyzerTestHarness.AnalyzeAsync<ReliabilityGuardAnalyzer>(assemblyName, sources);

    [Fact]
    public async Task PAL0010_rejects_untyped_empty_catch_and_Windows_only_Normal_ReadOnly_FileAttributes()
    {
        var badCatch = await AnalyzeAsync("Pal.Core",
            """
            namespace Pal.Core.Save;
            public sealed class Cleanup {
                public void Run() { try { } catch { } }
            }
            """);
        Assert.Single(badCatch, d => d.Id == ReliabilityGuardAnalyzer.SilentCatchAndPlatformAttrId);

        var badAttrs = await AnalyzeAsync("Pal.Game.Tests",
            """
            using System.IO;
            namespace Pal.Game.Tests;
            public sealed class AttrTest {
                public FileAttributes Bad() => FileAttributes.Normal | FileAttributes.ReadOnly;
            }
            """);
        Assert.Single(badAttrs, d => d.Id == ReliabilityGuardAnalyzer.SilentCatchAndPlatformAttrId);

        var good = await AnalyzeAsync("Pal.Core",
            """
            using System.IO;
            namespace Pal.Core.Save;
            public sealed class SafeCleanup {
                public FileAttributes Good() => FileAttributes.ReadOnly;
                public void Run() { try { } catch (IOException) { } }
            }
            """);
        Assert.DoesNotContain(good, d => d.Id == ReliabilityGuardAnalyzer.SilentCatchAndPlatformAttrId);
    }
}
