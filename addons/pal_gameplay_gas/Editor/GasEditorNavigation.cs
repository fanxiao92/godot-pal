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
    /// Resolves the target <see cref="Resource"/> for a diagnostic, preferring its already-loaded
    /// <see cref="GasResourceValidationDiagnostic.Resource"/> reference and falling back to an
    /// uncached <see cref="ResourceLoader.Load"/> when <see cref="GasResourceValidationDiagnostic.ResourcePath"/>
    /// points to an existing loadable resource.
    /// </summary>
    public static Resource? ResolveDiagnosticResource(GasResourceValidationDiagnostic? diagnostic)
    {
        if (diagnostic is null)
        {
            return null;
        }

        if (diagnostic.Resource is not null && GodotObject.IsInstanceValid(diagnostic.Resource))
        {
            return diagnostic.Resource;
        }

        if (string.IsNullOrWhiteSpace(diagnostic.ResourcePath) ||
            !ResourceLoader.Exists(diagnostic.ResourcePath))
        {
            return null;
        }

        return ResourceLoader.Load<Resource>(
            diagnostic.ResourcePath,
            cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
    }

    /// <summary>
    /// Navigates the Godot Editor to the offending diagnostic's <c>.tres</c> file and resource
    /// using <see cref="EditorInterface.Singleton"/>. Returns <see langword="false"/> safely
    /// when not running inside the Godot Editor.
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

        bool navigated = false;
        if (!string.IsNullOrWhiteSpace(diagnostic.ResourcePath))
        {
            editorInterface.SelectFile(diagnostic.ResourcePath);
            navigated = true;
        }

        Resource? targetResource = ResolveDiagnosticResource(diagnostic);
        if (targetResource is not null && GodotObject.IsInstanceValid(targetResource))
        {
            editorInterface.EditResource(targetResource);
            navigated = true;
        }

        return navigated;
    }
}
