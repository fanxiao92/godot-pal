using System;
using System.IO;
using Pal.Game.Tests.E2E;

namespace Pal.Game.Tests;

internal static class PalBuildProcessFixture
{
    internal static string Dotnet => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";

    internal static string AssemblyPath => ResolveAssembly(Environment.GetEnvironmentVariable("PAL_GAME_TEST_BUILD_ASSEMBLY"));

    internal static string ResolveAssembly(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !string.Equals(Path.GetFileName(path), "Pal.Build.dll", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new InvalidOperationException("The running Pal.Build assembly is required for Game process fixtures.");
        return path;
    }

    internal static ExternalPolicyBridge CreateDemoPolicy() =>
        new("c1-demo-ai", Dotnet, [AssemblyPath, "c1-demo-policy"]);
}
