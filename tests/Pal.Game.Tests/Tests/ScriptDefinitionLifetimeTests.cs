using System;
using System.Runtime.CompilerServices;
using GdUnit4;
using Godot;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Profiles")]
public class ScriptDefinitionLifetimeTests
{
    [TestCase]
    public void ScriptDefinitionSurvivesLastInstanceReleaseAndFullCollection()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        AssertThat(tree.Root.GetNodeOrNull<Node>("GameTestHost")).IsNotNull();

        ulong scriptId = ConstructReadAndRelease(17);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        AssertThat(ConstructReadAndRelease(29)).IsEqual(scriptId);
    }

    // Only a native identity leaves this frame: neither the Resource instance nor
    // its Script wrapper may accidentally keep the definition alive during GC.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong ConstructReadAndRelease(int roleId)
    {
        var source = new PalWalkFramesSource { RoleId = roleId, Field = "rgwWalkFrames" };
        AssertThat(source.Get(PalWalkFramesSource.PropertyName.RoleId).AsInt32()).IsEqual(roleId);
        AssertThat(source.Get(PalWalkFramesSource.PropertyName.Field).AsString()).IsEqual("rgwWalkFrames");
        var script = source.GetScript().As<CSharpScript>();
        AssertThat(script).IsNotNull();
        return script.GetInstanceId();
    }
}
