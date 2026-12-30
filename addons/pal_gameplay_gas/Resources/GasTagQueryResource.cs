#nullable enable
using System;
using System.Collections.Generic;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Pure-data recursive Godot Resource isomorphic 1:1 with <see cref="GameplayTagQuery"/>.
/// Supports leaf predicates (<see cref="GameplayTagQueryKind.AllTags"/>,
/// <see cref="GameplayTagQueryKind.AnyTags"/>, <see cref="GameplayTagQueryKind.NoTags"/>)
/// with per-node <see cref="GameplayTagMatchMode"/>, and boolean combinators
/// (<see cref="GameplayTagQueryKind.And"/>, <see cref="GameplayTagQueryKind.Or"/>,
/// <see cref="GameplayTagQueryKind.Not"/>).
/// </summary>
[Tool]
[GlobalClass]
public partial class GasTagQueryResource : Resource
{
    [Export]
    public GameplayTagQueryKind Kind { get; set; }

    [Export]
    public GameplayTagMatchMode MatchMode { get; set; }

    [Export]
    public global::Godot.Collections.Array<string> Tags { get; set; } = new();

    [Export]
    public global::Godot.Collections.Array<GasTagQueryResource> Children { get; set; } = new();

    /// <summary>
    /// Converts this resource tree into an immutable pure .NET <see cref="GameplayTagQuery"/>.
    /// Tracks active recursion ancestors by object reference to detect directed cycles cleanly.
    /// </summary>
    public GameplayTagQuery ToSpec()
    {
        var activePath = new HashSet<GasTagQueryResource>(ReferenceEqualityComparer.Instance);
        return ConvertNode(this, activePath, "Query");
    }

    private static GameplayTagQuery ConvertNode(
        GasTagQueryResource node,
        HashSet<GasTagQueryResource> activePath,
        string path)
    {
        if (!activePath.Add(node))
        {
            throw new InvalidOperationException(
                $"Circular GasTagQueryResource reference detected at '{path}'.");
        }

        try
        {
            if (!Enum.IsDefined(node.Kind))
            {
                throw new InvalidOperationException(
                    $"Invalid GameplayTagQueryKind value '{(int)node.Kind}' at '{path}'.");
            }

            switch (node.Kind)
            {
                case GameplayTagQueryKind.AllTags:
                case GameplayTagQueryKind.AnyTags:
                case GameplayTagQueryKind.NoTags:
                    return ConvertLeaf(node, path);

                case GameplayTagQueryKind.And:
                    return GameplayTagQuery.And(ConvertChildren(node, activePath, path));

                case GameplayTagQueryKind.Or:
                    return GameplayTagQuery.Or(ConvertChildren(node, activePath, path));

                case GameplayTagQueryKind.Not:
                    return ConvertNot(node, activePath, path);

                default:
                    throw new InvalidOperationException(
                        $"Unsupported GameplayTagQueryKind '{node.Kind}' at '{path}'.");
            }
        }
        finally
        {
            activePath.Remove(node);
        }
    }

    private static GameplayTagQuery ConvertLeaf(GasTagQueryResource node, string path)
    {
        if (!Enum.IsDefined(node.MatchMode))
        {
            throw new InvalidOperationException(
                $"Invalid GameplayTagMatchMode value '{(int)node.MatchMode}' at '{path}'.");
        }

        global::Godot.Collections.Array<string>? rawTags = node.Tags;
        int count = rawTags?.Count ?? 0;
        var parsedTags = count == 0 ? Array.Empty<GameplayTag>() : new GameplayTag[count];

        for (int i = 0; i < count; i++)
        {
            string? raw = rawTags![i];
            if (!GameplayTag.TryParse(raw, out GameplayTag tag))
            {
                throw new InvalidOperationException(
                    $"Invalid gameplay tag '{raw ?? "<null>"}' at '{path}.Tags[{i}]'.");
            }

            parsedTags[i] = tag;
        }

        return node.Kind switch
        {
            GameplayTagQueryKind.AllTags => GameplayTagQuery.AllTags(parsedTags, node.MatchMode),
            GameplayTagQueryKind.AnyTags => GameplayTagQuery.AnyTags(parsedTags, node.MatchMode),
            GameplayTagQueryKind.NoTags => GameplayTagQuery.NoTags(parsedTags, node.MatchMode),
            _ => throw new InvalidOperationException($"Unexpected leaf query kind '{node.Kind}' at '{path}'."),
        };
    }

    private static GameplayTagQuery[] ConvertChildren(
        GasTagQueryResource node,
        HashSet<GasTagQueryResource> activePath,
        string path)
    {
        global::Godot.Collections.Array<GasTagQueryResource>? children = node.Children;
        if (children is null || children.Count == 0)
        {
            return Array.Empty<GameplayTagQuery>();
        }

        var converted = new GameplayTagQuery[children.Count];
        for (int i = 0; i < children.Count; i++)
        {
            GasTagQueryResource? child = children[i];
            if (child is null)
            {
                throw new InvalidOperationException(
                    $"Null child GasTagQueryResource at '{path}.Children[{i}]'.");
            }

            converted[i] = ConvertNode(child, activePath, $"{path}.Children[{i}]");
        }

        return converted;
    }

    private static GameplayTagQuery ConvertNot(
        GasTagQueryResource node,
        HashSet<GasTagQueryResource> activePath,
        string path)
    {
        global::Godot.Collections.Array<GasTagQueryResource>? children = node.Children;
        if (children is null || children.Count != 1)
        {
            throw new InvalidOperationException(
                $"GasTagQueryResource with Kind=Not at '{path}' requires exactly 1 child query (found {children?.Count ?? 0}).");
        }

        GasTagQueryResource? operand = children[0];
        if (operand is null)
        {
            throw new InvalidOperationException(
                $"Null operand GasTagQueryResource at '{path}.Children[0]'.");
        }

        return GameplayTagQuery.Not(ConvertNode(operand, activePath, $"{path}.Children[0]"));
    }
}
