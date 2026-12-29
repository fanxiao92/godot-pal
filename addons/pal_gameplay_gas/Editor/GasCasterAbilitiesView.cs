#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Godot;

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Thin sub-view for <c>Caster</c> abilities inside <see cref="GasPlaygroundPanelView"/>:
/// grant/revoke by source, deduplicated granted abilities table with live
/// <see cref="GasPlaygroundSession.CanActivateAbility"/> pre-check, multi-target activation
/// with optional named parameters, and structured last-activation result summary.
/// </summary>
[Tool]
public partial class GasCasterAbilitiesView : VBoxContainer
{
    private readonly List<string> _availableAbilityIds = new();
    private readonly List<GasPlaygroundGrantedAbilityInfo> _grantedAbilities = new();
    private readonly List<TreeItem> _grantedItems = new();

    private OptionButton _abilityIdOption = null!;
    private LineEdit _abilitySourceIdEdit = null!;
    private LineEdit _abilitySourceCategoryEdit = null!;
    private Button _grantAbilityButton = null!;
    private Button _revokeAbilityBySourceButton = null!;

    private Tree _grantedAbilitiesTree = null!;
    private Button _revokeSelectedAbilityHandleButton = null!;
    private LineEdit _activationParametersEdit = null!;
    private Button _activateAbilityButton = null!;
    private Label _precheckStatusLabel = null!;
    private TextEdit _lastActivationResultText = null!;

    private GasPlaygroundSession? _session;
    private Action<string>? _reportFeedback;
    private string _selectedGrantedAbilityId = string.Empty;
    private bool _isRefreshing;
    private bool _isCleanedUp;

    public GasCasterAbilitiesView()
    {
        Name = "CasterAbilitiesView";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        BuildUi();
    }

    public OptionButton AbilityIdOption => _abilityIdOption;

    public LineEdit AbilitySourceIdEdit => _abilitySourceIdEdit;

    public LineEdit AbilitySourceCategoryEdit => _abilitySourceCategoryEdit;

    public Button GrantAbilityButton => _grantAbilityButton;

    public Button RevokeAbilityBySourceButton => _revokeAbilityBySourceButton;

    public Tree GrantedAbilitiesTree => _grantedAbilitiesTree;

    public Button RevokeSelectedAbilityHandleButton => _revokeSelectedAbilityHandleButton;

    public LineEdit ActivationParametersEdit => _activationParametersEdit;

    public Button ActivateAbilityButton => _activateAbilityButton;

    public Label PrecheckStatusLabel => _precheckStatusLabel;

    public TextEdit LastActivationResultText => _lastActivationResultText;

    public void Bind(GasPlaygroundSession? session, Action<string>? reportFeedback)
    {
        _session = session;
        _reportFeedback = reportFeedback;
    }

    public void Refresh(GasPlaygroundSession? session)
    {
        if (_isCleanedUp)
        {
            return;
        }

        _session = session;
        _isRefreshing = true;
        try
        {
            RefreshAvailableAbilityOptions(session);
            RefreshGrantedAbilitiesTree(session);
            RefreshLastActivationResult(session);
        }
        finally
        {
            _isRefreshing = false;
        }

        RefreshLivePrecheck();
    }

    public bool SelectAbilityForGrant(string abilityId)
    {
        for (int i = 0; i < _availableAbilityIds.Count; i++)
        {
            if (string.Equals(_availableAbilityIds[i], abilityId, StringComparison.OrdinalIgnoreCase))
            {
                _abilityIdOption.Selected = i;
                return true;
            }
        }

        return false;
    }

    public bool SelectGrantedAbility(string abilityId)
    {
        for (int i = 0; i < _grantedAbilities.Count; i++)
        {
            if (string.Equals(_grantedAbilities[i].AbilityId, abilityId, StringComparison.OrdinalIgnoreCase))
            {
                _selectedGrantedAbilityId = _grantedAbilities[i].AbilityId;
                if (i < _grantedItems.Count)
                {
                    _isRefreshing = true;
                    try
                    {
                        _grantedItems[i].Select(0);
                    }
                    finally
                    {
                        _isRefreshing = false;
                    }
                }

                RefreshLivePrecheck();
                return true;
            }
        }

        return false;
    }

    public void Cleanup()
    {
        if (_isCleanedUp)
        {
            return;
        }

        _isCleanedUp = true;
        _session = null;
        _reportFeedback = null;
        _availableAbilityIds.Clear();
        _grantedAbilities.Clear();
        _grantedItems.Clear();

        if (_grantAbilityButton is not null && GodotObject.IsInstanceValid(_grantAbilityButton))
        {
            _grantAbilityButton.Pressed -= OnGrantAbilityPressed;
        }

        if (_revokeAbilityBySourceButton is not null && GodotObject.IsInstanceValid(_revokeAbilityBySourceButton))
        {
            _revokeAbilityBySourceButton.Pressed -= OnRevokeAbilityBySourcePressed;
        }

        if (_revokeSelectedAbilityHandleButton is not null && GodotObject.IsInstanceValid(_revokeSelectedAbilityHandleButton))
        {
            _revokeSelectedAbilityHandleButton.Pressed -= OnRevokeSelectedAbilityHandlePressed;
        }

        if (_activateAbilityButton is not null && GodotObject.IsInstanceValid(_activateAbilityButton))
        {
            _activateAbilityButton.Pressed -= OnActivateAbilityPressed;
        }

        if (_grantedAbilitiesTree is not null && GodotObject.IsInstanceValid(_grantedAbilitiesTree))
        {
            _grantedAbilitiesTree.ItemSelected -= OnGrantedAbilityRowSelected;
        }

        if (_activationParametersEdit is not null && GodotObject.IsInstanceValid(_activationParametersEdit))
        {
            _activationParametersEdit.TextChanged -= OnActivationParametersChanged;
        }
    }

    public override void _ExitTree()
    {
        Cleanup();
    }

    private void BuildUi()
    {
        // 1. Grant / Revoke by Source bar
        var grantRow = new HBoxContainer { Name = "AbilityGrantRow" };
        grantRow.AddChild(new Label { Text = "Ability:" });

        _abilityIdOption = new OptionButton
        {
            Name = "AbilityIdOption",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        grantRow.AddChild(_abilityIdOption);

        _abilitySourceIdEdit = new LineEdit
        {
            Name = "AbilitySourceIdEdit",
            PlaceholderText = "GrantSource Id (e.g. class.mage)",
            Text = "playground.manual",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        grantRow.AddChild(_abilitySourceIdEdit);

        _abilitySourceCategoryEdit = new LineEdit
        {
            Name = "AbilitySourceCategoryEdit",
            PlaceholderText = "Category (optional)",
            CustomMinimumSize = new Vector2(110, 0),
        };
        grantRow.AddChild(_abilitySourceCategoryEdit);

        _grantAbilityButton = new Button
        {
            Name = "GrantAbilityButton",
            Text = "Grant",
        };
        _grantAbilityButton.Pressed += OnGrantAbilityPressed;
        grantRow.AddChild(_grantAbilityButton);

        _revokeAbilityBySourceButton = new Button
        {
            Name = "RevokeAbilityBySourceButton",
            Text = "Revoke Source",
        };
        _revokeAbilityBySourceButton.Pressed += OnRevokeAbilityBySourcePressed;
        grantRow.AddChild(_revokeAbilityBySourceButton);

        AddChild(grantRow);

        // 2. Deduplicated Granted Abilities table
        _grantedAbilitiesTree = new Tree
        {
            Name = "GrantedAbilitiesTree",
            Columns = 3,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SelectMode = Tree.SelectModeEnum.Row,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 95),
        };
        _grantedAbilitiesTree.SetColumnTitle(0, "AbilityId (Deduplicated)");
        _grantedAbilitiesTree.SetColumnTitle(1, "Grant Sources / Handles");
        _grantedAbilitiesTree.SetColumnTitle(2, "Live CanActivateAbility");
        _grantedAbilitiesTree.SetColumnExpand(0, true);
        _grantedAbilitiesTree.SetColumnExpand(1, true);
        _grantedAbilitiesTree.SetColumnExpand(2, true);
        _grantedAbilitiesTree.ItemSelected += OnGrantedAbilityRowSelected;
        AddChild(_grantedAbilitiesTree);

        // 3. Activation + Live precheck bar
        var activateRow = new HBoxContainer { Name = "AbilityActivateRow" };
        activateRow.AddChild(new Label { Text = "Params:" });

        _activationParametersEdit = new LineEdit
        {
            Name = "ActivationParametersEdit",
            PlaceholderText = "Optional key=value (e.g. fire_damage=-30, burn_tick=-5)",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _activationParametersEdit.TextChanged += OnActivationParametersChanged;
        activateRow.AddChild(_activationParametersEdit);

        _activateAbilityButton = new Button
        {
            Name = "ActivateAbilityButton",
            Text = "Activate on Checked Targets",
        };
        _activateAbilityButton.Pressed += OnActivateAbilityPressed;
        activateRow.AddChild(_activateAbilityButton);

        _revokeSelectedAbilityHandleButton = new Button
        {
            Name = "RevokeSelectedAbilityHandleButton",
            Text = "Revoke Handle",
        };
        _revokeSelectedAbilityHandleButton.Pressed += OnRevokeSelectedAbilityHandlePressed;
        activateRow.AddChild(_revokeSelectedAbilityHandleButton);

        AddChild(activateRow);

        _precheckStatusLabel = new Label
        {
            Name = "PrecheckStatusLabel",
            Text = "CanActivateAbility: (select a granted ability)",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        AddChild(_precheckStatusLabel);

        // 4. Structured Last Activation Result
        AddChild(new Label { Text = "Last Activation Result:" });
        _lastActivationResultText = new TextEdit
        {
            Name = "LastActivationResultText",
            Editable = false,
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 90),
            Text = GasPlaygroundSession.CustomExecutionRuntimeNote,
        };
        AddChild(_lastActivationResultText);
    }

    private void RefreshAvailableAbilityOptions(GasPlaygroundSession? session)
    {
        string previousId = GetSelectedAvailableAbilityId();
        _availableAbilityIds.Clear();
        _abilityIdOption.Clear();

        if (session is null || !session.IsReady)
        {
            return;
        }

        IReadOnlyList<string> ids = session.AvailableAbilityIds;
        int restoredIndex = 0;
        for (int i = 0; i < ids.Count; i++)
        {
            _availableAbilityIds.Add(ids[i]);
            _abilityIdOption.AddItem(ids[i], i);
            if (string.Equals(ids[i], previousId, StringComparison.OrdinalIgnoreCase))
            {
                restoredIndex = i;
            }
        }

        if (_availableAbilityIds.Count > 0)
        {
            _abilityIdOption.Selected = restoredIndex;
        }
    }

    private void RefreshGrantedAbilitiesTree(GasPlaygroundSession? session)
    {
        _grantedAbilities.Clear();
        _grantedItems.Clear();
        _grantedAbilitiesTree.Clear();
        TreeItem root = _grantedAbilitiesTree.CreateItem();

        GasPlaygroundUnitSnapshot? caster = session is { IsReady: true }
            ? session.GetUnitSnapshot(GasPlaygroundSession.CasterUnitId)
            : null;
        if (caster is null)
        {
            _selectedGrantedAbilityId = string.Empty;
            return;
        }

        int restoredIndex = -1;
        for (int i = 0; i < caster.GrantedAbilities.Count; i++)
        {
            GasPlaygroundGrantedAbilityInfo info = caster.GrantedAbilities[i];
            _grantedAbilities.Add(info);

            TreeItem row = _grantedAbilitiesTree.CreateItem(root);
            row.SetMetadata(0, i);
            row.SetText(0, info.AbilityId);
            row.SetText(1, FormatAbilityGrants(info));
            row.SetText(2, FormatPrecheck(info.CanActivate));
            row.SetCustomColor(2, info.CanActivate.IsSuccess
                ? new Color(0.55f, 0.95f, 0.55f)
                : new Color(1.0f, 0.55f, 0.45f));

            _grantedItems.Add(row);

            if (string.Equals(info.AbilityId, _selectedGrantedAbilityId, StringComparison.OrdinalIgnoreCase))
            {
                restoredIndex = i;
            }
        }

        if (restoredIndex < 0 && _grantedAbilities.Count > 0)
        {
            restoredIndex = 0;
        }

        if (restoredIndex >= 0)
        {
            _selectedGrantedAbilityId = _grantedAbilities[restoredIndex].AbilityId;
            _grantedItems[restoredIndex].Select(0);
        }
        else
        {
            _selectedGrantedAbilityId = string.Empty;
        }
    }

    private void RefreshLivePrecheck()
    {
        if (_isCleanedUp)
        {
            return;
        }

        if (_session is null || !_session.IsReady)
        {
            _precheckStatusLabel.Text = "CanActivateAbility: Playground not ready.";
            _activateAbilityButton.Disabled = true;
            return;
        }

        string abilityId = _selectedGrantedAbilityId;
        if (string.IsNullOrEmpty(abilityId))
        {
            _precheckStatusLabel.Text = "CanActivateAbility: Grant and select an ability on Caster.";
            _activateAbilityButton.Disabled = true;
            return;
        }

        if (!GasPlaygroundInputParser.TryParseNamedParameters(
                _activationParametersEdit.Text,
                out IReadOnlyDictionary<string, double>? parameters,
                out string? parseError))
        {
            _precheckStatusLabel.Text = $"CanActivateAbility ({abilityId}): Parameter parse error — {parseError}";
            _activateAbilityButton.Disabled = true;
            return;
        }

        GasResult precheck = _session.CanActivateAbility(abilityId, parameters);
        int selectedTargets = _session.SelectedTargets.Count;
        _precheckStatusLabel.Text =
            $"CanActivateAbility ({abilityId}, targets={selectedTargets}): {FormatPrecheck(precheck)}";
        _activateAbilityButton.Disabled = false;
    }

    private void RefreshLastActivationResult(GasPlaygroundSession? session)
    {
        GasPlaygroundActivationOutcome? outcome = session?.LastActivationOutcome;
        if (outcome is null)
        {
            _lastActivationResultText.Text =
                $"No ability activated yet.\nNote: {GasPlaygroundSession.CustomExecutionRuntimeNote}";
            return;
        }

        var sb = new StringBuilder();
        sb.Append("Ability: ").AppendLine(outcome.AbilityId);
        sb.Append("Status: ")
          .Append(outcome.WasCommitted ? "Committed" : "Blocked")
          .Append(" | FailureReason: ")
          .Append(outcome.FailureReason);
        if (!string.IsNullOrWhiteSpace(outcome.Message))
        {
            sb.Append(" — ").Append(outcome.Message);
        }

        sb.AppendLine();

        if (outcome.CooldownResult.HasValue)
        {
            EffectApplyResult cd = outcome.CooldownResult.Value;
            sb.Append("Cooldown: ")
              .AppendLine(cd.IsSuccess
                  ? $"Applied (handle=#{cd.Handle.Value})"
                  : $"Failed ({cd.FailureReason}: {cd.Message})");
        }

        if (outcome.SelfEffectResults.Count > 0)
        {
            sb.Append("Self Effects (").Append(outcome.SelfEffectResults.Count).Append("): ");
            for (int i = 0; i < outcome.SelfEffectResults.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append("; ");
                }

                AbilityEffectOutcome self = outcome.SelfEffectResults[i];
                sb.Append(self.EffectId)
                  .Append('=')
                  .Append(self.IsSuccess ? "OK" : self.Result.FailureReason.ToString());
            }

            sb.AppendLine();
        }

        if (outcome.TargetOutcomes.Count > 0)
        {
            sb.AppendLine($"Target Outcomes ({outcome.TargetOutcomes.Count}):");
            for (int i = 0; i < outcome.TargetOutcomes.Count; i++)
            {
                GasPlaygroundTargetActivationOutcome target = outcome.TargetOutcomes[i];
                sb.Append("  - ")
                  .Append(target.TargetDisplayName)
                  .Append(" [")
                  .Append(target.TargetUnitId)
                  .Append("]: applied=")
                  .Append(target.AppliedCount)
                  .Append(", immune=")
                  .Append(target.BlockedByImmunityCount)
                  .Append(", rejected=")
                  .Append(target.ApplicationRejectedCount);

                if (target.EffectOutcomes.Count > 0)
                {
                    sb.Append(" (");
                    for (int j = 0; j < target.EffectOutcomes.Count; j++)
                    {
                        if (j > 0)
                        {
                            sb.Append(", ");
                        }

                        AbilityEffectOutcome eff = target.EffectOutcomes[j];
                        sb.Append(eff.EffectId)
                          .Append(':')
                          .Append(eff.IsSuccess ? "Applied" : eff.Result.FailureReason.ToString());
                    }

                    sb.Append(')');
                }

                sb.AppendLine();
            }
        }
        else
        {
            sb.AppendLine("Target Outcomes: (0 checked targets)");
        }

        sb.Append("Runtime Note: ").Append(outcome.CustomExecutionNote);
        _lastActivationResultText.Text = sb.ToString();
    }

    private void OnGrantAbilityPressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        string abilityId = GetSelectedAvailableAbilityId();
        if (string.IsNullOrEmpty(abilityId))
        {
            _reportFeedback?.Invoke("No ability available to grant.");
            return;
        }

        if (!GasPlaygroundInputParser.TryParseGrantSource(
                _abilitySourceIdEdit.Text,
                _abilitySourceCategoryEdit.Text,
                out GrantSource source,
                out string? error))
        {
            _reportFeedback?.Invoke(error!);
            return;
        }

        _reportFeedback?.Invoke(string.Empty);
        _session.GrantAbility(abilityId, source);
    }

    private void OnRevokeAbilityBySourcePressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        if (!GasPlaygroundInputParser.TryParseGrantSource(
                _abilitySourceIdEdit.Text,
                _abilitySourceCategoryEdit.Text,
                out GrantSource source,
                out string? error))
        {
            _reportFeedback?.Invoke(error!);
            return;
        }

        _reportFeedback?.Invoke(string.Empty);
        _session.RevokeAbilitiesBySource(source);
    }

    private void OnRevokeSelectedAbilityHandlePressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        GasPlaygroundGrantedAbilityInfo? selected = FindSelectedGrantedAbilityInfo();
        if (selected is null || selected.Grants.Count == 0)
        {
            _reportFeedback?.Invoke("Select a granted ability to revoke one of its grant handles.");
            return;
        }

        _reportFeedback?.Invoke(string.Empty);
        _session.RevokeAbility(selected.Grants[0].Handle);
    }

    private void OnActivateAbilityPressed()
    {
        if (_session is null || !_session.IsReady)
        {
            return;
        }

        if (string.IsNullOrEmpty(_selectedGrantedAbilityId))
        {
            _reportFeedback?.Invoke("Select a granted ability to activate.");
            return;
        }

        if (!GasPlaygroundInputParser.TryParseNamedParameters(
                _activationParametersEdit.Text,
                out IReadOnlyDictionary<string, double>? parameters,
                out string? error))
        {
            _reportFeedback?.Invoke(error!);
            return;
        }

        _reportFeedback?.Invoke(string.Empty);
        _session.ActivateAbility(_selectedGrantedAbilityId, parameters);
    }

    private void OnGrantedAbilityRowSelected()
    {
        if (_isRefreshing || _isCleanedUp)
        {
            return;
        }

        TreeItem? selected = _grantedAbilitiesTree.GetSelected();
        if (selected is null)
        {
            return;
        }

        Variant meta = selected.GetMetadata(0);
        if (meta.VariantType != Variant.Type.Int)
        {
            return;
        }

        int index = meta.AsInt32();
        if (index >= 0 && index < _grantedAbilities.Count)
        {
            _selectedGrantedAbilityId = _grantedAbilities[index].AbilityId;
            RefreshLivePrecheck();
        }
    }

    private void OnActivationParametersChanged(string _newText)
    {
        if (!_isRefreshing && !_isCleanedUp)
        {
            RefreshLivePrecheck();
        }
    }

    private string GetSelectedAvailableAbilityId()
    {
        int selected = _abilityIdOption.Selected;
        return selected >= 0 && selected < _availableAbilityIds.Count
            ? _availableAbilityIds[selected]
            : string.Empty;
    }

    private GasPlaygroundGrantedAbilityInfo? FindSelectedGrantedAbilityInfo()
    {
        for (int i = 0; i < _grantedAbilities.Count; i++)
        {
            if (string.Equals(_grantedAbilities[i].AbilityId, _selectedGrantedAbilityId, StringComparison.OrdinalIgnoreCase))
            {
                return _grantedAbilities[i];
            }
        }

        return null;
    }

    private static string FormatAbilityGrants(GasPlaygroundGrantedAbilityInfo info)
    {
        var sb = new StringBuilder();
        sb.Append(info.GrantCount).Append(" grant(s): ");
        for (int i = 0; i < info.Grants.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            AbilityGrantRecord record = info.Grants[i];
            sb.Append('#')
              .Append(record.Handle.Value)
              .Append('@')
              .Append(GasPlaygroundInputParser.FormatGrantSource(record.Source));
        }

        return sb.ToString();
    }

    private static string FormatPrecheck(GasResult result)
        => result.IsSuccess
            ? "Ready"
            : $"Blocked ({result.FailureReason}){(string.IsNullOrWhiteSpace(result.Message) ? string.Empty : $": {result.Message}")}";
}
