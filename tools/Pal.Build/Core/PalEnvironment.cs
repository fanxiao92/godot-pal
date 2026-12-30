using Pal.Core.Logging;

namespace Pal.Build.Core;

internal static class PalEnvironment
{
    private static readonly StringComparer KeyComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private static readonly AsyncLocal<ScopedState?> CurrentScope = new();
    private static readonly AsyncLocal<PalCliIo?> ScopedIo = new();

    internal static PalCliIo? CurrentIo => ScopedIo.Value;

    internal static IReadOnlyDictionary<string, string?>? CurrentOverrides
    {
        get
        {
            var state = CurrentScope.Value;
            if (state is null)
            {
                return null;
            }

            lock (state.Gate)
            {
                return new Dictionary<string, string?>(state.Values, KeyComparer);
            }
        }
    }

    internal static string? Get(string name)
    {
        var state = CurrentScope.Value;
        if (state is not null)
        {
            lock (state.Gate)
            {
                if (state.Values.TryGetValue(name, out var value))
                {
                    return value;
                }
            }
        }

        return Environment.GetEnvironmentVariable(name);
    }

    internal static string GetTempPath()
    {
        if (CurrentScope.Value is not null)
        {
            var scoped = OperatingSystem.IsWindows()
                ? Get("TMP") ?? Get("TEMP") ?? Get("TMPDIR")
                : Get("TMPDIR") ?? Get("TMP") ?? Get("TEMP");
            if (!string.IsNullOrWhiteSpace(scoped))
            {
                return scoped;
            }
        }

        return Path.GetTempPath();
    }

    internal static DirectoryInfo CreateTempSubdirectory(string prefix)
    {
        if (CurrentScope.Value is null)
        {
            return Directory.CreateTempSubdirectory(prefix);
        }

        var path = Path.Combine(GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..12]);
        return Directory.CreateDirectory(path);
    }

    internal static void Set(string name, string? value)
    {
        var state = CurrentScope.Value;
        if (state is not null)
        {
            lock (state.Gate)
            {
                state.Values[name] = value;
            }

            return;
        }

        Environment.SetEnvironmentVariable(name, value);
    }

    internal static LogPathRedactor CreatePathRedactor(string? worktreeRoot = null, string? externalAssetsRoot = null)
    {
        if (CurrentScope.Value is null)
        {
            return LogPathRedactor.CreateFromEnvironment(worktreeRoot, externalAssetsRoot);
        }

        var effectiveWorktreeRoot = string.IsNullOrWhiteSpace(worktreeRoot)
            ? LogPathRedactor.TryDiscoverWorktreeRoot(Environment.CurrentDirectory)
                ?? LogPathRedactor.TryDiscoverWorktreeRoot(AppContext.BaseDirectory)
            : worktreeRoot;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Get("HOME");
        }

        var extraExternalRoots = new List<string>();
        var packDir = Get("PAL_ASSETS_PACK_DIR");
        if (!string.IsNullOrWhiteSpace(packDir))
        {
            extraExternalRoots.Add(packDir);
        }

        var rawDataDir = Get("PAL_RAW_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(rawDataDir))
        {
            extraExternalRoots.Add(rawDataDir);
        }

        return new LogPathRedactor(
            worktreeRoot: effectiveWorktreeRoot,
            externalAssetsRoot: externalAssetsRoot,
            homeRoot: home,
            caseInsensitive: OperatingSystem.IsWindows(),
            additionalExternalAssetRoots: extraExternalRoots);
    }

    internal static IDisposable Push(IEnumerable<KeyValuePair<string, string?>>? overrides)
    {
        var previous = CurrentScope.Value;
        if (overrides is null)
        {
            return NoOpScope.Instance;
        }

        var merged = new Dictionary<string, string?>(KeyComparer);
        if (previous is not null)
        {
            lock (previous.Gate)
            {
                foreach (var (key, value) in previous.Values)
                {
                    merged[key] = value;
                }
            }
        }

        foreach (var (key, value) in overrides)
        {
            merged[key] = value;
        }

        CurrentScope.Value = new ScopedState(merged);
        return new RestoreScope(previous);
    }

    internal static IDisposable PushIo(PalCliIo io)
    {
        var previous = ScopedIo.Value;
        ScopedIo.Value = io;
        return new RestoreIoScope(previous);
    }

    private sealed class ScopedState(Dictionary<string, string?> values)
    {
        public object Gate { get; } = new();
        public Dictionary<string, string?> Values { get; } = values;
    }

    private sealed class RestoreScope(ScopedState? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CurrentScope.Value = previous;
        }
    }

    private sealed class RestoreIoScope(PalCliIo? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ScopedIo.Value = previous;
        }
    }

    private sealed class NoOpScope : IDisposable
    {
        internal static readonly NoOpScope Instance = new();
        public void Dispose() { }
    }
}
