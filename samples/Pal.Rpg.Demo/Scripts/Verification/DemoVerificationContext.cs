using Godot;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Execution context passed to each <see cref="IDemoVerificationScenario"/> running inside a real Godot <see cref="SceneTree"/>.
/// Provides an isolated per-scenario host node and deterministic process/physics frame stepping helpers.
/// </summary>
public sealed class DemoVerificationContext
{
    public DemoVerificationContext(SceneTree tree, Node scenarioRoot)
    {
        Tree = tree ?? throw new ArgumentNullException(nameof(tree));
        ScenarioRoot = scenarioRoot ?? throw new ArgumentNullException(nameof(scenarioRoot));
    }

    public SceneTree Tree { get; }

    public Node ScenarioRoot { get; }

    public async Task WaitProcessFramesAsync(int frames = 1)
    {
        if (frames < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(frames), frames, "Frame count must be at least 1.");
        }

        for (int i = 0; i < frames; i++)
        {
            await Tree.ToSignal(Tree, SceneTree.SignalName.ProcessFrame);
        }
    }

    public async Task WaitPhysicsFramesAsync(int frames = 1)
    {
        if (frames < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(frames), frames, "Physics frame count must be at least 1.");
        }

        for (int i = 0; i < frames; i++)
        {
            await Tree.ToSignal(Tree, SceneTree.SignalName.PhysicsFrame);
        }
    }
}
