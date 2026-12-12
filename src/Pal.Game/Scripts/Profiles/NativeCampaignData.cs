using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.Profiles;

/// <summary>Runtime loader &amp; adapter over prepared native PalCampaignData.tres and optional
/// ABC/F/FIRE/EFFECT/BALL native sprite directories (M10-A4 #332, zero JSON/MKF at runtime).</summary>
public sealed class NativeCampaignData
{
    private static readonly Vector2I[][] PlayerLayout =
        [[new(240, 170)], [new(200, 176), new(256, 152)], [new(180, 180), new(234, 170), new(270, 146)]];

    private static readonly IReadOnlyDictionary<int, string> DefaultZhWords = new Dictionary<int, string>
    {
        [PalStoryBattleView.AttackWord] = "攻击",
        [PalStoryBattleView.TargetWord] = "目标",
        [PalStoryBattleView.MissWord] = "失误",
        [PalStoryBattleView.CriticalWord] = "会心",
        [PalStoryBattleView.HpWord] = "体力",
        [PalStoryBattleView.BoostWord] = "增益",
        [PalStoryBattleView.ExpWord] = "经验",
        [PalStoryBattleView.CashWord] = "金钱",
        [PalStoryBattleView.LevelUpWord] = "升级",
        [PalStoryBattleView.LearnedMagicWord] = "习得",
        [PalStoryBattleView.EscapeFailWord] = "逃跑失败",
        [ExplorationShopSession.ConfirmNoWord] = "否",
        [ExplorationShopSession.ConfirmYesWord] = "是",
        [ExplorationShopSession.ShopOwnedWord] = "持有",
        [ExplorationShopSession.ShopPriceWord] = "价格",
        [ExplorationMenuSession.StatusEntryWord] = "状态",
        [ExplorationMenuSession.LevelWord] = "等级",
        [ExplorationMenuSession.MpWord] = "真气",
        [ExplorationMenuSession.AttackPowerWord] = "武术",
        [ExplorationMenuSession.MagicPowerWord] = "灵力",
        [ExplorationMenuSession.DefenseWord] = "防御",
        [ExplorationMenuSession.DexterityWord] = "身法",
        [ExplorationMenuSession.FleeRateWord] = "吉运",
        [ExplorationMenuSession.EquipmentEntryWord] = "装备",
        [ExplorationMenuSession.PartWordBase + 0] = "头戴",
        [ExplorationMenuSession.PartWordBase + 1] = "身穿",
        [ExplorationMenuSession.PartWordBase + 2] = "披挂",
        [ExplorationMenuSession.PartWordBase + 3] = "手持",
        [ExplorationMenuSession.PartWordBase + 4] = "脚穿",
        [ExplorationMenuSession.PartWordBase + 5] = "佩戴",
        [ExplorationMenuSession.ItemsEntryWord] = "物品",
        [ExplorationMenuSession.MagicEntryWord] = "仙术",
        [ExplorationMenuSession.SystemEntryWord] = "系统",
        [ExplorationMenuSession.SaveItemWord] = "进度",
        [ExplorationMenuSession.LoadItemWord] = "读取",
    };

    private static readonly IReadOnlyDictionary<int, string> DefaultEnWords = new Dictionary<int, string>
    {
        [PalStoryBattleView.AttackWord] = "ATK",
        [PalStoryBattleView.TargetWord] = "TGT",
        [PalStoryBattleView.MissWord] = "MISS",
        [PalStoryBattleView.CriticalWord] = "CRIT",
        [PalStoryBattleView.HpWord] = "HP",
        [PalStoryBattleView.BoostWord] = "BOOST",
        [PalStoryBattleView.ExpWord] = "EXP",
        [PalStoryBattleView.CashWord] = "CASH",
        [PalStoryBattleView.LevelUpWord] = "LVUP",
        [PalStoryBattleView.LearnedMagicWord] = "LEARN",
        [PalStoryBattleView.EscapeFailWord] = "NO FLEE",
        [ExplorationShopSession.ConfirmNoWord] = "NO",
        [ExplorationShopSession.ConfirmYesWord] = "YES",
        [ExplorationShopSession.ShopOwnedWord] = "OWNED",
        [ExplorationShopSession.ShopPriceWord] = "PRICE",
        [ExplorationMenuSession.StatusEntryWord] = "STATUS",
        [ExplorationMenuSession.LevelWord] = "LV",
        [ExplorationMenuSession.MpWord] = "MP",
        [ExplorationMenuSession.AttackPowerWord] = "ATK",
        [ExplorationMenuSession.MagicPowerWord] = "MAG",
        [ExplorationMenuSession.DefenseWord] = "DEF",
        [ExplorationMenuSession.DexterityWord] = "DEX",
        [ExplorationMenuSession.FleeRateWord] = "FLEE",
        [ExplorationMenuSession.EquipmentEntryWord] = "EQUIP",
        [ExplorationMenuSession.PartWordBase + 0] = "HEAD",
        [ExplorationMenuSession.PartWordBase + 1] = "BODY",
        [ExplorationMenuSession.PartWordBase + 2] = "SHLD",
        [ExplorationMenuSession.PartWordBase + 3] = "HAND",
        [ExplorationMenuSession.PartWordBase + 4] = "FEET",
        [ExplorationMenuSession.PartWordBase + 5] = "WEAR",
        [ExplorationMenuSession.ItemsEntryWord] = "ITEM",
        [ExplorationMenuSession.MagicEntryWord] = "MAGIC",
        [ExplorationMenuSession.SystemEntryWord] = "SYSTEM",
        [ExplorationMenuSession.SaveItemWord] = "SAVE",
        [ExplorationMenuSession.LoadItemWord] = "LOAD",
    };

    private readonly Dictionary<int, PalCampaignRole> rolesById;
    private readonly Dictionary<int, PalCampaignObject> objectsById;
    private readonly Dictionary<int, PalCampaignEnemy> enemiesById;
    private readonly Dictionary<int, PalCampaignBattleField> battleFieldsById;
    private readonly Dictionary<int, PalSprite> enemySpriteCache = new();
    private readonly Dictionary<int, PalSprite> fighterSpriteCache;
    private readonly Dictionary<int, PalSprite> fireSpriteCache = new();
    private readonly Dictionary<int, PalSprite> itemBitmapCache = new();
    private readonly Dictionary<int, BattleMagicVisualSpec?> magicVisualCache = new();
    private BattleMagicTable? magicTableCache;
    private PalSprite? effectSpriteCache;
    private bool effectSpriteAttempted;
    private PalSprite? uiSpriteCache;
    private bool uiSpriteAttempted;

    public string CampaignDataUri { get; }
    public PalCampaignData Data { get; }
    public TriggerBattleContent BattleContent { get; }
    public RuntimeObjectUnionTable? ObjectTable { get; }
    public IReadOnlyList<int> StoreZeroItems { get; }
    public BattleEnemyTemplateTable EnemyTemplates { get; }
    public IReadOnlyDictionary<int, string> Words { get; }
    public string? EnemySpritesDirectory { get; }
    public string? FighterSpritesDirectory { get; }
    public string? FireSpritesDirectory { get; }
    public string? EffectSpritesDirectory { get; }
    public string? UiSpritesDirectory { get; }
    public string? ItemBitmapsDirectory { get; }

    private NativeCampaignData(
        string campaignDataUri,
        PalCampaignData data,
        TriggerBattleContent battleContent,
        RuntimeObjectUnionTable? objectTable,
        IReadOnlyList<int> storeZeroItems,
        BattleEnemyTemplateTable enemyTemplates,
        IReadOnlyDictionary<int, string> words,
        Dictionary<int, PalCampaignRole> rolesById,
        Dictionary<int, PalCampaignObject> objectsById,
        Dictionary<int, PalCampaignEnemy> enemiesById,
        Dictionary<int, PalCampaignBattleField> battleFieldsById,
        string? enemySpritesDirectory,
        string? fighterSpritesDirectory,
        string? fireSpritesDirectory,
        string? effectSpritesDirectory,
        string? itemBitmapsDirectory,
        string? uiSpritesDirectory,
        Dictionary<int, PalSprite>? preloadedFighterSprites = null)
    {
        CampaignDataUri = campaignDataUri;
        Data = data;
        BattleContent = battleContent;
        ObjectTable = objectTable;
        StoreZeroItems = storeZeroItems;
        EnemyTemplates = enemyTemplates;
        Words = words;
        this.rolesById = rolesById;
        this.objectsById = objectsById;
        this.enemiesById = enemiesById;
        this.battleFieldsById = battleFieldsById;
        fighterSpriteCache = preloadedFighterSprites ?? new Dictionary<int, PalSprite>();
        EnemySpritesDirectory = enemySpritesDirectory?.TrimEnd('/');
        FighterSpritesDirectory = fighterSpritesDirectory?.TrimEnd('/');
        FireSpritesDirectory = fireSpritesDirectory?.TrimEnd('/');
        EffectSpritesDirectory = effectSpritesDirectory?.TrimEnd('/');
        UiSpritesDirectory = ResolveUiSpritesDirectory(uiSpritesDirectory, EffectSpritesDirectory);
        ItemBitmapsDirectory = itemBitmapsDirectory?.TrimEnd('/');
    }

    private static string? ResolveUiSpritesDirectory(string? explicitDir, string? effectSpritesDir)
    {
        if (!string.IsNullOrWhiteSpace(explicitDir)) return explicitDir.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(effectSpritesDir)) return null;
        int lastSlash = effectSpritesDir.LastIndexOf('/');
        return lastSlash > 0 ? effectSpritesDir[..lastSlash] + "/UiSprite" : null;
    }

    public static NativeCampaignData Load(
        string campaignDataUri,
        string language,
        string? enemySpritesDirectory = null,
        string? fighterSpritesDirectory = null,
        string? fireSpritesDirectory = null,
        string? effectSpritesDirectory = null,
        string? itemBitmapsDirectory = null,
        TriggerEventCollection? events = null,
        string? uiSpritesDirectory = null)
    {
        NativeContentDependencies.ValidateUri(campaignDataUri);
        if (!ResourceLoader.Exists(campaignDataUri))
            throw new InvalidDataException($"{campaignDataUri}: native PalCampaignData resource missing.");
        var data = ResourceLoader.Load(campaignDataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) as PalCampaignData
            ?? throw new InvalidDataException($"{campaignDataUri}: expected PalCampaignData resource.");

        return FromResource(
            data,
            campaignDataUri,
            language,
            enemySpritesDirectory,
            fighterSpritesDirectory,
            fireSpritesDirectory,
            effectSpritesDirectory,
            itemBitmapsDirectory,
            events,
            uiSpritesDirectory);
    }

    public static NativeCampaignData FromResource(
        PalCampaignData data,
        string sourceIdentity,
        string language,
        string? enemySpritesDirectory = null,
        string? fighterSpritesDirectory = null,
        string? fireSpritesDirectory = null,
        string? effectSpritesDirectory = null,
        string? itemBitmapsDirectory = null,
        TriggerEventCollection? events = null,
        string? uiSpritesDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Roles is null || data.Roles.Count == 0)
            throw new InvalidDataException($"{sourceIdentity}: PalCampaignData requires at least one role.");

        var rolesById = new Dictionary<int, PalCampaignRole>();
        foreach (var r in data.Roles)
        {
            if (r is null) continue;
            rolesById[r.RoleId] = r;
        }

        var objectsById = new Dictionary<int, PalCampaignObject>();
        if (data.Objects is not null)
        {
            foreach (var obj in data.Objects)
            {
                if (obj is null) continue;
                objectsById[obj.ObjectId] = obj;
            }
        }
        var effectiveViews = ResolveEffectiveObjectViews(objectsById, rolesById, data, events);

        var enemiesById = new Dictionary<int, PalCampaignEnemy>();
        var enemyTemplatesList = new List<ClassicBattleEnemy>();
        if (data.Enemies is not null)
        {
            foreach (var e in data.Enemies)
            {
                if (e is null) continue;
                enemiesById[e.EnemyId] = e;
                enemyTemplatesList.Add(BuildEnemy(e, objectId: 0, obj: null));
            }
        }

        var battleFieldsById = new Dictionary<int, PalCampaignBattleField>();
        if (data.BattleFields is not null)
        {
            foreach (var bf in data.BattleFields)
            {
                if (bf is null) continue;
                battleFieldsById[bf.BattleFieldId] = bf;
            }
        }

        // 1. Build words dictionary for selected language + fallback UI labels
        var words = new Dictionary<int, string>();
        var primaryWords = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase)
            ? data.WordsEn
            : data.WordsZhHans;
        if (data.WordsDat is not null)
            foreach (var kv in data.WordsDat)
                if (!string.IsNullOrEmpty(kv.Value)) words[kv.Key] = kv.Value;
        if (primaryWords is not null)
            foreach (var kv in primaryWords)
                if (!string.IsNullOrEmpty(kv.Value)) words[kv.Key] = kv.Value;
        var uiDefaults = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase)
            ? DefaultEnWords : DefaultZhWords;
        foreach (var kv in uiDefaults)
            if (!words.ContainsKey(kv.Key)) words[kv.Key] = kv.Value;

        // 2. Build 6-role snapshots, players, and growth tables
        int[] levelUpExp = data.LevelUpExp is { Length: > 0 }
            ? data.LevelUpExp
            : Enumerable.Range(0, 100).Select(i => i * 100).ToArray();
        var roleSnapshots = new List<BattleRoleSnapshot>();
        var players = new List<ClassicBattlePlayer>();
        var growthByRole = new Dictionary<int, ClassicBattleGrowthData>();
        var panelDeclaredRoles = new List<int>();

        foreach (var role in rolesById.Values.OrderBy(r => r.RoleId))
        {
            var equip = PadOrTruncate(role.Equipment, BattleEquipmentState.SlotCount);
            var roleMagics = PadOrTruncate(role.Magics, PlayerSaveContract.MaxLearnedMagics);
            var statuses = new int[BattleEquipmentState.StatusCount];
            var exp = new BattleExperienceSnapshot(0, role.Level, 0);
            var hidden = PlayerSaveContract.HiddenExperienceTrackNames.ToDictionary(k => k, _ => exp, StringComparer.Ordinal);
            var elemRes = PadOrTruncate(role.ElementalResistance, 5);

            var snapshot = new BattleRoleSnapshot(
                role.RoleId, role.Level, role.Hp, role.MaxHp, role.Mp, role.MaxMp,
                exp, hidden, equip, roleMagics, statuses, role.CoveredBy,
                role.AttackStrength, role.MagicStrength, role.Defense, role.Dexterity, role.FleeRate)
            {
                Avatar = role.Avatar,
                BattleSprite = role.BattleSprite,
                SpriteNum = role.SpriteNum,
                NameWord = role.NameWord,
                AttackAll = role.AttackAll,
                PoisonResistance = role.PoisonResistance,
                ElementalResistance = elemRes,
                WalkFrames = role.WalkFrames,
                CooperativeMagic = role.CooperativeMagic,
            };
            roleSnapshots.Add(snapshot);

            int dyingScript = 0, friendDeathScript = 0;
            if (objectsById.TryGetValue(role.NameWord, out var playerObj))
            {
                friendDeathScript = playerObj.PlayerScriptOnFriendDeath;
                dyingScript = playerObj.PlayerScriptOnDying;
            }
            int? coveredBy = role.CoveredBy >= 0 && role.CoveredBy < BattleEquipmentState.RoleCount && role.CoveredBy != role.RoleId
                ? role.CoveredBy : null;

            players.Add(new ClassicBattlePlayer(
                role.RoleId, role.Hp, role.MaxHp,
                role.AttackStrength, role.Defense, role.Dexterity)
            {
                Equipment = equip,
                Statuses = statuses,
                Poisons = [],
                NameObjectId = role.NameWord is >= 0 and <= 65535 ? role.NameWord : null,
                DyingScript = dyingScript,
                FriendDeathScript = friendDeathScript,
                CoveredByRoleId = coveredBy,
                AttackAll = role.AttackAll != 0,
                MagicPower = role.MagicStrength,
                FleeRate = role.FleeRate,
                CooperativeMagic = role.CooperativeMagic,
                Mp = role.Mp,
                MaxMp = role.MaxMp,
                Magics = roleMagics,
                PoisonResistance = role.PoisonResistance,
                ElementalResistance = elemRes,
                DeathSound = role.DeathSound,
                AttackSound = role.AttackSound,
                WeaponSound = role.WeaponSound,
                CriticalSound = role.CriticalSound,
                MagicSound = role.MagicSound,
                CoverSound = role.CoverSound,
                DyingSound = role.DyingSound,
            });
            panelDeclaredRoles.Add(role.RoleId);

            var learnable = new List<BattleLevelUpMagic>();
            int magicCount = Math.Min(role.LevelUpMagicLevels?.Length ?? 0, role.LevelUpMagicIds?.Length ?? 0);
            for (int i = 0; i < magicCount; i++)
            {
                int lv = role.LevelUpMagicLevels![i];
                int mid = role.LevelUpMagicIds![i];
                if (mid > 0) learnable.Add(new BattleLevelUpMagic(lv, mid));
            }
            growthByRole[role.RoleId] = new ClassicBattleGrowthData(levelUpExp, learnable);
        }

        // 3. Build enemy teams (1..5 slots per team; empty slots keep IsEmpty=true)
        var enemyTeams = new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>>();
        if (data.EnemyTeams is not null)
        {
            foreach (var team in data.EnemyTeams)
            {
                if (team is null || team.Enemies is null || team.Enemies.Length == 0) continue;
                var slots = new List<ClassicBattleEnemy>();
                bool hasAliveEnemy = false;
                int count = Math.Min(5, team.Enemies.Length);
                for (int s = 0; s < count; s++)
                {
                    int raw = team.Enemies[s];
                    if (raw <= 0 || raw == 0xFFFF)
                    {
                        slots.Add(EmptyEnemySlot());
                        continue;
                    }
                    PalCampaignObject? enemyObj = null;
                    PalCampaignEnemy? enemyTemplate = null;
                    if (objectsById.TryGetValue(raw, out var obj)
                        && (string.Equals(obj.View, "enemy", StringComparison.OrdinalIgnoreCase) || enemiesById.ContainsKey(obj.EnemyId))
                        && enemiesById.TryGetValue(obj.EnemyId, out var fromObj))
                    {
                        enemyObj = obj;
                        enemyTemplate = fromObj;
                    }
                    else if (enemiesById.TryGetValue(raw, out var direct))
                    {
                        enemyTemplate = direct;
                    }

                    if (enemyTemplate is null || enemyTemplate.Health <= 0)
                    {
                        slots.Add(EmptyEnemySlot());
                        continue;
                    }

                    slots.Add(BuildEnemy(enemyTemplate, objectId: enemyObj?.ObjectId ?? raw, obj: enemyObj));
                    hasAliveEnemy = true;
                }
                if (hasAliveEnemy)
                {
                    // Trim trailing empty slots so single/small teams keep compact slot counts
                    while (slots.Count > 1 && slots[^1].IsEmpty)
                        slots.RemoveAt(slots.Count - 1);
                    enemyTeams[team.TeamId] = slots;
                }
            }
        }

        // 4. Build shop objects, use-menu bindings, magic-menu bindings, & stores
        bool hasItemBitmaps = !string.IsNullOrEmpty(itemBitmapsDirectory);
        var shopObjects = new Dictionary<int, BattleShopObjectBinding>();
        var useMenu = new List<BattleUseMenuBinding>();
        foreach (var obj in objectsById.Values.OrderBy(o => o.ObjectId))
        {
            if (obj.ObjectId is < 1 or > 65535) continue;
            string effectiveView = effectiveViews[obj.ObjectId];
            if (!words.ContainsKey(obj.ObjectId))
                words[obj.ObjectId] = string.Equals(effectiveView, "magic", StringComparison.OrdinalIgnoreCase)
                    ? $"Magic{obj.ObjectId}"
                    : $"Item{obj.ObjectId}";
            if (!string.Equals(effectiveView, "item", StringComparison.OrdinalIgnoreCase)) continue;
            bool sellable = (obj.ItemFlags & (1 << 5)) != 0;
            int price = Math.Clamp(obj.ItemPrice, 0, 65535);
            int bitmap = hasItemBitmaps ? Math.Clamp(obj.ItemBitmap, 0, 65535) : 0;
            shopObjects[obj.ObjectId] = new BattleShopObjectBinding(obj.ObjectId, price, sellable, bitmap);

            bool usable = (obj.ItemFlags & (1 << 0)) != 0;
            if (usable)
            {
                bool consuming = (obj.ItemFlags & (1 << 3)) != 0;
                bool applyToAll = (obj.ItemFlags & (1 << 4)) != 0;
                useMenu.Add(new BattleUseMenuBinding(obj.ObjectId, consuming, applyToAll, bitmap));
            }
        }

        // Ensure every role has a resolvable display name word
        foreach (var role in rolesById.Values)
        {
            int fallbackWord = ExplorationMenuSession.RoleNameWordBase + role.RoleId;
            if (role.NameWord > 0 && words.ContainsKey(role.NameWord))
            {
                if (!words.ContainsKey(fallbackWord))
                    words[fallbackWord] = words[role.NameWord];
            }
            else if (!words.ContainsKey(fallbackWord))
            {
                words[fallbackWord] = $"Role{role.RoleId}";
            }
        }

        var stores = new List<BattleShopStoreBinding>();
        if (data.Stores is not null)
        {
            foreach (var store in data.Stores)
            {
                if (store is null || store.StoreId < 1 || store.Items is null) continue;
                var items = store.Items.Where(id => id is >= 1 and <= 65535).Take(9).ToArray();
                if (items.Length == 0) continue;
                foreach (int itemId in items)
                {
                    if (!shopObjects.ContainsKey(itemId))
                        shopObjects[itemId] = new BattleShopObjectBinding(itemId, 0, false, 0);
                    if (!words.ContainsKey(itemId))
                        words[itemId] = $"Item{itemId}";
                }
                stores.Add(new BattleShopStoreBinding(store.StoreId, items));
            }
        }

        // 5. Build magic records & exploration magic-menu bindings
        var magics = new List<BattleMagicRecord>();
        var magicCostByNumber = new Dictionary<int, int>();
        if (data.Magics is not null)
        {
            foreach (var m in data.Magics)
            {
                if (m is null || m.MagicId is < 0 or > 65535) continue;
                magicCostByNumber[m.MagicId] = Math.Clamp(m.CostMp, 0, 65535);
                magics.Add(ReadBattleMagic(m));
            }
        }

        var magicMenu = new List<BattleMagicMenuBinding>();
        foreach (var obj in objectsById.Values.OrderBy(o => o.ObjectId))
        {
            if (obj.ObjectId is < 1 or > 65535) continue;
            if (!string.Equals(effectiveViews[obj.ObjectId], "magic", StringComparison.OrdinalIgnoreCase)) continue;
            int costMp = magicCostByNumber.TryGetValue(obj.MagicNumber, out int c) ? c : 0;
            bool usableOutsideBattle = (obj.MagicFlags & (1 << 0)) != 0;
            bool applyToAll = (obj.MagicFlags & (1 << 4)) != 0;
            magicMenu.Add(new BattleMagicMenuBinding(obj.ObjectId, costMp, applyToAll, usableOutsideBattle));
        }

        var fighterSprites = LoadBoundFighterSprites(fighterSpritesDirectory);
        int[] boundEquipmentBattleSprites = fighterSprites
            .Where(pair => pair.Key is >= 1 and <= 65535 && pair.Value.Frames is not null
                && Enumerable.Range(0, 10).All(index => pair.Value.Frames.Any(frame => frame.Index == index)))
            .Select(pair => pair.Key).ToArray();

        var battleContent = new TriggerBattleContent(
            roleSnapshots,
            players,
            growthByRole,
            enemyTeams,
            panelDeclaredRoles: panelDeclaredRoles,
            useMenu: useMenu,
            magicMenu: magicMenu,
            shopObjects: shopObjects.Values.ToArray(),
            stores: stores,
            magics: magics,
            allowFullRoster: true,
            boundEquipmentBattleSpriteIds: boundEquipmentBattleSprites);

        int[] storeZeroItems = data.GetAlchemyItems().Where(id => id is >= 1 and <= 65535).ToArray();
        var enemyTemplates = new BattleEnemyTemplateTable(enemyTemplatesList);
        RuntimeObjectUnionTable? objectTable = BuildObjectTable(objectsById, effectiveViews);

        return new NativeCampaignData(
            sourceIdentity,
            data,
            battleContent,
            objectTable,
            storeZeroItems,
            enemyTemplates,
            new ReadOnlyDictionary<int, string>(words),
            rolesById,
            objectsById,
            enemiesById,
            battleFieldsById,
            enemySpritesDirectory,
            fighterSpritesDirectory,
            fireSpritesDirectory,
            effectSpritesDirectory,
            itemBitmapsDirectory,
            uiSpritesDirectory,
            fighterSprites);
    }

    private static Dictionary<int, string> ResolveEffectiveObjectViews(
        Dictionary<int, PalCampaignObject> objectsById,
        Dictionary<int, PalCampaignRole> rolesById,
        PalCampaignData data,
        TriggerEventCollection? events)
    {
        var itemEvidence = new HashSet<int>();
        var magicEvidence = new HashSet<int>();
        var poisonEvidence = new HashSet<int>();

        if (events is not null)
        {
            var hints = events.CollectObjectViewHints();
            foreach (int id in hints.ItemIds) itemEvidence.Add(id);
            foreach (int id in hints.MagicIds) magicEvidence.Add(id);
            foreach (int id in hints.PoisonIds) poisonEvidence.Add(id);
        }

        if (data.Stores is not null)
        {
            foreach (var store in data.Stores)
            {
                if (store?.Items is null) continue;
                foreach (int id in store.Items)
                    if (id is >= 1 and <= 65535) itemEvidence.Add(id);
            }
        }
        foreach (int id in data.GetAlchemyItems())
            if (id is >= 1 and <= 65535) itemEvidence.Add(id);

        foreach (var role in rolesById.Values)
        {
            if (role.Equipment is not null)
                foreach (int id in role.Equipment)
                    if (id is >= 1 and <= 65535) itemEvidence.Add(id);
            if (role.Magics is not null)
                foreach (int id in role.Magics)
                    if (id is >= 1 and <= 65535) magicEvidence.Add(id);
            if (role.LevelUpMagicIds is not null)
                foreach (int id in role.LevelUpMagicIds)
                    if (id is >= 1 and <= 65535) magicEvidence.Add(id);
            if (role.CooperativeMagic is >= 1 and <= 65535)
                magicEvidence.Add(role.CooperativeMagic);
        }

        var resolved = new Dictionary<int, string>(objectsById.Count);
        foreach (var (id, obj) in objectsById)
        {
            string view = obj.View ?? "";
            if (string.Equals(view, "undetermined", StringComparison.OrdinalIgnoreCase) && id is >= 1 and <= 65535)
            {
                bool isItem = itemEvidence.Contains(id);
                bool isMagic = magicEvidence.Contains(id);
                bool isPoison = poisonEvidence.Contains(id);
                int matches = (isItem ? 1 : 0) + (isMagic ? 1 : 0) + (isPoison ? 1 : 0);
                if (matches == 1)
                {
                    view = isItem ? "item" : isMagic ? "magic" : "poison";
                }
            }
            resolved[id] = view;
        }
        return resolved;
    }

    internal static BattleMagicRecord ReadBattleMagic(PalCampaignMagic magic) => new(
        magic.MagicId, magic.BaseDamage, magic.Elemental, magic.CostMp, ToSignedWord(magic.Sound),
        magic.Effect, magic.Type, ToSignedWord(magic.XOffset), ToSignedWord(magic.YOffset),
        magic.Type == (int)BattleMagicType.Summon ? magic.LayerOffset : ToSignedWord(magic.LayerOffset),
        magic.SummonEffect, ToSignedWord(magic.Speed), magic.KeepEffect, magic.FireDelay,
        ToSignedWord(magic.EffectTimes), magic.Shake, magic.Wave);

    internal static PalCampaignMagic WriteBattleMagic(BattleMagicRecord magic) => new()
    {
        MagicId = magic.MagicNumber, BaseDamage = magic.BaseDamage, Elemental = magic.Elemental,
        CostMp = magic.CostMp, Sound = magic.SoundId, Effect = magic.Effect, Type = magic.Type,
        XOffset = magic.XOffset, YOffset = magic.YOffset, LayerOffset = magic.LayerOffset,
        SummonEffect = magic.SummonEffect, Speed = magic.Speed, KeepEffect = magic.KeepEffect,
        FireDelay = magic.FireDelay, EffectTimes = magic.EffectTimes, Shake = magic.Shake, Wave = magic.Wave
    };

    internal static RuntimeObjectUnionTable? BuildObjectTable(
        Dictionary<int, PalCampaignObject> objectsById,
        IReadOnlyDictionary<int, string> effectiveViews)
    {
        if (objectsById.Count == 0) return null;
        int maxId = objectsById.Keys.Max();
        if (maxId < 0) return null;
        var records = new ObjectUnionRecord[maxId + 1];
        for (int i = 0; i <= maxId; i++)
        {
            if (!objectsById.TryGetValue(i, out var obj))
            {
                records[i] = new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
                continue;
            }
            string view = effectiveViews.TryGetValue(i, out var v) ? v : obj.View;
            records[i] = view switch
            {
                "player" => new ObjectUnionRecord(i, ObjectUnionKind.Player, Player: new PlayerObjectInfo(
                    obj.PlayerScriptOnFriendDeath, obj.PlayerScriptOnDying)),
                "item" => new ObjectUnionRecord(i, ObjectUnionKind.Item, Item: new ItemObjectInfo(
                    obj.ItemBitmap, obj.ItemPrice, obj.ItemScriptOnUse, obj.ItemScriptOnEquip,
                    obj.ItemScriptOnThrow, obj.ItemScriptDesc, obj.ItemFlags)),
                "magic" => new ObjectUnionRecord(i, ObjectUnionKind.Magic, Magic: new MagicObjectInfo(
                    obj.MagicNumber, obj.MagicScriptOnSuccess, obj.MagicScriptOnUse, obj.MagicScriptDesc, obj.MagicFlags)),
                "enemy" => new ObjectUnionRecord(i, ObjectUnionKind.Enemy, Enemy: new EnemyObjectInfo(
                    obj.EnemyId, obj.EnemyResistanceToSorcery, obj.EnemyScriptOnTurnStart,
                    obj.EnemyScriptOnBattleEnd, obj.EnemyScriptOnReady)),
                "poison" => new ObjectUnionRecord(i, ObjectUnionKind.Poison, Poison: new PoisonObjectInfo(
                    obj.PoisonLevel, obj.PoisonColor, obj.PoisonPlayerScript, obj.PoisonEnemyScript)),
                _ => new ObjectUnionRecord(i, ObjectUnionKind.Undetermined, RawWords: obj.RawWords),
            };
        }
        return new RuntimeObjectUnionTable(records);
    }

    public BattleMagicTable CreateMagicTable() => BattleContent.CreateMagicTable();

    public IReadOnlyList<int>? GetBattlefieldMagicEffects(int battlefieldId) =>
        battleFieldsById.TryGetValue(battlefieldId, out var bf) && bf.MagicEffect is { Length: > 0 }
            ? bf.MagicEffect
            : null;

    public int GetBattlefieldScreenWave(int battlefieldId) =>
        battleFieldsById.TryGetValue(battlefieldId, out var bf) ? bf.ScreenWave : 0;

    /// <summary>Returns the display-name WORD id for a role, preferring its authored NameWord when
    /// present in <see cref="Words"/> and falling back to RoleNameWordBase + roleId.</summary>
    public int ResolveRoleNameWord(int roleId) =>
        rolesById.TryGetValue(roleId, out var role) && role.NameWord > 0 && Words.ContainsKey(role.NameWord)
            ? role.NameWord
            : ExplorationMenuSession.RoleNameWordBase + roleId;

    public int GetItemScriptOnUse(int objectId) =>
        objectsById.TryGetValue(objectId, out var obj) ? obj.ItemScriptOnUse : 0;

    public int GetItemScriptOnEquip(int objectId) =>
        objectsById.TryGetValue(objectId, out var obj) ? obj.ItemScriptOnEquip : 0;

    public int GetMagicScriptOnUse(int objectId) =>
        objectsById.TryGetValue(objectId, out var obj) ? obj.MagicScriptOnUse : 0;

    public int GetMagicScriptOnSuccess(int objectId) =>
        objectsById.TryGetValue(objectId, out var obj) ? obj.MagicScriptOnSuccess : 0;

    /// <summary>Builds equip-menu bindings and BattleEquipmentObject effect rows for all equipable
    /// items (kItemFlagEquipable) by resolving each item's wScriptOnEquip in <paramref name="events"/>.</summary>
    public (IReadOnlyList<BattleEquipMenuBinding> EquipMenu, IReadOnlyDictionary<int, BattleEquipmentObject> EquipmentObjects)
        BuildEquipMenuContext(TriggerEventCollection events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var equipMenu = new List<BattleEquipMenuBinding>();
        var equipObjects = new Dictionary<int, BattleEquipmentObject>();
        foreach (var obj in objectsById.Values.OrderBy(o => o.ObjectId))
        {
            if (obj.ObjectId is < 1 or > 65535) continue;
            bool isItem = (ObjectTable is not null && ObjectTable.TryGet(obj.ObjectId, out var objRec) && objRec!.Kind == ObjectUnionKind.Item)
                || string.Equals(obj.View, "item", StringComparison.OrdinalIgnoreCase);
            if (!isItem) continue;
            if ((obj.ItemFlags & (1 << 1)) == 0) continue; // kItemFlagEquipable
            int roleMask = (obj.ItemFlags >> 6) & 0x3F;
            var (binding, equipObj) = events.ResolveEquipmentScript(obj.ObjectId, obj.ItemScriptOnEquip, roleMask);
            equipMenu.Add(binding);
            equipObjects[obj.ObjectId] = equipObj;
        }
        return (equipMenu, equipObjects);
    }

    /// <summary>Builds exploration magic-menu bindings from <see cref="BattleContent"/> plus any
    /// runtime-promoted or role/growth-learned magic objects (e.g. level-up spells like 344 whose
    /// retail record view stayed undetermined due to unrelated script hints).</summary>
    public IReadOnlyList<BattleMagicMenuBinding> BuildMagicMenuContext(RoleLiveState? liveRoles = null)
    {
        var bindings = BattleContent.MagicMenu.ToDictionary(b => b.ObjectId);
        var costByMagicNum = new Dictionary<int, int>();
        foreach (var magic in BattleContent.Magics)
            costByMagicNum[magic.MagicNumber] = magic.CostMp;

        var candidates = new HashSet<int>();
        foreach (var obj in objectsById.Values)
        {
            if (obj.ObjectId is < 1 or > 65535) continue;
            bool isMagic = (ObjectTable is not null && ObjectTable.TryGet(obj.ObjectId, out var objRec) && objRec!.Kind == ObjectUnionKind.Magic)
                || string.Equals(obj.View, "magic", StringComparison.OrdinalIgnoreCase);
            if (isMagic) candidates.Add(obj.ObjectId);
        }
        foreach (var role in BattleContent.InitialRoles.Values)
        {
            foreach (int magicId in role.Magics)
                if (magicId is >= 1 and <= 65535) candidates.Add(magicId);
            if (role.CooperativeMagic is >= 1 and <= 65535)
                candidates.Add(role.CooperativeMagic);
        }
        foreach (var growth in BattleContent.GrowthByRole.Values)
            foreach (var lum in growth.LevelUpMagics)
                if (lum.MagicId is >= 1 and <= 65535) candidates.Add(lum.MagicId);
        if (liveRoles is not null)
        {
            for (int roleId = 0; roleId < liveRoles.Roles.Count; roleId++)
                foreach (int magicId in liveRoles.Roles[roleId].Magics)
                    if (magicId is >= 1 and <= 65535) candidates.Add(magicId);
        }

        foreach (int id in candidates)
        {
            if (bindings.ContainsKey(id) || !objectsById.TryGetValue(id, out var obj)) continue;
            int costMp = costByMagicNum.TryGetValue(obj.MagicNumber, out int c) ? c : 0;
            bool usableOutsideBattle = (obj.MagicFlags & (1 << 0)) != 0;
            bool applyToAll = (obj.MagicFlags & (1 << 4)) != 0;
            bindings[id] = new BattleMagicMenuBinding(id, costMp, applyToAll, usableOutsideBattle);
        }

        return bindings.Values.OrderBy(b => b.ObjectId).ToArray();
    }

    /// <summary>Returns prepared BALL item bitmaps keyed by ObjectId when --item-bitmaps is configured,
    /// or null when no item-bitmaps directory was supplied.</summary>
    public IReadOnlyDictionary<int, PalSprite>? LoadItemBitmapsForObjects(IEnumerable<int> objectIds)
    {
        if (string.IsNullOrEmpty(ItemBitmapsDirectory)) return null;
        var map = new Dictionary<int, PalSprite>();
        foreach (int objectId in objectIds)
        {
            int bitmap = BattleContent.ShopObjects.TryGetValue(objectId, out var binding)
                ? binding.Bitmap
                : objectsById.TryGetValue(objectId, out var obj) ? Math.Clamp(obj.ItemBitmap, 0, 65535) : 0;
            if (bitmap <= 0) continue;
            var sprite = LoadSpriteCached(ItemBitmapsDirectory, bitmap, itemBitmapCache);
            if (sprite is not null) map[objectId] = sprite;
        }
        return map;
    }

    /// <summary>Loads and caches a prepared <c>FIRE.MKF</c> spell-effect sprite when
    /// <see cref="FireSpritesDirectory"/> is configured, or null if omitted/absent.</summary>
    public PalSprite? LoadFireEffectSprite(int effectId) =>
        LoadSpriteCached(FireSpritesDirectory, effectId, fireSpriteCache);

    /// <summary>Projects and caches the <see cref="BattleMagicVisualSpec"/> for a magic object ID
    /// from the campaign's object union table and <c>DATA.MKF #4</c> magic table.</summary>
    public BattleMagicVisualSpec? ProjectMagicVisual(int magicObjectId)
    {
        if (magicObjectId <= 0) return null;
        if (magicVisualCache.TryGetValue(magicObjectId, out var cached))
            return cached;

        magicTableCache ??= CreateMagicTable();
        BattleMagicVisualSpec? projected = null;
        if (ObjectTable is not null)
        {
            projected = BattleMagicVisualProjector.Project(magicObjectId, ObjectTable, magicTableCache);
        }
        else if (magicTableCache.TryGet(magicObjectId, out var rec) && rec is not null)
        {
            projected = BattleMagicVisualProjector.ProjectRecord(magicObjectId, rec);
        }

        magicVisualCache[magicObjectId] = projected;
        return projected;
    }

    private void PreloadFireEffectForSpec(BattleMagicVisualSpec? spec, HashSet<int> visited)
    {
        if (spec is null || !visited.Add(spec.MagicObjectId)) return;
        if (!string.IsNullOrEmpty(FireSpritesDirectory) && spec.Type != BattleMagicType.Summon && spec.Effect >= 0)
            _ = LoadFireEffectSprite(spec.Effect);
        if (spec.FollowUpVisual is not null)
            PreloadFireEffectForSpec(spec.FollowUpVisual, visited);
    }

    /// <summary>Builds a CheckedBattleVisualProfile for the current active party (1..3 roles) and
    /// enemy team using prepared ABC/F/FIRE/EFFECT native sprites and an optional battlefield FBP
    /// background (<c>fbp.mkf</c> chunk <c>wNumBattleField</c>, battle.c PAL_LoadBattleBackground),
    /// or clean fallback frames/placeholder background when omitted in synthetic tests.</summary>
    public CheckedBattleVisualProfile BuildBattleVisualProfile(
        IReadOnlyList<int> partyRoleIds,
        int enemyTeamId,
        IReadOnlyList<Color> palette,
        PalFbpImage? battleBackground = null,
        IReadOnlyList<BattleMagicVisualSpec>? spells = null,
        BattleEquipmentState? equipment = null,
        RoleLiveState? liveRoles = null)
    {
        if (partyRoleIds.Count is < 1 or > 3)
            throw new InvalidDataException($"Battle visual profile requires 1..3 party roles, got {partyRoleIds.Count}.");

        var palPalette = new PalPalette { PaletteId = 0, SelectedLighting = "day", Rgb = ToRgbBytes(palette) };
        var effectSprite = LoadEffectSprite();
        bool fighterDirConfigured = !string.IsNullOrEmpty(FighterSpritesDirectory);
        bool enemyDirConfigured = !string.IsNullOrEmpty(EnemySpritesDirectory);
        var projectedMagicVisuals = new Dictionary<int, BattleMagicVisualSpec>();
        var preloadedMagicIds = new HashSet<int>();

        void RegisterMagicVisual(int magicObjectId)
        {
            if (magicObjectId <= 0 || projectedMagicVisuals.ContainsKey(magicObjectId)) return;
            var spec = ProjectMagicVisual(magicObjectId);
            if (spec is null) return;
            projectedMagicVisuals[magicObjectId] = spec;
            PreloadFireEffectForSpec(spec, preloadedMagicIds);
        }

        var visualPlayers = new CheckedBattleVisualProfile.CheckedBattleVisualPlayer[partyRoleIds.Count];
        for (int i = 0; i < partyRoleIds.Count; i++)
        {
            int roleId = partyRoleIds[i];
            int baseBattleSprite = liveRoles is not null && liveRoles.Roles.TryGetValue(roleId, out var liveRole)
                ? liveRole.BattleSprite
                : (rolesById.TryGetValue(roleId, out var role) ? role.BattleSprite : roleId);
            int effectiveBattleSprite = BattleEffectIndexResolver.ResolveEffectiveBattleSprite(roleId, baseBattleSprite, equipment);

            var loadedFighter = fighterDirConfigured
                ? LoadSpriteCached(FighterSpritesDirectory, effectiveBattleSprite, fighterSpriteCache)
                : null;
            PalSprite fighterSprite = BattleSpriteLoadPolicy.ResolveFighterSprite(
                fighterDirConfigured,
                effectiveBattleSprite,
                loadedFighter is not null,
                loadedFighter?.Frames?.Count ?? 0) switch
            {
                BattleSpriteLoadResolution.UseLoaded => loadedFighter!,
                BattleSpriteLoadResolution.SkipEmpty => CreateEmptySprite(effectiveBattleSprite),
                BattleSpriteLoadResolution.UseSyntheticFallback => CreateFallbackSprite(effectiveBattleSprite, frameCount: 12),
                _ => throw new InvalidDataException(
                    $"Missing required fighter battle sprite {effectiveBattleSprite} (role {roleId}) in configured directory '{FighterSpritesDirectory}'."),
            };

            BattleEffectSlice atkSlice = BattleEffectIndexResolver.ResolveAttackSlice(effectiveBattleSprite, Data.BattleEffectAttackIndices);
            BattleEffectSlice preSlice = BattleEffectIndexResolver.ResolvePreMagicSlice(effectiveBattleSprite, Data.BattleEffectPreMagicIndices);

            IReadOnlyList<PalFrame> atkFrames = ResolveEffectFrames(effectSprite, atkSlice);
            IReadOnlyList<PalFrame> preFrames = ResolveEffectFrames(effectSprite, preSlice);

            visualPlayers[i] = new CheckedBattleVisualProfile.CheckedBattleVisualPlayer(
                roleId,
                PlayerLayout[partyRoleIds.Count - 1][i],
                fighterSprite,
                atkSlice.TableIndex,
                effectSprite,
                atkFrames,
                preSlice.TableIndex,
                preFrames);

            if (liveRoles is not null && liveRoles.Roles.TryGetValue(roleId, out var lr))
            {
                foreach (int mid in lr.Magics) RegisterMagicVisual(mid);
                if (lr.CooperativeMagic > 0) RegisterMagicVisual(lr.CooperativeMagic);
            }
            else if (rolesById.TryGetValue(roleId, out var campaignRole))
            {
                if (campaignRole.Magics is not null)
                    foreach (int mid in campaignRole.Magics) RegisterMagicVisual(mid);
                if (campaignRole.CooperativeMagic > 0) RegisterMagicVisual(campaignRole.CooperativeMagic);
            }
        }

        var enemies = BattleContent.EnemyTeams[enemyTeamId];
        int maxEnemyIndex = Math.Clamp(enemies.Count - 1, 0, 4);
        var visualSlots = new CheckedBattleVisualEnemySlot[enemies.Count];
        for (int slot = 0; slot < enemies.Count; slot++)
        {
            var e = enemies[slot];
            var pos = Data.GetEnemyPosition(slot, maxEnemyIndex);
            if (pos == Vector2I.Zero)
                pos = new Vector2I(72 + slot * 40, 120);
            if (e.IsEmpty)
            {
                visualSlots[slot] = new CheckedBattleVisualEnemySlot(0, pos, null, 0, 0, 0, 0, 0) { IsEmpty = true };
                continue;
            }
            var template = enemiesById.TryGetValue(e.Id, out var tmpl) ? tmpl : null;
            int idleFrames = Math.Max(1, template?.IdleFrames ?? 1);
            int idleSpeed = Math.Max(1, template?.IdleAnimSpeed ?? 1);
            int magicFrames = Math.Max(0, template?.MagicFrames ?? 0);
            int attackFrames = Math.Max(1, template?.AttackFrames ?? 1);
            int actWait = Math.Max(0, template?.ActWaitFrames ?? 0);
            int yOffset = template is null ? 0 : ToSignedWord(template.YPosOffset);

            var loadedEnemy = enemyDirConfigured
                ? LoadSpriteCached(EnemySpritesDirectory, e.Id, enemySpriteCache)
                : null;
            PalSprite enemySprite = BattleSpriteLoadPolicy.ResolveEnemySprite(
                enemyDirConfigured,
                e.Id,
                loadedEnemy is not null,
                loadedEnemy?.Frames?.Count ?? 0) switch
            {
                BattleSpriteLoadResolution.UseLoaded => loadedEnemy!,
                BattleSpriteLoadResolution.SkipEmpty => CreateEmptySprite(e.Id),
                BattleSpriteLoadResolution.UseSyntheticFallback => CreateFallbackSprite(e.Id, frameCount: Math.Max(1, idleFrames + magicFrames + attackFrames)),
                _ => throw new InvalidDataException(
                    $"Missing required enemy battle sprite {e.Id} in configured directory '{EnemySpritesDirectory}'."),
            };

            visualSlots[slot] = new CheckedBattleVisualEnemySlot(
                e.Id,
                new Vector2I(pos.X, pos.Y + yOffset),
                enemySprite,
                idleFrames,
                idleSpeed,
                magicFrames,
                attackFrames,
                actWait);

            if (e.MagicId > 0) RegisterMagicVisual(e.MagicId);
        }

        byte[] bgIndices;
        string bgSourceIdentity;
        if (battleBackground is not null)
        {
            if (battleBackground.Width != PalFbpImage.ExpectedWidth
                || battleBackground.Height != PalFbpImage.ExpectedHeight
                || battleBackground.Indices is null
                || battleBackground.Indices.Length != PalFbpImage.ExpectedByteLength)
            {
                throw new InvalidDataException(
                    $"Battle background FBP {battleBackground.FbpId} must be {PalFbpImage.ExpectedWidth}x{PalFbpImage.ExpectedHeight} ({PalFbpImage.ExpectedByteLength} bytes).");
            }

            bgIndices = battleBackground.Indices.ToArray();
            bgSourceIdentity = $"fbp:{battleBackground.FbpId}";
        }
        else
        {
            bgIndices = new byte[PalFbpImage.ExpectedByteLength];
            bgSourceIdentity = string.Empty;
        }

        var bg = new PalDialogueIndexedImage
        {
            SourceIdentity = bgSourceIdentity,
            Width = PalFbpImage.ExpectedWidth,
            Height = PalFbpImage.ExpectedHeight,
            PaletteIndices = bgIndices,
            Alpha = Enumerable.Repeat((byte)255, PalFbpImage.ExpectedByteLength).ToArray(),
        };

        var team = new CheckedBattleVisualTeam(enemyTeamId, visualSlots, bg);
        var teams = new Dictionary<int, CheckedBattleVisualTeam> { [enemyTeamId] = team };
        var dummyProfile = new PalBattleVisualProfile { FormatVersion = 2, SourceIdentity = CampaignDataUri };

        var uiSprite = LoadUiSprite();
        var summons = new Dictionary<int, PalSprite>();
        if (fighterDirConfigured)
        {
            foreach (var projected in projectedMagicVisuals.Values)
                for (BattleMagicVisualSpec? part = projected; part is not null; part = part.FollowUpVisual)
                {
                    if (part.Type != BattleMagicType.Summon || summons.ContainsKey(part.SummonSpriteChunkIndex)) continue;
                    var sprite = LoadBattleSummonSprite(part.SummonSpriteChunkIndex);
                    if (sprite is not null) summons[part.SummonSpriteChunkIndex] = sprite;
                }
        }
        foreach (var spell in spells ?? Array.Empty<BattleMagicVisualSpec>())
            for (BattleMagicVisualSpec? part = spell; part is not null; part = part.FollowUpVisual)
            {
                var sprite = part.Type == BattleMagicType.Summon
                    ? LoadBattleSummonSprite(part.SummonSpriteChunkIndex) : LoadBattleFireSprite(part.Effect);
                if (sprite is null)
                    throw new InvalidDataException("Battle visual binding requires the native spell or summon sprite.");
                if (part.Type == BattleMagicType.Summon) summons[part.SummonSpriteChunkIndex] = sprite;
            }

        return new CheckedBattleVisualProfile(
            dummyProfile,
            palPalette,
            uiSprite: uiSprite,
            visualPlayers,
            teams,
            new Dictionary<string, string>(StringComparer.Ordinal),
            effectSprite: effectSprite,
            fireEffectSprites: fireSpriteCache,
            summonSprites: summons.Count > 0 ? summons : null,
            magicVisuals: projectedMagicVisuals);
    }

    public PalSprite? LoadBattleFireSprite(int effectId) => LoadSpriteCached(FireSpritesDirectory, effectId, fireSpriteCache);
    public PalSprite? LoadBattleSummonSprite(int chunkIndex) => LoadSpriteCached(FighterSpritesDirectory, chunkIndex, fighterSpriteCache);

    private PalUiSpriteSheet? cachedUiSpriteSheet;

    public PalUiSpriteSheet? LoadUiSpriteSheet()
    {
        if (cachedUiSpriteSheet is not null)
            return cachedUiSpriteSheet;
        var sprite = LoadUiSprite();
        if (sprite is null)
            return null;
        cachedUiSpriteSheet = new PalUiSpriteSheet(sprite);
        return cachedUiSpriteSheet;
    }

    private PalSprite? LoadUiSprite()
    {
        if (uiSpriteAttempted) return uiSpriteCache;
        uiSpriteAttempted = true;
        if (string.IsNullOrEmpty(UiSpritesDirectory)) return null;
        string uri = ResolveSpriteUri(UiSpritesDirectory, 9);
        if (uri.Length > 0)
            uiSpriteCache = ResourceLoader.Load<PalSprite>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        return uiSpriteCache;
    }

    private PalSprite? LoadEffectSprite()
    {
        if (effectSpriteAttempted) return effectSpriteCache;
        effectSpriteAttempted = true;
        if (string.IsNullOrEmpty(EffectSpritesDirectory)) return null;
        string uri = ResolveSpriteUri(EffectSpritesDirectory, 10);
        if (uri.Length > 0)
            effectSpriteCache = ResourceLoader.Load<PalSprite>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        return effectSpriteCache;
    }

    private static Dictionary<int, PalSprite> LoadBoundFighterSprites(string? directory)
    {
        var sprites = new Dictionary<int, PalSprite>();
        if (string.IsNullOrEmpty(directory)) return sprites;
        string spriteDirectory = $"{directory.TrimEnd('/')}/Sprites";
        IEnumerable<string> files = ResourceLoader.ListDirectory(spriteDirectory);
        // ResourceLoader supplies original names from exported packs. Newly saved native
        // resources can also live in a loose overlay that the pack's directory listing omits.
        string looseDirectory = ProjectSettings.GlobalizePath(spriteDirectory);
        if (Directory.Exists(looseDirectory))
            files = files.Concat(Directory.EnumerateFiles(looseDirectory).Select(file => Path.GetFileName(file)));
        foreach (string file in files.Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal))
        {
            if (Path.GetExtension(file) is not (".res" or ".tres")
                || !int.TryParse(Path.GetFileNameWithoutExtension(file), out int spriteId)
                || spriteId is < 1 or > 65535 || sprites.ContainsKey(spriteId)) continue;
            string uri = ResolveSpriteUri(directory.TrimEnd('/'), spriteId);
            if (uri.Length == 0) continue;
            var sprite = ResourceLoader.Load<PalSprite>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            if (sprite is null) continue;
            if (sprite.SpriteId != spriteId)
                throw new InvalidDataException($"{uri}: fighter sprite ID {sprite.SpriteId} differs from resource ID {spriteId}.");
            sprites.Add(spriteId, sprite);
        }
        return sprites;
    }

    private static PalSprite? LoadSpriteCached(string? directory, int chunkId, Dictionary<int, PalSprite> cache)
    {
        if (string.IsNullOrEmpty(directory) || chunkId < 0) return null;
        if (cache.TryGetValue(chunkId, out var existing)) return existing;
        string uri = ResolveSpriteUri(directory, chunkId);
        if (uri.Length == 0) return null;
        var loaded = ResourceLoader.Load<PalSprite>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
        if (loaded is not null) cache[chunkId] = loaded;
        return loaded;
    }

    private static string ResolveSpriteUri(string directory, int chunkId)
    {
        string resUri = $"{directory}/Sprites/{chunkId}.res";
        if (ResourceLoader.Exists(resUri)) return resUri;
        string tresUri = $"{directory}/Sprites/{chunkId}.tres";
        if (ResourceLoader.Exists(tresUri)) return tresUri;
        return string.Empty;
    }

    private static IReadOnlyList<PalFrame> ResolveEffectFrames(PalSprite? effectSprite, BattleEffectSlice slice)
    {
        if (effectSprite is null || !slice.IsValid || effectSprite.Frames is null || effectSprite.Frames.Count == 0)
            return Array.Empty<PalFrame>();
        var byIndex = new Dictionary<int, PalFrame>(effectSprite.Frames.Count);
        foreach (var frame in effectSprite.Frames)
            if (frame is not null)
                byIndex.TryAdd(frame.Index, frame);
        var list = new List<PalFrame>(slice.FrameCount);
        for (int offset = 0; offset < slice.FrameCount; offset++)
        {
            if (byIndex.TryGetValue(slice.StartFrame + offset, out var frame))
                list.Add(frame);
        }
        return list;
    }

    private static PalSprite CreateEmptySprite(int spriteId) =>
        new()
        {
            SpriteId = Math.Max(0, spriteId),
            DecodedByteLength = 0,
            FrameCount = 0,
            Frames = new Godot.Collections.Array<PalFrame>(),
        };

    private static PalSprite CreateFallbackSprite(int spriteId, int frameCount)
    {
        var frames = new Godot.Collections.Array<PalFrame>();
        for (int i = 0; i < frameCount; i++)
        {
            frames.Add(new PalFrame
            {
                Index = i,
                SourceOffset = 0,
                Width = 1,
                Height = 1,
                Indices = [0],
                Alpha = [0],
            });
        }
        return new PalSprite
        {
            SpriteId = Math.Max(0, spriteId),
            DecodedByteLength = frameCount,
            FrameCount = frameCount,
            Frames = frames,
        };
    }

    private static ClassicBattleEnemy EmptyEnemySlot() =>
        new(0, 0, 0, 0, 0, 0, 0) { IsEmpty = true };

    private static int ToSignedWord(int value) => unchecked((short)value);

    private static ClassicBattleEnemy BuildEnemy(PalCampaignEnemy e, int objectId, PalCampaignObject? obj) =>
        new(
            e.EnemyId,
            e.Level,
            Math.Max(1, e.Health),
            ToSignedWord(e.AttackStrength),
            ToSignedWord(e.Defense),
            ToSignedWord(e.Dexterity),
            e.PhysicalResistance)
        {
            ObjectId = objectId,
            MaxHealth = e.Health,
            MagicId = e.MagicId,
            MagicRate = e.MagicRate,
            MagicStrength = ToSignedWord(e.MagicStrength),
            DualMove = e.DualMove,
            AttackEquivItem = e.AttackEquivItemId,
            AttackEquivItemRate = e.AttackEquivItemRate,
            Experience = e.Exp,
            Cash = e.Cash,
            CollectValue = e.CollectValue,
            StealItem = e.StealItemId,
            StealItemCount = e.StealItemCount,
            PoisonResistance = e.PoisonResistance,
            ElementalResistance = e.ElementalResistance is { Length: > 0 } ? e.ElementalResistance : Array.Empty<int>(),
            ResistanceToSorcery = obj?.EnemyResistanceToSorcery ?? 0,
            TurnStartScript = obj?.EnemyScriptOnTurnStart ?? 0,
            BattleEndScript = obj?.EnemyScriptOnBattleEnd ?? 0,
            ReadyScript = obj?.EnemyScriptOnReady ?? 0,
            AttackSound = e.AttackSound,
            ActionSound = e.ActionSound,
            MagicSound = e.MagicSound,
            DeathSound = e.DeathSound,
            CallSound = e.CallSound,
        };

    private static int[] PadOrTruncate(int[]? source, int length)
    {
        var result = new int[length];
        if (source is not null)
            Array.Copy(source, result, Math.Min(source.Length, length));
        return result;
    }

    private static byte[] ToRgbBytes(IReadOnlyList<Color> palette)
    {
        var rgb = new byte[768];
        int count = Math.Min(256, palette.Count);
        for (int i = 0; i < count; i++)
        {
            rgb[i * 3] = (byte)Mathf.RoundToInt(palette[i].R * 255f);
            rgb[i * 3 + 1] = (byte)Mathf.RoundToInt(palette[i].G * 255f);
            rgb[i * 3 + 2] = (byte)Mathf.RoundToInt(palette[i].B * 255f);
        }
        return rgb;
    }
}
