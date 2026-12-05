using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;

namespace Pal.Game.Tests;

// The project autoload enters the tree before the GdUnit runner starts accepting
// tests. Keep definitions alive even when a fixture releases the last instance.
public partial class GameTestHost : Node
{
    private readonly List<CSharpScript> scriptDefinitions = [];

    public override void _EnterTree()
    {
        GameProjectMount.EnsureMounted();
        var paths = typeof(Main).Assembly.GetTypes()
            .Concat(typeof(GameTestHost).Assembly.GetTypes())
            .Where(type => typeof(GodotObject).IsAssignableFrom(type))
            .SelectMany(type => type.GetCustomAttributes<ScriptPathAttribute>(inherit: false))
            .Select(attribute => attribute.Path)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal);

        foreach (string path in paths)
        {
            // Assembly metadata identifies live scripts; do not inspect stale uid
            // files or create a second registry for scripts no longer on disk.
            if (!Godot.FileAccess.FileExists(path)) continue;
            var script = ResourceLoader.Load<CSharpScript>(path, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
                ?? throw new InvalidOperationException("Test host could not retain C# script definition: " + path);
            scriptDefinitions.Add(script);
        }
        // Godot #109711: retain the definitions, not mutable Resource instances.
        // The autoload owns these references until the test process shuts down.
    }
}
