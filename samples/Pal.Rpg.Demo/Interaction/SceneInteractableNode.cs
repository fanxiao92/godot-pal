using Godot;
using Pal.Gameplay.Interaction;
using CoreInteractableId = Pal.Gameplay.Interaction.InteractableId;

namespace Pal.Rpg.Demo.Interaction;

/// <summary>
/// Editor-visible Godot <see cref="Node2D"/> representing an interactable scene object.
/// Exposes inline <see cref="SceneInteractionOptionConfig"/> sub-resources, produces raw
/// <see cref="InteractableSpec"/> definitions without dropping authoring mistakes, and surfaces
/// live Godot <see cref="Node._GetConfigurationWarnings"/> diagnostics.
/// </summary>
[Tool]
[GlobalClass]
public partial class SceneInteractableNode : Node2D
{
    private readonly List<SceneInteractionOptionConfig> _subscribedOptions = [];

    private string _interactableId = string.Empty;
    private Godot.Collections.Array<SceneInteractionOptionConfig> _options = [];
    private string _defaultOptionId = string.Empty;
    private int _candidatePriority;
    private SceneInteractionHost? _attachedHost;

    [Export]
    public string InteractableId
    {
        get => _interactableId;
        set
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(_interactableId, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _interactableId = normalized;
            NotifyConfigurationChanged(notifyHostPeers: true);
        }
    }

    [Export]
    public Godot.Collections.Array<SceneInteractionOptionConfig> Options
    {
        get => _options;
        set
        {
            _options = value ?? [];
            RebindOptionChangeSignals();
            NotifyConfigurationChanged(notifyHostPeers: false);
        }
    }

    [Export]
    public string DefaultOptionId
    {
        get => _defaultOptionId;
        set
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(_defaultOptionId, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _defaultOptionId = normalized;
            NotifyConfigurationChanged(notifyHostPeers: false);
        }
    }

    [Export]
    public int CandidatePriority
    {
        get => _candidatePriority;
        set => _candidatePriority = value;
    }

    /// <summary>
    /// Optional non-serialized runtime dynamic option provider decoupled from static scene authoring.
    /// </summary>
    public InteractionOptionProvider? DynamicOptionProvider { get; set; }

    public override void _EnterTree()
    {
        base._EnterTree();
        _attachedHost = FindOwningHost();
        RebindOptionChangeSignals();
        NotifyConfigurationChanged(notifyHostPeers: true);

        if (!Engine.IsEditorHint()
            && IsNodeReady()
            && _attachedHost is not null
            && GodotObject.IsInstanceValid(_attachedHost))
        {
            _attachedHost.HandleNodeReady(this);
        }
    }

    public override void _Ready()
    {
        base._Ready();
        if (Engine.IsEditorHint())
        {
            return;
        }

        SceneInteractionHost? host = _attachedHost ?? FindOwningHost();
        _attachedHost = host;
        if (host is not null && GodotObject.IsInstanceValid(host))
        {
            host.HandleNodeReady(this);
        }
    }

    public override void _ExitTree()
    {
        UnbindOptionChangeSignals();

        SceneInteractionHost? host = _attachedHost ?? FindOwningHost();
        _attachedHost = null;
        if (host is not null && GodotObject.IsInstanceValid(host))
        {
            host.HandleNodeExitingTree(this);
        }

        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        base._Notification(what);
        if (what is (int)NotificationParented or (int)NotificationUnparented)
        {
            _attachedHost = IsInsideTree() ? FindOwningHost() : null;
            NotifyConfigurationChanged(notifyHostPeers: true);
        }
    }

    public override bool _Set(StringName property, Variant value)
    {
        if (property == PropertyName.Options
            || (Engine.IsEditorHint() && property.ToString().StartsWith("Options/", StringComparison.Ordinal)))
        {
            if (IsInsideTree())
            {
                CallDeferred(MethodName.RefreshOptionsBindingsDeferred);
            }
            else
            {
                RebindOptionChangeSignals();
            }
        }

        return false;
    }

    /// <summary>
    /// Explicitly projects this node's authored properties into an <see cref="InteractableSpec"/>,
    /// preserving invalid identifiers, null option slots, empty trigger sources, duplicate option IDs,
    /// and invalid/unknown default option references so <see cref="InteractableSpecValidator"/> can
    /// report every diagnostic cleanly.
    /// </summary>
    public InteractableSpec ToSpec()
    {
        CoreInteractableId parsedInteractableId = CoreInteractableId.TryParse(_interactableId, out CoreInteractableId validId)
            ? validId
            : CoreInteractableId.Invalid;

        var optionSpecs = new InteractionOptionSpec?[_options.Count];
        for (int i = 0; i < _options.Count; i++)
        {
            SceneInteractionOptionConfig? optionConfig = _options[i];
            optionSpecs[i] = optionConfig is null ? null : optionConfig.ToOptionSpec();
        }

        InteractionOptionId? parsedDefaultOptionId = null;
        if (!string.IsNullOrEmpty(_defaultOptionId))
        {
            parsedDefaultOptionId = InteractionOptionId.TryParse(_defaultOptionId, out InteractionOptionId validDefault)
                ? validDefault
                : InteractionOptionId.Invalid;
        }

        return new InteractableSpec(parsedInteractableId, optionSpecs, parsedDefaultOptionId);
    }

    public InteractionValidationReport ValidateSpec() => InteractableSpecValidator.Validate(ToSpec());

    public override string[] _GetConfigurationWarnings()
    {
        RebindOptionChangeSignals();

        var warnings = new List<string>();
        InteractionValidationReport specReport = ValidateSpec();
        for (int i = 0; i < specReport.Diagnostics.Count; i++)
        {
            InteractionValidationDiagnostic diagnostic = specReport.Diagnostics[i];
            warnings.Add($"[{diagnostic.Code}] {diagnostic.Message}");
        }

        SceneInteractionHost? host = FindOwningHost();
        if (host is not null && GodotObject.IsInstanceValid(host))
        {
            IReadOnlyList<SceneInteractionDiagnostic> duplicateDiagnostics = host.GetDuplicateIdDiagnosticsFor(this);
            for (int i = 0; i < duplicateDiagnostics.Count; i++)
            {
                warnings.Add(duplicateDiagnostics[i].FormatNodeWarning());
            }
        }

        return warnings.ToArray();
    }

    internal SceneInteractionHost? FindOwningHost()
    {
        Node? current = GetParent();
        while (current is not null)
        {
            if (current is SceneInteractionHost host)
            {
                return host;
            }

            current = current.GetParent();
        }

        return null;
    }

    private void RebindOptionChangeSignals()
    {
        UnbindOptionChangeSignals();

        for (int i = 0; i < _options.Count; i++)
        {
            SceneInteractionOptionConfig? option = _options[i];
            if (option is null || !GodotObject.IsInstanceValid(option))
            {
                continue;
            }

            if (ContainsReference(_subscribedOptions, option))
            {
                continue;
            }

            option.Changed += OnOptionConfigChanged;
            _subscribedOptions.Add(option);
        }
    }

    private void UnbindOptionChangeSignals()
    {
        for (int i = 0; i < _subscribedOptions.Count; i++)
        {
            SceneInteractionOptionConfig option = _subscribedOptions[i];
            if (GodotObject.IsInstanceValid(option))
            {
                option.Changed -= OnOptionConfigChanged;
            }
        }

        _subscribedOptions.Clear();
    }

    private void OnOptionConfigChanged() => NotifyConfigurationChanged(notifyHostPeers: false);

    private void RefreshOptionsBindingsDeferred()
    {
        if (!GodotObject.IsInstanceValid(this) || IsQueuedForDeletion())
        {
            return;
        }

        RebindOptionChangeSignals();
        NotifyConfigurationChanged(notifyHostPeers: false);
    }

    private void NotifyConfigurationChanged(bool notifyHostPeers)
    {
        if (IsInsideTree())
        {
            UpdateConfigurationWarnings();
        }

        SceneInteractionHost? host = _attachedHost ?? FindOwningHost();
        if (host is null || !GodotObject.IsInstanceValid(host))
        {
            return;
        }

        if (notifyHostPeers)
        {
            host.RefreshConfigurationWarnings();
        }
        else
        {
            host.RefreshHostConfigurationWarningsOnly();
        }
    }

    private static bool ContainsReference(List<SceneInteractionOptionConfig> items, SceneInteractionOptionConfig candidate)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (ReferenceEquals(items[i], candidate))
            {
                return true;
            }
        }

        return false;
    }
}
