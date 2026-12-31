using Godot;
using Pal.Gameplay.Interaction;

namespace Pal.Rpg.Demo.Interaction;

/// <summary>
/// Inline Godot <see cref="Resource"/> sub-resource authored directly on <see cref="SceneInteractableNode"/>.
/// Fields mirror <see cref="InteractionOptionSpec"/> without requiring external resource files or hardcoded display prose.
/// </summary>
[Tool]
[GlobalClass]
public partial class SceneInteractionOptionConfig : Resource
{
    private string _optionId = string.Empty;
    private InteractionTriggerSources _allowedSources = InteractionTriggerSources.Manual;
    private int _priority;
    private InteractionCompletionMode _completionMode = InteractionCompletionMode.External;

    [Export]
    public string OptionId
    {
        get => _optionId;
        set
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(_optionId, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _optionId = normalized;
            EmitChanged();
        }
    }

    [Export]
    public InteractionTriggerSources AllowedSources
    {
        get => _allowedSources;
        set
        {
            if (_allowedSources == value)
            {
                return;
            }

            _allowedSources = value;
            EmitChanged();
        }
    }

    [Export]
    public int Priority
    {
        get => _priority;
        set
        {
            if (_priority == value)
            {
                return;
            }

            _priority = value;
            EmitChanged();
        }
    }

    [Export]
    public InteractionCompletionMode CompletionMode
    {
        get => _completionMode;
        set
        {
            if (_completionMode == value)
            {
                return;
            }

            _completionMode = value;
            EmitChanged();
        }
    }

    /// <summary>
    /// Converts this authored sub-resource into an <see cref="InteractionOptionSpec"/> while preserving
    /// invalid identifiers, empty sources, and undefined enum values verbatim for <see cref="InteractableSpecValidator"/>.
    /// </summary>
    public InteractionOptionSpec ToOptionSpec()
    {
        InteractionOptionId parsedId = InteractionOptionId.TryParse(_optionId, out InteractionOptionId validId)
            ? validId
            : InteractionOptionId.Invalid;

        return new InteractionOptionSpec(
            OptionId: parsedId,
            AllowedSources: _allowedSources,
            Priority: _priority,
            CompletionMode: _completionMode);
    }
}
