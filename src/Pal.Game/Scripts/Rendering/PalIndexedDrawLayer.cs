using System;
using Godot;

namespace Pal.Game.Rendering;

/// <summary>Lightweight Node2D draw layer inside an index SubViewport.
/// Renders pre-resolved RG8 indexed textures in exact painter order using pal_index_write.gdshader.</summary>
public partial class PalIndexedDrawLayer : Node2D
{
    private (Texture2D Texture, Vector2 Position)[] commands = Array.Empty<(Texture2D, Vector2)>();

    public int CommandCount => commands.Length;
    internal ReadOnlySpan<(Texture2D Texture, Vector2 Position)> Commands => commands;

    public void SetCommands((Texture2D Texture, Vector2 Position)[] resolvedCommands)
    {
        commands = resolvedCommands ?? Array.Empty<(Texture2D, Vector2)>();
        TextureFilter = TextureFilterEnum.Nearest;
        QueueRedraw();
    }

    public void Clear()
    {
        commands = Array.Empty<(Texture2D, Vector2)>();
        QueueRedraw();
    }

    public override void _Draw()
    {
        for (int i = 0; i < commands.Length; i++)
        {
            var (texture, position) = commands[i];
            DrawTexture(texture, position);
        }
    }
}
