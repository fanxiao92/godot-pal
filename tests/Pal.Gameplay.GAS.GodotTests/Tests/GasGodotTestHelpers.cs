#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Godot;
using static GdUnit4.Assertions;

namespace Pal.Gameplay.GAS.GodotTests;

/// <summary>
/// Shared test helpers for <c>Pal.Gameplay.GAS.GodotTests</c>:
/// scoped staged config directories under <c>res://Fixtures/</c>, deterministic <c>.tres</c>
/// SHA-256 hash verification, and detached Godot node cleanup.
/// </summary>
internal static class GasGodotTestHelpers
{
    public static Dictionary<string, string> ComputeTresHashes(string resRoot)
    {
        string globalRoot = ProjectSettings.GlobalizePath(resRoot);
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string filePath in Directory.EnumerateFiles(globalRoot, "*.tres", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            string relative = Path.GetRelativePath(globalRoot, filePath).Replace('\\', '/');
            hashes[relative] = hash;
        }

        return hashes;
    }

    public static void AssertTresHashesUnchanged(string resRoot, Dictionary<string, string> hashesBefore)
    {
        Dictionary<string, string> hashesAfter = ComputeTresHashes(resRoot);
        AssertThat(hashesAfter.Count).IsEqual(hashesBefore.Count);
        foreach (KeyValuePair<string, string> entry in hashesBefore)
        {
            AssertThat(hashesAfter.ContainsKey(entry.Key)).IsTrue();
            AssertThat(hashesAfter[entry.Key]).IsEqual(entry.Value);
        }
    }

    public static void FreeDetached(Node? node)
    {
        if (node is not null && GodotObject.IsInstanceValid(node))
        {
            node.Free();
        }
    }

    internal sealed class ScopedStagedConfigDirectory : IDisposable
    {
        private readonly string _globalDir;

        public ScopedStagedConfigDirectory(string prefix = "_tmp_gas_")
        {
            string unique = $"{prefix}{Guid.NewGuid():N}";
            ResRoot = $"res://Fixtures/{unique}";
            _globalDir = ProjectSettings.GlobalizePath(ResRoot);
            Directory.CreateDirectory(_globalDir);
        }

        public string ResRoot { get; }

        public void WriteText(string relativePath, string content)
        {
            string fullPath = Path.Combine(_globalDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            string? parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.WriteAllText(fullPath, content);
        }

        public void Dispose()
        {
            if (!Directory.Exists(_globalDir))
            {
                return;
            }

            try
            {
                Directory.Delete(_globalDir, recursive: true);
            }
            catch (Exception ex)
            {
                throw new AggregateException($"Failed to clean up staged test directory '{_globalDir}'.", ex);
            }
        }
    }
}
