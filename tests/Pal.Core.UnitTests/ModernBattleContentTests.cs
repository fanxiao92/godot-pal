using System.Text.Json.Nodes;
using Xunit;
using Pal.Core.State;
using Pal.Core.Battle;
using Pal.Core.Events;

namespace Pal.Core.Tests;

public sealed class ModernBattleContentTests
{
    [Fact]
    public void Physical_battle_without_event_host_rejects_selected_battle_end_hook()
    {
        var data = PartyData();
        data["teams"]![0]!["enemies"]![1]!["battleEndScript"] = 65535;
        var content = ModernBattleContent.Parse(data.ToJsonString());
        ModernBattleContent.Validate(content);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.ValidatePhysicalBattle(content, 18));
        Assert.Contains("teams[18].enemies[1].battleEndScript", error.Message);
        Assert.Contains("event host", error.Message);
        Assert.Equal(65535, content.EnemyTeams[18][1].BattleEndScript);
    }

    [Theory]
    [InlineData("dyingScript", 0)]
    [InlineData("dyingScript", 1)]
    [InlineData("friendDeathScript", 0)]
    [InlineData("friendDeathScript", 1)]
    public void Physical_battle_requires_event_host_for_each_party_hook(string field, int partyIndex)
    {
        var data = PartyData();
        data["players"]![partyIndex]![field] = 123;
        var content = ModernBattleContent.Parse(data.ToJsonString());
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.ValidatePhysicalBattle(content, 18));
        Assert.Contains($"players[{partyIndex}].{field}", error.Message);
        Assert.Contains("event host", error.Message);
        Assert.Equal(123, field == "dyingScript" ? content.Players[partyIndex].DyingScript : content.Players[partyIndex].FriendDeathScript);
    }

    [Theory]
    [InlineData("roles.0.level", 100)]
    [InlineData("roles.0.maxHp", 32768)]
    [InlineData("roles.0.statuses.0", 1)]
    [InlineData("roles.0.equipment.0", 42)]
    [InlineData("roles.0.hiddenExperience.attack.level", 100)]
    [InlineData("growth.0.levelUpExperience.1", 0)]
    [InlineData("growth.0.levelUpExperience.99", 0)]
    [InlineData("players.0.statuses.0", 1)]
    [InlineData("players.0.poisons.0", 1)]
    [InlineData("teams.0.enemies.0.hp", 32768)]
    [InlineData("teams.0.enemies.0.statuses.0", 1)]
    [InlineData("teams.0.enemies.0.poisons.0", 1)]
    [InlineData("teams.0.enemies.0.turnStartScript", 1)]
    [InlineData("teams.0.enemies.0.readyScript", 1)]
    [InlineData("teams.0.enemies.0.dualMove", 1)]
    [InlineData("teams.0.enemies.0.attackEquivItem", 1)]
    [InlineData("teams.0.enemies.0.attackEquivItemRate", 1)]
    public void Physical_battle_reuses_existing_numeric_capability_gates(string path, int value)
    {
        var data = Data();
        Set(data, path, JsonValue.Create(value));
        if (path == "roles.0.maxHp") data["players"]![0]!["maxHp"] = value;
        var content = ModernBattleContent.Parse(data.ToJsonString());
        ModernBattleContent.Validate(content); // Each rejection below is capability, not malformed format.
        string before = System.Text.Json.JsonSerializer.Serialize(content);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.ValidatePhysicalBattle(content, 18));
        Assert.Contains("teams[18]", error.Message);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(content));
    }

    [Fact]
    public void Physical_battle_executes_the_authored_attack_all_word_through_the_trigger_chain()
    {
        // #143 (T15): the authored player attackAll word is now an executable capability through
        // the formal validation and trigger chains, not merely a preserved format field.
        var data = Data();
        data["players"]![0]!["attackAll"] = true;
        var content = ModernBattleContent.Parse(data.ToJsonString());
        ModernBattleContent.ValidatePhysicalBattle(content, 18);
        Assert.True(content.Player.AttackAll);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(content, random);
        script.Start("shared", "npc", 28);
        Assert.True(script.PendingBattle!.Session.Current.Players[0].CanAttackAll);
    }

    [Theory]
    [InlineData(-1, "expected team ID")]
    [InlineData(65536, "expected team ID")]
    [InlineData(19, "missing selected battle team")]
    public void Physical_battle_rejects_invalid_or_missing_selection(int teamId, string diagnostic)
    {
        var content = ModernBattleContent.Parse(Data().ToJsonString());
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.ValidatePhysicalBattle(content, teamId));
        Assert.Contains($"teams[{teamId}]", error.Message);
        Assert.Contains(diagnostic, error.Message);
    }

    [Fact]
    public void Physical_battle_rejects_null_content_with_existing_format_diagnostic()
    {
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.ValidatePhysicalBattle(null!, 18));
        Assert.Contains("content is null", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Physical_battle_checks_all_format_but_only_selected_enemy_capabilities(bool malformed)
    {
        var data = Data();
        var other = data["teams"]![0]!.DeepClone();
        other["teamId"] = 65535;
        other["enemies"]![0]!["magicId"] = 65535;
        other["enemies"]![0]!["battleEndScript"] = 123;
        data["teams"]!.AsArray().Add(other);
        var source = ModernBattleContent.Parse(data.ToJsonString());
        var teams = source.EnemyTeams.ToDictionary(x => x.Key, x => x.Value);
        if (malformed) teams[65535] = [teams[65535][0] with { Attack = 32768 }];
        var content = new TriggerBattleContent(source.InitialRoles.Values.ToArray(), source.Players, source.GrowthByRole, teams);
        if (malformed)
        {
            var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.ValidatePhysicalBattle(content, 18));
            Assert.Contains("teams[65535].enemies[0].attack", error.Message);
        }
        else
        {
            ModernBattleContent.ValidatePhysicalBattle(content, 18);
            Assert.Throws<InvalidDataException>(() => ModernBattleContent.ValidatePhysicalBattle(content, 65535));
            Assert.Equal(65535, content.EnemyTeams[65535][0].MagicId);
            Assert.Equal(123, content.EnemyTeams[65535][0].BattleEndScript);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Physical_battle_accepts_entry_normalization_and_growth_without_applying_them(int hp)
    {
        var data = PartyData();
        foreach (var role in data["roles"]!.AsArray()) { role!["hp"] = hp; role["level"] = 0; }
        foreach (var player in data["players"]!.AsArray()) player!["hp"] = hp;
        foreach (var growth in data["growth"]!.AsArray()) growth!["levelUpExperience"]![0] = 0;
        data["teams"]![0]!["teamId"] = 0;
        data["teams"]![0]!["enemies"]![0]!["attack"] = -32768;
        data["teams"]![0]!["enemies"]![1]!["defense"] = 32767;
        var content = ModernBattleContent.Parse(data.ToJsonString());
        string before = System.Text.Json.JsonSerializer.Serialize(content);
        ModernBattleContent.ValidatePhysicalBattle(content, 0);
        ModernBattleContent.ValidatePhysicalBattle(content, 0);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(content));
        Assert.Equal(new[] { 4, 1 }, content.Players.Select(x => x.RoleId));
        Assert.Equal(new[] { 7, 7 }, content.EnemyTeams[0].Select(x => x.Id));
        Assert.All(content.InitialRoles.Values, role =>
        {
            Assert.Equal(hp, role.Hp); // PAL_StartBattle HP0->1 is validated, never committed here.
            Assert.Equal(0, role.Level);
            Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), role.PrimaryExperience);
            Assert.All(role.HiddenExperience.Values, xp => Assert.Equal(new BattleExperienceSnapshot(7, 3, 55), xp));
        });
        Assert.All(content.GrowthByRole.Values, growth => Assert.Equal(0, growth.LevelUpExperience[0]));
    }

    [Theory]
    [InlineData("cooperativeMagic", 351, true)]
    [InlineData("battleSprite", 6, false)]
    [InlineData("attackAll", 0, true)]
    [InlineData("cooperativeMagic", 0, true)]
    [InlineData("attackAll", 1, true)]
    [InlineData("attackAll", 65535, true, 0)]
    public void Physical_battle_reuses_selected_equipment_closure_without_mutating_it(string field, int value, bool supported, int effectRole = 1)
    {
        var data = Data();
        data["roles"]![0]!["equipment"]![0] = 42;
        data["players"]![0]!["equipment"]![0] = 42;
        var grid = new JsonArray();
        var effects = new JsonArray();
        for (int role = 0; role < 6; role++)
        {
            grid.Add(new JsonArray(role <= 1 ? 42 : 0, 0, 0, 0, 0, 0));
            effects.Add(JsonNode.Parse("""{"attack":3,"defense":2,"dexterity":1,"battleSprite":0,"statuses":[0,0,0,0,0,0,0,0,0]}"""));
        }
        effects[effectRole]![field] = value;
        data["roleEquipment"] = grid;
        data["equipments"] = new JsonArray(new JsonObject { ["objectId"] = 42, ["effects"] = effects });
        var content = ModernBattleContent.Parse(data.ToJsonString());
        string before = System.Text.Json.JsonSerializer.Serialize(content);
        if (supported)
        {
            ModernBattleContent.ValidatePhysicalBattle(content, 18);
            ModernBattleContent.ValidatePhysicalBattle(content, 18);
            Assert.Equal(43, BattleEquipmentState.Initialize(content).EffectiveAttack(1, 40));
        }
        else Assert.Throws<InvalidDataException>(() => ModernBattleContent.ValidatePhysicalBattle(content, 18));
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(content));
        Assert.Equal(40, content.Player.Attack);
        Assert.Equal(42, content.InitialRole.Equipment[0]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(65536)]
    public void Typed_name_object_rejects_outside_WORD(int nameObjectId)
    {
        var content = NamedParty(nameObjectId, nameObjectId, 0, 0);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Validate(content));
        Assert.Contains("players[0].nameObjectId", error.Message);
        Assert.Contains("expected integer in 0..65535", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Typed_name_object_rejects_partial_mapping(int mappedIndex)
    {
        var content = NamedParty(mappedIndex == 0 ? 37 : null, mappedIndex == 1 ? 37 : null, 0, 0);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Validate(content));
        Assert.Contains("nameObjectId", error.Message);
        Assert.Contains("declared together", error.Message);
    }

    [Theory]
    [InlineData("dyingScript", false)]
    [InlineData("dyingScript", true)]
    [InlineData("friendDeathScript", false)]
    [InlineData("friendDeathScript", true)]
    public void Typed_same_name_rejects_conflicting_hook_seeds(string slot, bool reverse)
    {
        var source = NamedParty(37, 37, 0, 0);
        var players = source.Players.ToArray();
        players[1] = slot == "dyingScript" ? players[1] with { DyingScript = 1 } : players[1] with { FriendDeathScript = 1 };
        if (reverse) Array.Reverse(players);
        var content = new TriggerBattleContent(source.InitialRoles.Values.ToArray(), players, source.GrowthByRole, source.EnemyTeams);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Validate(content));
        Assert.Contains("players[1]." + slot, error.Message);
        Assert.Contains("same nameObjectId", error.Message);
    }

    [Theory]
    [InlineData(null, null, 0, 0)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(65535, 65535, 65535, 65535)]
    [InlineData(37, 37, 123, 456)]
    [InlineData(0, 65535, 123, 456)]
    [InlineData(36, 37, 123, 456)]
    public void Typed_name_object_accepts_legacy_matching_and_distinct_identities(int? firstName, int? secondName, int dying, int friend)
    {
        var content = NamedParty(firstName, secondName, dying, friend);
        ModernBattleContent.Validate(content);
        Assert.Equal(new[] { 4, 1 }, content.Players.Select(x => x.RoleId));
        Assert.Equal(new int?[] { firstName, secondName }, content.Players.Select(x => x.NameObjectId));
        Assert.All(content.Players, player =>
        {
            Assert.Equal(dying, player.DyingScript);
            Assert.Equal(friend, player.FriendDeathScript);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(65535)]
    public void Typed_name_object_survives_defensive_projection_and_record_with(int? nameObjectId)
    {
        var legacy = ModernBattleContent.Parse(Data().ToJsonString());
        Assert.Null(legacy.Player.NameObjectId);
        int[] equipment = new int[6];
        var player = legacy.Player with { NameObjectId = nameObjectId, DyingScript = 123, FriendDeathScript = 456, Equipment = equipment };
        var content = new TriggerBattleContent(legacy.InitialRole, player, legacy.Growth, legacy.Teams);
        equipment[0] = 99;
        ModernBattleContent.Validate(content);
        Assert.Equal(nameObjectId, content.Player.NameObjectId);
        Assert.Equal(0, content.Player.Equipment[0]);
        var copy = content.Player with { Attack = 999 };
        Assert.Equal(nameObjectId, copy.NameObjectId);
        Assert.Equal(123, copy.DyingScript);
        Assert.Equal(456, copy.FriendDeathScript);
        Assert.Equal(999, copy.Attack);
        Assert.Equal(40, content.Player.Attack);
        var renamed = copy with { NameObjectId = 37 };
        Assert.Equal(37, renamed.NameObjectId);
        Assert.Equal(nameObjectId, content.Player.NameObjectId);
    }

    [Theory]
    [InlineData(null, null, 0, 0)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(65535, 65535, 65535, 65535)]
    [InlineData(37, 37, 123, 456)]
    [InlineData(0, 65535, 123, 456)]
    [InlineData(36, 37, 123, 456)]
    public void JSON_name_object_preserves_legacy_aliases_and_distinct_names(int? firstName, int? secondName, int dying, int friend)
    {
        var data = PartyData();
        if (firstName.HasValue) data["players"]![0]!["nameObjectId"] = firstName.Value;
        if (secondName.HasValue) data["players"]![1]!["nameObjectId"] = secondName.Value;
        foreach (var player in data["players"]!.AsArray())
        {
            player!["dyingScript"] = dying;
            player["friendDeathScript"] = friend;
        }
        var content = ModernBattleContent.Parse(data.ToJsonString());
        Assert.Equal(new[] { 4, 1 }, content.Players.Select(x => x.RoleId));
        Assert.Equal(new[] { 1, 4 }, content.InitialRoles.Keys.OrderBy(x => x));
        Assert.Equal(4, content.InitialRoles[4].RoleId);
        Assert.Equal(1, content.InitialRoles[1].RoleId);
        Assert.Equal(new[] { 1, 4 }, content.GrowthByRole.Keys.OrderBy(x => x));
        Assert.Equal(firstName, content.Players[0].NameObjectId);
        Assert.Equal(secondName, content.Players[1].NameObjectId);
        Assert.True(content.InitialRoles[4].NameWord == (firstName ?? 0)
            && content.InitialRoles[1].NameWord == (secondName ?? 0),
            "Modern JSON must bind declared nameObjectId to the corresponding initial role NameWord.");
        Assert.Equal(firstName ?? 0, content.InitialRoles[4].NameWord);
        Assert.Equal(secondName ?? 0, content.InitialRoles[1].NameWord);
        Assert.Equal(dying, content.Players[0].DyingScript);
        Assert.Equal(friend, content.Players[0].FriendDeathScript);
        Assert.Equal(dying, content.Players[1].DyingScript);
        Assert.Equal(friend, content.Players[1].FriendDeathScript);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("\"0\"")]
    [InlineData("1.5")]
    [InlineData("1.0")]
    [InlineData("-1")]
    [InlineData("65536")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void JSON_name_object_rejects_non_WORD(string token)
    {
        var data = Data();
        data["players"]![0]!["nameObjectId"] = 0;
        string property = "\"nameObjectId\":" + token;
        string json = data.ToJsonString().Replace("\"nameObjectId\":0", property, StringComparison.Ordinal);
        Assert.Contains(property, json, StringComparison.Ordinal);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(json));
        Assert.Contains("battle-data.json.$.players[0].nameObjectId", error.Message);
        Assert.Contains("expected integer in 0..65535", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void JSON_name_object_requires_complete_mapping(int mappedIndex)
    {
        var data = PartyData();
        data["players"]![mappedIndex]!["nameObjectId"] = 37;
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        Assert.Contains("nameObjectId", error.Message);
        Assert.Contains("declared together", error.Message);
    }

    [Theory]
    [InlineData("dyingScript", false)]
    [InlineData("dyingScript", true)]
    [InlineData("friendDeathScript", false)]
    [InlineData("friendDeathScript", true)]
    public void JSON_same_name_rejects_conflicting_seeds(string slot, bool reverse)
    {
        var data = PartyData();
        foreach (var player in data["players"]!.AsArray())
        {
            player!["nameObjectId"] = 37;
            player["dyingScript"] = 0;
            player["friendDeathScript"] = 0;
        }
        data["players"]![1]![slot] = 1;
        if (reverse)
        {
            var first = data["players"]![0]!.DeepClone();
            var second = data["players"]![1]!.DeepClone();
            data["players"] = new JsonArray(second, first);
        }
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        Assert.Contains("players[1]." + slot, error.Message);
        Assert.Contains("same nameObjectId", error.Message);
    }

    [Fact]
    public void JSON_duplicate_name_object_key_is_rejected()
    {
        var data = Data();
        data["players"]![0]!["nameObjectId"] = 0;
        string property = "\"nameObjectId\":0";
        string duplicate = property + "," + property;
        string json = data.ToJsonString().Replace(property, duplicate, StringComparison.Ordinal);
        Assert.Contains(duplicate, json, StringComparison.Ordinal);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(json));
        Assert.Contains("duplicate JSON key 'nameObjectId'", error.Message);
    }

    [Fact]
    public void JSON_name_object_key_is_case_sensitive()
    {
        var data = Data();
        data["players"]![0]!["nameObjectId"] = 0;
        string json = data.ToJsonString().Replace("\"nameObjectId\":0", "\"NameObjectId\":0", StringComparison.Ordinal);
        Assert.Contains("\"NameObjectId\":0", json, StringComparison.Ordinal);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(json));
        Assert.Contains("unknown field 'NameObjectId'", error.Message);
    }

    private static TriggerBattleContent NamedParty(int? firstName, int? secondName, int dying, int friend)
    {
        var source = ModernBattleContent.Parse(PartyData().ToJsonString());
        var players = source.Players.Select((player, index) => player with
        {
            NameObjectId = index == 0 ? firstName : secondName,
            DyingScript = dying,
            FriendDeathScript = friend
        }).ToArray();
        return new TriggerBattleContent(source.InitialRoles.Values.ToArray(), players, source.GrowthByRole, source.EnemyTeams);
    }

    [Theory]
    [InlineData("magicPower", -1)]
    [InlineData("magicPower", 65536)]
    [InlineData("fleeRate", -1)]
    [InlineData("fleeRate", 65536)]
    public void Typed_player_panels_reject_values_outside_WORD_with_field_location(string field, int value)
    {
        var content = ModernBattleContent.Parse(Data().ToJsonString());
        var player = field == "magicPower" ? content.Player with { MagicPower = value } : content.Player with { FleeRate = value };
        var invalid = new TriggerBattleContent(content.InitialRole, player, content.Growth, content.Teams);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Validate(invalid));
        Assert.Contains("players[0]." + field, error.Message);
        Assert.Contains("expected integer in 0..65535", error.Message);
    }

    [Theory]
    [InlineData(321, 654)]
    [InlineData(0, 65535)]
    [InlineData(65535, 0)]
    [InlineData(0, 0)]
    public void Typed_player_panel_WORDs_validate_and_feed_public_boss_flee(int magicPower, int fleeRate)
    {
        var legacy = ModernBattleContent.Parse(Data().ToJsonString());
        Assert.Equal(0, legacy.Player.MagicPower);
        Assert.Equal(0, legacy.Player.FleeRate);
        var content = new TriggerBattleContent(legacy.InitialRole, legacy.Player with { MagicPower = magicPower, FleeRate = fleeRate },
            legacy.Growth, legacy.Teams);
        ModernBattleContent.Validate(content);
        Assert.Equal(magicPower, content.Player.MagicPower);
        Assert.Equal(fleeRate, content.Player.FleeRate);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(content, random);
        script.Start("shared", "npc", 28);
        var request = Assert.IsType<TriggerBattleRequest>(script.PendingBattle);
        Assert.True(request.Setup.Configuration.IsBoss);
        Assert.Equal(0x12345678u, random.CurrentState);
        var battle = request.Session;
        battle.SelectFlee(0);
        Assert.True(battle.Advance());
        var attempt = Assert.IsType<ClassicBattleFleeAttempt>(battle.Current.LastFleeAttempt);
        Assert.Equal((1, 0, 1, fleeRate, 24, false),
            (attempt.Round, attempt.PartyIndex, attempt.RoleId, attempt.FleeRate, attempt.EnemyFleeDefense, attempt.Escaped));
        Assert.InRange(attempt.Draw, 0, 24);
        Assert.Equal(2, battle.Current.Players[0].Counts.Flee);
        Assert.Null(battle.Result);
        Assert.Same(request, script.PendingBattle);
        Assert.False(script.AcknowledgeBattle(request.Id, null));
        Assert.Equal(0x12345678u, random.CurrentState);
    }

    [Theory]
    [InlineData(321, 654)]
    [InlineData(0, 65535)]
    [InlineData(65535, 0)]
    [InlineData(0, 0)]
    public void Typed_player_panel_WORDs_preserve_the_exact_boss_flee_rule(int magicPower, int fleeRate)
    {
        // Companion to the formal entry above: preserve its original draw0 oracle without
        // introducing a fake-random mode into BattleSession.
        var legacy = ModernBattleContent.Parse(Data().ToJsonString());
        var content = new TriggerBattleContent(legacy.InitialRole,
            legacy.Player with { MagicPower = magicPower, FleeRate = fleeRate }, legacy.Growth, legacy.Teams);
        ModernBattleContent.Validate(content);
        var (_, battle) = Rule(content, new BattleRandom());
        battle.SelectFlee(0);
        Assert.True(battle.ResolveNextAction());
        // fight.c: enemy dex0 + (level0+6)*4; draw0 cannot escape a boss even at WORD max.
        Assert.Equal(new ClassicBattleFleeAttempt(1, 0, 1, fleeRate, 24, 0, false), battle.Current.Combat.LastFleeAttempt);
        Assert.Null(battle.Completion);
    }

    [Fact]
    public void Two_roles_and_duplicate_enemy_slots_enter_the_same_owned_lifecycle()
    {
        var data = PartyData();
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(ModernBattleContent.Parse(data.ToJsonString()), random);
        script.Start("shared", "npc", 28);
        Assert.Equal(0x12345678u, random.CurrentState); // The formal entry keeps its shared entropy owner untouched.
        Assert.Equal(new[] { 4, 1 }, script.PendingBattle!.Session.Current.Players.Select(x => x.RoleId));
        Assert.Equal(new[] { 7, 7 }, script.PendingBattle.Session.Current.Enemies.Select(x => x.Id));
    }

    [Fact]
    public void Three_roles_enter_the_same_owned_lifecycle_and_four_roles_are_rejected()
    {
        var data = PartyData();
        foreach (string key in new[] { "roles", "players", "growth" })
        {
            var third = data[key]![1]!.DeepClone();
            third["roleId"] = 0;
            data[key]!.AsArray().Add(third);
        }
        var content = ModernBattleContent.Parse(data.ToJsonString());
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(content, random);
        script.Start("shared", "npc", 28);
        Assert.Equal(0x12345678u, random.CurrentState); // The formal entry keeps its shared entropy owner untouched.
        Assert.Equal(new[] { 4, 1, 0 }, script.PendingBattle!.Session.Current.Players.Select(x => x.RoleId));
        Assert.Equal(new[] { 7, 7 }, script.PendingBattle.Session.Current.Enemies.Select(x => x.Id));
        foreach (string key in new[] { "roles", "players", "growth" })
        {
            var fourth = data[key]![2]!.DeepClone();
            fourth["roleId"] = 3;
            data[key]!.AsArray().Add(fourth);
        }
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        Assert.Contains("unique matching RoleId keys", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Party_real_terminal_settlement_receipt_and_next_battle_keep_role_identity(bool lost)
    {
        var data = PartyData();
        if (lost)
        {
            foreach (var role in data["roles"]!.AsArray()) role!["hp"] = 1;
            foreach (var player in data["players"]!.AsArray()) { player!["hp"] = 1; player["dexterity"] = 0; }
            foreach (var enemy in data["teams"]![0]!["enemies"]!.AsArray()) { enemy!["hp"] = 1000; enemy["dexterity"] = 200; }
        }
        var content = ModernBattleContent.Parse(data.ToJsonString());
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(content, random);
        script.Start("shared", "npc", 28);
        var request = script.PendingBattle!;
        var old = request.Session.State;
        string sharedBefore = System.Text.Json.JsonSerializer.Serialize(script.BattleRoles);
        Assert.Equal(0x12345678u, random.CurrentState);
        Assert.Throws<InvalidOperationException>(() => _ = content.Player);
        Assert.Throws<InvalidOperationException>(() => _ = content.InitialRole);
        Assert.Throws<InvalidOperationException>(() => _ = content.Growth);
        Assert.Throws<InvalidOperationException>(() => _ = content.Teams);
        Assert.Throws<InvalidOperationException>(() => _ = script.BattleRole);
        Assert.False(script.AcknowledgeBattle(Guid.NewGuid(), null));
        Assert.False(script.AcknowledgeBattle(request.Id, null));
        var battle = request.Session;
        for (int guard = 0; guard < 100 && battle.Result is null; guard++)
        {
            if (battle.Current.SelectingPlayerIndex is int party) battle.SelectAttack(party, battle.Current.Enemies.First(x => x.Hp > 0).Slot);
            else
            {
                Assert.True(battle.Advance());
                battle.AcknowledgeRoundBoundary();
            }
        }
        Assert.NotNull(battle.Result);
        Assert.Equal(lost ? ClassicBattlePhase.Lost : ClassicBattlePhase.Won, battle.Result.Outcome);
        Assert.False(battle.Result is null);
        Assert.True(battle.OwnsResult(battle.Result));
        Assert.Equal(sharedBefore, System.Text.Json.JsonSerializer.Serialize(script.BattleRoles));
        Assert.Equal(0x12345678u, random.CurrentState);
        foreach (var role in battle.Roles().Values)
        {
            int hp = battle.Current.Players.Single(x => x.RoleId == role.RoleId).Hp;
            Assert.Equal(lost ? hp : hp + (150 - hp) / 2, role.Hp);
            Assert.Equal(lost ? 20 : 35, role.Mp);
            Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), role.PrimaryExperience);
            Assert.All(role.Statuses, x => Assert.Equal(0, x));
        }
        Assert.False(script.AcknowledgeBattle(Guid.NewGuid(), battle.Result));
        Assert.True(script.AcknowledgeBattle(request.Id, battle.Result));
        Assert.False(script.AcknowledgeBattle(request.Id, battle.Result));
        Assert.Equal(battle.Result.RandomState, random.CurrentState);
        Assert.False(battle.Advance());
        if (!lost) FinishDisplays(script);
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal(1, script.ReturnEntry);
        Assert.Equal(28, script.Caller);
        script.Start("shared", "npc", 28);
        var next = Assert.IsType<TriggerBattleRequest>(script.PendingBattle);
        Assert.NotEqual(request.Id, next.Id);
        Assert.NotSame(battle, next.Session);
        Assert.False(script.AcknowledgeBattle(request.Id, battle.Result));
        Assert.False(script.AcknowledgeBattle(next.Id, battle.Result));
        Assert.Same(next, script.PendingBattle);
        Assert.Equal(battle.Result.RandomState, random.CurrentState);
        foreach (var role in battle.Roles().Values)
        {
            Assert.Equal(Math.Max(1, role.Hp), script.PendingBattle!.Session.Roles()[role.RoleId].Hp);
            Assert.Equal(0, script.PendingBattle.Session.Roles()[role.RoleId].HiddenExperience["attack"].Count);
        }
        Assert.Throws<NotSupportedException>(() => ((IList<BattleRoleSnapshot>)battle.State.Roles).Clear());
        Assert.Equal(lost ? 1 : 100, old.Roles.Single(role => role.RoleId == 4).Hp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Party_terminal_rules_preserve_the_original_target_draws_and_role_settlement(bool lost)
    {
        // The associated formal test owns entry/result/next-battle identity. This companion
        // retains the original per-target stream and numerical settlement on the same Classic rules.
        var data = PartyData();
        if (lost)
        {
            foreach (var role in data["roles"]!.AsArray()) role!["hp"] = 1;
            foreach (var player in data["players"]!.AsArray()) { player!["hp"] = 1; player["dexterity"] = 0; }
            foreach (var enemy in data["teams"]![0]!["enemies"]!.AsArray()) { enemy!["hp"] = 1000; enemy["dexterity"] = 200; }
        }
        IBattleRandom random = lost ? new PartyLossRandom() : new BattleRandom();
        var (_, battle) = Rule(ModernBattleContent.Parse(data.ToJsonString()), random);
        var old = battle.Current;
        for (int guard = 0; guard < 100 && battle.Completion is null; guard++)
        {
            if (battle.Current.Combat.SelectingPlayerIndex is int party)
                battle.SelectAttack(party, battle.Current.Combat.Enemies.First(x => x.Hp > 0).Slot);
            else Assert.True(battle.ResolveNextAction());
        }
        Assert.NotNull(battle.Completion);
        Assert.Equal(lost ? ClassicBattlePhase.Lost : ClassicBattlePhase.Won, battle.Completion.Outcome);
        Assert.Equal(new[] { 4, 1 }, battle.Current.Combat.Players.Select(player => player.RoleId));
        foreach (var role in battle.Current.Roles.Values)
        {
            int hp = battle.Current.Combat.Players.Single(x => x.RoleId == role.RoleId).Hp;
            Assert.Equal(lost ? hp : hp + (150 - hp) / 2, role.Hp);
            Assert.Equal(lost ? 20 : 35, role.Mp);
            Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), role.PrimaryExperience);
            Assert.All(role.Statuses, x => Assert.Equal(0, x));
        }
        if (random is PartyLossRandom partyLoss) partyLoss.AssertComplete();
        Assert.False(battle.ResolveNextAction());
        Assert.Equal(lost ? 1 : 100, old.Roles[4].Hp);
    }

    [Theory]
    [InlineData("next")]
    [InlineData("loss")]
    [InlineData("flee")]
    [InlineData("growth")]
    public void Party_complete_downstream_closure_rejects_without_session_or_random_effects(string branch)
    {
        var data = PartyData();
        var events = new EventFixture();
        events.Commands[1] = JsonNode.Parse("""
          {"label":"L0001","op":"startBattle","enemyTeamId":18,"lossTarget":null,"isBoss":true,"fleeTarget":null,
           "next":"L0002","source":{"index":1,"opcode":7,"operands":[18,0,0]}}
          """);
        if (branch == "growth") data["growth"]![1]!["levelUpExperience"]![2] = 0;
        else
        {
            // next is always the actual WORD successor; loss/flee alone may branch to L0004.
            int downstream = branch == "next" ? 2 : 4;
            events.Commands[downstream] = JsonNode.Parse($$"""
              {"label":"L{{downstream:X4}}","op":"startBattle","enemyTeamId":19,"lossTarget":null,"isBoss":true,"fleeTarget":null,
               "next":"L{{downstream + 1:X4}}","source":{"index":{{downstream}},"opcode":7,"operands":[19,0,0]}
              }
              """);
            if (downstream == 4)
            {
                events.Commands.Add(JsonNode.Parse("""{"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}"""));
                events.Index["source"]!["instructionCount"] = 6;
                events.Index["source"]!["byteLength"] = 48;
            }
            if (branch == "loss") events.Commands[1]!["lossTarget"] = "L0004";
            if (branch == "flee")
            {
                events.Commands[1]!["fleeTarget"] = "L0004";
                events.Commands[1]!["isBoss"] = false;
            }
        }
        var random = new BattleRandom();
        var script = new TriggerScriptSession(events.Load(), TriggerScriptSessionTests.Language(), ModernBattleContent.Parse(data.ToJsonString()), random);
        Assert.Throws<InvalidDataException>(() => script.Start("shared", "npc", 28));
        Assert.Equal(0, random.Draws);
        Assert.Equal(Guid.Empty, script.CallId);
        Assert.Null(script.PendingBattle);
        Assert.Equal(TriggerScriptPhase.Ready, script.Phase);
    }

    [Theory]
    [InlineData("roles")]
    [InlineData("players")]
    [InlineData("growth")]
    [InlineData("enemies")]
    public void Party_schema_rejects_null_empty_and_over_capacity_arrays(string field)
    {
        foreach (int kind in new[] { 0, 1, 2 })
        {
            var data = PartyData();
            var parent = field == "enemies" ? data["teams"]![0]! : data;
            if (kind == 0) parent[field] = null;
            else if (kind == 1) parent[field]!.AsArray().Clear();
            else
            {
                int limit = field == "enemies" ? 5 : 2;
                while (parent[field]!.AsArray().Count <= limit)
                    parent[field]!.AsArray().Add(parent[field]![0]!.DeepClone());
            }
            Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Party_schema_preserves_one_to_five_complete_enemy_slots_without_merging_duplicate_ids(int count)
    {
        var data = PartyData();
        var enemies = data["teams"]![0]!["enemies"]!.AsArray();
        var enemy = enemies[0]!.DeepClone();
        enemies.Clear();
        for (int slot = 0; slot < count; slot++)
        {
            var row = enemy.DeepClone();
            row["hp"] = 100 + slot;
            enemies.Add(row);
        }

        var content = ModernBattleContent.Parse(data.ToJsonString());
        var team = Assert.Single(content.EnemyTeams).Value;
        Assert.Equal(count, team.Count);
        Assert.Equal(Enumerable.Repeat(7, count), team.Select(e => e.Id));
        Assert.Equal(Enumerable.Range(100, count), team.Select(e => e.Hp));
        enemies[0]!["hp"] = 1;
        Assert.Equal(100, team[0].Hp);
    }

    [Fact]
    public void Sparse_zero_slots_parse_as_canonical_empty_runtime_slots_and_enter_the_trigger_chain()
    {
        var data = Data();
        var loaded = data["teams"]![0]!["enemies"]![0]!.DeepClone();
        var enemies = data["teams"]![0]!["enemies"]!.AsArray();
        enemies.Clear();
        enemies.Add(loaded);
        enemies.Add(EmptyJsonEnemy());
        enemies.Add(loaded.DeepClone());
        enemies.Add(EmptyJsonEnemy());
        var content = ModernBattleContent.Parse(data.ToJsonString());
        ModernBattleContent.Validate(content);
        ModernBattleContent.ValidatePhysicalBattle(content, 18);
        Assert.Equal(new[] { (7, 43, false), (0, 0, true), (7, 43, false), (0, 0, true) },
            content.EnemyTeams[18].Select(e => (e.Id, e.Hp, e.IsEmpty)));
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(content, random);
        script.Start("shared", "npc", 28);
        Assert.Equal(0x12345678u, random.CurrentState); // The formal entry keeps its shared entropy owner untouched.
        var combat = script.PendingBattle!.Session.Current;
        Assert.Equal(new[] { (0, 7, 43, false), (1, 0, 0, true), (2, 7, 43, false), (3, 0, 0, true) },
            combat.Enemies.Select(e => (e.Slot, e.Id, e.Hp, e.IsEmpty)));
        var session = script.PendingBattle.Session;
        string before = System.Text.Json.JsonSerializer.Serialize(new { session.Current, session.State });
        var error = Assert.Throws<InvalidOperationException>(() => session.SelectAttack(0, 1));
        Assert.Equal("This player command is not available at the current selection boundary.", error.Message);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(new { session.Current, session.State }));
        Assert.Equal(0x12345678u, random.CurrentState);
        session.SelectAttack(0, 0);
        Assert.Equal(0, session.Current.Players[0].SelectedEnemySlot);
    }

    [Fact]
    public void Sparse_zero_slots_keep_the_exact_classic_target_rejection()
    {
        // The formal companion above tests its command catalog; the low-level rule still owns
        // the original argument-domain rejection and canonical slot identities.
        var data = Data();
        var loaded = data["teams"]![0]!["enemies"]![0]!.DeepClone();
        var enemies = data["teams"]![0]!["enemies"]!.AsArray();
        enemies.Clear();
        enemies.Add(loaded);
        enemies.Add(EmptyJsonEnemy());
        enemies.Add(loaded.DeepClone());
        enemies.Add(EmptyJsonEnemy());
        var random = new BattleRandom();
        var (_, battle) = Rule(ModernBattleContent.Parse(data.ToJsonString()), random);
        Assert.Equal(new[] { (0, 7, 43, false), (1, 0, 0, true), (2, 7, 43, false), (3, 0, 0, true) },
            battle.Current.Combat.Enemies.Select(e => (e.Slot, e.Id, e.Hp, e.IsEmpty)));
        Assert.Throws<ArgumentOutOfRangeException>(() => battle.SelectAttack(0, 1));
        Assert.Equal(0, random.Draws);
        battle.SelectAttack(0, 0);
        Assert.Equal(0, battle.Current.Combat.Players[0].SelectedEnemySlot);
    }

    [Theory]
    [InlineData("id", 7)]
    [InlineData("hp", 43)]
    [InlineData("attack", 1)]
    [InlineData("experience", 1)]
    [InlineData("cash", 1)]
    [InlineData("battleEndScript", 1)]
    public void JSON_empty_slots_reject_any_nonzero_word(string field, int value)
    {
        var data = Data();
        var empty = (JsonObject)EmptyJsonEnemy();
        empty[field] = value;
        data["teams"]![0]!["enemies"]![0] = empty;
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        Assert.Contains("isEmpty", error.Message);
        Assert.Contains("canonical", error.Message);
    }

    [Fact]
    public void JSON_empty_status_words_follow_the_same_canonical_rule()
    {
        var data = Data();
        var empty = (JsonObject)EmptyJsonEnemy();
        empty["statuses"] = new JsonArray(1, 0, 0, 0, 0, 0, 0, 0, 0);
        data["teams"]![0]!["enemies"]![0] = empty;
        Assert.Contains("isEmpty", Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString())).Message);
    }

    [Fact]
    public void JSON_isEmpty_accepts_only_booleans()
    {
        var data = Data();
        data["teams"]![0]!["enemies"]![0]!["isEmpty"] = 1;
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        Assert.Contains("isEmpty", error.Message);
        Assert.Contains("expected boolean", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JSON_non_empty_id_zero_keeps_the_legacy_rejection(bool declared)
    {
        var data = Data();
        if (declared) data["teams"]![0]!["enemies"]![0]!["isEmpty"] = false;
        data["teams"]![0]!["enemies"]![0]!["id"] = 0;
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        Assert.Contains("enemies[0].id", error.Message);
        Assert.Contains("expected integer in 1..65535", error.Message);
    }

    [Fact]
    public void Typed_empty_slots_require_canonical_zeros_and_all_empty_teams_reject_before_side_effects()
    {
        var content = ModernBattleContent.Parse(Data().ToJsonString());
        var loaded = content.Teams[18];
        var empty = loaded with { Id = 0, ObjectId = 0, Hp = 0, MaxHealth = 0, PhysicalResistance = 0, IsEmpty = true };
        var growth = new Dictionary<int, ClassicBattleGrowthData> { [1] = content.Growth };
        var sparse = new TriggerBattleContent([content.InitialRole], [content.Player], growth,
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [loaded, empty, loaded] });
        string before = System.Text.Json.JsonSerializer.Serialize(sparse);
        ModernBattleContent.Validate(sparse);
        ModernBattleContent.ValidatePhysicalBattle(sparse, 18);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(sparse));
        var allEmpty = new TriggerBattleContent([content.InitialRole], [content.Player], growth,
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [empty, empty] });
        ModernBattleContent.Validate(allEmpty);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.ValidatePhysicalBattle(allEmpty, 18));
        Assert.Contains("teams[18]", error.Message);
        Assert.Contains("non-empty enemy", error.Message);
        var illegal = new TriggerBattleContent([content.InitialRole], [content.Player], growth,
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [loaded, empty with { Attack = 1 }] });
        Assert.Contains("isEmpty", Assert.Throws<InvalidDataException>(() => ModernBattleContent.Validate(illegal)).Message);
    }

    private static JsonObject PartyData()
    {
        var data = Data();
        foreach (string key in new[] { "roles", "players", "growth" })
        {
            var second = data[key]![0]!.DeepClone();
            data[key]![0]!["roleId"] = 4;
            data[key]!.AsArray().Add(second);
        }
        // Role and growth order deliberately differ from party order.
        foreach (string key in new[] { "roles", "growth" })
        {
            var first = data[key]![0]!.DeepClone();
            data[key]!.AsArray().RemoveAt(0);
            data[key]!.AsArray().Add(first);
        }
        data["teams"]![0]!["enemies"]!.AsArray().Add(data["teams"]![0]!["enemies"]![0]!.DeepClone());
        return data;
    }

    [Theory]
    [InlineData("role-level")]
    [InlineData("role-mp")]
    [InlineData("role-cover")]
    [InlineData("role-equipment")]
    [InlineData("role-magics")]
    [InlineData("role-statuses")]
    [InlineData("role-xp")]
    [InlineData("hidden-name")]
    [InlineData("hidden-null")]
    [InlineData("player-attack")]
    [InlineData("player-defense")]
    [InlineData("player-dexterity")]
    [InlineData("player-equipment")]
    [InlineData("player-statuses")]
    [InlineData("player-poisons")]
    [InlineData("player-dying")]
    [InlineData("player-friend")]
    [InlineData("player-cover")]
    [InlineData("threshold-shape")]
    [InlineData("threshold-word")]
    [InlineData("magic-level")]
    [InlineData("magic-id")]
    [InlineData("magic-null")]
    [InlineData("empty-teams")]
    [InlineData("team-id")]
    [InlineData("enemy-id")]
    [InlineData("enemy-level")]
    [InlineData("enemy-hp")]
    [InlineData("enemy-attack")]
    [InlineData("enemy-defense")]
    [InlineData("enemy-dexterity")]
    [InlineData("enemy-resistance")]
    [InlineData("enemy-statuses")]
    [InlineData("enemy-poisons")]
    [InlineData("enemy-start")]
    [InlineData("enemy-ready")]
    [InlineData("enemy-end")]
    [InlineData("enemy-magic")]
    [InlineData("enemy-dual")]
    [InlineData("enemy-item")]
    [InlineData("enemy-rate")]
    [InlineData("enemy-xp")]
    [InlineData("enemy-cash")]
    public void Typed_format_rejects_invalid_shapes_ranges_and_Ordinal_experience(string defect)
    {
        var data = ModernBattleContent.Parse(Data().ToJsonString());
        var role = data.InitialRole;
        var player = data.Player;
        var growth = data.Growth;
        var enemy = data.Teams[18];
        var hidden = role.HiddenExperience.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        switch (defect)
        {
            case "role-level": role = role with { Level = 65536 }; break;
            case "role-mp": role = role with { Mp = 51 }; break;
            case "role-cover": role = role with { CoveredByRoleId = 6 }; break;
            case "role-equipment": role = role with { Equipment = new int[5] }; break;
            case "role-magics": role = role with { Magics = new int[33] }; break;
            case "role-statuses": role = role with { Statuses = [-1,0,0,0,0,0,0,0,0] }; break;
            case "role-xp": role = role with { PrimaryExperience = new(0, 65536, 0) }; break;
            case "hidden-name": hidden["magicpower"] = hidden["magicPower"]; hidden.Remove("magicPower"); role = role with { HiddenExperience = hidden }; break;
            case "hidden-null": hidden["flee"] = null!; role = role with { HiddenExperience = hidden }; break;
            case "player-attack": player = player with { Attack = -1 }; break;
            case "player-defense": player = player with { Defense = 65536 }; break;
            case "player-dexterity": player = player with { Dexterity = -1 }; break;
            case "player-equipment": player = player with { Equipment = [] }; break;
            case "player-statuses": player = player with { Statuses = new int[10] }; break;
            case "player-poisons": player = player with { Poisons = [65536] }; break;
            case "player-dying": player = player with { DyingScript = -1 }; break;
            case "player-friend": player = player with { FriendDeathScript = 65536 }; break;
            case "player-cover": player = player with { CoveredByRoleId = -1 }; break;
            case "threshold-shape": growth = growth with { LevelUpExperience = new int[99] }; break;
            case "threshold-word": growth = growth with { LevelUpExperience = Enumerable.Repeat(-1, 100).ToArray() }; break;
            case "magic-level": growth = growth with { LevelUpMagics = [new(-1, 0)] }; break;
            case "magic-id": growth = growth with { LevelUpMagics = [new(0, 65536)] }; break;
            case "magic-null": growth = growth with { LevelUpMagics = [null!] }; break;
            case "enemy-id": enemy = enemy with { Id = 0 }; break;
            case "enemy-level": enemy = enemy with { Level = 65536 }; break;
            case "enemy-hp": enemy = enemy with { Hp = 0 }; break;
            case "enemy-attack": enemy = enemy with { Attack = -32769 }; break;
            case "enemy-defense": enemy = enemy with { Defense = 32768 }; break;
            case "enemy-dexterity": enemy = enemy with { Dexterity = -32769 }; break;
            case "enemy-resistance": enemy = enemy with { PhysicalResistance = -1 }; break;
            case "enemy-statuses": enemy = enemy with { Statuses = new int[8] }; break;
            case "enemy-poisons": enemy = enemy with { Poisons = [-1] }; break;
            case "enemy-start": enemy = enemy with { TurnStartScript = 65536 }; break;
            case "enemy-ready": enemy = enemy with { ReadyScript = -1 }; break;
            case "enemy-end": enemy = enemy with { BattleEndScript = 65536 }; break;
            case "enemy-magic": enemy = enemy with { MagicId = -1 }; break;
            case "enemy-dual": enemy = enemy with { DualMove = 65536 }; break;
            case "enemy-item": enemy = enemy with { AttackEquivItem = -1 }; break;
            case "enemy-rate": enemy = enemy with { AttackEquivItemRate = 65536 }; break;
            case "enemy-xp": enemy = enemy with { Experience = -1 }; break;
            case "enemy-cash": enemy = enemy with { Cash = 65536 }; break;
        }
        var teams = new Dictionary<int, ClassicBattleEnemy> { [defect == "team-id" ? 65536 : 18] = enemy };
        if (defect == "empty-teams") teams.Clear();
        var invalid = new TriggerBattleContent(role, player, growth, teams);
        Assert.Contains("battle-data.json.$", Assert.Throws<InvalidDataException>(() => ModernBattleContent.Validate(invalid)).Message);
    }

    [Fact]
    public void Typed_format_validation_accepts_parsed_data_and_rejects_invalid_WORD_without_capability_gate()
    {
        var content = ModernBattleContent.Parse(Data().ToJsonString());
        ModernBattleContent.Validate(content);
        var legal = new TriggerBattleContent(content.InitialRole, content.Player with { Attack = 65535, AttackAll = true },
            new(new int[100], [new(0, 0), new(0, 0)]), content.Teams);
        ModernBattleContent.Validate(legal);
        var invalid = new TriggerBattleContent(content.InitialRole, content.Player with { Attack = 65536 }, content.Growth, content.Teams);
        Assert.Contains("attack", Assert.Throws<InvalidDataException>(() => ModernBattleContent.Validate(invalid)).Message);
    }

    [Fact]
    public void Parsed_content_runs_real_Won_settlement_and_event_dialogue_to_end()
    {
        var content = ModernBattleContent.Parse(Data().ToJsonString());
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(content, random);
        script.Start("shared", "npc", 28);
        Assert.Equal(0x12345678u, random.CurrentState);
        var request = script.PendingBattle!;
        Assert.False(script.AcknowledgeBattle(request.Id, null));
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Equal(ClassicBattlePhase.Won, request.Session.Result!.Outcome);
        Assert.True(request.Session.OwnsResult(request.Session.Result));
        Assert.Equal(0, request.Session.Current.Enemies[0].Hp);
        Assert.Equal(125, request.Session.Role().Hp);
        Assert.Equal(35, request.Session.Role().Mp);
        Assert.Equal(100, script.BattleRole!.Hp);
        Assert.Equal(20, script.BattleRole.Mp);
        Assert.Equal(0x12345678u, random.CurrentState);
        Assert.False(script.AcknowledgeBattle(Guid.NewGuid(), request.Session.Result));
        Assert.True(script.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Equal(125, script.BattleRole.Hp);
        Assert.Equal(35, script.BattleRole.Mp);
        Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), script.BattleRole.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), script.BattleRole.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, request.Session.Current.Counts.Health), script.BattleRole.HiddenExperience["health"]);
        Assert.InRange(script.BattleRole.HiddenExperience["health"].Count, 2, 3);
        Assert.Equal(request.Session.Result.RandomState, random.CurrentState);
        FinishDisplays(script);
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal(1, script.ReturnEntry);
        Assert.Equal(28, script.Caller);
        Assert.False(script.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Equal(request.Session.Result.RandomState, random.CurrentState);
    }

    [Fact]
    public void Parsed_content_Won_rules_preserve_damage_counts_recovery_and_six_draws()
    {
        // Companion to the real owned entry above. These are its unchanged original numerical inputs.
        var content = ModernBattleContent.Parse(Data().ToJsonString());
        var random = new BattleRandom();
        var (_, battle) = Rule(content, random);
        Assert.Equal(0, random.Draws);
        battle.SelectAttack(0, 0);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Won, battle.Completion!.Outcome);
        Assert.Equal(43, battle.Current.Combat.LastAction!.Damage);
        Assert.False(battle.Current.Combat.LastAction.Critical);
        Assert.Equal(125, battle.Current.Role.Hp);
        Assert.Equal(35, battle.Current.Role.Mp);
        Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), battle.Current.Role.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), battle.Current.Role.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), battle.Current.Role.HiddenExperience["health"]);
        Assert.Equal(6, random.Draws);
    }

    [Theory]
    [InlineData("$")]
    [InlineData("roles.0")]
    [InlineData("roles.0.primaryExperience")]
    [InlineData("roles.0.hiddenExperience")]
    [InlineData("roles.0.hiddenExperience.attack")]
    [InlineData("players.0")]
    [InlineData("growth.0")]
    [InlineData("growth.0.levelUpMagics.0")]
    [InlineData("teams.0")]
    [InlineData("teams.0.enemies.0")]
    public void Unknown_fields_are_rejected_at_every_object_boundary(string path)
    {
        var data = Data();
        At(data, path).AsObject()["typo"] = JsonNode.Parse("""{"value":0,"level":0,"count":0}""");
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        Assert.Contains("unknown field 'typo'", error.Message);
        Assert.Contains("battle-data.json.$", error.Message);
    }

    [Fact]
    public void Parsed_data_exposes_immutable_typed_inputs_for_native_preparation()
    {
        var content = ModernBattleContent.Parse(Data().ToJsonString());
        Assert.Equal(100, content.InitialRole.Hp);
        Assert.Equal(40, content.Player.Attack);
        Assert.Equal(100, content.Growth.LevelUpExperience[99]);
        Assert.Equal(7, content.Teams[18].Id);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)content.InitialRole.Equipment)[0] = 3);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)content.InitialRole.Magics)[0] = 3);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)content.InitialRole.Statuses)[0] = 3);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, BattleExperienceSnapshot>)content.InitialRole.HiddenExperience)["attack"] = new(0, 0, 0));
        Assert.Throws<NotSupportedException>(() => ((IList<int>)content.Player.Equipment)[0] = 3);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)content.Player.Statuses)[0] = 3);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)content.Player.Poisons)[0] = 3);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)content.Growth.LevelUpExperience)[0] = 3);
        Assert.Throws<NotSupportedException>(() => ((IList<BattleLevelUpMagic>)content.Growth.LevelUpMagics)[0] = new(0, 0));
        Assert.Throws<NotSupportedException>(() => ((IDictionary<int, ClassicBattleEnemy>)content.Teams).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<int>)content.Teams[18].Statuses)[0] = 3);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)content.Teams[18].Poisons)[0] = 3);
        var changedCopy = content.Player with { Attack = 999 };
        Assert.Equal(999, changedCopy.Attack);
        Assert.Equal(40, content.Player.Attack);
    }

    [Fact]
    public void Parsed_content_runs_real_Lost_without_recovery_and_uses_loss_end()
    {
        var data = Data();
        data["roles"]![0]!["hp"] = 20;
        data["players"]![0]!["hp"] = 20;
        data["teams"]![0]!["enemies"]![0]!["hp"] = 100;
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(ModernBattleContent.Parse(data.ToJsonString()), random);
        script.Start("shared", "npc", 28);
        var request = script.PendingBattle!;
        Assert.Equal(0x12345678u, random.CurrentState);
        Assert.False(script.AcknowledgeBattle(request.Id, null));
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Null(request.Session.Result);
        Assert.True(request.Session.Advance());
        Assert.Equal(ClassicBattlePhase.Lost, request.Session.Result!.Outcome);
        Assert.Equal(20, request.Session.Current.LastAction!.Damage);
        Assert.Equal(0, request.Session.Role().Hp);
        Assert.Equal(20, request.Session.Role().Mp);
        Assert.Equal(20, script.BattleRole!.Hp);
        Assert.Equal(0x12345678u, random.CurrentState);
        Assert.False(script.AcknowledgeBattle(Guid.NewGuid(), request.Session.Result));
        Assert.True(script.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Equal(0, script.BattleRole!.Hp);
        Assert.Equal(20, script.BattleRole.Mp);
        Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), script.BattleRole.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), script.BattleRole.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, request.Session.Current.Counts.Health), script.BattleRole.HiddenExperience["health"]);
        Assert.InRange(script.BattleRole.HiddenExperience["health"].Count, 2, 3);
        Assert.Null(script.PendingDisplay);
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal(new TriggerPosition("shared", "L0004", 4), script.CurrentPosition);
        Assert.Equal(1, script.ReturnEntry);
        Assert.Equal(28, script.Caller);
        Assert.Equal(request.Session.Result.RandomState, random.CurrentState);
        Assert.False(script.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Equal(request.Session.Result.RandomState, random.CurrentState);
    }

    [Fact]
    public void Parsed_content_Lost_rules_preserve_damage_counts_no_recovery_and_eleven_draws()
    {
        var data = Data();
        data["roles"]![0]!["hp"] = 20;
        data["players"]![0]!["hp"] = 20;
        data["teams"]![0]!["enemies"]![0]!["hp"] = 100;
        var random = new BattleRandom();
        var (_, battle) = Rule(ModernBattleContent.Parse(data.ToJsonString()), random);
        battle.SelectAttack(0, 0);
        Assert.True(battle.ResolveNextAction());
        Assert.Null(battle.Completion);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Lost, battle.Completion!.Outcome);
        Assert.Equal(20, battle.Current.Combat.LastAction!.Damage);
        Assert.Equal(0, battle.Current.Role.Hp);
        Assert.Equal(20, battle.Current.Role.Mp);
        Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), battle.Current.Role.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), battle.Current.Role.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), battle.Current.Role.HiddenExperience["health"]);
        Assert.Equal(11, random.Draws);
    }

    [Theory]
    [InlineData("roles.0.equipment.0")]
    [InlineData("roles.0.statuses.0")]
    [InlineData("players.0.equipment.0")]
    [InlineData("players.0.statuses.0")]
    [InlineData("players.0.poisons.0")]
    [InlineData("players.0.dyingScript")]
    [InlineData("players.0.friendDeathScript")]
    [InlineData("teams.0.enemies.0.statuses.0")]
    [InlineData("teams.0.enemies.0.poisons.0")]
    [InlineData("teams.0.enemies.0.turnStartScript")]
    [InlineData("teams.0.enemies.0.readyScript")]
    [InlineData("teams.0.enemies.0.battleEndScript")]
    [InlineData("teams.0.enemies.0.dualMove")]
    [InlineData("teams.0.enemies.0.attackEquivItem")]
    [InlineData("teams.0.enemies.0.attackEquivItemRate")]
    public void Legal_nonzero_effects_are_preserved_and_selected_entry_rejects_before_RNG(string path)
    {
        var data = Data();
        Set(data, path, JsonValue.Create(1));
        var content = ModernBattleContent.Parse(data.ToJsonString());
        var enemy = content.Teams[18];
        int preserved = path switch
        {
            "roles.0.equipment.0" => content.InitialRole.Equipment[0],
            "roles.0.statuses.0" => content.InitialRole.Statuses[0],
            "roles.0.coveredByRoleId" => content.InitialRole.CoveredByRoleId,
            "players.0.equipment.0" => content.Player.Equipment[0],
            "players.0.statuses.0" => content.Player.Statuses[0],
            "players.0.poisons.0" => content.Player.Poisons[0],
            "players.0.dyingScript" => content.Player.DyingScript,
            "players.0.friendDeathScript" => content.Player.FriendDeathScript,
            "players.0.coveredByRoleId" => content.Player.CoveredByRoleId!.Value,
            "teams.0.enemies.0.statuses.0" => enemy.Statuses[0],
            "teams.0.enemies.0.poisons.0" => enemy.Poisons[0],
            "teams.0.enemies.0.turnStartScript" => enemy.TurnStartScript,
            "teams.0.enemies.0.readyScript" => enemy.ReadyScript,
            "teams.0.enemies.0.battleEndScript" => enemy.BattleEndScript,
            "teams.0.enemies.0.magicId" => enemy.MagicId,
            "teams.0.enemies.0.dualMove" => enemy.DualMove,
            "teams.0.enemies.0.attackEquivItem" => enemy.AttackEquivItem,
            "teams.0.enemies.0.attackEquivItemRate" => enemy.AttackEquivItemRate,
            _ => throw new ArgumentOutOfRangeException(nameof(path))
        };
        Assert.Equal(1, preserved);
        AssertUnsupported(content);
    }

    [Fact]
    public void Legal_cover_relationship_is_preserved_and_the_selected_entry_executes_it()
    {
        // #48 opens the rgwCoveredBy relationship for combat: an in-range role number no longer hits
        // the old prebattle rejection, whether or not that role fights beside the covered player.
        var data = Data();
        data["roles"]![0]!["coveredByRoleId"] = 1;
        data["players"]![0]!["coveredByRoleId"] = 1;
        var content = ModernBattleContent.Parse(data.ToJsonString());
        Assert.Equal(1, content.InitialRole.CoveredByRoleId);
        Assert.Equal(1, content.Player.CoveredByRoleId);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(content, random);
        script.Start("shared", "npc", 28);
        Assert.NotNull(script.PendingBattle);
    }

    [Fact]
    public void True_attack_all_is_preserved_and_consumed_by_the_session_selection()
    {
        var data = Data();
        data["players"]![0]!["attackAll"] = true;
        var content = ModernBattleContent.Parse(data.ToJsonString());
        Assert.True(content.Player.AttackAll);
        var session = new ClassicBattleSession(new([content.Player], content.EnemyTeams[18]), new BattleRandom());
        Assert.True(session.Current.Players[0].CanAttackAll);
        session.SelectAttackAll(0);
        Assert.Equal(ClassicBattlePhase.Resolving, session.Current.Phase);
        Assert.True(session.Current.Players[0].SelectedAttackAll);
    }

    [Theory]
    [InlineData("growth.0.levelUpExperience.2", 0)]
    [InlineData("roles.0.level", 100)]
    public void Structurally_illegal_growth_is_rejected_before_rng_or_request_state(string path, int value)
    {
        var data = Data();
        Set(data, path, JsonValue.Create(value));
        var content = ModernBattleContent.Parse(data.ToJsonString());
        if (value == 0) Assert.Equal(0, content.Growth.LevelUpExperience[2]);
        AssertUnsupported(content);
    }

    [Theory]
    [InlineData("teams.0.enemies.0.experience")]
    [InlineData("teams.0.enemies.0.cash")]
    [InlineData("roles.0.primaryExperience.value", 100)]
    [InlineData("roles.0.hiddenExperience.attack.value", 100)]
    [InlineData("growth.0.levelUpMagics.1.level", 2)]
    public void Reward_and_growth_capabilities_start_the_selected_entry_without_rejection(string path, int value = 1)
    {
        var data = Data();
        Set(data, path, JsonValue.Create(value));
        var content = ModernBattleContent.Parse(data.ToJsonString());
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(content, random);
        script.Start("shared", "npc", 28);
        Assert.NotNull(script.PendingBattle);
    }

    [Fact]
    public void Ordered_duplicate_zero_and_known_magic_rows_survive_and_remain_executable()
    {
        var data = Data();
        data["growth"]![0]!["levelUpMagics"] = JsonNode.Parse("""
            [{"level":2,"magicId":9},{"level":2,"magicId":0},{"level":2,"magicId":9},{"level":2,"magicId":0},{"level":3,"magicId":10}]
            """);
        var content = ModernBattleContent.Parse(data.ToJsonString());
        Assert.Equal(new BattleLevelUpMagic[] { new(2, 9), new(2, 0), new(2, 9), new(2, 0), new(3, 10) }, content.Growth.LevelUpMagics);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(content, random);
        script.Start("shared", "npc", 28);
        Assert.NotNull(script.PendingBattle);
    }

    [Fact]
    public void Signed_offsets_WORD_edges_and_distinct_team_identity_are_preserved()
    {
        var data = Data();
        var enemy = data["teams"]![0]!["enemies"]![0]!;
        enemy["attack"] = -32768;
        enemy["defense"] = 32767;
        enemy["dexterity"] = -123;
        enemy["physicalResistance"] = 65535;
        enemy["level"] = 65535;
        var secondTeam = data["teams"]![0]!.DeepClone();
        secondTeam["teamId"] = 65535;
        secondTeam["enemies"]![0]!["id"] = 65535;
        data["teams"]!.AsArray().Add(secondTeam);
        var content = ModernBattleContent.Parse(data.ToJsonString());
        Assert.Equal(2, content.Teams.Count);
        Assert.Equal(7, content.Teams[18].Id);
        Assert.Equal(65535, content.Teams[65535].Id);
        Assert.Equal(-32768, content.Teams[18].Attack);
        Assert.Equal(32767, content.Teams[18].Defense);
        Assert.Equal(-123, content.Teams[18].Dexterity);
        Assert.Equal(65535, content.Teams[18].PhysicalResistance);
        Assert.Equal(65535, content.Teams[18].Level);
        Assert.Equal(1, content.Player.RoleId);
        Assert.Equal(100, content.Player.Hp);
        Assert.Equal(150, content.Player.MaxHp);
        Assert.Equal(40, content.Player.Attack);
        Assert.Equal(20, content.Player.Defense);
        Assert.Equal(100, content.Player.Dexterity);
        Assert.Equal(2, content.InitialRole.Level);
        Assert.Equal(50, content.InitialRole.MaxMp);
        Assert.All(content.InitialRole.HiddenExperience.Values, xp => Assert.Equal(new BattleExperienceSnapshot(7, 3, 55), xp));
    }

    [Theory]
    [InlineData("formatVersion", "2")]
    [InlineData("formatVersion", "1.0")]
    [InlineData("roles", "null")]
    [InlineData("roles.0.roleId", "6")]
    [InlineData("roles.0.roleId", "-1")]
    [InlineData("roles.0.level", "65536")]
    [InlineData("roles.0.hp", "151")]
    [InlineData("roles.0.maxHp", "0")]
    [InlineData("roles.0.mp", "51")]
    [InlineData("roles.0.primaryExperience.value", "-1")]
    [InlineData("roles.0.primaryExperience.level", "65536")]
    [InlineData("roles.0.primaryExperience.count", "\"17\"")]
    [InlineData("roles.0.hiddenExperience.attack", "null")]
    [InlineData("roles.0.hiddenExperience.magicPower.value", "1.5")]
    [InlineData("roles.0.magics.0", "65536")]
    [InlineData("roles.0.coveredByRoleId", "null")]
    [InlineData("players.0.roleId", "0")]
    [InlineData("players.0.hp", "99")]
    [InlineData("players.0.maxHp", "151")]
    [InlineData("players.0.attack", "true")]
    [InlineData("players.0.defense", "-1")]
    [InlineData("players.0.dexterity", "65536")]
    [InlineData("players.0.dyingScript", "65536")]
    [InlineData("players.0.coveredByRoleId", "6")]
    [InlineData("players.0.attackAll", "0")]
    [InlineData("players.0.poisons", "{}")]
    [InlineData("growth.0.roleId", "2")]
    [InlineData("growth.0.levelUpExperience.99", "65536")]
    [InlineData("growth.0.levelUpMagics.0.level", "-1")]
    [InlineData("growth.0.levelUpMagics.0.magicId", "null")]
    [InlineData("teams", "[]")]
    [InlineData("teams.0.teamId", "-1")]
    [InlineData("teams.0.enemies.0.id", "0")]
    [InlineData("teams.0.enemies.0.id", "65536")]
    [InlineData("teams.0.enemies.0.level", "-1")]
    [InlineData("teams.0.enemies.0.hp", "0")]
    [InlineData("teams.0.enemies.0.attack", "-32769")]
    [InlineData("teams.0.enemies.0.defense", "32768")]
    [InlineData("teams.0.enemies.0.dexterity", "\"0\"")]
    [InlineData("teams.0.enemies.0.physicalResistance", "-1")]
    [InlineData("teams.0.enemies.0.experience", "65536")]
    public void Invalid_types_ranges_and_relationships_are_rejected_with_field_location(string path, string json)
    {
        var data = Data();
        if (!path.Contains('.')) data[path] = JsonNode.Parse(json);
        else Set(data, path, JsonNode.Parse(json));
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        Assert.Contains("battle-data.json.$", error.Message);
        // Cross-object consistency errors identify all three related inputs rather than guessing which was intended.
        Assert.Contains(path.StartsWith("players.0.") && path is "players.0.hp" or "players.0.roleId" or "players.0.maxHp"
            ? "players[0]" : path == "growth.0.roleId" ? "growth[0]" : path.Split('.').Last(), error.Message);
    }

    [Theory]
    [InlineData("roles.0.equipment")]
    [InlineData("roles.0.magics")]
    [InlineData("roles.0.statuses")]
    [InlineData("players.0.equipment")]
    [InlineData("players.0.statuses")]
    [InlineData("growth.0.levelUpExperience")]
    [InlineData("teams.0.enemies.0.statuses")]
    public void Fixed_width_arrays_reject_both_missing_and_extra_slots(string path)
    {
        foreach (bool extra in new[] { false, true })
        {
            var data = Data();
            var list = At(data, path).AsArray();
            if (extra) list.Add(0); else list.RemoveAt(list.Count - 1);
            var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
            Assert.Contains(path.Split('.').Last(), error.Message);
        }
    }

    [Theory]
    [InlineData("roles")]
    [InlineData("players")]
    [InlineData("growth")]
    public void Actor_binding_rejects_zero_and_duplicate_RoleIds(string path)
    {
        foreach (bool duplicate in new[] { false, true })
        {
            var data = Data();
            var list = At(data, path).AsArray();
            if (duplicate) list.Add(list[0]!.DeepClone()); else list.Clear();
            var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
            Assert.Contains("battle-data.json.$", error.Message);
        }
    }

    [Fact]
    public void Duplicate_team_ID_is_rejected_but_target_ID_can_be_reused_in_another_team()
    {
        var data = Data();
        data["teams"]!.AsArray().Add(data["teams"]![0]!.DeepClone());
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        Assert.Contains("teams[1].teamId: duplicate team ID 18", error.Message);
        data["teams"]![1]!["teamId"] = 19;
        data["teams"]![1]!["enemies"]![0]!["cash"] = 5;
        var content = ModernBattleContent.Parse(data.ToJsonString());
        Assert.Equal(7, content.Teams[19].Id);
        Assert.Equal(5, content.Teams[19].Cash);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(content, random);
        script.Start("shared", "npc", 28);
        Assert.NotNull(script.PendingBattle);
        Assert.Equal(0x12345678u, random.CurrentState); // The formal entry keeps its shared entropy owner untouched.
    }

    [Theory]
    [InlineData("formatVersion"), InlineData("roles"), InlineData("players"), InlineData("growth"), InlineData("teams")]
    [InlineData("roles.0.roleId"), InlineData("roles.0.level")]
    [InlineData("roles.0.hp"), InlineData("roles.0.maxHp"), InlineData("roles.0.mp"), InlineData("roles.0.maxMp")]
    [InlineData("roles.0.primaryExperience"), InlineData("roles.0.hiddenExperience")]
    [InlineData("roles.0.equipment"), InlineData("roles.0.magics"), InlineData("roles.0.statuses"), InlineData("roles.0.coveredByRoleId")]
    [InlineData("roles.0.hiddenExperience.health"), InlineData("roles.0.hiddenExperience.magic")]
    [InlineData("roles.0.hiddenExperience.attack"), InlineData("roles.0.hiddenExperience.magicPower")]
    [InlineData("roles.0.hiddenExperience.defense"), InlineData("roles.0.hiddenExperience.dexterity"), InlineData("roles.0.hiddenExperience.flee")]
    [InlineData("roles.0.primaryExperience.value"), InlineData("roles.0.hiddenExperience.attack.value")]
    [InlineData("roles.0.primaryExperience.level"), InlineData("roles.0.hiddenExperience.attack.level")]
    [InlineData("roles.0.primaryExperience.count"), InlineData("roles.0.hiddenExperience.attack.count")]
    [InlineData("players.0.roleId"), InlineData("players.0.hp"), InlineData("players.0.maxHp")]
    [InlineData("players.0.attack"), InlineData("players.0.defense"), InlineData("players.0.dexterity")]
    [InlineData("players.0.equipment"), InlineData("players.0.statuses"), InlineData("players.0.poisons")]
    [InlineData("players.0.dyingScript"), InlineData("players.0.friendDeathScript")]
    [InlineData("players.0.coveredByRoleId"), InlineData("players.0.attackAll")]
    [InlineData("growth.0.roleId"), InlineData("growth.0.levelUpExperience"), InlineData("growth.0.levelUpMagics")]
    [InlineData("growth.0.levelUpMagics.0.level"), InlineData("growth.0.levelUpMagics.0.magicId")]
    [InlineData("teams.0.teamId"), InlineData("teams.0.enemies")]
    [InlineData("teams.0.enemies.0.id"), InlineData("teams.0.enemies.0.level"), InlineData("teams.0.enemies.0.hp")]
    [InlineData("teams.0.enemies.0.attack"), InlineData("teams.0.enemies.0.defense"), InlineData("teams.0.enemies.0.dexterity")]
    [InlineData("teams.0.enemies.0.physicalResistance"), InlineData("teams.0.enemies.0.statuses"), InlineData("teams.0.enemies.0.poisons")]
    [InlineData("teams.0.enemies.0.turnStartScript"), InlineData("teams.0.enemies.0.readyScript"), InlineData("teams.0.enemies.0.battleEndScript")]
    [InlineData("teams.0.enemies.0.magicId"), InlineData("teams.0.enemies.0.dualMove")]
    [InlineData("teams.0.enemies.0.attackEquivItem"), InlineData("teams.0.enemies.0.attackEquivItemRate")]
    [InlineData("teams.0.enemies.0.experience"), InlineData("teams.0.enemies.0.cash")]
    public void Every_numeric_or_capability_field_is_required_even_when_zero_or_null(string path)
    {
        var data = Data();
        int dot = path.LastIndexOf('.');
        var parent = dot < 0 ? data : At(data, path[..dot]).AsObject();
        parent.Remove(path[(dot + 1)..]);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        Assert.Contains("missing field '" + path[(dot + 1)..] + "'", error.Message);
    }

    [Theory]
    [InlineData("formatVersion", "1")]
    [InlineData("dyingScript", "0")]
    [InlineData("readyScript", "0")]
    [InlineData("value", "7")]
    public void Duplicate_JSON_keys_are_rejected_recursively_including_same_values(string key, string value)
    {
        string json = Data().ToJsonString();
        string property = $"\"{key}\":{value}";
        json = json.Replace(property, property + "," + property, StringComparison.Ordinal);
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(json));
        Assert.Contains("duplicate JSON key '" + key + "'", error.Message);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"formatVersion\":NaN}")]
    [InlineData("{\"formatVersion\":1,}")]
    [InlineData("{/*comment*/\"formatVersion\":1}")]
    public void Invalid_JSON_or_root_kind_is_rejected(string json) =>
        Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(json));

    [Fact]
    public void Underscore_annotations_are_ignored_but_do_not_hide_duplicate_keys_or_case_aliases()
    {
        var data = Data();
        data["_comment"] = "numeric data is not provenance";
        data["roles"]![0]!["hiddenExperience"]!["_note"] = false;
        var content = ModernBattleContent.Parse(data.ToJsonString());
        Assert.Equal(7, content.InitialRole.HiddenExperience.Count);
        string json = data.ToJsonString().Replace("\"_note\":false", "\"_note\":false,\"_note\":false", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(json));
        var hidden = data["roles"]![0]!["hiddenExperience"]!.AsObject();
        hidden.Remove("magicPower");
        hidden["magicpower"] = JsonNode.Parse("""{"value":7,"level":3,"count":55}""");
        Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
    }

    private static void AssertUnsupported(TriggerBattleContent content)
    {
        var random = new BattleRandom();
        var script = Script(content, random);
        var before = (script.Phase, script.Caller, script.CurrentPosition, script.BattleRole);
        Assert.Throws<InvalidDataException>(() => script.Start("shared", "npc", 28));

        Assert.Equal(0, random.Draws);
        Assert.Equal(before, (script.Phase, script.Caller, script.CurrentPosition, script.BattleRole));
        Assert.Null(script.PendingBattle);
        Assert.Null(script.PendingDisplay);
    }

    private static void Set(JsonNode root, string path, JsonNode? value)
    {
        int dot = path.LastIndexOf('.');
        var parent = At(root, path[..dot]);
        string key = path[(dot + 1)..];
        if (int.TryParse(key, out int index)) parent[index] = value;
        else parent[key] = value;
    }

    [Fact]
    public void Role_panel_words_declare_together_and_mark_the_flowback_source()
    {
        var data = Data();
        data["roles"]![0]!["attack"] = 40;
        data["roles"]![0]!["magicPower"] = 12;
        data["roles"]![0]!["defense"] = 20;
        data["roles"]![0]!["dexterity"] = 100;
        data["roles"]![0]!["fleeRate"] = 6;
        var content = ModernBattleContent.Parse(data.ToJsonString());
        Assert.Equal(40, content.InitialRole.Attack);
        Assert.True(content.PanelDeclaredRoles.SetEquals([1]));
        // Absent panel words stay legal and declare no flowback (legacy content is unchanged).
        var legacy = ModernBattleContent.Parse(Data().ToJsonString());
        Assert.Empty(legacy.PanelDeclaredRoles);
        // A partial declaration is rejected before any content is granted.
        data["roles"]![0]!.AsObject().Remove("fleeRate");
        var error = Assert.Throws<InvalidDataException>(() => ModernBattleContent.Parse(data.ToJsonString()));
        Assert.Contains("must be declared together", error.Message);
    }

    private static JsonNode At(JsonNode root, string path)
    {
        if (path == "$") return root;
        foreach (string part in path.Split('.')) root = int.TryParse(part, out int index) ? root[index]! : root[part]!;
        return root;
    }

    private static JsonObject Data()
    {
        var data = JsonNode.Parse("""
        {"formatVersion":1,"roles":[{
          "roleId":1,"level":2,"hp":100,"maxHp":150,"mp":20,"maxMp":50,
          "primaryExperience":{"value":5,"level":2,"count":17},
          "hiddenExperience":{
            "health":{"value":7,"level":3,"count":55},"magic":{"value":7,"level":3,"count":55},
            "attack":{"value":7,"level":3,"count":55},"magicPower":{"value":7,"level":3,"count":55},
            "defense":{"value":7,"level":3,"count":55},"dexterity":{"value":7,"level":3,"count":55},
            "flee":{"value":7,"level":3,"count":55}},
          "equipment":[0,0,0,0,0,0],"magics":[],"statuses":[0,0,0,0,0,0,0,0,0],"coveredByRoleId":0}],
         "players":[{"roleId":1,"hp":100,"maxHp":150,"attack":40,"defense":20,"dexterity":100,
          "equipment":[0,0,0,0,0,0],"statuses":[0,0,0,0,0,0,0,0,0],"poisons":[0],
          "dyingScript":0,"friendDeathScript":0,"coveredByRoleId":null,"attackAll":false}],
         "growth":[{"roleId":1,"levelUpExperience":[],"levelUpMagics":[{"level":2,"magicId":9},{"level":3,"magicId":10}]}],
         "teams":[{"teamId":18,"enemies":[{"id":7,"level":0,"hp":43,"attack":0,"defense":0,"dexterity":0,"physicalResistance":1,
          "statuses":[0,0,0,0,0,0,0,0,0],"poisons":[0],"turnStartScript":0,"readyScript":0,"battleEndScript":0,
          "magicId":0,"dualMove":0,"attackEquivItem":0,"attackEquivItemRate":0,"experience":0,"cash":0}]}]}
        """)!.AsObject();
        data["roles"]![0]!["magics"] = new JsonArray(Enumerable.Range(0, 32).Select(i => JsonValue.Create(i == 0 ? 9 : 0) as JsonNode).ToArray());
        data["growth"]![0]!["levelUpExperience"] = new JsonArray(Enumerable.Repeat(100, 100).Select(x => JsonValue.Create(x) as JsonNode).ToArray());
        return data;
    }

    private static JsonNode EmptyJsonEnemy() => JsonNode.Parse("""
        {"isEmpty":true,"id":0,"level":0,"hp":0,"attack":0,"defense":0,"dexterity":0,"physicalResistance":0,
         "statuses":[0,0,0,0,0,0,0,0,0],"poisons":[],"turnStartScript":0,"readyScript":0,"battleEndScript":0,
         "magicId":0,"dualMove":0,"attackEquivItem":0,"attackEquivItemRate":0,"experience":0,"cash":0}
        """)!;

    private static TriggerScriptSession Script(TriggerBattleContent content, IBattleRandom random)
    {
        var events = new EventFixture();
        events.Commands[1] = JsonNode.Parse("""
          {"label":"L0001","op":"startBattle","enemyTeamId":18,"lossTarget":"L0004","isBoss":true,"fleeTarget":null,
           "next":"L0002","source":{"index":1,"opcode":7,"operands":[18,4,0]}}
          """);
        return new(events.Load(), TriggerScriptSessionTests.Language(), content, random);
    }

    private static void FinishDisplays(TriggerScriptSession script)
    {
        Assert.Equal(TriggerScriptPhase.WaitingForDisplay, script.Phase);
        var display = Assert.IsType<TriggerDialogueRequest>(script.PendingDisplay);
        var reference = Assert.Single(display.MessageReferences);
        Assert.Equal(61, reference.StartMessageId);
        Assert.Equal(1, reference.Span);
        Assert.Equal(new TriggerPosition("shared", "L0002", 2), reference.Position);
        display.Display.Update(24, false, true);
        display.Display.Update(100, true, false);
        Assert.True(script.AcknowledgeDisplay(display.Id));
        Assert.Null(script.PendingDisplay);
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal(new TriggerPosition("shared", "L0004", 4), script.CurrentPosition);
    }

    private static (TriggerScriptSession Script, ClassicBattleLifecycleSession Battle) Rule(
        TriggerBattleContent content, IBattleRandom random) =>
        BattleScriptRuleFixture.Create(new EventFixture().Load(), TriggerScriptSessionTests.Language(),
            content, random, isBossBattle: true);

    // Four speed draws, then two enemy hits. Targets 0 and 1 are fixed independently of SUT state.
    private sealed class PartyLossRandom : IBattleRandom
    {
        private int speeds;
        private readonly Queue<(int From, int To, int Value)> hits = new([
            (0, 1, 0), (0, 16, 0), (0, 2, 0), (0, 1, 0), (1, 10, 1),
            (0, 1, 1), (0, 16, 0), (0, 2, 0), (0, 1, 0), (1, 10, 1)]);
        public float NextInclusive(float from, float to)
        {
            Assert.Equal((.9f, 1.1f), (from, to));
            Assert.True(++speeds <= 4);
            return 1;
        }
        public int NextInclusive(int from, int to)
        {
            Assert.Equal(4, speeds);
            Assert.NotEmpty(hits);
            var hit = hits.Dequeue();
            Assert.Equal((hit.From, hit.To), (from, to));
            return hit.Value;
        }
        public void AssertComplete()
        {
            Assert.Equal(4, speeds);
            Assert.Empty(hits);
        }
    }

    private sealed class BattleRandom : IBattleRandom
    {
        public int Draws { get; private set; }
        public int NextInclusive(int from, int to) { Draws++; return from == 0 && to == 5 ? 1 : from; }
        public float NextInclusive(float from, float to) { Draws++; return 1; }
    }
}
