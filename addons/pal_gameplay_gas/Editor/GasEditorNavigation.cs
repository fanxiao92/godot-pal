#nullable enable
using System;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Safe click-to-jump navigation helper for GAS static validation diagnostics.
/// Selects the offending <c>.tres</c> file in the Godot FileSystem dock and inspects it
/// in the Inspector when running inside the Godot Editor, while failing safely (returning
/// <see langword="false"/> without throwing) in headless or non-editor runs.
/// </summary>
public static class GasEditorNavigation
{
    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="resourcePath"/> is non-empty and points to
    /// an existing file or directory that can safely be selected in the Godot Editor FileSystem dock.
    /// </summary>
    public static bool PathExistsForSelection(string? resourcePath)
    {
        if (string.IsNullOrWhiteSpace(resourcePath))
        {
            return false;
        }

        return FileAccess.FileExists(resourcePath) || DirAccess.DirExistsAbsolute(resourcePath);
    }

    /// <summary>
    /// Resolves the target <see cref="Resource"/> for editor inspection.
    /// When <see cref="GasResourceValidationDiagnostic.ResourcePath"/> is non-empty and exists on disk,
    /// loads via <see cref="ResourceLoader.CacheMode.Reuse"/> so the Godot Inspector edits the live
    /// cached resource rather than a detached <see cref="ResourceLoader.CacheMode.IgnoreDeep"/> copy.
    /// Falls back to <see cref="GasResourceValidationDiagnostic.Resource"/> only when
    /// <see cref="GasResourceValidationDiagnostic.ResourcePath"/> is empty/virtual.
    /// </summary>
    public static Resource? ResolveDiagnosticResource(GasResourceValidationDiagnostic? diagnostic)
    {
        if (diagnostic is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(diagnostic.ResourcePath))
        {
            if (!FileAccess.FileExists(diagnostic.ResourcePath) ||
                !ResourceLoader.Exists(diagnostic.ResourcePath))
            {
                return null;
            }

            return ResourceLoader.Load<Resource>(
                diagnostic.ResourcePath,
                cacheMode: ResourceLoader.CacheMode.Reuse);
        }

        if (diagnostic.Resource is not null && GodotObject.IsInstanceValid(diagnostic.Resource))
        {
            return diagnostic.Resource;
        }

        return null;
    }

    /// <summary>
    /// Navigates the Godot Editor to the offending diagnostic's <c>.tres</c> file and resource
    /// using <see cref="EditorInterface.Singleton"/>. Returns <see langword="false"/> safely
    /// when not running inside the Godot Editor or when the diagnostic target does not exist.
    /// </summary>
    public static bool NavigateToDiagnostic(GasResourceValidationDiagnostic? diagnostic)
    {
        if (diagnostic is null || !Engine.IsEditorHint())
        {
            return false;
        }

        EditorInterface? editorInterface = EditorInterface.Singleton;
        if (editorInterface is null || !GodotObject.IsInstanceValid(editorInterface))
        {
            return false;
        }

        return DispatchNavigation(
            diagnostic,
            editorInterface.SelectFile,
            editorInterface.EditResource);
    }

    internal static bool DispatchNavigation(
        GasResourceValidationDiagnostic? diagnostic,
        Action<string> selectFile,
        Action<Resource> editResource)
    {
        if (diagnostic is null)
        {
            return false;
        }

        bool navigated = false;
        if (PathExistsForSelection(diagnostic.ResourcePath))
        {
            selectFile(diagnostic.ResourcePath);
            navigated = true;
        }

        Resource? targetResource = ResolveDiagnosticResource(diagnostic);
        if (targetResource is not null && GodotObject.IsInstanceValid(targetResource))
        {
            editResource(targetResource);
            navigated = true;
        }

        return navigated;
    }
}
