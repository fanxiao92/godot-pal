using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;

namespace Pal.Rpg.Demo.Runtime;

/// <summary>
/// Pure C# non-Node session coordinator for <c>Pal.Rpg.Demo</c>.
/// Owns loaded <see cref="TableDatabase"/>, <see cref="Pal.Gameplay.GAS.AbilitySystem"/>,
/// <see cref="CharacterProgressionController"/>, external buff toggle, vital simulation helpers,
/// and read-only view-model projection. Structured so #869 (Equipment Loadout + Bag) and
/// #870 (Atomic Save/Restore) compose directly onto this session.
/// </summary>
public sealed class RpgDemoSession
{
    public const string ExternalBuffCategory = "ExternalBuff";
    public const double DefaultDamageAmount = 35.0;
    private const int MaxOperationLogEntries = 200;

    public static readonly GrantSource ExternalBuffSource = new("buff:demo_focus", ExternalBuffCategory);

    public static readonly IReadOnlyList<AttributeModifier> ExternalBuffModifiers = Array.AsReadOnly(
    [
        new AttributeModifier(CharacterGrowthAttributeIds.Attack, AttributeModifierOp.Add, 10.0),
        new AttributeModifier(CharacterGrowthAttributeIds.Attack, AttributeModifierOp.Multiply, 0.20),
        new AttributeModifier(CharacterGrowthAttributeIds.Defense, AttributeModifierOp.Add, 6.0),
        new AttributeModifier(CharacterGrowthAttributeIds.MagicPower, AttributeModifierOp.Add, 8.0),
    ]);

    private static readonly IReadOnlyDictionary<string, string> AttributeDisplayNameKeys =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [CharacterProgressionController.HpAttributeId] = "attr.hp.name",
            [CharacterGrowthAttributeIds.MaxHp] = "attr.max_hp.name",
            [CharacterProgressionController.MpAttributeId] = "attr.mp.name",
            [CharacterGrowthAttributeIds.MaxMp] = "attr.max_mp.name",
            [CharacterGrowthAttributeIds.Attack] = "attr.atk.name",
            [CharacterGrowthAttributeIds.MagicPower] = "attr.magic_power.name",
            [CharacterGrowthAttributeIds.Defense] = "attr.def.name",
            [CharacterGrowthAttributeIds.Dexterity] = "attr.dexterity.name",
            [CharacterGrowthAttributeIds.FleeRate] = "attr.flee_rate.name",
        });

    private readonly AbilitySystemDefinition _characterAbilitySystemDefinition;
    private readonly List<string> _operationLog = [];
    private readonly string _equipmentCatalogSummaryText;

    private AbilitySystem _abilitySystem;
    private CharacterProgressionController _progression;
    private DemoActionResult _lastFeedback;

    public RpgDemoSession(TableDatabase database, string? initialCharacterId = null)
    {
        Database = database ?? throw new ArgumentNullException(nameof(database));
        GasCatalog = database.ToGasSpec();
        ProgressionCatalog = database.ToCharacterProgressionCatalog();
        EquipmentCatalog = database.ToEquipmentCatalog();
        Texts = DemoUiTexts.FromDatabase(database);

        if (ProgressionCatalog.CharacterIds.Count == 0)
        {
            throw new InvalidOperationException("Character progression catalog contains no characters.");
        }

        _characterAbilitySystemDefinition = GasCatalog.CreateAbilitySystemDefinition(
            CharacterProgressionController.RpgCharacterAttributeSetId);

        _equipmentCatalogSummaryText = DemoCatalogSummaryBuilder.Build(database).EquipmentsSummaryText;

        string targetCharacterId = string.IsNullOrWhiteSpace(initialCharacterId)
            ? ProgressionCatalog.CharacterIds[0]
            : initialCharacterId;

        if (!TrySpawnCharacterSession(targetCharacterId, out AbilitySystem? newSystem, out CharacterProgressionController? newProgression, out string errorMessage))
        {
            throw new InvalidOperationException(errorMessage);
        }

        _abilitySystem = newSystem!;
        _progression = newProgression!;
        _lastFeedback = new DemoActionResult(true, Texts.ReadyFeedback);
        AppendLog(_lastFeedback);
    }

    public TableDatabase Database { get; }

    public GasCatalogSpec GasCatalog { get; }

    public CharacterProgressionCatalogSpec ProgressionCatalog { get; }

    public EquipmentCatalogSpec EquipmentCatalog { get; }

    public DemoUiTexts Texts { get; }

    public AbilitySystem AbilitySystem => _abilitySystem;

    public CharacterProgressionController Progression => _progression;

    public bool IsExternalBuffActive =>
        _abilitySystem.Attributes.GetModifiersBySource(ExternalBuffSource).Count > 0;

    public DemoActionResult LastFeedback => _lastFeedback;

    public IReadOnlyList<string> OperationLog => _operationLog;

    public DemoActionResult SelectCharacter(string characterId)
    {
        if (!TrySpawnCharacterSession(
                characterId,
                out AbilitySystem? newSystem,
                out CharacterProgressionController? newProgression,
                out string errorMessage))
        {
            return RecordResult(false, errorMessage);
        }

        _abilitySystem = newSystem!;
        _progression = newProgression!;

        string displayName = ResolveText(_progression.Profile.NameKey);
        string message = FormatLocalized(
            "demo.msg.character_switched",
            displayName,
            _progression.Level,
            _progression.MaxLevel,
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId)),
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp)),
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.MpAttributeId)),
            DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp)));

        return RecordResult(true, message);
    }

    public DemoActionResult AddExperience(int delta)
    {
        ProgressionOperationResult op = _progression.AddExperience(delta);
        if (op.IsFailure)
        {
            return RecordResult(false, FormatProgressionFailure(op));
        }

        if (delta == 0)
        {
            return RecordResult(
                true,
                FormatLocalized("demo.msg.exp_zero_noop", op.NewLevel, op.NewExp, _progression.ExpToNextLevel));
        }

        if (op.PreviousLevel == _progression.MaxLevel && op.WasCappedAtMaxLevel)
        {
            return RecordResult(
                true,
                FormatLocalized("demo.msg.exp_already_max", op.NewLevel, delta));
        }

        if (op.WasCappedAtMaxLevel)
        {
            return RecordResult(
                true,
                FormatLocalized(
                    "demo.msg.exp_added_max_capped",
                    delta,
                    op.PreviousLevel,
                    op.NewLevel,
                    op.GrantedAbilityIds.Count));
        }

        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.exp_added",
                delta,
                op.PreviousLevel,
                op.PreviousExp,
                op.NewLevel,
                op.NewExp,
                _progression.ExpToNextLevel,
                op.GrantedAbilityIds.Count));
    }

    public DemoActionResult AddExperienceFromInput(string? rawInput)
    {
        string trimmed = (rawInput ?? string.Empty).Trim();
        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delta))
        {
            return RecordResult(false, FormatLocalized("demo.msg.exp_invalid_input", trimmed));
        }

        return AddExperience(delta);
    }

    public DemoActionResult SetLevel(int targetLevel)
    {
        ProgressionOperationResult op = _progression.SetLevel(targetLevel);
        if (op.IsFailure)
        {
            return RecordResult(false, FormatProgressionFailure(op));
        }

        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.level_set",
                op.NewLevel,
                op.PreviousLevel,
                op.GrantedAbilityIds.Count,
                op.RevokedAbilityIds.Count));
    }

    public DemoActionResult SetLevelFromInput(string? rawInput)
    {
        string trimmed = (rawInput ?? string.Empty).Trim();
        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int targetLevel))
        {
            return RecordResult(false, FormatLocalized("demo.msg.level_invalid_input", trimmed));
        }

        return SetLevel(targetLevel);
    }

    public DemoActionResult SimulateDamageHp(double amount = DefaultDamageAmount)
    {
        if (!double.IsFinite(amount) || amount <= 0)
        {
            return RecordResult(false, FormatLocalized("demo.msg.hp_damage_invalid", DemoFormatting.FormatNumber(amount)));
        }

        double previousHp = GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId);
        double maxHp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);
        double nextHp = Math.Max(0.0, previousHp - amount);

        GasResult setResult = _abilitySystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, nextHp);
        if (setResult.IsFailure)
        {
            return RecordResult(false, FormatLocalized("demo.msg.gas_operation_failed", setResult.Message));
        }

        double actualHp = GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId);
        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.hp_damaged",
                DemoFormatting.FormatNumber(amount),
                DemoFormatting.FormatNumber(previousHp),
                DemoFormatting.FormatNumber(actualHp),
                DemoFormatting.FormatNumber(maxHp)));
    }

    public DemoActionResult RestoreFullVitals()
    {
        double maxHp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxHp);
        double maxMp = GetCurrentAttributeValue(CharacterGrowthAttributeIds.MaxMp);

        using (_abilitySystem.BeginBatch())
        {
            GasResult hpRes = _abilitySystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, maxHp);
            if (hpRes.IsFailure)
            {
                return RecordResult(false, FormatLocalized("demo.msg.gas_operation_failed", hpRes.Message));
            }

            GasResult mpRes = _abilitySystem.Attributes.SetBaseValue(CharacterProgressionController.MpAttributeId, maxMp);
            if (mpRes.IsFailure)
            {
                return RecordResult(false, FormatLocalized("demo.msg.gas_operation_failed", mpRes.Message));
            }
        }

        return RecordResult(
            true,
            FormatLocalized(
                "demo.msg.vitals_restored",
                DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.HpAttributeId)),
                DemoFormatting.FormatNumber(maxHp),
                DemoFormatting.FormatNumber(GetCurrentAttributeValue(CharacterProgressionController.MpAttributeId)),
                DemoFormatting.FormatNumber(maxMp)));
    }

    public DemoActionResult SetExternalBuffEnabled(bool enabled)
    {
        bool currentlyActive = IsExternalBuffActive;
        if (enabled == currentlyActive)
        {
            return RecordResult(
                true,
                ResolveText(enabled ? "demo.msg.external_buff_on" : "demo.msg.external_buff_off"));
        }

        if (enabled)
        {
            var addedHandles = new List<GrantHandle>(ExternalBuffModifiers.Count);
            using (_abilitySystem.BeginBatch())
            {
                foreach (AttributeModifier modifier in ExternalBuffModifiers)
                {
                    GrantResult grant = _abilitySystem.Attributes.AddModifier(modifier, ExternalBuffSource);
                    if (grant.IsFailure)
                    {
                        for (int i = addedHandles.Count - 1; i >= 0; i--)
                        {
                            _ = _abilitySystem.Revoke(addedHandles[i]);
                        }

                        return RecordResult(false, FormatLocalized("demo.msg.gas_operation_failed", grant.Message));
                    }

                    addedHandles.Add(grant.Handle);
                }
            }

            return RecordResult(true, ResolveText("demo.msg.external_buff_on"));
        }

        AbilitySystemRevocationResult revoke = _abilitySystem.RevokeBySource(ExternalBuffSource);
        if (revoke.IsFailure)
        {
            return RecordResult(false, FormatLocalized("demo.msg.gas_operation_failed", revoke.Message));
        }

        return RecordResult(true, ResolveText("demo.msg.external_buff_off"));
    }

    public void ClearOperationLog()
    {
        _operationLog.Clear();
    }

    public DemoSessionViewModel BuildViewModel()
    {
        var characters = new List<DemoCharacterOption>(ProgressionCatalog.CharacterIds.Count);
        foreach (string characterId in ProgressionCatalog.CharacterIds)
        {
            CharacterProgressionProfileSpec profile = ProgressionCatalog.GetProfile(characterId);
            characters.Add(new DemoCharacterOption(
                profile.CharacterId,
                ResolveText(profile.NameKey),
                profile.MaxLevel));
        }

        AttributeBreakdown hpBreakdown = GetRequiredBreakdown(CharacterProgressionController.HpAttributeId);
        AttributeBreakdown maxHpBreakdown = GetRequiredBreakdown(CharacterGrowthAttributeIds.MaxHp);
        AttributeBreakdown mpBreakdown = GetRequiredBreakdown(CharacterProgressionController.MpAttributeId);
        AttributeBreakdown maxMpBreakdown = GetRequiredBreakdown(CharacterGrowthAttributeIds.MaxMp);

        string hpName = ResolveAttributeDisplayName(CharacterProgressionController.HpAttributeId);
        string maxHpName = ResolveAttributeDisplayName(CharacterGrowthAttributeIds.MaxHp);
        string mpName = ResolveAttributeDisplayName(CharacterProgressionController.MpAttributeId);
        string maxMpName = ResolveAttributeDisplayName(CharacterGrowthAttributeIds.MaxMp);

        var vitals = new DemoVitalsViewModel(
            HpDisplayName: hpName,
            MaxHpDisplayName: maxHpName,
            MpDisplayName: mpName,
            MaxMpDisplayName: maxMpName,
            HpBreakdown: hpBreakdown,
            MaxHpBreakdown: maxHpBreakdown,
            MpBreakdown: mpBreakdown,
            MaxMpBreakdown: maxMpBreakdown,
            HpLine: string.Create(
                CultureInfo.InvariantCulture,
                $"{hpName} (HP): {DemoFormatting.FormatNumber(hpBreakdown.CurrentValue)} / {DemoFormatting.FormatNumber(maxHpBreakdown.CurrentValue)}  [{Texts.ColBase}: {DemoFormatting.FormatNumber(hpBreakdown.BaseValue)} / {DemoFormatting.FormatNumber(maxHpBreakdown.BaseValue)}]"),
            MpLine: string.Create(
                CultureInfo.InvariantCulture,
                $"{mpName} (MP): {DemoFormatting.FormatNumber(mpBreakdown.CurrentValue)} / {DemoFormatting.FormatNumber(maxMpBreakdown.CurrentValue)}  [{Texts.ColBase}: {DemoFormatting.FormatNumber(mpBreakdown.BaseValue)} / {DemoFormatting.FormatNumber(maxMpBreakdown.BaseValue)}]"));

        var growthAttributes = new List<DemoAttributeBreakdownViewModel>(CharacterProgressionController.GrowthAttributeOrder.Count);
        foreach (string attributeId in CharacterProgressionController.GrowthAttributeOrder)
        {
            growthAttributes.Add(BuildAttributeBreakdownViewModel(attributeId));
        }

        var grantedAbilities = BuildGrantedAbilityViewModels();

        string statusLine = string.Create(
            CultureInfo.InvariantCulture,
            $"{Texts.StatusLoaded} — Characters: {ProgressionCatalog.CharacterIds.Count}, Equipments: {EquipmentCatalog.OrderedEquipments.Count}, Effects: {GasCatalog.Registry.EffectCount}, Abilities: {GasCatalog.Registry.AbilityCount}");

        return new DemoSessionViewModel(
            Texts: Texts,
            StatusLine: statusLine,
            Characters: Array.AsReadOnly(characters.ToArray()),
            SelectedCharacterId: _progression.CharacterId,
            SelectedCharacterDisplayName: ResolveText(_progression.Profile.NameKey),
            Level: _progression.Level,
            MaxLevel: _progression.MaxLevel,
            CurrentExp: _progression.CurrentExp,
            ExpToNextLevel: _progression.ExpToNextLevel,
            IsMaxLevel: _progression.IsMaxLevel,
            GrowthCurveText: BuildCurrentCharacterGrowthCurveText(),
            Vitals: vitals,
            GrowthAttributes: Array.AsReadOnly(growthAttributes.ToArray()),
            IsExternalBuffActive: IsExternalBuffActive,
            GrantedAbilities: grantedAbilities,
            EquipmentCatalogSummaryText: _equipmentCatalogSummaryText,
            LastFeedback: _lastFeedback,
            OperationLog: Array.AsReadOnly(_operationLog.ToArray()));
    }

    private bool TrySpawnCharacterSession(
        string characterId,
        out AbilitySystem? abilitySystem,
        out CharacterProgressionController? progression,
        out string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(characterId) || !ProgressionCatalog.TryGetProfile(characterId, out _))
        {
            abilitySystem = null;
            progression = null;
            errorMessage = FormatLocalized("demo.msg.character_unknown", characterId ?? string.Empty);
            return false;
        }

        var candidateSystem = new AbilitySystem(characterId, _characterAbilitySystemDefinition);
        if (!CharacterProgressionController.TryCreate(
                ProgressionCatalog,
                candidateSystem,
                characterId,
                out CharacterProgressionController? candidateProgression,
                out ProgressionOperationResult initResult,
                initialLevel: 1,
                initialExp: 0) ||
            candidateProgression is null)
        {
            abilitySystem = null;
            progression = null;
            errorMessage = FormatProgressionFailure(initResult);
            return false;
        }

        // Initialize fresh spawn vitals once to Lv.1 MaxHP/MaxMP; progression driver itself never touches HP/MP.
        using (candidateSystem.BeginBatch())
        {
            double maxHp = candidateSystem.Attributes.GetCurrentValue(CharacterGrowthAttributeIds.MaxHp).Value;
            double maxMp = candidateSystem.Attributes.GetCurrentValue(CharacterGrowthAttributeIds.MaxMp).Value;
            _ = candidateSystem.Attributes.SetBaseValue(CharacterProgressionController.HpAttributeId, maxHp);
            _ = candidateSystem.Attributes.SetBaseValue(CharacterProgressionController.MpAttributeId, maxMp);
        }

        abilitySystem = candidateSystem;
        progression = candidateProgression;
        errorMessage = string.Empty;
        return true;
    }

    private DemoAttributeBreakdownViewModel BuildAttributeBreakdownViewModel(string attributeId)
    {
        AttributeBreakdown breakdown = GetRequiredBreakdown(attributeId);
        string displayName = ResolveAttributeDisplayName(attributeId);

        var modifiers = new List<DemoAttributeModifierItem>(breakdown.Modifiers.Count);
        foreach (ActiveAttributeModifier active in breakdown.Modifiers)
        {
            string formattedOp = DemoFormatting.FormatModifierOperation(active.Modifier);
            string line = string.Create(
                CultureInfo.InvariantCulture,
                $"  • {Texts.ColSource}: {active.Source} | {active.Modifier.Operation} {formattedOp} (Handle #{active.Handle.Value})");

            modifiers.Add(new DemoAttributeModifierItem(
                active.Handle,
                active.Source,
                active.Modifier.Operation,
                active.Modifier.Magnitude,
                active.Modifier.Priority,
                line));
        }

        string overridePart = breakdown.HasOverride && breakdown.WinningOverride.HasValue
            ? string.Create(
                CultureInfo.InvariantCulture,
                $" | {Texts.ColOverride}={DemoFormatting.FormatNumber(breakdown.WinningOverride.Value.Modifier.Magnitude)}")
            : string.Empty;

        string summaryLine = string.Create(
            CultureInfo.InvariantCulture,
            $"{displayName} [{attributeId}]  {Texts.ColBase}={DemoFormatting.FormatNumber(breakdown.BaseValue)}  {Texts.ColAdd}={DemoFormatting.FormatSignedNumber(breakdown.AddSum)}  {Texts.ColMul}={DemoFormatting.FormatPercent(breakdown.MultiplySum)}{overridePart}  ->  {Texts.ColFinal}={DemoFormatting.FormatNumber(breakdown.CurrentValue)}");

        return new DemoAttributeBreakdownViewModel(
            attributeId,
            displayName,
            breakdown,
            summaryLine,
            Array.AsReadOnly(modifiers.ToArray()));
    }

    private IReadOnlyList<DemoGrantedAbilityViewModel> BuildGrantedAbilityViewModels()
    {
        IReadOnlyList<AbilityDefinition> deduplicated = _abilitySystem.Abilities.GetGrantedAbilities();
        var items = new List<DemoGrantedAbilityViewModel>(deduplicated.Count);

        foreach (AbilityDefinition ability in deduplicated)
        {
            string displayName = ResolveAbilityName(ability.AbilityId);
            string description = ResolveAbilityDescription(ability.AbilityId);
            IReadOnlyList<AbilityGrantRecord> grants = _abilitySystem.Abilities.GetAbilityGrants(ability.AbilityId);

            var grantItems = new List<DemoAbilityGrantSourceItem>(grants.Count);
            foreach (AbilityGrantRecord grant in grants)
            {
                string categoryPart = string.IsNullOrEmpty(grant.Source.Category)
                    ? Texts.LabelNone
                    : grant.Source.Category;
                string formatted = string.Create(
                    CultureInfo.InvariantCulture,
                    $"  • {Texts.ColSource}: {categoryPart} / {grant.Source.Id}  (Handle #{grant.Handle.Value})");
                grantItems.Add(new DemoAbilityGrantSourceItem(grant.Handle, grant.Source, formatted));
            }

            string header = string.Create(
                CultureInfo.InvariantCulture,
                $"{displayName} [{ability.AbilityId}]  ({Texts.AbilityGrantsCountLabel}: {grantItems.Count})");

            items.Add(new DemoGrantedAbilityViewModel(
                ability.AbilityId,
                displayName,
                description,
                header,
                Array.AsReadOnly(grantItems.ToArray())));
        }

        return Array.AsReadOnly(items.ToArray());
    }

    private string BuildCurrentCharacterGrowthCurveText()
    {
        var sb = new StringBuilder();
        foreach (CharacterGrowthSpec row in _progression.Profile.Levels)
        {
            string marker = row.Level == _progression.Level ? ">> " : "   ";
            string unlocks = row.UnlockAbilityIds.Count == 0
                ? Texts.LabelNone
                : string.Join(", ", row.UnlockAbilityIds.Select(ResolveAbilityName));

            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{marker}Lv.{row.Level} | Next={row.ExpToNext} | MaxHP={row.MaxHp} MaxMP={row.MaxMp} ATK={row.Attack} MAG={row.MagicPower} DEF={row.Defense} DEX={row.Dexterity} FLEE={row.FleeRate} | +[{unlocks}]"));
        }

        return sb.ToString().TrimEnd();
    }

    private AttributeBreakdown GetRequiredBreakdown(string attributeId)
    {
        AttributeBreakdownResult res = _abilitySystem.Attributes.GetBreakdown(attributeId);
        if (res.IsFailure || res.Breakdown is null)
        {
            throw new InvalidOperationException(
                $"Failed to read GAS breakdown for attribute '{attributeId}': {res.Message}");
        }

        return res.Breakdown;
    }

    private double GetCurrentAttributeValue(string attributeId)
    {
        AttributeValueResult res = _abilitySystem.Attributes.GetCurrentValue(attributeId);
        if (res.IsFailure)
        {
            throw new InvalidOperationException(
                $"Failed to read GAS current value for attribute '{attributeId}': {res.Message}");
        }

        return res.Value;
    }

    private string ResolveAttributeDisplayName(string attributeId) =>
        AttributeDisplayNameKeys.TryGetValue(attributeId, out string? key)
            ? ResolveText(key)
            : attributeId;

    private string ResolveAbilityName(string abilityId) =>
        GasCatalog.AbilityMetadata.TryGetValue(abilityId, out GasAbilityMetadata? meta)
            ? ResolveText(meta.NameKey)
            : abilityId;

    private string ResolveAbilityDescription(string abilityId) =>
        GasCatalog.AbilityMetadata.TryGetValue(abilityId, out GasAbilityMetadata? meta)
            ? ResolveText(meta.DescKey)
            : string.Empty;

    private string ResolveText(string key) =>
        Database.ResolveText(key, TableDatabase.DefaultLanguage);

    private string FormatLocalized(string key, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, ResolveText(key), args);

    private string FormatProgressionFailure(ProgressionOperationResult op) =>
        op.FailureReason switch
        {
            ProgressionFailureReason.UnknownCharacter =>
                FormatLocalized("demo.msg.character_unknown", op.FailureDetail ?? string.Empty),
            ProgressionFailureReason.NegativeExperience =>
                FormatLocalized("demo.msg.exp_negative_rejected", op.FailureDetail ?? op.ExperienceDelta.ToString(CultureInfo.InvariantCulture)),
            ProgressionFailureReason.LevelOutOfRange =>
                FormatLocalized("demo.msg.level_out_of_range", op.FailureDetail ?? string.Empty, _progression?.MaxLevel ?? 0),
            ProgressionFailureReason.MissingAbilityDefinition =>
                FormatLocalized("demo.msg.missing_ability_rejected", op.FailureDetail ?? string.Empty),
            ProgressionFailureReason.MissingAttributeDefinition =>
                FormatLocalized("demo.msg.missing_attribute_rejected", op.FailureDetail ?? string.Empty),
            _ => FormatLocalized("demo.msg.gas_operation_failed", op.FailureDetail ?? op.FailureReason.ToString()),
        };

    private DemoActionResult RecordResult(bool isSuccess, string message)
    {
        _lastFeedback = new DemoActionResult(isSuccess, message);
        AppendLog(_lastFeedback);
        return _lastFeedback;
    }

    private void AppendLog(DemoActionResult result)
    {
        string prefix = result.IsSuccess ? Texts.OkPrefix : Texts.ErrPrefix;
        _operationLog.Insert(0, $"{prefix} {result.Message}");
        if (_operationLog.Count > MaxOperationLogEntries)
        {
            _operationLog.RemoveAt(_operationLog.Count - 1);
        }
    }
}
