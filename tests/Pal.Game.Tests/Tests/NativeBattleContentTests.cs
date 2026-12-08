using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GdUnit4;
using Godot;
using Pal.Core;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.Security.Cryptography;
using Pal.Game.Editor;
using static GdUnit4.Assertions;
using Pal.Core.State;
using Pal.Core.Dialogue;
using Pal.Core.Battle;
using Pal.Core.Events;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Profiles")]
public class NativeBattleContentTests
{
    [TestCase(0, false)]
    [TestCase(4, false)]
    [TestCase(6, false)]
    [TestCase(0, true)]
    [TestCase(4, true)]
    [TestCase(6, true)]
    public void Native_role_metadata_rejects_non_five_element_arrays_before_snapshot_normalization(int length, bool envelope)
    {
        bool rejected = false;
        try
        {
            if (envelope)
            {
                using var fixture = new NativeBattleProfileFixture();
                fixture.Native.Roles[0].ElementalResistance = Enumerable.Range(1, length).ToArray();
                _ = NativeBattleEnvelopeAdapter.Read(fixture.Native, fixture.Uri);
            }
            else
            {
                var native = NativeBattleContent.Write(Data());
                native.Roles[0].ElementalResistance = Enumerable.Range(1, length).ToArray();
                _ = NativeBattleContent.CreateCore(native);
            }
        }
        catch (InvalidDataException error)
        {
            AssertThat(error.Message).Contains("Role.ElementalResistance requires exactly five WORDs.");
            rejected = true;
        }
        AssertThat(rejected).OverrideFailureMessage("Malformed native elemental-resistance shape must reject before snapshot normalization.").IsTrue();
    }

    [TestCase(0, false)]
    [TestCase(65535, false)]
    [TestCase(37, false)]
    [TestCase(0, true)]
    [TestCase(65535, true)]
    [TestCase(37, true)]
    public void Native_role_metadata_survives_both_resource_chains(int nameWord, bool firstBattleEnvelope)
    {
        BattleRoleSnapshot Author(BattleRoleSnapshot role) => role with { Avatar = 11, BattleSprite = 12,
            SpriteNum = 13, NameWord = nameWord, AttackAll = 65535, PoisonResistance = 17,
            ElementalResistance = new[] { 1, 2, 3, 4, 5 }, WalkFrames = 3, CooperativeMagic = 40 };
        void Check(BattleRoleSnapshot role)
        {
            AssertThat(new[] { role.Avatar, role.BattleSprite, role.SpriteNum, role.NameWord, role.AttackAll,
                role.PoisonResistance, role.WalkFrames, role.CooperativeMagic })
                .OverrideFailureMessage("Native battle role metadata must survive the declared resource roundtrip.")
                .ContainsExactly(11, 12, 13, nameWord, 65535, 17, 3, 40);
            AssertThat(role.ElementalResistance.ToArray()).ContainsExactly(1, 2, 3, 4, 5);
            AssertThat(((IList<int>)role.ElementalResistance).IsReadOnly).IsTrue();
        }
        if (firstBattleEnvelope)
        {
            using var fixture = new NativeBattleProfileFixture();
            var original = fixture.Core.ToTypedEnvelope();
            var roles = original.Roles.ToArray(); roles[0] = Author(roles[0]);
            var envelope = new Pal.Core.Legacy.FirstMandatoryBattleEnvelope(original.ContextSha256, original.Identity,
                original.Provenance, original.Layout, original.PartyRoleIds, roles, original.World, original.Closure, original.Resources);
            NativeBattleEnvelopeAdapter.Write(fixture.Native, envelope);
            fixture.Save();
            var native = ResourceLoader.Load<PalFirstMandatoryBattleProfile>(fixture.Uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            var decoded = NativeBattleEnvelopeAdapter.Read(native, fixture.Uri);
            Check(decoded.Roles[0]);
            native.Roles[0].NameWord = 99;
            native.Roles[0].ElementalResistance[0] = 99;
            Check(decoded.Roles[0]);
            Check(envelope.Roles[0]);
            Check(NativeFirstMandatoryBattleProfile.Load(fixture.Uri).Profile.Roles[0]);
            Check(NativeFirstMandatoryBattleProfile.Load(fixture.Uri).Profile.Roles[0]);
            return;
        }
        var data = Data();
        var content = new TriggerBattleContent([Author(data.InitialRole)], [data.Player with { NameObjectId = 37 }],
            data.GrowthByRole, data.EnemyTeams);
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var native = NativeBattleContent.Write(content);
            string uri = root + "/Metadata.tres";
            AssertThat(ResourceSaver.Save(native, uri)).IsEqual(Error.Ok);
            var loaded = NativeBattleContent.Load(uri);
            var decoded = NativeBattleContent.CreateCore(native);
            Check(loaded.InitialRole);
            Check(decoded.InitialRole);
            native.Roles[0].NameWord = 99;
            native.Roles[0].ElementalResistance[0] = 99;
            Check(loaded.InitialRole);
            Check(decoded.InitialRole);
            Check(content.InitialRole);
            Check(NativeBattleContent.Load(uri).InitialRole);
            AssertThat(content.Player.NameObjectId).IsEqual(37); // valid role Name0 is never replaced by the player's distinct declaration
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase]
    public void ReceiptParserBindsOriginalBytesAndFreezesOneNumericSelection()
    {
        var (receipt, numeric) = ReceiptFixture();
        byte[] receiptBytes = Encoding.UTF8.GetBytes(receipt.ToJsonString()), numericBytes = Encoding.UTF8.GetBytes(numeric.ToJsonString());
        var (content, source) = ProjectedBattleSource.Parse(receiptBytes, numericBytes);
        AssertThat(source.ReceiptSha256).IsEqual(Convert.ToHexStringLower(SHA256.HashData(receiptBytes)));
        AssertThat(source.NumericSha256).IsEqual(Convert.ToHexStringLower(SHA256.HashData(numericBytes)));
        AssertThat(source.ReceiptByteLength).IsEqual((long)receiptBytes.Length);
        AssertThat(source.NumericByteLength).IsEqual((long)numericBytes.Length);
        AssertThat(source.RoleIds.ToArray()).IsEqual(new[] { 4, 0 });
        AssertThat(source.TeamIds.ToArray()).IsEqual(new[] { 65535, 0 });
        AssertThat(source.ModernInputs.Count).IsEqual(14);
        AssertThat(source.EnemySlots.Count).IsEqual(10);
        AssertThat(source.EnemySlots[0]).IsEqual(new BattleProjectionEnemySlot(65535, 0, 97, "loaded", 0, 0, 1));
        AssertThat(source.EnemySlots[2]).IsEqual(new BattleProjectionEnemySlot(65535, 2, 97, "loaded", 0, 1, 2));
        AssertThat(source.EnemySlots[1]).IsEqual(new BattleProjectionEnemySlot(65535, 1, 65535, "skip-FFFF"));
        AssertThat(content.Players.Select(p => p.RoleId).ToArray()).IsEqual(new[] { 4, 0 });
        AssertThat(content.Players[0].Attack).IsEqual(40);
        AssertThat(content.EnemyTeams[65535].Select(e => e.Id).ToArray()).IsEqual(new[] { 1, 2 });
        string expected = JsonSerializer.Serialize(content), sourceExpected = JsonSerializer.Serialize(source);
        System.Array.Fill<byte>(numericBytes, 0); System.Array.Fill<byte>(receiptBytes, 0);
        numeric["players"]![0]!["attack"] = 1; receipt["roles"]![0] = 3;
        AssertThat(JsonSerializer.Serialize(content)).IsEqual(expected);
        AssertThat(JsonSerializer.Serialize(source)).IsEqual(sourceExpected);
        AssertReadOnly(source.RoleIds, 3); AssertReadOnly(source.TeamIds, 3);
        AssertReadOnly(source.ModernInputs, new BattleProjectionModernInput("bad", "", 0));
        AssertReadOnly(source.EnemySlots, new BattleProjectionEnemySlot(0, 0, 0, "bad"));
    }

    [TestCase("space")]
    [TestCase("newline")]
    [TestCase("crlf")]
    [TestCase("bom")]
    public void ReceiptParserUsesExactNumericAndReceiptBytesIncludingBomAndWhitespace(string kind)
    {
        string decoration = kind switch { "space" => " ", "newline" => "\n", "crlf" => "\r\n", "bom" => "\uFEFF", _ => throw new ArgumentException(kind) };
        var (receipt, numeric) = ReceiptFixture();
        string numericText = decoration == "\uFEFF" ? decoration + numeric.ToJsonString() : numeric.ToJsonString() + decoration;
        byte[] bytes = Encoding.UTF8.GetBytes(numericText);
        receipt["output"]!["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes));
        receipt["output"]!["byteLength"] = bytes.Length;
        string receiptText = decoration == "\uFEFF" ? decoration + receipt.ToJsonString() : receipt.ToJsonString() + decoration;
        byte[] originalReceipt = Encoding.UTF8.GetBytes(receiptText);
        var result = ProjectedBattleSource.Parse(originalReceipt, bytes);
        AssertThat(result.Source.ReceiptSha256).IsEqual(Convert.ToHexStringLower(SHA256.HashData(originalReceipt)));
        AssertThat(result.Source.NumericSha256).IsEqual(Convert.ToHexStringLower(SHA256.HashData(bytes)));
        AssertReceiptRejected(Encoding.UTF8.GetBytes(receipt.ToJsonString()), Encoding.UTF8.GetBytes(numeric.ToJsonString()), "output");
    }

    [TestCase]
    public void ReceiptParserRejectsEqualLengthNumericChangesByHashRatherThanReserializing()
    {
        var (receipt, numeric) = ReceiptFixture();
        byte[] original = Encoding.UTF8.GetBytes(numeric.ToJsonString() + "\n");
        ReceiptOutputBytes(receipt, original);
        byte[] changed = Encoding.UTF8.GetBytes(numeric.ToJsonString() + "\t");
        AssertThat(changed.Length).IsEqual(original.Length);
        AssertReceiptRejected(Encoding.UTF8.GetBytes(receipt.ToJsonString()), changed, "output.sha256");
    }

    [TestCase("root-missing", "kind")]
    [TestCase("root-extra", "unknown")]
    [TestCase("version", "FormatVersion")]
    [TestCase("kind", "Kind")]
    [TestCase("snapshot", "SnapshotKind")]
    [TestCase("trust", "inputTrust")]
    [TestCase("limits", "limits")]
    [TestCase("source-missing", "declaredSources")]
    [TestCase("source-duplicate", "archive")]
    [TestCase("source-archive", "archive")]
    [TestCase("source-hash", "sha256")]
    [TestCase("source-extra", "unknown")]
    [TestCase("tables-missing", "declaredTables")]
    [TestCase("tables-duplicate", "file")]
    [TestCase("table-unknown", "file")]
    [TestCase("table-archive", "archive/chunk")]
    [TestCase("table-chunk", "archive/chunk")]
    [TestCase("table-length", "recordCount/byteLength")]
    [TestCase("table-zero", "recordCount/byteLength")]
    [TestCase("table-overflow", "recordCount/byteLength")]
    [TestCase("table-single", "recordCount/byteLength")]
    [TestCase("object-dos", "recordCount/byteLength")]
    [TestCase("object-ambiguous", "ambiguous")]
    [TestCase("table-hash", "sha256")]
    [TestCase("table-extra", "unknown")]
    [TestCase("inputs-missing", "ModernInputs")]
    [TestCase("inputs-duplicate", "ModernInputs")]
    [TestCase("inputs-order", "ModernInputs")]
    [TestCase("input-hash", "sha256")]
    [TestCase("input-length", "ByteLength")]
    [TestCase("input-extra", "unknown")]
    [TestCase("roles-order", "RoleIds")]
    [TestCase("roles-duplicate", "RoleIds")]
    [TestCase("role5", "RoleIds")]
    [TestCase("teams-order", "EnemySlots")]
    [TestCase("teams-declaration", "teams")]
    [TestCase("slots-missing", "EnemySlots")]
    [TestCase("slots-duplicate", "EnemySlots")]
    [TestCase("slot-zero", "EnemySlots")]
    [TestCase("slot-compact", "EnemySlots")]
    [TestCase("slot-battle", "EnemySlots")]
    [TestCase("slot-mode", "EnemySlots")]
    [TestCase("slot-skip-extra", "unknown")]
    [TestCase("slot-loaded-missing", "enemyId")]
    [TestCase("slot-object-declaration", "enemySlots")]
    [TestCase("slot-enemy-declaration", "enemySlots")]
    [TestCase("output-file", "output.file")]
    [TestCase("output-length", "output.byteLength")]
    [TestCase("output-hash", "output.sha256")]
    [TestCase("output-extra", "unknown")]
    [TestCase("field-missing", "fieldSources")]
    [TestCase("field-empty-array-missing", "fieldSources")]
    [TestCase("field-extra", "fieldSources")]
    [TestCase("field-duplicate", "fieldSources")]
    [TestCase("field-empty-path", "path")]
    [TestCase("field-empty-source", "source")]
    [TestCase("field-unknown", "unknown")]
    [TestCase("capability", "dyingScript")]
    public void ReceiptParserRejectsMalformedDeclarationsCoverageSelectionAndCapability(string fault, string cause)
    {
        var (receipt, numeric) = ReceiptFixture();
        var sources = receipt["declaredSources"]!.AsArray(); var tables = receipt["declaredTables"]!.AsArray();
        var inputs = receipt["modernInputs"]!.AsArray(); var slots = receipt["enemySlots"]!.AsArray();
        var fields = receipt["fieldSources"]!.AsArray();
        switch (fault)
        {
            case "root-missing": receipt.Remove("kind"); break;
            case "root-extra": receipt["unknown"] = 1; break;
            case "version": receipt["formatVersion"] = 2; break;
            case "kind": receipt["kind"] = "unknown"; break;
            case "snapshot": receipt["snapshotKind"] = "natural-save"; break;
            case "trust": receipt["inputTrust"] = "authenticated"; break;
            case "limits": receipt["limits"] = null; break;
            case "source-missing": sources.RemoveAt(0); break;
            case "source-duplicate": sources[1] = sources[0]!.DeepClone(); break;
            case "source-archive": sources[0]!["archive"] = "sss.mkf"; break;
            case "source-hash": sources[0]!["sha256"] = "bad"; break;
            case "source-extra": sources[0]!["unknown"] = 1; break;
            case "tables-missing": tables.RemoveAt(0); break;
            case "tables-duplicate": tables.Add(tables[0]!.DeepClone()); break;
            case "table-unknown": tables[0]!["file"] = "../object.json"; break;
            case "table-archive": tables[0]!["archive"] = "DATA.MKF"; break;
            case "table-chunk": tables[0]!["chunk"] = 0; break;
            case "table-length": tables[0]!["byteLength"] = 1; break;
            case "table-zero": tables[0]!["recordCount"] = 0; break;
            case "table-overflow": tables[0]!["recordCount"] = 65537; break;
            case "table-single": tables[6]!["recordCount"] = 2; tables[6]!["byteLength"] = 1800; break;
            case "object-dos": tables[0]!["byteLength"] = 65535 * 12; break;
            case "object-ambiguous": tables[0]!["recordCount"] = 6; tables[0]!["byteLength"] = 84; break;
            case "table-hash": tables[0]!["sha256"] = new string('g', 64); break;
            case "table-extra": tables[0]!["unknown"] = 1; break;
            case "inputs-missing": inputs.RemoveAt(0); break;
            case "inputs-duplicate": inputs[1] = inputs[0]!.DeepClone(); break;
            case "inputs-order": var first = inputs[0]!.DeepClone(); inputs[0] = inputs[1]!.DeepClone(); inputs[1] = first; break;
            case "input-hash": inputs[0]!["sha256"] = new string('A', 64); break;
            case "input-length": inputs[0]!["byteLength"] = 67108865; break;
            case "input-extra": inputs[0]!["unknown"] = 1; break;
            case "roles-order": receipt["roles"] = new JsonArray(0, 4); break;
            case "roles-duplicate": receipt["roles"] = new JsonArray(4, 4); break;
            case "role5": receipt["roles"]![0] = 5; break;
            case "teams-order": receipt["teams"] = new JsonArray(0, 65535); break;
            case "teams-declaration": tables[5]!["recordCount"] = 65535; tables[5]!["byteLength"] = 655350; break;
            case "slots-missing": slots.RemoveAt(0); break;
            case "slots-duplicate": slots[1] = slots[0]!.DeepClone(); break;
            case "slot-zero": slots[0]!["objectId"] = 0; break;
            case "slot-compact": slots[2]!["compactSlot"] = 0; break;
            case "slot-battle": slots[2]!["battleId"] = 1; break;
            case "slot-mode": slots[1]!["disposition"] = "skip"; break;
            case "slot-skip-extra": slots[1]!["enemyId"] = -1; break;
            case "slot-loaded-missing": slots[0]!.AsObject().Remove("enemyId"); break;
            case "slot-object-declaration": tables[0]!["recordCount"] = 101; tables[0]!["byteLength"] = 1414; break;
            case "slot-enemy-declaration": tables[4]!["recordCount"] = 1; tables[4]!["byteLength"] = 70; break;
            case "output-file": receipt["output"]!["file"] = "battle-data.json"; break;
            case "output-length": receipt["output"]!["byteLength"] = 1; break;
            case "output-hash": receipt["output"]!["sha256"] = new string('0', 64); break;
            case "output-extra": receipt["output"]!["unknown"] = 1; break;
            case "field-missing": fields.RemoveAt(0); break;
            case "field-empty-array-missing": fields.Remove(fields.Single(row => row!["path"]!.GetValue<string>() == "players[0].poisons")); break;
            case "field-extra": fields.Add(new JsonObject { ["path"] = "teams[2].teamId", ["source"] = "authored" }); break;
            case "field-duplicate": fields.Add(fields[0]!.DeepClone()); break;
            case "field-empty-path": fields[0]!["path"] = ""; break;
            case "field-empty-source": fields[0]!["source"] = " "; break;
            case "field-unknown": fields[0]!["unknown"] = 1; break;
            case "capability": numeric["players"]![0]!["dyingScript"] = 1; ReceiptOutput(receipt, numeric); break;
            default: throw new ArgumentException(fault);
        }
        AssertReceiptRejected(Encoding.UTF8.GetBytes(receipt.ToJsonString()), Encoding.UTF8.GetBytes(numeric.ToJsonString()), cause);
    }

    [TestCase("decimal")]
    [TestCase("exponent")]
    [TestCase("fraction")]
    [TestCase("bool")]
    [TestCase("null")]
    [TestCase("string")]
    [TestCase("array")]
    [TestCase("object")]
    [TestCase("overflow")]
    public void ReceiptParserRejectsNonIntegerSpellingsAndTypesAtEveryIntegerSection(string kind)
    {
        string raw = kind switch { "decimal" => "1.0", "exponent" => "1e0", "fraction" => "1.5", "bool" => "true", "null" => "null",
            "string" => "\"1\"", "array" => "[]", "object" => "{}", "overflow" => "9223372036854775808", _ => throw new ArgumentException(kind) };
        foreach (string section in new[] { "formatVersion", "chunk", "recordCount", "byteLength", "roles", "teams", "sourceSlot", "enemyId", "battleId" })
        {
            var (receipt, numeric) = ReceiptFixture();
            JsonNode? value = JsonNode.Parse(raw);
            switch (section)
            {
                case "formatVersion": receipt[section] = value; break;
                case "chunk": case "recordCount": receipt["declaredTables"]![0]![section] = value; break;
                case "byteLength": receipt["output"]![section] = value; break;
                case "roles": case "teams": receipt[section]![0] = value; break;
                default: receipt["enemySlots"]![0]![section] = value; break;
            }
            AssertReceiptRejected(Encoding.UTF8.GetBytes(receipt.ToJsonString()), Encoding.UTF8.GetBytes(numeric.ToJsonString()), section);
        }
    }

    [TestCase("receipt-utf8")]
    [TestCase("numeric-utf8")]
    [TestCase("receipt-json")]
    [TestCase("numeric-json")]
    [TestCase("receipt-empty")]
    [TestCase("numeric-empty")]
    [TestCase("numeric-large")]
    [TestCase("root-array")]
    [TestCase("duplicate-root")]
    [TestCase("duplicate-annotation")]
    [TestCase("duplicate-numeric")]
    [TestCase("receipt-depth")]
    [TestCase("surrogate-high-source")]
    [TestCase("surrogate-low-source")]
    [TestCase("surrogate-pair-source")]
    [TestCase("surrogate-high-name")]
    [TestCase("surrogate-high-annotation")]
    [TestCase("surrogate-high-limits")]
    [TestCase("numeric-low-name")]
    [TestCase("collision-property")]
    [TestCase("collision-array")]
    public void ReceiptParserRejectsMalformedRawBytesAndRecursiveDuplicateKeys(string fault)
    {
        var (receipt, numeric) = ReceiptFixture();
        string text = receipt.ToJsonString();
        byte[] r = Encoding.UTF8.GetBytes(text), n = Encoding.UTF8.GetBytes(numeric.ToJsonString());
        string cause;
        switch (fault)
        {
            case "receipt-utf8": r = [0xff]; cause = "UTF-8"; break;
            case "numeric-utf8": n = [0xff]; cause = "UTF-8"; break;
            case "receipt-json": r = Encoding.UTF8.GetBytes("{\"x\":1,}"); cause = "JSON"; break;
            case "numeric-json": n = Encoding.UTF8.GetBytes("{"); ReceiptOutputBytes(receipt, n); r = Encoding.UTF8.GetBytes(receipt.ToJsonString()); cause = "JSON"; break;
            case "receipt-empty": r = []; cause = "JSON"; break;
            case "numeric-empty": n = []; cause = "1..16777216"; break;
            case "numeric-large": n = new byte[16777217]; cause = "1..16777216"; break;
            case "root-array": r = Encoding.UTF8.GetBytes("[]"); cause = "object"; break;
            case "duplicate-root": r = Encoding.UTF8.GetBytes("{\"formatVersion\":1," + text[1..]); cause = "duplicate"; break;
            case "duplicate-annotation": receipt["declaredSources"]![0]!["_note"] = JsonNode.Parse("{\"a\":1}"); r = Encoding.UTF8.GetBytes(receipt.ToJsonString().Replace("\"a\":1", "\"a\":1,\"a\":1", StringComparison.Ordinal)); cause = "duplicate"; break;
            case "duplicate-numeric": n = Encoding.UTF8.GetBytes("{\"formatVersion\":1," + numeric.ToJsonString()[1..]); ReceiptOutputBytes(receipt, n); r = Encoding.UTF8.GetBytes(receipt.ToJsonString()); cause = "duplicate"; break;
            case "receipt-depth": r = Encoding.UTF8.GetBytes(new string('[', 65) + "0" + new string(']', 65)); cause = "JSON"; break;
            case "surrogate-high-source": case "surrogate-low-source": case "surrogate-pair-source":
                string escaped = fault == "surrogate-high-source" ? "\\ud800" : fault == "surrogate-low-source" ? "\\udc00" : "\\ud800\\u0041";
                r = Encoding.UTF8.GetBytes(text.Replace("authored independent fixture", escaped, StringComparison.Ordinal)); cause = "fieldSources"; break;
            case "surrogate-high-name": r = Encoding.UTF8.GetBytes("{\"\\ud800\":0," + text[1..]); cause = "receipt.json"; break;
            case "surrogate-high-annotation": r = Encoding.UTF8.GetBytes(text.Replace("\"declaredSources\":[{", "\"declaredSources\":[{\"_note\":\"\\ud800\",", StringComparison.Ordinal)); cause = "declaredSources"; break;
            case "surrogate-high-limits": r = Encoding.UTF8.GetBytes(text.Replace("independent authored values, not natural save", "\\ud800", StringComparison.Ordinal)); cause = "limits"; break;
            case "numeric-low-name":
                n = Encoding.UTF8.GetBytes("{\"_\\udc00\":0," + numeric.ToJsonString()[1..]);
                ReceiptOutputBytes(receipt, n); r = Encoding.UTF8.GetBytes(receipt.ToJsonString()); cause = "battle-data.json"; break;
            case "collision-property": case "collision-array":
                if (fault == "collision-property") { numeric["_a.b"] = 1; numeric["_a"] = new JsonObject { ["b"] = 2 }; }
                else { numeric["_a[0]"] = 1; numeric["_a"] = new JsonArray(2); }
                // A single receipt row must not account for two different numeric leaves.
                receipt["fieldSources"]!.AsArray().Add(new JsonObject { ["path"] = fault == "collision-property" ? "_a.b" : "_a[0]", ["source"] = "authored collision" });
                n = Encoding.UTF8.GetBytes(numeric.ToJsonString()); ReceiptOutputBytes(receipt, n); r = Encoding.UTF8.GetBytes(receipt.ToJsonString()); cause = "ambiguous numeric leaf"; break;
            default: throw new ArgumentException(fault);
        }
        AssertReceiptRejected(r, n, cause);
    }

    [TestCase]
    public void ReceiptParserAllowsCopiedDeclarationAnnotationsAndTraceabilityProseWithoutAuthenticatingThem()
    {
        var (receipt, numeric) = ReceiptFixture();
        receipt["declaredSources"]![0]!["sha256"] = new string('A', 64);
        receipt["declaredSources"]![0]!["_note"] = new JsonObject { ["anything"] = new JsonArray(1, "text") };
        receipt["declaredTables"]![0]!["_note"] = "upstream";
        foreach (var field in receipt["fieldSources"]!.AsArray()) field!["source"] = "追溯 😀 is not authentication";
        var result = ProjectedBattleSource.Parse(Encoding.UTF8.GetBytes(receipt.ToJsonString()), Encoding.UTF8.GetBytes(numeric.ToJsonString()));
        AssertThat(result.Content.Players[0].RoleId).IsEqual(4);
        AssertThat(result.Source.InputTrust).IsEqual("caller-verified-upstream; declarations-and-byte-identities-not-independent-authentication");
    }

    private static void AssertReceiptRejected(byte[] receipt, byte[] numeric, string cause)
    {
        InvalidDataException? failure = null;
        try { ProjectedBattleSource.Parse(receipt, numeric); }
        catch (InvalidDataException error) { failure = error; }
        AssertThat(failure is not null).OverrideFailureMessage("receipt must reject " + cause).IsTrue();
        AssertThat(failure!.Message.Contains(cause, StringComparison.OrdinalIgnoreCase)).OverrideFailureMessage(failure.Message).IsTrue();
    }

    private static (JsonObject Receipt, JsonObject Numeric) ReceiptFixture()
    {
        // Independently authored numeric JSON, never NativeBattleContent.Write or the projector.
        var numeric = DataJson();
        foreach (string group in new[] { "roles", "players", "growth" })
        {
            JsonNode row = numeric[group]![0]!.DeepClone(); row["roleId"] = 4;
            JsonNode second = row.DeepClone(); second["roleId"] = 0;
            numeric[group] = new JsonArray(row, second);
        }
        JsonNode enemy = numeric["teams"]![0]!["enemies"]![0]!.DeepClone(); enemy["id"] = 1;
        JsonNode secondEnemy = enemy.DeepClone(); secondEnemy["id"] = 2;
        numeric["teams"] = new JsonArray(new JsonObject { ["teamId"] = 65535, ["enemies"] = new JsonArray(enemy, secondEnemy) },
            new JsonObject { ["teamId"] = 0, ["enemies"] = new JsonArray(enemy.DeepClone(), secondEnemy.DeepClone()) });
        foreach (var player in numeric["players"]!.AsArray()) player!["poisons"] = new JsonArray();
        foreach (var team in numeric["teams"]!.AsArray())
            foreach (var e in team!["enemies"]!.AsArray()) e!["poisons"] = new JsonArray();
        var tables = JsonNode.Parse("""
            [
              {"file":"object.json","archive":"SSS.MKF","chunk":2,"recordCount":65535,"byteLength":917490},
              {"file":"event-object.json","archive":"SSS.MKF","chunk":0,"recordCount":1,"byteLength":32},
              {"file":"scene.json","archive":"SSS.MKF","chunk":1,"recordCount":1,"byteLength":8},
              {"file":"store.json","archive":"DATA.MKF","chunk":0,"recordCount":1,"byteLength":18},
              {"file":"enemy.json","archive":"DATA.MKF","chunk":1,"recordCount":65536,"byteLength":4587520},
              {"file":"enemy-team.json","archive":"DATA.MKF","chunk":2,"recordCount":65536,"byteLength":655360},
              {"file":"player-roles.json","archive":"DATA.MKF","chunk":3,"recordCount":1,"byteLength":900},
              {"file":"magic.json","archive":"DATA.MKF","chunk":4,"recordCount":1,"byteLength":32},
              {"file":"battle-field.json","archive":"DATA.MKF","chunk":5,"recordCount":1,"byteLength":12},
              {"file":"level-up-magic.json","archive":"DATA.MKF","chunk":6,"recordCount":1,"byteLength":20},
              {"file":"battle-effect-index.json","archive":"DATA.MKF","chunk":11,"recordCount":1,"byteLength":40},
              {"file":"enemy-pos.json","archive":"DATA.MKF","chunk":13,"recordCount":1,"byteLength":100},
              {"file":"level-up-exp.json","archive":"DATA.MKF","chunk":14,"recordCount":1,"byteLength":200}
            ]
            """)!.AsArray();
        foreach (var table in tables) table!["sha256"] = new string('a', 64);
        var inputs = new JsonArray(ProjectionInputs().Select(row => (JsonNode)new JsonObject { ["file"] = row.File, ["sha256"] = row.Sha256, ["byteLength"] = row.ByteLength }).ToArray());
        var slots = new JsonArray(ProjectionSlots().Select(row => (JsonNode)Slot(row)).ToArray());
        var fields = new JsonArray();
        AddFields(numeric, "");
        var receipt = new JsonObject {
            ["formatVersion"] = 1, ["kind"] = "m5-base-table-physical-projection",
            ["snapshotKind"] = "independent-base-table-context-not-natural-save",
            ["inputTrust"] = "caller-verified-upstream; declarations-and-byte-identities-not-independent-authentication",
            ["declaredSources"] = new JsonArray(new JsonObject { ["archive"] = "SSS.MKF", ["sha256"] = new string('b', 64) },
                new JsonObject { ["archive"] = "DATA.MKF", ["sha256"] = new string('c', 64) }),
            ["declaredTables"] = tables, ["modernInputs"] = inputs, ["roles"] = new JsonArray(4, 0), ["teams"] = new JsonArray(65535, 0),
            ["enemySlots"] = slots, ["fieldSources"] = fields, ["limits"] = "independent authored values, not natural save" };
        ReceiptOutput(receipt, numeric);
        return (receipt, numeric);

        static JsonObject Slot(BattleProjectionEnemySlot row)
        {
            var result = new JsonObject { ["teamId"] = row.TeamId, ["sourceSlot"] = row.SourceSlot, ["objectId"] = row.ObjectId, ["disposition"] = row.Disposition };
            if (row.Disposition == "loaded") { result["enemyId"] = row.EnemyId; result["compactSlot"] = row.CompactSlot; result["battleId"] = row.BattleId; }
            return result;
        }
        void AddFields(JsonNode? node, string path)
        {
            switch (node)
            {
                case JsonObject obj: foreach (var field in obj) AddFields(field.Value, path.Length == 0 ? field.Key : path + "." + field.Key); break;
                case JsonArray array when array.Count > 0: for (int i = 0; i < array.Count; i++) AddFields(array[i], path + $"[{i}]"); break;
                default: fields.Add(new JsonObject { ["path"] = path, ["source"] = "authored independent fixture" }); break;
            }
        }
    }
    private static void ReceiptOutput(JsonObject receipt, JsonObject numeric) => ReceiptOutputBytes(receipt, Encoding.UTF8.GetBytes(numeric.ToJsonString()));
    private static void ReceiptOutputBytes(JsonObject receipt, byte[] bytes) => receipt["output"] = new JsonObject {
        ["file"] = "numeric/battle-data.json", ["byteLength"] = bytes.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) };


    [TestCase]
    public void ProjectionFieldsWithoutPresenceRejectThroughLegacyCreateCore()
    {
        var native = NativeBattleContent.Write(Data());
        native.ProjectionReceiptSha256 = new string('a', 64);
        InvalidDataException? error = null;
        try { NativeBattleContent.CreateCore(native, "projection-presence.tres"); }
        catch (InvalidDataException caught) { error = caught; }
        AssertThat(error is not null).OverrideFailureMessage("Projection fields without presence must be rejected by CreateCore").IsTrue();
        AssertThat(error!.Message.Contains("projection-presence.tres", StringComparison.Ordinal)).IsTrue();
        AssertThat(error.Message.Contains("ProjectionPresent", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void ProjectionSourceRoundtripKeepsIndependentIdentitiesOrderSlotsAndFrozenCollections()
    {
        BattleProjectionModernInput[] inputs = ProjectionInputs();
        int[] roles = [4, 0], teams = [65535, 0];
        BattleProjectionEnemySlot[] slots = ProjectionSlots();
        var source = ProjectionSource(inputs, roles, teams, slots);
        inputs[0] = new("wrong", "", 0); roles[0] = 2; teams[0] = 2;
        slots[0] = new(2, 0, 0, "wrong");
        var native = NativeBattleContent.Write(ProjectionContent(), source);
        var checkedContent = NativeBattleContent.CreateChecked(native, "projection-valid.tres");
        AssertProjection(checkedContent);
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/Projection.tres";
            AssertThat(ResourceSaver.Save(native, uri)).IsEqual(Error.Ok);
            var loaded = NativeBattleContent.LoadChecked(uri);
            AssertProjection(loaded);
            AssertThat(NativeBattleContent.Load(uri).Players.Select(p => p.RoleId).ToArray()).IsEqual(new[] { 4, 0 });
            native.ProjectionInputFiles[0] = "changed"; native.ProjectionInputSha256[0] = "changed";
            native.ProjectionInputByteLengths[0] = 0; native.ProjectionRoleIds[0] = 3;
            native.ProjectionTeamIds[0] = 3; native.ProjectionEnemySlots[0] = 3;
            native.ProjectionReceiptByteLength = 0; native.Players[0].Attack = 1;
            foreach (var copy in new[] { checkedContent, loaded, NativeBattleContent.LoadChecked(uri) }) AssertProjection(copy);
            var frozen = loaded.ProjectedSource!;
            AssertReadOnly(frozen.ModernInputs, new BattleProjectionModernInput("changed", "", 0));
            AssertReadOnly(frozen.RoleIds, 3); AssertReadOnly(frozen.TeamIds, 3);
            AssertReadOnly(frozen.EnemySlots, new BattleProjectionEnemySlot(0, 0, 0, "changed"));
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase(4)]
    [TestCase(0)]
    public void ProjectionSingleRoleAndEnemyRemainSupportedWithoutRequiringRoleZero(int roleId)
    {
        var data = Data();
        var content = new TriggerBattleContent(data.InitialRole with { RoleId = roleId }, data.Player with { RoleId = roleId }, data.Growth,
            new Dictionary<int, ClassicBattleEnemy> { [0] = data.Teams[18] with { Id = 1 } });
        var source = new BattleProjectionSourceInfo(1, "m5-base-table-physical-projection", "independent-base-table-context-not-natural-save",
            new string('0', 64), 1, new string('f', 64), 1, ProjectionInputs(), [roleId], [0], [
            new(0, 0, 65535, "skip-FFFF"), new(0, 1, 1, "loaded", 0, 0, 1),
            new(0, 2, 65535, "skip-FFFF"), new(0, 3, 65535, "skip-FFFF"), new(0, 4, 65535, "skip-FFFF")]);
        var native = NativeBattleContent.Write(content, source);
        var result = NativeBattleContent.CreateChecked(native);
        AssertThat(result.ProjectedSource!.RoleIds.ToArray()).IsEqual(new[] { roleId });
        AssertThat(result.Content.Players.Count).IsEqual(1);
        AssertThat(result.Content.EnemyTeams[0].Count).IsEqual(1);
    }

    [TestCase]
    public void ProjectionAbsentStaysNullAcrossOldAndCheckedSaveLoad()
    {
        var native = NativeBattleContent.Write(Data());
        AssertThat(NativeBattleContent.CreateChecked(native).ProjectedSource is null).IsTrue();
        AssertThat(NativeBattleContent.CreateCore(native).Player.RoleId).IsEqual(1);
        var explicitNull = NativeBattleContent.Write(Data(), null);
        AssertThat(explicitNull.ProjectionFormatVersion).IsEqual(-1);
        AssertThat(explicitNull.ProjectionReceiptByteLength).IsEqual(-1L);
        AssertThat(explicitNull.ProjectionNumericByteLength).IsEqual(-1L);
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/Legacy.tres";
            AssertThat(ResourceSaver.Save(native, uri)).IsEqual(Error.Ok);
            AssertThat(NativeBattleContent.LoadChecked(uri).ProjectedSource is null).IsTrue();
            AssertThat(NativeBattleContent.Load(uri).Player.RoleId).IsEqual(1);
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase("version")]
    [TestCase("kind")]
    [TestCase("snapshot")]
    [TestCase("receipt-hash")]
    [TestCase("receipt-length")]
    [TestCase("numeric-hash")]
    [TestCase("numeric-length")]
    [TestCase("files")]
    [TestCase("hashes")]
    [TestCase("lengths")]
    [TestCase("roles")]
    [TestCase("teams")]
    [TestCase("slots")]
    [TestCase("null-array")]
    [TestCase("null-string")]
    public void ProjectionAbsentRejectsEveryNonDefaultField(string field)
    {
        var native = NativeBattleContent.Write(Data());
        switch (field)
        {
            case "version": native.ProjectionFormatVersion = 0; break;
            case "kind": native.ProjectionKind = "x"; break;
            case "snapshot": native.ProjectionSnapshotKind = "x"; break;
            case "receipt-hash": native.ProjectionReceiptSha256 = "x"; break;
            case "receipt-length": native.ProjectionReceiptByteLength = 0; break;
            case "numeric-hash": native.ProjectionNumericSha256 = "x"; break;
            case "numeric-length": native.ProjectionNumericByteLength = 0; break;
            case "files": native.ProjectionInputFiles = ["x"]; break;
            case "hashes": native.ProjectionInputSha256 = ["x"]; break;
            case "lengths": native.ProjectionInputByteLengths = [0]; break;
            case "roles": native.ProjectionRoleIds = [0]; break;
            case "teams": native.ProjectionTeamIds = [0]; break;
            case "slots": native.ProjectionEnemySlots = [0]; break;
            case "null-array": native.ProjectionInputFiles = null!; break;
            case "null-string": native.ProjectionKind = null!; break;
            default: throw new ArgumentException(field);
        }
        AssertProjectionRejected(native, "ProjectionPresent");
    }

    [TestCase("half-declared", "FormatVersion")]
    [TestCase("version", "FormatVersion")]
    [TestCase("kind", "Kind")]
    [TestCase("snapshot", "SnapshotKind")]
    [TestCase("receipt-empty", "ReceiptSha256")]
    [TestCase("receipt-short", "ReceiptSha256")]
    [TestCase("receipt-upper", "ReceiptSha256")]
    [TestCase("receipt-nonhex", "ReceiptSha256")]
    [TestCase("receipt-zero", "ReceiptByteLength")]
    [TestCase("receipt-negative", "ReceiptByteLength")]
    [TestCase("numeric-empty", "NumericSha256")]
    [TestCase("numeric-short", "NumericSha256")]
    [TestCase("numeric-upper", "NumericSha256")]
    [TestCase("numeric-nonhex", "NumericSha256")]
    [TestCase("numeric-zero", "NumericByteLength")]
    [TestCase("numeric-negative", "NumericByteLength")]
    [TestCase("numeric-large", "NumericByteLength")]
    [TestCase("inputs-missing", "ModernInputs")]
    [TestCase("inputs-extra", "ModernInputs")]
    [TestCase("inputs-duplicate", "ModernInputs")]
    [TestCase("inputs-unknown", "ModernInputs")]
    [TestCase("inputs-path", "ModernInputs")]
    [TestCase("inputs-case", "ModernInputs")]
    [TestCase("inputs-order", "ModernInputs")]
    [TestCase("input-hash", "Sha256")]
    [TestCase("input-zero", "ByteLength")]
    [TestCase("input-negative", "ByteLength")]
    [TestCase("input-large", "ByteLength")]
    [TestCase("inputs-hashes-short", "ModernInputs")]
    [TestCase("inputs-lengths-short", "ModernInputs")]
    [TestCase("inputs-null", "ProjectionInputFiles")]
    [TestCase("input-row-null", "ProjectionInputFiles")]
    [TestCase("roles-empty", "RoleIds")]
    [TestCase("roles-many", "RoleIds")]
    [TestCase("roles-duplicate", "RoleIds")]
    [TestCase("roles-negative", "RoleIds")]
    [TestCase("role5", "RoleIds")]
    [TestCase("roles-order", "RoleIds")]
    [TestCase("roles-identity", "RoleIds")]
    [TestCase("teams-empty", "TeamIds")]
    [TestCase("teams-duplicate", "TeamIds")]
    [TestCase("teams-negative", "TeamIds")]
    [TestCase("teams-overflow", "TeamIds")]
    [TestCase("teams-order", "TeamIds")]
    [TestCase("teams-identity", "TeamIds")]
    [TestCase("slot-half", "EnemySlots")]
    [TestCase("slot-missing", "EnemySlots")]
    [TestCase("slot-extra", "EnemySlots")]
    [TestCase("slot-duplicate", "EnemySlots")]
    [TestCase("slot-negative", "EnemySlots")]
    [TestCase("slot-overflow", "EnemySlots")]
    [TestCase("slot-team", "EnemySlots")]
    [TestCase("slot-disposition", "EnemySlots")]
    [TestCase("loaded-zero", "EnemySlots")]
    [TestCase("loaded-FFFF", "EnemySlots")]
    [TestCase("loaded-negative", "EnemySlots")]
    [TestCase("loaded-overflow", "EnemySlots")]
    [TestCase("enemy-missing", "EnemySlots")]
    [TestCase("enemy-overflow", "EnemySlots")]
    [TestCase("enemy-negative", "EnemySlots")]
    [TestCase("compact-gap", "EnemySlots")]
    [TestCase("compact-missing", "EnemySlots")]
    [TestCase("battle-id", "EnemySlots")]
    [TestCase("battle-missing", "EnemySlots")]
    [TestCase("skip-zero", "EnemySlots")]
    [TestCase("skip-enemy", "EnemySlots")]
    [TestCase("skip-compact", "EnemySlots")]
    [TestCase("skip-battle", "EnemySlots")]
    [TestCase("all-FFFF", "EnemySlots")]
    [TestCase("three-loaded", "EnemySlots")]
    [TestCase("native-enemy-id", "EnemySlots")]
    [TestCase("native-enemy-count", "EnemySlots")]
    [TestCase("native-role-coverage", "growth")]
    [TestCase("native-role-hook", "dyingScript")]
    [TestCase("native-enemy-hook", "battleEndScript")]
    public void ProjectionSelectedRejectsMalformedMetadataOrPhysicalCapabilityThroughBothReads(string defect, string cause)
    {
        var native = NativeBattleContent.Write(ProjectionContent(), ProjectionSource());
        switch (defect)
        {
            case "half-declared": native.ProjectionFormatVersion = -1; break;
            case "version": native.ProjectionFormatVersion = 2; break;
            case "kind": native.ProjectionKind = "unknown"; break;
            case "snapshot": native.ProjectionSnapshotKind = "natural-save"; break;
            case "receipt-empty": native.ProjectionReceiptSha256 = ""; break;
            case "receipt-short": native.ProjectionReceiptSha256 = "a"; break;
            case "receipt-upper": native.ProjectionReceiptSha256 = new string('A', 64); break;
            case "receipt-nonhex": native.ProjectionReceiptSha256 = new string('g', 64); break;
            case "receipt-zero": native.ProjectionReceiptByteLength = 0; break;
            case "receipt-negative": native.ProjectionReceiptByteLength = -2; break;
            case "numeric-empty": native.ProjectionNumericSha256 = ""; break;
            case "numeric-short": native.ProjectionNumericSha256 = "a"; break;
            case "numeric-upper": native.ProjectionNumericSha256 = new string('B', 64); break;
            case "numeric-nonhex": native.ProjectionNumericSha256 = new string('x', 64); break;
            case "numeric-zero": native.ProjectionNumericByteLength = 0; break;
            case "numeric-negative": native.ProjectionNumericByteLength = -1; break;
            case "numeric-large": native.ProjectionNumericByteLength = 16777217; break;
            case "inputs-missing": native.ProjectionInputFiles = native.ProjectionInputFiles[..13]; break;
            case "inputs-extra": native.ProjectionInputFiles = [.. native.ProjectionInputFiles, "extra.json"]; break;
            case "inputs-duplicate": native.ProjectionInputFiles[1] = native.ProjectionInputFiles[0]; break;
            case "inputs-unknown": native.ProjectionInputFiles[0] = "extra.json"; break;
            case "inputs-path": native.ProjectionInputFiles[0] = "../battle-effect-index.json"; break;
            case "inputs-case": native.ProjectionInputFiles[0] = "Battle-effect-index.json"; break;
            case "inputs-order": native.ProjectionInputFiles = native.ProjectionInputFiles.Reverse().ToArray(); break;
            case "input-hash": native.ProjectionInputSha256[13] = new string('Z', 64); break;
            case "input-zero": native.ProjectionInputByteLengths[13] = 0; break;
            case "input-negative": native.ProjectionInputByteLengths[13] = -1; break;
            case "input-large": native.ProjectionInputByteLengths[13] = 67108865; break;
            case "inputs-hashes-short": native.ProjectionInputSha256 = []; break;
            case "inputs-lengths-short": native.ProjectionInputByteLengths = []; break;
            case "inputs-null": native.ProjectionInputFiles = null!; break;
            case "input-row-null": native.ProjectionInputFiles[0] = null!; break;
            case "roles-empty": native.ProjectionRoleIds = []; break;
            case "roles-many": native.ProjectionRoleIds = [4, 0, 1, 2]; break;
            case "roles-duplicate": native.ProjectionRoleIds = [4, 4]; break;
            case "roles-negative": native.ProjectionRoleIds = [-1, 0]; break;
            case "role5": native.ProjectionRoleIds = [5, 0]; break;
            case "roles-order": native.ProjectionRoleIds = [0, 4]; break;
            case "roles-identity": native.ProjectionRoleIds = [3, 0]; break;
            case "teams-empty": native.ProjectionTeamIds = []; break;
            case "teams-duplicate": native.ProjectionTeamIds = [65535, 65535]; break;
            case "teams-negative": native.ProjectionTeamIds = [-1, 0]; break;
            case "teams-overflow": native.ProjectionTeamIds = [65536, 0]; break;
            case "teams-order": native.Teams = native.Teams.Reverse().ToArray(); break;
            case "teams-identity": native.Teams[0].TeamId = 65534; break;
            case "slot-half": native.ProjectionEnemySlots = native.ProjectionEnemySlots[..^1]; break;
            case "slot-missing": native.ProjectionEnemySlots = native.ProjectionEnemySlots[..^7]; break;
            case "slot-extra": native.ProjectionEnemySlots = [.. native.ProjectionEnemySlots, 0, 0, 0, -1, -1, -1, 0]; break;
            case "slot-duplicate": native.ProjectionEnemySlots[8] = 0; break;
            case "slot-negative": native.ProjectionEnemySlots[1] = -1; break;
            case "slot-overflow": native.ProjectionEnemySlots[29] = 5; break;
            case "slot-team": native.ProjectionEnemySlots[0] = 0; break;
            case "slot-disposition": native.ProjectionEnemySlots[6] = 2; break;
            case "loaded-zero": native.ProjectionEnemySlots[2] = 0; break;
            case "loaded-FFFF": native.ProjectionEnemySlots[2] = 65535; break;
            case "loaded-negative": native.ProjectionEnemySlots[2] = -1; break;
            case "loaded-overflow": native.ProjectionEnemySlots[2] = 65536; break;
            case "enemy-missing": native.ProjectionEnemySlots[3] = -1; break;
            case "enemy-overflow": native.ProjectionEnemySlots[3] = 65536; break;
            case "enemy-negative": native.ProjectionEnemySlots[3] = -2; break;
            case "compact-gap": native.ProjectionEnemySlots[18] = 2; break;
            case "compact-missing": native.ProjectionEnemySlots[4] = -1; break;
            case "battle-id": native.ProjectionEnemySlots[5] = 2; break;
            case "battle-missing": native.ProjectionEnemySlots[5] = -1; break;
            case "skip-zero": native.ProjectionEnemySlots[9] = 0; break;
            case "skip-enemy": native.ProjectionEnemySlots[10] = 0; break;
            case "skip-compact": native.ProjectionEnemySlots[11] = 0; break;
            case "skip-battle": native.ProjectionEnemySlots[12] = 0; break;
            case "all-FFFF":
                native.ProjectionEnemySlots[2] = 65535; native.ProjectionEnemySlots[3] = -1;
                native.ProjectionEnemySlots[4] = -1; native.ProjectionEnemySlots[5] = -1; native.ProjectionEnemySlots[6] = 0;
                native.ProjectionEnemySlots[16] = 65535; native.ProjectionEnemySlots[17] = -1;
                native.ProjectionEnemySlots[18] = -1; native.ProjectionEnemySlots[19] = -1; native.ProjectionEnemySlots[20] = 0; break;
            case "three-loaded":
                native.ProjectionEnemySlots[30] = 97; native.ProjectionEnemySlots[31] = 0;
                native.ProjectionEnemySlots[32] = 2; native.ProjectionEnemySlots[33] = 3; native.ProjectionEnemySlots[34] = 1; break;
            case "native-enemy-id": native.Teams[0].Enemies[0].Id = 7; break;
            case "native-enemy-count": native.Teams[0].Enemies = [native.Teams[0].Enemies[0]]; break;
            case "native-role-coverage": native.Growth = native.Growth[..1]; break;
            case "native-role-hook": native.Players[1].DyingScript = 7; break;
            case "native-enemy-hook": native.Teams[1].Enemies[1].BattleEndScript = 7; break;
            default: throw new ArgumentException(defect);
        }
        AssertProjectionRejected(native, cause);
    }

    [TestCase]
    public void ProjectionWriterRejectsMismatchedSelectionBeforePublishingResource()
    {
        InvalidDataException? error = null;
        try { NativeBattleContent.Write(Data(), ProjectionSource()); }
        catch (InvalidDataException caught) { error = caught; }
        AssertThat(error is not null).IsTrue();
        AssertThat(error!.Message.Contains("RoleIds", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase]
    public void ProjectionAcceptsThreeOrderedRolesMatchingThreePlayerContent()
    {
        // battle.h MAX_PLAYERS_IN_PARTY: the projection receipt accepts a third ordered role;
        // enemy slots follow the outer 1..5 loaded-slot domain migrated by #210.
        var data = Data();
        var content = new TriggerBattleContent(
            [data.InitialRole with { RoleId = 4 }, data.InitialRole with { RoleId = 0 }, data.InitialRole with { RoleId = 1 }],
            [data.Player with { RoleId = 4 }, data.Player with { RoleId = 0 }, data.Player with { RoleId = 1 }],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = data.Growth, [0] = data.Growth, [1] = data.Growth },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> {
                [65535] = [data.Teams[18] with { Id = 1 }, data.Teams[18] with { Id = 2 }],
                [0] = [data.Teams[18] with { Id = 1 }, data.Teams[18] with { Id = 2 }] });
        var native = NativeBattleContent.Write(content,
            ProjectionSource(ProjectionInputs(), [4, 0, 1], [65535, 0], ProjectionSlots()));
        var checkedResult = NativeBattleContent.CreateChecked(native, "three-role-projection.tres");
        AssertThat(checkedResult.ProjectedSource!.RoleIds.ToArray()).IsEqual(new[] { 4, 0, 1 });
        AssertThat(checkedResult.Content.Players.Select(player => player.RoleId).ToArray()).IsEqual(new[] { 4, 0, 1 });
        var coreResult = NativeBattleContent.CreateCore(native, "three-role-projection.tres");
        AssertThat(coreResult.Players.Select(player => player.RoleId).ToArray()).IsEqual(new[] { 4, 0, 1 });
    }

    [TestCase]
    public void FiveLoadedSlotsRoundtripOnTheNonProjectedNativeChain()
    {
        // #210: the non-projected native chain migrates with Core to the 1..5 loaded-slot
        // domain; repeated enemy definition 7 stays five independent slots (per-slot HP).
        var data = Data();
        var enemies = Enumerable.Range(0, 5).Select(i => data.Teams[18] with { Id = 7, Hp = 43 + i }).ToArray();
        var content = new TriggerBattleContent([data.InitialRole], [data.Player],
            new Dictionary<int, ClassicBattleGrowthData> { [data.Player.RoleId] = data.Growth },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = enemies });
        var native = NativeBattleContent.Write(content);
        var checkedResult = NativeBattleContent.CreateChecked(native, "five-slot-native.tres");
        AssertThat(checkedResult.ProjectedSource is null).IsTrue();
        AssertThat(checkedResult.Content.EnemyTeams[18].Select(enemy => enemy.Id).ToArray()).IsEqual(new[] { 7, 7, 7, 7, 7 });
        AssertThat(checkedResult.Content.EnemyTeams[18].Select(enemy => enemy.Hp).ToArray()).IsEqual(new[] { 43, 44, 45, 46, 47 });
    }

    [TestCase]
    public void EmptyEnemySlotsRoundtripThroughNativeWriteSaveLoadAndCreateCore()
    {
        // #141 (T13c): PAL_StartBattle's zero source row keeps a real runtime slot (battle.c:1617-1717).
        // The native transport carries the typed flag symmetrically; first/middle/last empty slots
        // keep slot order while loaded neighbours keep their identity, HP and rewards.
        var data = Data();
        ClassicBattleEnemy Empty() => new(0, 0, 0, 0, 0, 0, 0) { Statuses = new int[9], Poisons = [0], IsEmpty = true };
        var content = new TriggerBattleContent([data.InitialRole], [data.Player],
            new Dictionary<int, ClassicBattleGrowthData> { [data.Player.RoleId] = data.Growth },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> {
                [18] = [Empty(), data.Teams[18] with { Id = 2, Hp = 44 }, Empty(), data.Teams[18] with { Id = 4, Hp = 45 }, Empty()] });
        InvalidDataException? rejected = null;
        PalBattleContent? native = null;
        try { native = NativeBattleContent.Write(content); }
        catch (InvalidDataException error) { rejected = error; }
        if (native is null)
            throw new InvalidDataException("T13c native battle content must round-trip #140 empty enemy slots instead of rejecting them: " + rejected!.Message, rejected);
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/EmptySlots.tres";
            AssertThat(ResourceSaver.Save(native, uri)).IsEqual(Error.Ok);
            var loaded = NativeBattleContent.LoadChecked(uri);
            var team = loaded.Content.EnemyTeams[18];
            AssertThat(team.Select(enemy => enemy.IsEmpty).ToArray()).IsEqual(new[] { true, false, true, false, true });
            AssertThat(team.Select(enemy => enemy.Id).ToArray()).IsEqual(new[] { 0, 2, 0, 4, 0 });
            AssertThat(team.Select(enemy => enemy.Hp).ToArray()).IsEqual(new[] { 0, 44, 0, 45, 0 });
            // The flag survives transport: no loaded enemy turns empty and no empty slot degrades to a bad id.
            AssertThat(NativeBattleContent.CreateCore(native).EnemyTeams[18].Select(enemy => (enemy.Id, enemy.IsEmpty)).ToArray())
                .IsEqual(new[] { (0, true), (2, false), (0, true), (4, false), (0, true) });
            AssertThat(NativeBattleContent.LoadChecked(uri).Content.EnemyTeams[18].Select(enemy => enemy.IsEmpty).ToArray())
                .IsEqual(new[] { true, false, true, false, true });
            // The typed export itself is symmetric: the flag neither drops out of the saved resource
            // nor turns a loaded neighbour empty.
            var saved = ResourceLoader.Load<PalBattleContent>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            AssertThat(saved.Teams[0].Enemies.Select(enemy => enemy.IsEmpty).ToArray()).IsEqual(new[] { true, false, true, false, true });
            AssertThat(saved.Teams[0].Enemies[1].Id).IsEqual(2);
            AssertThat(saved.Teams[0].Enemies[3].Hp).IsEqual(45);
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase]
    public void ProjectionEmptyZeroRowsTransportMixedRuntimeSlots()
    {
        // #141 (T13c): empty-0 receipt rows ride the native seven-word transport and bind the
        // numeric mixed runtime slots in order; loaded battle ids stay runtime slot + 1 (#210/#140).
        var native = NativeBattleContent.Write(MixedEmptyContent(), MixedEmptySource());
        var checkedResult = NativeBattleContent.CreateChecked(native, "empty-zero-projection.tres");
        var slots = checkedResult.ProjectedSource!.EnemySlots;
        AssertThat(string.Join("|", slots.Select(x => $"{x.TeamId},{x.SourceSlot},{x.ObjectId},{x.Disposition},{x.EnemyId},{x.CompactSlot},{x.BattleId}")))
            .IsEqual("65535,0,0,empty-0,,,|65535,1,97,loaded,0,1,2|65535,2,0,empty-0,,,|65535,3,97,loaded,0,3,4|65535,4,0,empty-0,,,");
        AssertThat(checkedResult.Content.EnemyTeams[65535].Select(enemy => (enemy.Id, enemy.IsEmpty)).ToArray())
            .IsEqual(new[] { (0, true), (2, false), (0, true), (4, false), (0, true) });
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/EmptyZeroProjection.tres";
            AssertThat(ResourceSaver.Save(native, uri)).IsEqual(Error.Ok);
            AssertThat(NativeBattleContent.LoadChecked(uri).ProjectedSource!.EnemySlots.Select(row => row.Disposition).ToArray())
                .IsEqual(new[] { "empty-0", "loaded", "empty-0", "loaded", "empty-0" });
            AssertThat(NativeBattleContent.Load(uri).EnemyTeams[65535].Select(enemy => enemy.IsEmpty).ToArray())
                .IsEqual(new[] { true, false, true, false, true });
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase("row-loaded-where-empty")]
    [TestCase("row-empty-where-loaded")]
    [TestCase("empty-object-id")]
    [TestCase("empty-extra-enemy")]
    [TestCase("loaded-battle-mismatch")]
    [TestCase("content-dense")]
    public void ProjectionEmptyZeroRowsRejectMisalignedOrMalformedRows(string defect)
    {
        // #141: the two empty kinds never merge or swap slots: structural row spelling and the
        // per-slot numeric binding are both rejected with the EnemySlots diagnostics.
        var native = NativeBattleContent.Write(MixedEmptyContent(), MixedEmptySource());
        switch (defect)
        {
            case "row-loaded-where-empty":
                native.ProjectionEnemySlots[2] = 97; native.ProjectionEnemySlots[3] = 0;
                native.ProjectionEnemySlots[4] = 0; native.ProjectionEnemySlots[5] = 1; native.ProjectionEnemySlots[6] = 1;
                break;
            case "row-empty-where-loaded":
                native.ProjectionEnemySlots[9] = 0; native.ProjectionEnemySlots[10] = -1;
                native.ProjectionEnemySlots[11] = -1; native.ProjectionEnemySlots[12] = -1; native.ProjectionEnemySlots[13] = 2;
                break;
            case "empty-object-id":
                native.ProjectionEnemySlots[16] = 7;
                break;
            case "empty-extra-enemy":
                native.ProjectionEnemySlots[3] = 0;
                break;
            case "loaded-battle-mismatch":
                native.ProjectionEnemySlots[26] = 5;
                break;
            case "content-dense":
                native.Teams[0].Enemies = [native.Teams[0].Enemies[1], native.Teams[0].Enemies[3]];
                break;
            default: throw new ArgumentException(defect);
        }
        AssertProjectionRejected(native, "EnemySlots");
    }

    private static TriggerBattleContent MixedEmptyContent()
    {
        var data = Data();
        ClassicBattleEnemy Empty() => new(0, 0, 0, 0, 0, 0, 0) { Statuses = new int[9], Poisons = [0], IsEmpty = true };
        return new TriggerBattleContent([data.InitialRole with { RoleId = 4 }], [data.Player with { RoleId = 4 }],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = data.Growth },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> {
                [65535] = [Empty(), data.Teams[18] with { Id = 2 }, Empty(), data.Teams[18] with { Id = 4 }, Empty()] });
    }

    private static BattleProjectionSourceInfo MixedEmptySource() => ProjectionSource(ProjectionInputs(), [4], [65535], [
        new(65535, 0, 0, "empty-0"), new(65535, 1, 97, "loaded", 0, 1, 2), new(65535, 2, 0, "empty-0"),
        new(65535, 3, 97, "loaded", 0, 3, 4), new(65535, 4, 0, "empty-0")]);

    [TestCase]
    public void ProjectionAcceptsFiveLoadedSlotsPerTeam()
    {
        // #210: projection slot rows migrate with the native chain to the 1..5 loaded domain;
        // compact identity stays slot-based, never merged by objectId or enemyId.
        var data = Data();
        var enemies = Enumerable.Range(1, 5).Select(i => data.Teams[18] with { Id = i }).ToArray();
        var content = new TriggerBattleContent(
            [data.InitialRole with { RoleId = 4 }, data.InitialRole with { RoleId = 0 }],
            [data.Player with { RoleId = 4 }, data.Player with { RoleId = 0 }],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = data.Growth, [0] = data.Growth },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> {
                [65535] = enemies,
                [0] = enemies.Select(enemy => enemy with { }).ToArray() });
        BattleProjectionEnemySlot[] Slots(int teamId) => Enumerable.Range(0, 5)
            .Select(slot => new BattleProjectionEnemySlot(teamId, slot, 97, "loaded", 0, slot, slot + 1)).ToArray();
        var native = NativeBattleContent.Write(content,
            ProjectionSource(ProjectionInputs(), [4, 0], [65535, 0], [.. Slots(65535), .. Slots(0)]));
        var checkedResult = NativeBattleContent.CreateChecked(native, "five-slot-projection.tres");
        var source = checkedResult.ProjectedSource!;
        AssertThat(string.Join("|", source.EnemySlots.Select(x => $"{x.TeamId},{x.SourceSlot},{x.ObjectId},{x.Disposition},{x.EnemyId},{x.CompactSlot},{x.BattleId}")))
            .IsEqual("65535,0,97,loaded,0,0,1|65535,1,97,loaded,0,1,2|65535,2,97,loaded,0,2,3|65535,3,97,loaded,0,3,4|65535,4,97,loaded,0,4,5"
                + "|0,0,97,loaded,0,0,1|0,1,97,loaded,0,1,2|0,2,97,loaded,0,2,3|0,3,97,loaded,0,3,4|0,4,97,loaded,0,4,5");
        AssertThat(checkedResult.Content.EnemyTeams[65535].Select(enemy => enemy.Id).ToArray()).IsEqual(new[] { 1, 2, 3, 4, 5 });
        AssertThat(checkedResult.Content.EnemyTeams[0].Select(enemy => enemy.Id).ToArray()).IsEqual(new[] { 1, 2, 3, 4, 5 });
    }

    [TestCase]
    public void ProjectionBadSavedResourceCannotBypassLegacyLoad()
    {
        var native = NativeBattleContent.Write(ProjectionContent(), ProjectionSource());
        native.ProjectionNumericByteLength = 0;
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/BadProjection.tres";
            AssertThat(ResourceSaver.Save(native, uri)).IsEqual(Error.Ok);
            foreach (Action read in new Action[] { () => NativeBattleContent.Load(uri), () => NativeBattleContent.LoadChecked(uri) })
            {
                InvalidDataException? error = null;
                try { read(); } catch (InvalidDataException caught) { error = caught; }
                AssertThat(error is not null).IsTrue();
                AssertThat(error!.Message.Contains(uri, StringComparison.Ordinal)).IsTrue();
                AssertThat(error.Message.Contains("NumericByteLength", StringComparison.Ordinal)).IsTrue();
            }
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    private static void AssertProjectionRejected(PalBattleContent native, string cause)
    {
        foreach (Action read in new Action[] { () => NativeBattleContent.CreateCore(native, "selected-projection.tres"),
            () => NativeBattleContent.CreateChecked(native, "selected-projection.tres") })
        {
            InvalidDataException? error = null;
            try { read(); } catch (InvalidDataException caught) { error = caught; }
            AssertThat(error is not null).OverrideFailureMessage("Projection must reject " + cause).IsTrue();
            AssertThat(error!.Message.Contains("selected-projection.tres", StringComparison.Ordinal)).IsTrue();
            AssertThat(error.Message.Contains(cause, StringComparison.OrdinalIgnoreCase)).OverrideFailureMessage(error.Message).IsTrue();
        }
    }

    private static void AssertReadOnly<T>(IReadOnlyList<T> values, T replacement)
    {
        AssertThat(values is T[]).IsFalse();
        var list = (IList<T>)values;
        AssertThat(list.IsReadOnly).IsTrue();
        bool rejected = false;
        try { list[0] = replacement; } catch (NotSupportedException) { rejected = true; }
        AssertThat(rejected).IsTrue();
    }

    private static void AssertProjection(CheckedNativeBattleContent result)
    {
        var source = result.ProjectedSource!;
        AssertThat(source is not null).IsTrue();
        AssertThat(source!.FormatVersion).IsEqual(1);
        AssertThat(source.Kind).IsEqual("m5-base-table-physical-projection");
        AssertThat(source.SnapshotKind).IsEqual("independent-base-table-context-not-natural-save");
        AssertThat(source.InputTrust).IsEqual("caller-verified-upstream; declarations-and-byte-identities-not-independent-authentication");
        AssertThat(source.ReceiptSha256).IsEqual(new string('a', 64));
        AssertThat(source.ReceiptByteLength).IsEqual(long.MaxValue);
        AssertThat(source.NumericSha256).IsEqual(new string('b', 64));
        AssertThat(source.NumericByteLength).IsEqual(16777216L);
        AssertThat(source.RoleIds.ToArray()).IsEqual(new[] { 4, 0 });
        AssertThat(source.TeamIds.ToArray()).IsEqual(new[] { 65535, 0 });
        AssertThat(string.Join("|", source.ModernInputs.Select(x => x.File))).IsEqual("battle-effect-index.json|battle-field.json|enemy-pos.json|enemy-team.json|enemy.json|event-object.json|index.json|level-up-exp.json|level-up-magic.json|magic.json|object.json|player-roles.json|scene.json|store.json");
        AssertThat(source.ModernInputs.Select(x => x.Sha256).ToArray()).IsEqual(new[] { new string('c', 64), new string('d', 64), new string('e', 64), new string('f', 64),
            new string('0', 64), new string('1', 64), new string('2', 64), new string('3', 64), new string('4', 64), new string('5', 64),
            new string('6', 64), new string('7', 64), new string('8', 64), new string('9', 64) });
        AssertThat(source.ModernInputs.Select(x => x.ByteLength).ToArray()).IsEqual(new long[] { 1, 102, 103, 104, 105, 106, 107, 108, 109, 110, 111, 112, 113, 67108864 });
        AssertThat(string.Join("|", source.EnemySlots.Select(x => $"{x.TeamId},{x.SourceSlot},{x.ObjectId},{x.Disposition},{x.EnemyId},{x.CompactSlot},{x.BattleId}")))
            .IsEqual("65535,0,97,loaded,0,0,1|65535,1,65535,skip-FFFF,,,|65535,2,97,loaded,0,1,2|65535,3,65535,skip-FFFF,,,|65535,4,65535,skip-FFFF,,,|0,0,65535,skip-FFFF,,,|0,1,65534,loaded,65535,0,1|0,2,1,loaded,0,1,2|0,3,65535,skip-FFFF,,,|0,4,65535,skip-FFFF,,,");
        AssertThat(result.Content.Players.Select(p => p.RoleId).ToArray()).IsEqual(new[] { 4, 0 });
        AssertThat(result.Content.Players[0].Attack).IsEqual(40);
        AssertThat(result.Content.EnemyTeams.Keys.ToArray()).IsEqual(new[] { 65535, 0 });
        AssertThat(result.Content.EnemyTeams[65535].Select(e => e.Id).ToArray()).IsEqual(new[] { 1, 2 });
    }

    private static TriggerBattleContent ProjectionContent()
    {
        var data = Data();
        return new([data.InitialRole with { RoleId = 4 }, data.InitialRole with { RoleId = 0 }],
            [data.Player with { RoleId = 4 }, data.Player with { RoleId = 0 }],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = data.Growth, [0] = data.Growth },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> {
                [65535] = [data.Teams[18] with { Id = 1 }, data.Teams[18] with { Id = 2 }],
                [0] = [data.Teams[18] with { Id = 1 }, data.Teams[18] with { Id = 2 }] });
    }

    private static BattleProjectionModernInput[] ProjectionInputs() => [
        new("battle-effect-index.json", new string('c', 64), 1), new("battle-field.json", new string('d', 64), 102),
        new("enemy-pos.json", new string('e', 64), 103), new("enemy-team.json", new string('f', 64), 104),
        new("enemy.json", new string('0', 64), 105), new("event-object.json", new string('1', 64), 106),
        new("index.json", new string('2', 64), 107), new("level-up-exp.json", new string('3', 64), 108),
        new("level-up-magic.json", new string('4', 64), 109), new("magic.json", new string('5', 64), 110),
        new("object.json", new string('6', 64), 111), new("player-roles.json", new string('7', 64), 112),
        new("scene.json", new string('8', 64), 113), new("store.json", new string('9', 64), 67108864)];

    private static BattleProjectionEnemySlot[] ProjectionSlots() => [
        new(65535, 0, 97, "loaded", 0, 0, 1), new(65535, 1, 65535, "skip-FFFF"), new(65535, 2, 97, "loaded", 0, 1, 2),
        new(65535, 3, 65535, "skip-FFFF"), new(65535, 4, 65535, "skip-FFFF"), new(0, 0, 65535, "skip-FFFF"),
        new(0, 1, 65534, "loaded", 65535, 0, 1), new(0, 2, 1, "loaded", 0, 1, 2),
        new(0, 3, 65535, "skip-FFFF"), new(0, 4, 65535, "skip-FFFF")];

    private static BattleProjectionSourceInfo ProjectionSource() => ProjectionSource(ProjectionInputs(), [4, 0], [65535, 0], ProjectionSlots());
    private static BattleProjectionSourceInfo ProjectionSource(BattleProjectionModernInput[] inputs, int[] roles, int[] teams, BattleProjectionEnemySlot[] slots) =>
        new(1, "m5-base-table-physical-projection", "independent-base-table-context-not-natural-save", new string('a', 64), long.MaxValue,
            new string('b', 64), 16777216, inputs, roles, teams, slots);

    [TestCase(321, 654)]
    [TestCase(0, 65535)]
    [TestCase(65535, 0)]
    [TestCase(0, 0)]
    public void PlayerPanelsSurviveNativeReloadAndFeedPublicBossFlee(int magicPower, int fleeRate)
    {
        var data = DataJson();
        data["players"]![0]!["magicPower"] = magicPower;
        data["players"]![0]!["fleeRate"] = fleeRate;
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/Panels.tres";
            var native = NativeBattleContent.Write(ModernBattleContent.Parse(data.ToJsonString()));
            if (magicPower == 0 && fleeRate == 0)
            {
                // Save non-default sentinels so the legacy fixture must actually remove both exports.
                native.Players[0].MagicPower = 321;
                native.Players[0].FleeRate = 654;
            }
            AssertThat(ResourceSaver.Save(native, uri)).IsEqual(Error.Ok);
            if (magicPower == 0 && fleeRate == 0)
            {
                // Only the PalBattlePlayer sub-resource predates these exports, not Hidden.MagicPower.
                string path = ProjectSettings.GlobalizePath(uri);
                string[] lines = File.ReadAllLines(path);
                string declaration = lines.Single(line => line.StartsWith("[ext_resource ", StringComparison.Ordinal)
                    && line.Contains("path=\"res://Scripts/Resources/PalBattlePlayer.cs\"", StringComparison.Ordinal));
                string scriptId = declaration.Split(" id=\"", StringSplitOptions.None)[1].Split('"')[0];
                int scriptLine = Array.IndexOf(lines, "script = ExtResource(\"" + scriptId + "\")");
                AssertThat(scriptLine >= 0).IsTrue();
                int start = Array.FindLastIndex(lines, scriptLine, line => line.StartsWith("[sub_resource ", StringComparison.Ordinal));
                int end = Array.FindIndex(lines, scriptLine + 1, line => line.StartsWith("[", StringComparison.Ordinal));
                AssertThat(start >= 0 && end > scriptLine).IsTrue();
                string[] legacy = lines.Where((line, index) => index < start || index >= end
                    || (!line.StartsWith("MagicPower =", StringComparison.Ordinal) && !line.StartsWith("FleeRate =", StringComparison.Ordinal))).ToArray();
                AssertThat(lines.Length - legacy.Length).IsEqual(2);
                File.WriteAllLines(path, legacy);
            }
            var loaded = NativeBattleContent.Load(uri);
            AssertThat(loaded.Player.MagicPower).IsEqual(magicPower);
            AssertThat(loaded.Player.FleeRate).IsEqual(fleeRate);
            // Same native reload -> caller-owned Classic/ForBattleScript exact rule.
            // Keep the original fake's zero draw and all original boss-flee fields.
            var ruleRandom = new BattleRandom();
            var rule = NativeConsumerRule(loaded, ruleRandom);
            rule.Battle.SelectFlee(0);
            AssertThat(rule.Battle.ResolveNextAction()).IsTrue();
            AssertThat(rule.Battle.Current.Combat.LastFleeAttempt)
                .IsEqual(new ClassicBattleFleeAttempt(1, 0, 1, fleeRate, 24, 0, false));
            AssertThat(rule.Battle.Completion is null).IsTrue();

            // Actual formal boss input; arithmetic candidate state: two queue draws,
            // third LCG state80000000 -> raw0. Not a fake Original or a claimed test run.
            const uint originalState = 0xEF6DC5FB;
            using var random = OriginalBattleRandom.FromState(originalState);
            var formal = NativeConsumerFormal(loaded, random);
            Guid source = Guid.NewGuid();
            formal.Script.Start("shared", "npc", 28, source);
            var request = formal.Script.PendingBattle!;
            var battle = request.Session;
            string parked = AssertNativeConsumerEntry(loaded, formal.Script, formal.Owner, random, originalState, source, request);
            var originals = formal.Owner.Roles.ToDictionary(pair => pair.Key, pair => pair.Value);
            string fixedInput = request.Data.ExportJson();
            AssertNativeConsumerRejected(formal.Script, request,
                () => AssertThat(formal.Script.AcknowledgeBattle(request.Id, null)).IsFalse());
            battle.SelectFlee(0);
            AssertThat(battle.PendingPause is null).IsTrue();
            AssertThat(battle.Advance()).IsTrue();
            // draw0 still fails for a boss, including the fleeRate0 cases.
            AssertThat(battle.Current.LastFleeAttempt)
                .IsEqual(new ClassicBattleFleeAttempt(1, 0, 1, fleeRate, 24, 0, false));
            AssertThat(battle.Result is null && battle.PendingPause is null).IsTrue();
            AssertThat(battle.Current.Phase).IsEqual(ClassicBattlePhase.Resolving);
            AssertNativeConsumerParked(formal.Script, formal.Owner, request, parked, originals);
            AssertThat(request.Data.ExportJson()).IsEqual(fixedInput);
            AssertThat(NativeBattleContent.Load(uri).Player.MagicPower).IsEqual(magicPower);
            AssertThat(NativeBattleContent.Load(uri).Player.FleeRate).IsEqual(fleeRate);
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase]
    public void PartyNativeRoundtripRetainsRoleKeysSlotsAndRealOwnedCompletion()
    {
        var initial = Data();
        var content = new TriggerBattleContent([initial.InitialRole, initial.InitialRole with { RoleId = 4, Hp = 80 }],
            [initial.Player with { RoleId = 4, Hp = 80 }, initial.Player],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = initial.Growth, [initial.Player.RoleId] = initial.Growth },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [initial.Teams[18], initial.Teams[18]] });
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/Party.tres";
            AssertThat(ResourceSaver.Save(NativeBattleContent.Write(content), uri)).IsEqual(Error.Ok);
            var loaded = NativeBattleContent.Load(uri);
            AssertThat(loaded.Players.Select(x => x.RoleId).ToArray()).IsEqual(new[] { 4, initial.Player.RoleId });
            AssertThat(loaded.EnemyTeams[18].Select(x => x.Id).ToArray()).IsEqual(new[] { 7, 7 });
            AssertThat(loaded.InitialRoles[4].Hp).IsEqual(80);
            var ruleRandom = new BattleRandom();
            var rule = NativeConsumerRule(loaded, ruleRandom);
            for (int i = 0; i < 100 && rule.Battle.Completion is null; i++)
                if (rule.Battle.Current.Combat.SelectingPlayerIndex is int party)
                    rule.Battle.SelectAttack(party, rule.Battle.Current.Combat.Enemies.First(enemy => enemy.Hp > 0).Slot);
                else
                {
                    AssertThat(rule.Script.PendingBattleHook is null && rule.Battle.PendingBattleEndScript is null).IsTrue();
                    AssertThat(rule.Battle.ResolveNextAction()).IsTrue();
                }
            AssertThat(rule.Battle.Completion is not null).IsTrue();
            AssertThat(rule.Battle.Current.Combat.Phase).IsEqual(ClassicBattlePhase.Won);
            AssertThat(rule.Battle.Current.Roles[4].Hp).IsEqual(115);
            AssertThat(rule.Battle.Current.Roles[initial.Player.RoleId].Hp).IsEqual(125);
            AssertThat(rule.Battle.OwnsCompletion(rule.Battle.Completion)).IsTrue();
            AssertThat(rule.Owner.Roles[4].Hp).IsEqual(80);
            AssertThat(rule.Owner.Roles[initial.Player.RoleId].Hp).IsEqual(100);

            const uint originalState = 0x12345678;
            using var random = OriginalBattleRandom.FromState(originalState);
            var formal = NativeConsumerFormal(loaded, random);
            Guid source = Guid.NewGuid();
            formal.Script.Start("shared", "npc", 28, source);
            var request = formal.Script.PendingBattle!;
            var battle = request.Session;
            string parked = AssertNativeConsumerEntry(loaded, formal.Script, formal.Owner, random, originalState, source, request);
            var originals = formal.Owner.Roles.ToDictionary(pair => pair.Key, pair => pair.Value);
            AssertThat(battle.Current.Players.Select(player => player.RoleId).ToArray()).IsEqual(new[] { 4, initial.Player.RoleId });
            AssertThat(battle.Current.Enemies.Select(enemy => enemy.Slot).ToArray()).IsEqual(new[] { 0, 1 });
            AssertThat(battle.Current.Enemies.Select(enemy => enemy.Id).ToArray()).IsEqual(new[] { 7, 7 });
            for (int i = 0; i < 100 && battle.Result is null; i++)
            {
                AssertNativeConsumerParked(formal.Script, formal.Owner, request, parked, originals);
                AssertThat(battle.PendingPause is null).IsTrue();
                if (battle.Current.SelectingPlayerIndex is int party)
                    battle.SelectAttack(party, battle.Current.Enemies.First(enemy => enemy.Hp > 0).Slot);
                else AssertThat(battle.Advance()).IsTrue();
            }
            AssertThat(battle.Result is not null).IsTrue();
            AssertThat(battle.Result!.Outcome).IsEqual(ClassicBattlePhase.Won);
            AssertThat(battle.State.Roles.Single(role => role.RoleId == 4).Hp).IsEqual(115);
            AssertThat(battle.State.Roles.Single(role => role.RoleId == initial.Player.RoleId).Hp).IsEqual(125);
            AssertNativeConsumerOwnedOnce(formal.Script, formal.Owner, random, request, parked, originals, source);
            AssertThat(formal.Owner.Roles[4].Hp).IsEqual(115);
            AssertThat(formal.Owner.Roles[initial.Player.RoleId].Hp).IsEqual(125);
            AssertThat(((IList<ClassicBattleEnemy>)loaded.EnemyTeams[18]).IsReadOnly).IsTrue();
            AssertThat(NativeBattleContent.Load(uri).InitialRoles[4].Hp).IsEqual(80);
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase]
    public void NameObjectIdZeroSurvivesNativeRoundtrip()
    {
        var initial = Data();
        var content = new TriggerBattleContent([initial.InitialRole with { RoleId = 4 }, initial.InitialRole],
            [initial.Player with { RoleId = 4, NameObjectId = 0, DyingScript = 123, FriendDeathScript = 456 },
                initial.Player with { NameObjectId = 0, DyingScript = 123, FriendDeathScript = 456 }],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = initial.Growth, [1] = initial.Growth },
            initial.EnemyTeams);
        AssertNameNativeRoundtrip(content, 0, 0);
    }

    [TestCase]
    public void NameObjectId65535SurvivesNativeRoundtrip()
    {
        var initial = Data();
        var content = new TriggerBattleContent([initial.InitialRole with { RoleId = 4 }, initial.InitialRole],
            [initial.Player with { RoleId = 4, NameObjectId = 65535, DyingScript = 123, FriendDeathScript = 456 },
                initial.Player with { NameObjectId = 65535, DyingScript = 123, FriendDeathScript = 456 }],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = initial.Growth, [1] = initial.Growth },
            initial.EnemyTeams);
        AssertNameNativeRoundtrip(content, 65535, 65535);
    }

    [TestCase("alias")]
    [TestCase("distinct-extremes")]
    [TestCase("distinct")]
    public void NameObjectAliasesAndDistinctNamesSurviveNativeRoundtrip(string kind)
    {
        var (first, second) = kind switch
        {
            "alias" => (37, 37),
            "distinct-extremes" => (0, 65535),
            "distinct" => (36, 37),
            _ => throw new ArgumentException(nameof(kind))
        };
        var initial = Data();
        var content = new TriggerBattleContent([initial.InitialRole with { RoleId = 4 }, initial.InitialRole],
            [initial.Player with { RoleId = 4, NameObjectId = first, DyingScript = 123, FriendDeathScript = 456 },
                initial.Player with { NameObjectId = second, DyingScript = 123, FriendDeathScript = 456 }],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = initial.Growth, [1] = initial.Growth },
            initial.EnemyTeams);
        AssertNameNativeRoundtrip(content, first, second);
    }

    [TestCase]
    public void NameObjectNativeCanonicalValueRejects()
    {
        var native = NativeBattleContent.Write(Data());
        AssertThat(native.Players[0].HasNameObjectId).IsFalse();
        AssertThat(native.Players[0].NameObjectId).IsEqual(0);
        native.Players[0].NameObjectId = 7;
        AssertNameNativeRejection(native, "Player.NameObjectId", "HasNameObjectId");
    }

    [TestCase(-1)]
    [TestCase(65536)]
    public void NameObjectNativeWordValueRejects(int value)
    {
        var native = NativeBattleContent.Write(Data());
        native.Players[0].HasNameObjectId = true;
        native.Players[0].NameObjectId = value;
        AssertNameNativeRejection(native, "players[0].nameObjectId", "0..65535");
    }

    [TestCase(0)]
    [TestCase(1)]
    public void NameObjectNativePartialMappingRejects(int mappedIndex)
    {
        var initial = Data();
        var content = new TriggerBattleContent([initial.InitialRole with { RoleId = 4 }, initial.InitialRole],
            [initial.Player with { RoleId = 4 }, initial.Player],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = initial.Growth, [1] = initial.Growth },
            initial.EnemyTeams);
        var native = NativeBattleContent.Write(content);
        native.Players[mappedIndex].HasNameObjectId = true;
        native.Players[mappedIndex].NameObjectId = 37;
        AssertNameNativeRejection(native, "players", "nameObjectId", "declared together");
    }

    [TestCase("dying-forward")]
    [TestCase("dying-reverse")]
    [TestCase("friend-forward")]
    [TestCase("friend-reverse")]
    public void NameObjectNativeConflictingSeedsRejects(string kind)
    {
        var initial = Data();
        var content = new TriggerBattleContent([initial.InitialRole with { RoleId = 4 }, initial.InitialRole],
            [initial.Player with { RoleId = 4 }, initial.Player],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = initial.Growth, [1] = initial.Growth },
            initial.EnemyTeams);
        var native = NativeBattleContent.Write(content);
        foreach (var player in native.Players)
        {
            player.HasNameObjectId = true;
            player.NameObjectId = 37;
        }
        bool dying = kind.StartsWith("dying-", StringComparison.Ordinal);
        if (dying) native.Players[1].DyingScript = 1;
        else native.Players[1].FriendDeathScript = 1;
        if (kind.EndsWith("-reverse", StringComparison.Ordinal)) native.Players = native.Players.Reverse().ToArray();
        AssertNameNativeRejection(native, dying ? "players[1].dyingScript" : "players[1].friendDeathScript", "same nameObjectId");
    }

    [TestCase]
    public void LegacyNativePlayerWithoutNameExportsRemainsUnmapped()
    {
        // Write a legacy valid source first: the A guard must not prevent constructing this fixture.
        var native = NativeBattleContent.Write(Data());
        native.Players[0].HasNameObjectId = true;
        native.Players[0].NameObjectId = 37;
        native.Players[0].DyingScript = 123;
        native.Players[0].FriendDeathScript = 456;
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/LegacyName.tres";
            AssertThat(ResourceSaver.Save(native, uri)).IsEqual(Error.Ok);
            string path = ProjectSettings.GlobalizePath(uri);
            string[] lines = File.ReadAllLines(path);
            string declaration = lines.Single(line => line.StartsWith("[ext_resource ", StringComparison.Ordinal)
                && line.Contains("path=\"res://Scripts/Resources/PalBattlePlayer.cs\"", StringComparison.Ordinal));
            string scriptId = declaration.Split(" id=\"", StringSplitOptions.None)[1].Split('"')[0];
            int scriptLine = Array.IndexOf(lines, "script = ExtResource(\"" + scriptId + "\")");
            AssertThat(scriptLine >= 0).IsTrue();
            int start = Array.FindLastIndex(lines, scriptLine, line => line.StartsWith("[sub_resource ", StringComparison.Ordinal));
            int end = Array.FindIndex(lines, scriptLine + 1, line => line.StartsWith("[", StringComparison.Ordinal));
            AssertThat(start >= 0 && end > scriptLine).IsTrue();
            string[] legacy = lines.Where((line, index) => index < start || index >= end
                || (!line.StartsWith("HasNameObjectId =", StringComparison.Ordinal) && !line.StartsWith("NameObjectId =", StringComparison.Ordinal))).ToArray();
            AssertThat(lines.Length - legacy.Length).IsEqual(2);
            File.WriteAllLines(path, legacy);
            var loaded = NativeBattleContent.Load(uri);
            AssertThat(loaded.Player.NameObjectId is null).IsTrue();
            AssertThat(loaded.Player.DyingScript).IsEqual(123);
            AssertThat(loaded.Player.FriendDeathScript).IsEqual(456);
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase(100)]
    [TestCase(20)]
    public void NumericContentSavesLoadsAndCompletesRealLifecycle(int hp)
    {
        var initial = Data();
        var content = new TriggerBattleContent(initial.InitialRole with { Hp = hp }, initial.Player with { Hp = hp }, initial.Growth,
            new System.Collections.Generic.Dictionary<int, ClassicBattleEnemy> { [18] = initial.Teams[18] with { Hp = hp == 20 ? 100 : 43 } });
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/Battle.tres";
            AssertThat(ResourceSaver.Save(NativeBattleContent.Write(content), uri)).IsEqual(Error.Ok);
            var loaded = NativeBattleContent.Load(uri);
            var ruleRandom = new BattleRandom();
            var rule = NativeConsumerRule(loaded, ruleRandom);
            rule.Battle.SelectAttack(0, 0);
            AssertThat(rule.Battle.ResolveNextAction()).IsTrue();
            if (hp == 20) AssertThat(rule.Battle.ResolveNextAction()).IsTrue();
            AssertThat(rule.Battle.Current.Combat.Phase).IsEqual(hp == 20 ? ClassicBattlePhase.Lost : ClassicBattlePhase.Won);
            var role = rule.Battle.Current.Roles[loaded.Player.RoleId];
            AssertThat(role.Hp).IsEqual(hp == 20 ? 0 : 125);
            AssertThat(role.Mp).IsEqual(hp == 20 ? 20 : 35);
            AssertThat(rule.Battle.OwnsCompletion(rule.Battle.Completion)).IsTrue();
            AssertThat(rule.Battle.ResolveNextAction()).IsFalse();
            AssertThat(role.HiddenExperience["attack"].Count).IsEqual(1);
            AssertThat(role.HiddenExperience["health"].Count).IsEqual(2);
            AssertThat(rule.Owner.Roles[loaded.Player.RoleId].Hp).IsEqual(hp);
            AssertThat(rule.Owner.Roles[loaded.Player.RoleId].Mp).IsEqual(20);

            const uint originalState = 0x12345678;
            using var random = OriginalBattleRandom.FromState(originalState);
            var formal = NativeConsumerFormal(loaded, random);
            Guid source = Guid.NewGuid();
            formal.Script.Start("shared", "npc", 28, source);
            var request = formal.Script.PendingBattle!;
            var battle = request.Session;
            string parked = AssertNativeConsumerEntry(loaded, formal.Script, formal.Owner, random, originalState, source, request);
            var originals = formal.Owner.Roles.ToDictionary(pair => pair.Key, pair => pair.Value);
            AssertNativeConsumerRejected(formal.Script, request,
                () => AssertThat(formal.Script.AcknowledgeBattle(request.Id, null)).IsFalse());
            battle.SelectAttack(0, 0);
            AssertThat(battle.PendingPause is null).IsTrue();
            AssertThat(battle.Advance()).IsTrue();
            if (hp == 20)
            {
                AssertThat(battle.Result is null).IsTrue();
                AssertNativeConsumerParked(formal.Script, formal.Owner, request, parked, originals);
                AssertThat(battle.PendingPause is null).IsTrue();
                AssertThat(battle.Advance()).IsTrue();
            }
            AssertThat(battle.Result is not null && battle.PendingPause is null).IsTrue();
            AssertThat(battle.Result!.Outcome).IsEqual(hp == 20 ? ClassicBattlePhase.Lost : ClassicBattlePhase.Won);
            var privateRole = battle.State.Roles.Single(value => value.RoleId == loaded.Player.RoleId);
            AssertThat(privateRole.Hp).IsEqual(hp == 20 ? 0 : 125);
            AssertThat(privateRole.Mp).IsEqual(hp == 20 ? 20 : 35);
            AssertThat(privateRole.HiddenExperience["attack"].Count).IsEqual(1);
            AssertThat(privateRole.HiddenExperience["health"].Count).IsEqual(2);
            AssertNativeConsumerOwnedOnce(formal.Script, formal.Owner, random, request, parked, originals, source);
            AssertThat(formal.Owner.Roles[loaded.Player.RoleId].Hp).IsEqual(hp == 20 ? 0 : 125);
            AssertThat(formal.Owner.Roles[loaded.Player.RoleId].Mp).IsEqual(hp == 20 ? 20 : 35);
            AssertThat(NativeBattleContent.Load(uri).InitialRole.Hp).IsEqual(hp);
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase]
    public void EveryTypedFieldSurvivesNativeSaveLoadAndMutableResourceIsolation()
    {
        var initial = Data();
        var role = initial.InitialRole with
        {
            Level = 65535, Hp = 0, MaxHp = 65535, Mp = 65535, MaxMp = 65535,
            Attack = 41, MagicPower = 42, Defense = 43, Dexterity = 44, FleeRate = 45,
            Equipment = [1, 2, 3, 4, 5, 65535], Magics = Enumerable.Range(1, 32).ToArray(),
            Statuses = Enumerable.Range(1, 9).ToArray(), CoveredByRoleId = 5,
            PrimaryExperience = new(65535, 65534, 65533),
            HiddenExperience = new[] { "health", "magic", "attack", "magicPower", "defense", "dexterity", "flee" }
                .Select((name, index) => (name, index)).ToDictionary(x => x.name, x => new BattleExperienceSnapshot(x.index + 1, x.index + 11, x.index + 21), StringComparer.Ordinal)
        };
        var player = initial.Player with
        {
            Hp = 0, MaxHp = 65535, Attack = 65535, Defense = 123, Dexterity = 234,
            MagicPower = 321, FleeRate = 654,
            Equipment = [6, 5, 4, 3, 2, 1], Statuses = Enumerable.Range(10, 9).ToArray(), Poisons = [7, 65535],
            DyingScript = 12, FriendDeathScript = 13, AttackAll = true, CoveredByRoleId = 0
        };
        var enemy = initial.Teams[18] with
        {
            Id = 65535, Level = 65535, Hp = 65535, Attack = -32768, Defense = 32767, Dexterity = -123,
            PhysicalResistance = 65535, Statuses = Enumerable.Range(20, 9).ToArray(), Poisons = [9, 10],
            TurnStartScript = 11, ReadyScript = 12, BattleEndScript = 13, MagicId = 14, DualMove = 15,
            AttackEquivItem = 16, AttackEquivItemRate = 17, Experience = 18, Cash = 19
        };
        var content = new TriggerBattleContent(role, player,
            new(new int[100], [new(65535, 65535), new(0, 0), new(0, 0)]),
            new System.Collections.Generic.Dictionary<int, ClassicBattleEnemy> { [18] = enemy, [65535] = enemy with { Cash = 20 } });
        var native = NativeBattleContent.Write(content);
        AssertThat(native.Players[0].HasCoveredByRoleId).IsTrue();
        AssertThat(native.Players[0].CoveredByRoleId).IsEqual(0);
        var decoded = NativeBattleContent.CreateCore(native);
        AssertThat(JsonSerializer.Serialize(decoded)).IsEqual(JsonSerializer.Serialize(content));
        AssertThat(content.Player.CoveredByRoleId!.Value).IsEqual(0);
        AssertThat(content.Teams[65535].Attack).IsEqual(-32768);
        AssertThat(content.Growth.LevelUpExperience[99]).IsEqual(0);
        AssertThat(content.Growth.LevelUpMagics.Count).IsEqual(3);
        string expected = JsonSerializer.Serialize(content);
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/Battle.tres";
            var written = NativeBattleContent.Write(content);
            AssertThat(ResourceSaver.Save(written, uri)).IsEqual(Error.Ok);
            AssertThat(File.ReadAllLines(ProjectSettings.GlobalizePath(uri)).Contains("FormatVersion = 1")).IsTrue();
            AssertThat(JsonSerializer.Serialize(NativeBattleContent.Load(uri))).IsEqual(expected);
            written.Roles[0].Equipment[0] = 99; written.Roles[0].HiddenExperience!.Attack!.Count = 99;
            native.Roles[0].PrimaryExperience!.Value = 99; native.Roles[0].HiddenExperience!.Attack!.Count = 99;
            native.Roles[0].Equipment[0] = 99; native.Roles[0].Magics[0] = 99; native.Roles[0].Statuses[0] = 99;
            native.Players[0].Attack = 99; native.Players[0].Equipment[0] = 99;
            native.Players[0].Statuses[0] = 99; native.Players[0].Poisons[0] = 99;
            native.Growth[0].LevelUpExperience[99] = 99;
            native.Growth[0].LevelUpMagics[0].Level = 99; native.Growth[0].LevelUpMagics[0].MagicId = 99;
            native.Teams[0].Enemies[0].Attack = 99; native.Teams[0].Enemies[0].Cash = 99;
            native.Teams[0].Enemies[0].Statuses[0] = 99; native.Teams[0].Enemies[0].Poisons[0] = 99;
            AssertThat(JsonSerializer.Serialize(content)).IsEqual(expected);
            AssertThat(JsonSerializer.Serialize(decoded)).IsEqual(expected);
            AssertThat(decoded.InitialRole.PrimaryExperience.Value).IsEqual(65535);
        AssertThat(decoded.InitialRole.Attack).IsEqual(41);
        AssertThat(decoded.InitialRole.MagicPower).IsEqual(42);
        AssertThat(decoded.InitialRole.Defense).IsEqual(43);
        AssertThat(decoded.InitialRole.Dexterity).IsEqual(44);
        AssertThat(decoded.InitialRole.FleeRate).IsEqual(45);
            AssertThat(decoded.InitialRole.HiddenExperience["attack"].Count).IsEqual(23);
            AssertThat(decoded.InitialRole.Equipment[0]).IsEqual(1);
            AssertThat(decoded.InitialRole.Magics[0]).IsEqual(1);
            AssertThat(decoded.Player.Attack).IsEqual(65535);
            AssertThat(decoded.Player.Poisons[0]).IsEqual(7);
            AssertThat(decoded.Growth.LevelUpExperience[99]).IsEqual(0);
            AssertThat(decoded.Growth.LevelUpMagics[0]).IsEqual(new BattleLevelUpMagic(65535, 65535));
            AssertThat(decoded.Teams[18].Attack).IsEqual(-32768);
            AssertThat(decoded.Teams[18].Cash).IsEqual(19);
            AssertThat(decoded.Teams[18].Statuses[0]).IsEqual(20);
            AssertThat(decoded.Teams[18].Poisons[0]).IsEqual(9);
            foreach (var values in new[] { decoded.InitialRole.Equipment, decoded.InitialRole.Magics, decoded.InitialRole.Statuses,
                decoded.Player.Equipment, decoded.Player.Statuses, decoded.Player.Poisons, decoded.Growth.LevelUpExperience,
                decoded.Teams[18].Statuses, decoded.Teams[18].Poisons, decoded.Teams[65535].Statuses, decoded.Teams[65535].Poisons })
                AssertThat(((IList<int>)values).IsReadOnly).IsTrue();
            AssertThat(((IDictionary<string, BattleExperienceSnapshot>)decoded.InitialRole.HiddenExperience).IsReadOnly).IsTrue();
            AssertThat(((IList<BattleLevelUpMagic>)decoded.Growth.LevelUpMagics).IsReadOnly).IsTrue();
            AssertThat(((IDictionary<int, ClassicBattleEnemy>)decoded.Teams).IsReadOnly).IsTrue();
            AssertThat(JsonSerializer.Serialize(NativeBattleContent.Load(uri))).IsEqual(expected);
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase]
    public void EquipmentClosureRoundtripsTypedResourcesAndStaysPureData()
    {
        var content = ModernBattleContent.Parse(EquipmentData().ToJsonString());
        var before = BattleEquipmentState.Initialize(content);
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/Equipment.tres";
            AssertThat(ResourceSaver.Save(NativeBattleContent.Write(content), uri)).IsEqual(Error.Ok);
            var loaded = NativeBattleContent.Load(uri);
            AssertThat(loaded.RoleEquipment.Count).IsEqual(6);
            AssertThat(string.Join(",", loaded.RoleEquipment[1])).IsEqual("197,0,210,170,237,248");
            AssertThat(loaded.EquipmentObjects[170].Effects[1].Statuses[8]).IsEqual(60000);
            var after = BattleEquipmentState.Initialize(loaded);
            // Hand-computed from the reference getters: attack 35+3+4, defense 20+1+6, dexterity 100+8,
            // battle sprite 450 is the last non-zero register, and role0 (not in this party) still initializes to 600.
            AssertThat(after.EffectiveAttack(1, 35)).IsEqual(42);
            AssertThat(after.EffectiveDefense(1, 20)).IsEqual(27);
            AssertThat(after.EffectiveDexterity(1, 100)).IsEqual(108);
            AssertThat(after.BattleSprite(1, 3)).IsEqual(450);
            AssertThat(after.BattleSprite(0, 3)).IsEqual(600);
            AssertThat(after.AttackBonus(1)).IsEqual(before.AttackBonus(1));
            AssertThat(after.StatusOverlay(1).ToArray()).IsEqual(new[] { 0, 0, 0, 0, 0, 0, 0, 0, 60000 });
            AssertThat(after.EffectivePlayer(loaded.Player).Attack).IsEqual(42);
            // Pure data slice: the selected entry still refuses non-zero equipment before any draw.
            var random = new BattleRandom();
            InvalidDataException? rejection = null;
            try { _ = NativeConsumerRule(loaded, random); }
            catch (InvalidDataException caught) { rejection = caught; }
            AssertThat(rejection is not null).IsTrue();
            AssertThat(rejection!.Message).Contains("Classic combat does not yet support statuses, poisons or an equipment battle-sprite override");
            AssertThat(random.Draws).IsEqual(0);
            using var original = OriginalBattleRandom.FromState(0x12345678);
            var formal = NativeConsumerFormal(loaded, original);
            string ownerBefore = NativeConsumerOwnerWords(formal.Script);
            InvalidDataException? formalRejection = null;
            try { formal.Script.Start("shared", "npc", 28); }
            catch (InvalidDataException caught) { formalRejection = caught; }
            AssertThat(formalRejection is not null).IsTrue();
            AssertThat(formalRejection!.Message).Contains("shared.json#L0001 @0001: Classic combat does not yet support statuses, poisons or an equipment battle-sprite override");
            AssertThat(formal.Script.Phase).IsEqual(TriggerScriptPhase.Ready);
            AssertThat(formal.Script.CallId).IsEqual(Guid.Empty);
            AssertThat(formal.Script.PendingBattle is null && formal.Script.PendingDisplay is null).IsTrue();
            AssertThat(NativeConsumerOwnerWords(formal.Script)).IsEqual(ownerBefore);
            AssertThat(original.CurrentState).IsEqual(0x12345678u);
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase("version")]
    [TestCase("roles-null")]
    [TestCase("roles-empty")]
    [TestCase("roles-multiple")]
    [TestCase("role-null")]
    [TestCase("xp-null")]
    [TestCase("hidden-null")]
    [TestCase("hidden-xp-null")]
    [TestCase("equipment-null")]
    [TestCase("players-empty")]
    [TestCase("player-null")]
    [TestCase("player-hp")]
    [TestCase("player-role")]
    [TestCase("players-duplicate")]
    [TestCase("player-magic-negative")]
    [TestCase("player-magic-overflow")]
    [TestCase("player-flee-negative")]
    [TestCase("player-flee-overflow")]
    [TestCase("player-statuses")]
    [TestCase("player-poisons-null")]
    [TestCase("cover-conflict")]
    [TestCase("cover-range")]
    [TestCase("growth-null")]
    [TestCase("growth-role")]
    [TestCase("growth-threshold-null")]
    [TestCase("growth-threshold-shape")]
    [TestCase("growth-rows-null")]
    [TestCase("growth-row-null")]
    [TestCase("teams-empty")]
    [TestCase("team-null")]
    [TestCase("duplicate-team")]
    [TestCase("team-id")]
    [TestCase("enemies-empty")]
    [TestCase("enemies-overcapacity")]
    [TestCase("enemy-null")]
    [TestCase("enemy-statuses-null")]
    [TestCase("enemy-empty-nonzero-hp")]
    [TestCase("enemy-id-zero-dense")]
    [TestCase("enemy-attack")]
    [TestCase("enemy-hp")]
    [TestCase("grid-row-count")]
    [TestCase("grid-row-null")]
    [TestCase("grid-slot-count")]
    [TestCase("grid-undeclared")]
    [TestCase("grid-role-mismatch")]
    [TestCase("equipments-null")]
    [TestCase("equipment-object-null")]
    [TestCase("equipment-effects-count")]
    [TestCase("equipment-statuses-null")]
    [TestCase("equipment-status-rounds")]
    public void TypedNativeBoundaryRejectsMalformedFieldsBeforeLosingShapeOrIdentity(string defect)
    {
        var native = NativeBattleContent.Write(Data());
        switch (defect)
        {
            case "version": native.FormatVersion = 2; break;
            case "roles-null": native.Roles = null!; break;
            case "roles-empty": native.Roles = []; break;
            case "roles-multiple": native.Roles = [native.Roles[0], native.Roles[0]]; break;
            case "role-null": native.Roles = [null!]; break;
            case "xp-null": native.Roles[0].PrimaryExperience = null; break;
            case "hidden-null": native.Roles[0].HiddenExperience = null; break;
            case "hidden-xp-null": native.Roles[0].HiddenExperience!.Flee = null; break;
            case "equipment-null": native.Roles[0].Equipment = null!; break;
            case "players-empty": native.Players = []; break;
            case "player-null": native.Players = [null!]; break;
            case "player-hp": native.Players[0].Hp--; break;
            case "player-role": native.Players[0].RoleId = 0; break;
            case "players-duplicate": native.Players = [native.Players[0], native.Players[0]]; break;
            case "player-magic-negative": native.Players[0].MagicPower = -1; break;
            case "player-magic-overflow": native.Players[0].MagicPower = 65536; break;
            case "player-flee-negative": native.Players[0].FleeRate = -1; break;
            case "player-flee-overflow": native.Players[0].FleeRate = 65536; break;
            case "player-statuses": native.Players[0].Statuses = new int[8]; break;
            case "player-poisons-null": native.Players[0].Poisons = null!; break;
            case "cover-conflict": native.Players[0].CoveredByRoleId = 1; break;
            case "cover-range": native.Players[0].HasCoveredByRoleId = true; native.Players[0].CoveredByRoleId = 6; break;
            case "growth-null": native.Growth = [null!]; break;
            case "growth-role": native.Growth[0].RoleId = 0; break;
            case "growth-threshold-null": native.Growth[0].LevelUpExperience = null!; break;
            case "growth-threshold-shape": native.Growth[0].LevelUpExperience = new int[101]; break;
            case "growth-rows-null": native.Growth[0].LevelUpMagics = null!; break;
            case "growth-row-null": native.Growth[0].LevelUpMagics = [null!]; break;
            case "teams-empty": native.Teams = []; break;
            case "team-null": native.Teams = [null!]; break;
            case "duplicate-team": native.Teams = [native.Teams[0], native.Teams[0]]; break;
            case "team-id": native.Teams[0].TeamId = -1; break;
            case "enemies-empty": native.Teams[0].Enemies = []; break;
            case "enemies-overcapacity": native.Teams[0].Enemies = [native.Teams[0].Enemies[0], native.Teams[0].Enemies[0], native.Teams[0].Enemies[0], native.Teams[0].Enemies[0], native.Teams[0].Enemies[0], native.Teams[0].Enemies[0]]; break;
            case "enemy-null": native.Teams[0].Enemies = [null!]; break;
            case "enemy-statuses-null": native.Teams[0].Enemies[0].Statuses = null!; break;
            case "enemy-empty-nonzero-hp": native.Teams[0].Enemies[0].IsEmpty = true; break;
            case "enemy-id-zero-dense": native.Teams[0].Enemies[0].Id = 0; break;
            case "enemy-attack": native.Teams[0].Enemies[0].Attack = 32768; break;
            case "enemy-hp": native.Teams[0].Enemies[0].Hp = 0; break;
            case "grid-row-count": native.RoleEquipment = Grid(5); break;
            case "grid-row-null": native.RoleEquipment = new int[35]; break;
            case "grid-slot-count": native.RoleEquipment = Grid(7); break;
            case "grid-undeclared": native.RoleEquipment = Grid(6, 999); break;
            case "grid-role-mismatch": native.Equipments = Objects(170); native.RoleEquipment = Grid(6, 170); break;
            case "equipments-null": native.Equipments = null!; break;
            case "equipment-object-null": native.Equipments = [null!]; break;
            case "equipment-effects-count":
                native.Equipments = Objects(170);
                native.Equipments[0].Effects = native.Equipments[0].Effects[..5];
                break;
            case "equipment-statuses-null": native.Equipments = Objects(170); native.Equipments[0].Effects[1].Statuses = null!; break;
            case "equipment-status-rounds": native.Equipments = Objects(170); native.Equipments[0].Effects[1].Statuses[8] = 500; break;
        }
        InvalidDataException? error = null;
        try { NativeBattleContent.CreateCore(native, "selected-native.tres"); }
        catch (InvalidDataException caught) { error = caught; }
        AssertThat(error is not null).IsTrue();
        AssertThat(error!.Message.Contains("selected-native.tres", StringComparison.Ordinal)).IsTrue();
    }

    [TestCase("C:/Battle.tres")]
    [TestCase("res://Tests/../Battle.tres")]
    [TestCase("res://Tests/MissingBattleContent.tres")]
    public void LoadRejectsMissingOrIllegalUri(string uri)
    {
        bool rejected = false;
        try { NativeBattleContent.Load(uri); }
        catch (InvalidDataException error) { rejected = error.Message.Contains(uri, StringComparison.Ordinal); }
        AssertThat(rejected).IsTrue();
    }

    [TestCase]
    public void LoadRejectsMissingExplicitFormatVersion()
    {
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/Battle.tres";
            AssertThat(ResourceSaver.Save(NativeBattleContent.Write(Data()), uri)).IsEqual(Error.Ok);
            AssertThat(NativeBattleContent.Load(uri).InitialRole.Hp).IsEqual(100);
            string path = ProjectSettings.GlobalizePath(uri);
            File.WriteAllLines(path, File.ReadAllLines(path).Where(line => !line.StartsWith("FormatVersion =", StringComparison.Ordinal)));
            InvalidDataException? error = null;
            try { NativeBattleContent.Load(uri); }
            catch (InvalidDataException caught) { error = caught; }
            AssertThat(error is not null).OverrideFailureMessage("Load must reject a saved native resource missing explicit FormatVersion").IsTrue();
            AssertThat(error!.Message.Contains("FormatVersion", StringComparison.Ordinal)).IsTrue();
            AssertThat(error.Message.Contains(uri, StringComparison.Ordinal)).IsTrue();
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase("version")]
    [TestCase("type")]
    public void LoadRejectsWrongVersionOrResourceType(string defect)
    {
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            var native = NativeBattleContent.Write(Data()); native.FormatVersion = 2;
            string uri = root + "/Bad.tres";
            AssertThat(ResourceSaver.Save(defect == "type" ? new PalBattleRole() : native, uri)).IsEqual(Error.Ok);
            bool rejected = false;
            try { NativeBattleContent.Load(uri); }
            catch (InvalidDataException error) { rejected = error.Message.Contains(defect == "type" ? "expected PalBattleContent" : "FormatVersion", StringComparison.Ordinal); }
            AssertThat(rejected).IsTrue();
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    [TestCase]
    public void UnreferencedNonzeroTeamSurvivesButSelectedUnsupportedTeamRejectsBeforeRngOrRequest()
    {
        var native = NativeBattleContent.Write(Data());
        var extra = new PalBattleTeam { TeamId = 19, Enemies = [new() { Id = 7, Hp = 43, Statuses = new int[9], BattleEndScript = 1 }] };
        native.Teams = [native.Teams[0], extra];
        var content = NativeBattleContent.CreateCore(native);
        AssertThat(content.Teams[19].BattleEndScript).IsEqual(1);

        // Preserve the old exact zero-call claim on the same selected native input via
        // caller-owned Classic + public ForBattleScript. No fake formal startBattle.
        var ruleRandom = new BattleRandom();
        var rule = NativeConsumerRule(content, ruleRandom);
        AssertThat(rule.Script.Phase).IsEqual(TriggerScriptPhase.WaitingForBattle);
        AssertThat(ruleRandom.Draws).IsEqual(0);
        AssertThat(rule.Battle.Completion is null).IsTrue();

        const uint originalState = 0x12345678;
        using var random = OriginalBattleRandom.FromState(originalState);
        var formal = NativeConsumerFormal(content, random);
        Guid source = Guid.NewGuid();
        formal.Script.Start("shared", "npc", 28, source);
        var request = formal.Script.PendingBattle!;
        string parked = AssertNativeConsumerEntry(content, formal.Script, formal.Owner, random, originalState, source, request);
        var originals = formal.Owner.Roles.ToDictionary(pair => pair.Key, pair => pair.Value);
        AssertThat(formal.Script.PendingBattle is not null).IsTrue();
        AssertThat(random.CurrentState).IsEqual(originalState);
        string fixedInput = request.Data.ExportJson();
        string privateInput = NativeConsumerStateWords(request);

        native.Teams[0].Enemies[0].BattleEndScript = 1;
        var selectedBad = NativeBattleContent.CreateCore(native);
        AssertThat(selectedBad.Teams[18].BattleEndScript).IsEqual(1);
        var rejected = NativeConsumerFormal(selectedBad, random);
        string beforeOwners = NativeConsumerOwnerWords(rejected.Script);
        var beforeCall = NativeConsumerCallState(rejected.Script);
        var beforeRoles = rejected.Owner.Roles.ToDictionary(pair => pair.Key, pair => pair.Value);
        int starting = 0, started = 0;
        void Starting(TriggerScriptSession _, BattleConfiguration __) => starting++;
        void Started(TriggerBattleRequest _) => started++;
        rejected.Script.BattleStarting += Starting; rejected.Script.BattleStarted += Started;
        InvalidDataException? error = null;
        try
        {
            try { rejected.Script.Start("shared", "npc", 28, Guid.NewGuid()); }
            catch (InvalidDataException problem) { error = problem; }
        }
        finally { rejected.Script.BattleStarting -= Starting; rejected.Script.BattleStarted -= Started; }
        AssertThat(error is not null).IsTrue();
        AssertThat(error!.Message).IsEqual("shared.json#L0001 @0001: unsupported trigger command/context 'startBattle'.");
        AssertThat(rejected.Script.Phase).IsEqual(TriggerScriptPhase.Ready);
        AssertThat(rejected.Script.PendingBattle is null).IsTrue();
        AssertThat(rejected.Script.Caller).IsEqual(0);
        AssertThat(rejected.Script.CallId).IsEqual(Guid.Empty);
        AssertThat(rejected.Script.SourceRequestId is null && rejected.Script.StartedEntry is null).IsTrue();
        AssertThat(rejected.Script.PendingDisplay is null && rejected.Script.PendingBattleHook is null
            && rejected.Script.RunningBattleHook is null && rejected.Script.RunningBattleEndScript is null).IsTrue();
        AssertThat((starting, started)).IsEqual((0, 0));
        AssertThat(NativeConsumerCallState(rejected.Script).Equals(beforeCall)).IsTrue();
        AssertThat(NativeConsumerOwnerWords(rejected.Script)).IsEqual(beforeOwners);
        foreach (var role in beforeRoles) AssertThat(ReferenceEquals(rejected.Owner.Roles[role.Key], role.Value)).IsTrue();
        AssertThat(random.CurrentState).IsEqual(originalState);
        AssertThat(ruleRandom.Draws).IsEqual(0);
        // Mutating the source Resource cannot rewrite the already accepted native package.
        AssertThat(content.Teams[18].BattleEndScript).IsEqual(0);
        AssertThat(request.Data.ExportJson()).IsEqual(fixedInput);
        AssertThat(NativeConsumerStateWords(request)).IsEqual(privateInput);
        AssertNativeConsumerParked(formal.Script, formal.Owner, request, parked, originals);
    }

    private static void AssertNameNativeRoundtrip(TriggerBattleContent content, int first, int second)
    {
        ModernBattleContent.Validate(content);
        var native = NativeBattleContent.Write(content);
        AssertThat(native.Players.All(player => player.HasNameObjectId)).IsTrue();
        AssertThat(native.Players.Select(player => player.NameObjectId).ToArray()).IsEqual(new[] { first, second });
        AssertThat(native.Players.Select(player => player.DyingScript).ToArray()).IsEqual(new[] { 123, 123 });
        AssertThat(native.Players.Select(player => player.FriendDeathScript).ToArray()).IsEqual(new[] { 456, 456 });
        var decoded = NativeBattleContent.CreateCore(native);
        string root = "res://Tests/RuntimeBattleContent/" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(root));
        try
        {
            string uri = root + "/Name.tres";
            AssertThat(ResourceSaver.Save(native, uri)).IsEqual(Error.Ok);
            var loaded = NativeBattleContent.Load(uri);
            native.Players[0].HasNameObjectId = false;
            native.Players[0].NameObjectId = 39;
            native.Players[0].DyingScript = 9;
            native.Players[0].FriendDeathScript = 9;
            native.Players[0].Equipment[0] = 99;
            native.Roles[0].Equipment[0] = 99;
            foreach (var copy in new[] { content, decoded, loaded, NativeBattleContent.Load(uri) })
            {
                AssertThat(copy.Players.Count).IsEqual(2);
                AssertThat(copy.Players.Select(player => player.RoleId).ToArray()).IsEqual(new[] { 4, 1 });
                AssertThat(copy.InitialRoles.Keys.ToArray()).IsEqual(new[] { 4, 1 });
                AssertThat(copy.GrowthByRole.Keys.ToArray()).IsEqual(new[] { 4, 1 });
                AssertThat(copy.Players[0].NameObjectId == first).IsTrue();
                AssertThat(copy.Players[1].NameObjectId == second).IsTrue();
                AssertThat(copy.Players.Select(player => player.DyingScript).ToArray()).IsEqual(new[] { 123, 123 });
                AssertThat(copy.Players.Select(player => player.FriendDeathScript).ToArray()).IsEqual(new[] { 456, 456 });
                AssertThat(copy.Players[0].Equipment[0]).IsEqual(0);
                AssertThat(copy.InitialRoles[4].Equipment[0]).IsEqual(0);
            }
        }
        finally { Directory.Delete(ProjectSettings.GlobalizePath(root), true); }
    }

    private static void AssertNameNativeRejection(PalBattleContent native, params string[] causes)
    {
        InvalidDataException? error = null;
        try { NativeBattleContent.CreateCore(native, "selected-name.tres"); }
        catch (InvalidDataException caught) { error = caught; }
        AssertThat(error is not null).OverrideFailureMessage("CreateCore must reject the declared native Name mapping, not silently ignore exported fields.").IsTrue();
        if (error is null) return;
        AssertThat(error.Message.Contains("selected-name.tres", StringComparison.Ordinal)).IsTrue();
        foreach (string cause in causes) AssertThat(error.Message.Contains(cause, StringComparison.Ordinal)).IsTrue();
    }

    private static TriggerScriptSession Script(TriggerBattleContent content, BattleRandom random) =>
        new(NativeConsumerScripts(), new DialogueLanguagePackage("en", []), content, random);

    private static TriggerBattleContent Data() => ModernBattleContent.Parse(DataJson().ToJsonString());

    private static int[] Grid(int rows, int role1Object = 0)
    {
        var flat = new int[rows * BattleEquipmentState.SlotCount];
        if (role1Object != 0) flat[BattleEquipmentState.SlotCount + 3] = role1Object;
        return flat;
    }

    private static PalBattleEquipment[] Objects(int objectId) =>
    [
        new() { ObjectId = objectId, Effects = Enumerable.Range(0, 6).Select(_ => new PalBattleEquipmentEffect
            { Attack = 0, Defense = 0, Dexterity = 0, BattleSprite = 0, Statuses = new int[9] }).ToArray() }
    ];

    private static JsonObject DataJson()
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

    private static JsonObject EquipmentData()
    {
        var data = DataJson();
        JsonNode Row(int attack, int defense, int dexterity, int battleSprite, int dualAttack) => new JsonObject
        {
            ["attack"] = attack, ["defense"] = defense, ["dexterity"] = dexterity, ["battleSprite"] = battleSprite,
            ["statuses"] = new JsonArray(0, 0, 0, 0, 0, 0, 0, 0, dualAttack)
        };
        JsonNode Object(int id, params JsonNode[] rows) => new JsonObject
        { ["objectId"] = id, ["effects"] = new JsonArray(
            rows.Concat(Enumerable.Range(0, 6 - rows.Length).Select(_ => Row(0, 0, 0, 0, 0))).ToArray()) };
        JsonNode Zero() => Row(0, 0, 0, 0, 0);
        data["roles"]![0]!["equipment"] = new JsonArray(197, 0, 210, 170, 237, 248);
        data["players"]![0]!["equipment"] = new JsonArray(197, 0, 210, 170, 237, 248);
        data["players"]![0]!["attack"] = 35;
        data["roleEquipment"] = new JsonArray(
            new JsonArray(196, 225, 208, 166, 235, 249), new JsonArray(197, 0, 210, 170, 237, 248),
            new JsonArray(0, 0, 0, 0, 0, 0), new JsonArray(0, 0, 0, 0, 0, 0),
            new JsonArray(0, 0, 0, 0, 0, 0), new JsonArray(0, 0, 0, 0, 0, 0));
        data["equipments"] = new JsonArray(
            Object(197, Row(0, 0, 0, 0, 0), Row(3, 1, 0, 0, 0)),
            Object(210, Zero(), Row(4, 0, 0, 400, 0)),
            Object(170, Zero(), Row(0, 0, 0, 0, 60000)),
            Object(237, Zero(), Row(0, 6, 0, 0, 0)),
            Object(248, Zero(), Row(0, 0, 8, 450, 0)),
            Object(196, Row(5, 2, 0, 0, 0)),
            Object(225, Row(0, 4, 0, 0, 0)),
            Object(208, Row(0, 0, 0, 500, 0)),
            Object(166, Row(10, 0, 0, 0, 0)),
            Object(235, Row(0, 0, 6, 0, 0)),
            Object(249, Row(0, 0, 0, 600, 0)));
        return data;
    }

    private sealed class BattleRandom : IBattleRandom
    {
        public int Draws { get; private set; }
        public int NextInclusive(int from, int to) { Draws++; return from == 0 && to == 5 ? 1 : from; }
        public float NextInclusive(float from, float to) { Draws++; return 1; }
    }

    private static TriggerEventCollection NativeConsumerScripts()
    {
        const string index = """
            {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":3,"byteLength":24,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["shared"]}
            """;
        const string events = """
            {"formatVersion":1,"profile":"faithful","fileId":"shared","entries":[{"id":"npc","owner":{"type":"eventObject","id":28},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1}],"commands":[
            {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
            {"label":"L0001","op":"startBattle","enemyTeamId":18,"lossTarget":"L0002","isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[18,2,0]}},
            {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}]}
            """;
        var collection = TriggerEventCollection.Parse(index, new System.Collections.Generic.Dictionary<string, string> { ["shared"] = events });
        return collection;
    }
    // Formal entry is statically restricted to the actual Original stream. The explicit
    // shared role owner remains parked until this request's own terminal result is consumed.
    private static (TriggerScriptSession Script, RoleLiveState Owner) NativeConsumerFormal(
        TriggerBattleContent content, OriginalBattleRandom random)
    {
        var roles = new RoleLiveState(content.InitialRoles.Values.ToArray());
        var script = TriggerScriptSession.ForSharedRoles(NativeConsumerScripts(),
            new DialogueLanguagePackage("en", []), content, random, roles);
        return (script, roles);
    }

    // Pure rule/native transport companion; no world and no fake-RNG Trigger startBattle.
    // The same three-instruction event collection feeds formal and public ForBattleScript.
    private static (TriggerScriptSession Script, ClassicBattleLifecycleSession Battle, RoleLiveState Owner)
        NativeConsumerRule(TriggerBattleContent content, BattleRandom random)
    {
        var owner = new RoleLiveState(content.InitialRoles.Values.ToArray());
        var equipment = BattleEquipmentState.Initialize(content);
        var party = content.Players.Select(player => player.RoleId).ToArray();
        var context = new BattleScriptContext(new(party, party[0], owner.Roles.Values.ToArray(), equipment.Capture(),
            party.Select(role => new BattlePoisonRow(role,
                Enumerable.Repeat(new PoisonSlot(0, 0), PartyPoisonState.Capacity).ToArray())).ToArray(),
            null, null, [], [], new(0, 0, false, 28, 28, [], [])));
        var battle = new ClassicBattleLifecycleSession(content.InitialRoles.Values.ToArray(), content.Players,
            content.EnemyTeams[18], content.GrowthByRole, random, equipment,
            runEnemyBattleEndScripts: true, isBossBattle: true);
        var script = TriggerScriptSession.ForBattleScript(NativeConsumerScripts(), new DialogueLanguagePackage("en", []),
            content, random, owner, context, 28, 28, battle, equipment: equipment);
        AssertThat(script.Phase).IsEqual(TriggerScriptPhase.WaitingForBattle);
        AssertThat(script.Caller).IsEqual(28);
        AssertThat(ReferenceEquals(script.ActiveBattle!.Current, battle.Current.Combat)).IsTrue();
        AssertThat(random.Draws).IsEqual(0);
        return (script, battle, owner);
    }

    private static BattleConfiguration NativeConsumerConfiguration() =>
        new(18, true, 0, 2, 2, null, BattleSource.Story, BattleGoal.ContinueGame);

    private static string NativeConsumerOwnerWords(TriggerScriptSession script) =>
        BattleSetupJson.Serialize(script.CaptureBattleSetup("native-consumer-owner-guard", NativeConsumerConfiguration()));

    private static string NativeConsumerStateWords(TriggerBattleRequest request) =>
        BattleSetupJson.Serialize(request.Setup with { State = request.Session.State });

    private static object NativeConsumerCallState(TriggerScriptSession script) =>
        (script.Phase, script.BlocksSceneUpdates, script.CallId, script.SourceRequestId, script.StartedEntry,
            script.Caller, script.ReturnEntry, script.CurrentPosition, script.Context, script.ScriptSuccess,
            script.Music, script.FadedToRed, script.ScreenRestoreCount, script.PendingBattle, script.PendingDisplay,
            script.PendingLostReload, script.PendingSceneWait, script.PendingMovement, script.PendingTransition,
            script.PendingBattleHook, script.RunningBattleHook, script.RunningBattleEndScript, script.BattleRoles);

    private static string AssertNativeConsumerEntry(TriggerBattleContent content, TriggerScriptSession script,
        RoleLiveState owner, OriginalBattleRandom random, uint initialState, Guid source, TriggerBattleRequest request)
    {
        AssertThat(script.Phase).IsEqual(TriggerScriptPhase.WaitingForBattle);
        AssertThat(script.CallId == Guid.Empty || source == Guid.Empty || request.Id == Guid.Empty).IsFalse();
        AssertThat(script.SourceRequestId).IsEqual((Guid?)source);
        AssertThat(script.Caller).IsEqual(28); AssertThat(script.ReturnEntry).IsEqual(1);
        AssertThat(script.CurrentPosition).IsEqual(new TriggerPosition("shared", "L0001", 1));
        AssertThat(script.StartedEntry!.FileId).IsEqual("shared");
        AssertThat(script.StartedEntry.Id).IsEqual("npc");
        AssertThat(request.Caller).IsEqual(28);
        AssertThat(ReferenceEquals(script.PendingBattle, request)).IsTrue();
        AssertThat(request.Setup.Configuration).IsEqual(NativeConsumerConfiguration());
        var version = new BattleDataRepository(content, NativeConsumerScripts(), new DialogueLanguagePackage("en", [])).DataVersion;
        AssertThat(request.Setup.DataVersion).IsEqual(version);
        AssertThat(request.Data.DataVersion).IsEqual(version);
        AssertThat(request.Setup.RandomState).IsEqual(initialState);
        AssertThat(random.CurrentState).IsEqual(initialState);
        AssertThat(request.Setup.State.PartyRoleIds.SequenceEqual(content.Players.Select(player => player.RoleId))).IsTrue();
        AssertThat(request.Setup.CombatRoleIds.SequenceEqual(content.Players.Select(player => player.RoleId))).IsTrue();
        AssertThat(owner.Roles.Keys.Order().SequenceEqual(content.InitialRoles.Keys.Order())).IsTrue();
        AssertThat(request.Session.Result is null && request.Session.PendingPause is null).IsTrue();
        AssertThat(script.PendingDisplay is null && script.PendingBattleHook is null && script.RunningBattleHook is null).IsTrue();
        foreach (var role in owner.Roles)
        {
            AssertThat(ReferenceEquals(script.BattleRoles![role.Key], role.Value)).IsTrue();
            AssertThat(ReferenceEquals(request.Setup.State.Roles.Single(value => value.RoleId == role.Key), role.Value)).IsFalse();
        }
        return NativeConsumerOwnerWords(script);
    }

    private static void AssertNativeConsumerParked(TriggerScriptSession script, RoleLiveState owner,
        TriggerBattleRequest request, string parked, IReadOnlyDictionary<int, BattleRoleSnapshot> originals)
    {
        AssertThat(NativeConsumerOwnerWords(script)).IsEqual(parked);
        AssertThat(script.Phase).IsEqual(TriggerScriptPhase.WaitingForBattle);
        AssertThat(ReferenceEquals(script.PendingBattle, request)).IsTrue();
        foreach (var role in originals)
            AssertThat(ReferenceEquals(owner.Roles[role.Key], role.Value)).IsTrue();
    }

    private static void AssertNativeConsumerRejected(TriggerScriptSession script, TriggerBattleRequest request, Action operation)
    {
        var call = NativeConsumerCallState(script);
        var current = request.Session.Current;
        string state = NativeConsumerStateWords(request), owners = NativeConsumerOwnerWords(script);
        operation();
        AssertThat(NativeConsumerCallState(script).Equals(call)).IsTrue();
        AssertThat(ReferenceEquals(request.Session.Current, current)).IsTrue();
        AssertThat(NativeConsumerStateWords(request)).IsEqual(state);
        AssertThat(NativeConsumerOwnerWords(script)).IsEqual(owners);
    }

    private static void ResolveNativeConsumer(BattleSession battle)
    {
        // These exact three-command inputs declare no private script work. Unexpected
        // pauses are a contract failure; do not ACK away an unknown hook or changed graph.
        for (int step = 0; step < 100 && battle.Result is null; step++)
        {
            AssertThat(battle.PendingPause is null).IsTrue();
            if (battle.Current.SelectingPlayerIndex is int party)
                battle.SelectAttack(party, battle.Current.Enemies.First(enemy => enemy.Hp > 0).Slot);
            else AssertThat(battle.Advance()).IsTrue();
        }
        AssertThat(battle.Result is not null).IsTrue();
        AssertThat(battle.PendingPause is null).IsTrue();
    }

    private static void AssertNativeConsumerOwnedOnce(TriggerScriptSession script, RoleLiveState owner,
        OriginalBattleRandom random, TriggerBattleRequest request, string parked,
        IReadOnlyDictionary<int, BattleRoleSnapshot> originals, Guid source)
    {
        var battle = request.Session;
        var result = battle.Result ?? throw new InvalidOperationException("The actual native-content battle has no completion.");
        Guid callId = script.CallId;
        AssertThat(battle.OwnsResult(result)).IsTrue();
        AssertThat(battle.PendingPause is null).IsTrue();
        AssertThat(result.ScriptOutcomes.Count).IsEqual(0);
        AssertThat(battle.Advance()).IsFalse();
        AssertNativeConsumerParked(script, owner, request, parked, originals);
        AssertNativeConsumerRejected(script, request, () => AssertThat(script.AcknowledgeBattle(request.Id, null)).IsFalse());
        AssertNativeConsumerRejected(script, request, () => AssertThat(script.AcknowledgeBattle(callId, result)).IsFalse());

        // Same frozen native version and value input, independently executed real Session.
        // Matching results are still not interchangeable ownership receipts.
        var foreign = BattleSession.FromJson(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
        ResolveNativeConsumer(foreign);
        AssertThat(foreign.Result!.EventHash).IsEqual(result.EventHash);
        AssertThat(battle.OwnsResult(foreign.Result)).IsFalse();
        AssertNativeConsumerRejected(script, request, () => AssertThat(script.AcknowledgeBattle(request.Id, foreign.Result)).IsFalse());
        AssertNativeConsumerParked(script, owner, request, parked, originals);

        AssertThat(script.AcknowledgeBattle(request.Id, result)).IsTrue();
        AssertThat(script.Phase).IsEqual(TriggerScriptPhase.Completed);
        AssertThat(script.PendingBattle is null && script.PendingDisplay is null).IsTrue();
        AssertThat((script.Caller, script.ReturnEntry, script.CallId, script.SourceRequestId)
            .Equals((28, 1, callId, (Guid?)source))).IsTrue();
        AssertThat(script.CurrentPosition).IsEqual(new TriggerPosition("shared", "L0002", 2));
        AssertThat(random.CurrentState).IsEqual(result.RandomState);
        var expected = result.State with { Roles = result.State.Roles.OrderBy(role => role.RoleId).ToArray() };
        var actual = result.State with { Roles = owner.Roles.Values.OrderBy(role => role.RoleId).ToArray() };
        AssertThat(BattleSetupJson.Serialize(request.Setup with { State = actual }))
            .IsEqual(BattleSetupJson.Serialize(request.Setup with { State = expected }));
        foreach (var role in originals)
        {
            AssertThat(ReferenceEquals(owner.Roles[role.Key], role.Value)).IsFalse();
            AssertThat(ReferenceEquals(script.BattleRoles![role.Key], owner.Roles[role.Key])).IsTrue();
        }
        AssertNativeConsumerRejected(script, request, () => AssertThat(script.AcknowledgeBattle(request.Id, result)).IsFalse());
        AssertNativeConsumerRejected(script, request, () => AssertThat(script.AcknowledgeBattle(request.Id, foreign.Result)).IsFalse());
    }

}
