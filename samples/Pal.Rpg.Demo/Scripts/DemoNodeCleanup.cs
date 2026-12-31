using Godot;

namespace Pal.Rpg.Demo;

/// <summary>
/// Shared helper for safely detaching and queueing Godot nodes for deletion.
/// Callers tearing down a subscene that owns a <see cref="Interaction.SceneInteractionHost"/>
/// must invoke <see cref="Interaction.SceneInteractionHost.UnloadCleanup"/> before detaching
/// so interaction teardown remains atomic.
/// </summary>
internal static class DemoNodeCleanup
{
    public static void DetachAndQueueFree(Node? node, Node? expectedParent = null)
    {
        if (node is null || !GodotObject.IsInstanceValid(node))
        {
            return;
        }

        Node? parent = node.GetParent();
        if (parent is not null
            && GodotObject.IsInstanceValid(parent)
            && (expectedParent is null || ReferenceEquals(parent, expectedParent)))
        {
            parent.RemoveChild(node);
        }

        if (!node.IsQueuedForDeletion())
        {
            node.QueueFree();
        }
    }

    public static void ClearChildren(Node parent)
    {
        ArgumentNullException.ThrowIfNull(parent);

        foreach (Node child in parent.GetChildren())
        {
            DetachAndQueueFree(child, parent);
        }
    }
}
