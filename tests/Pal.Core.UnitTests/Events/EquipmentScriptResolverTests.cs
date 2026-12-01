using System.Collections.Generic;
using Pal.Core.Battle;
using Pal.Core.Events;
using Xunit;

namespace Pal.Core.UnitTests.Events;

public sealed class EquipmentScriptResolverTests
{
    [Fact]
    public void ResolveEquipmentScript_extracts_body_part_stat_bonuses_and_role_mask()
    {
        string indexJson = """
            {
              "formatVersion": 1,
              "profile": "faithful",
              "source": {
                "archive": "SSS.MKF",
                "chunk": 4,
                "byteOrder": "little",
                "instructionCount": 6,
                "byteLength": 48,
                "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
              },
              "files": ["world"]
            }
            """;
        string fileJson = """
            {
              "formatVersion": 1,
              "profile": "faithful",
              "fileId": "world",
              "entries": [],
              "commands": [
                {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                {"label":"L0001","op":"equipItem","equipPartWord":14,"itemId":160,"next":"L0002","source":{"index":1,"opcode":24,"operands":[14,160,0]}},
                {"label":"L0002","op":"setExtraAttr","equipPartWord":14,"field":17,"value":25,"next":"L0003","source":{"index":2,"opcode":23,"operands":[14,17,25]}},
                {"label":"L0003","op":"setExtraAttr","equipPartWord":14,"field":19,"value":10,"next":"L0004","source":{"index":3,"opcode":23,"operands":[14,19,10]}},
                {"label":"L0004","op":"setStatusPlayer","status":6,"rounds":9999,"next":"L0005","source":{"index":4,"opcode":45,"operands":[6,9999,0]}},
                {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
              ]
            }
            """;

        var events = TriggerEventCollection.Parse(indexJson, new Dictionary<string, string> { ["world"] = fileJson });
        var (binding, equipObj) = events.ResolveEquipmentScript(objectId: 160, scriptOnEquip: 1, equipableRoleMask: 0b000101);

        Assert.Equal(160, binding.ObjectId);
        Assert.Equal(3, binding.Part); // 14 - 0x0B = 3 (kBodyPartHand)
        Assert.Equal(0b000101, binding.EquipableRoleMask);
        Assert.True(binding.Eligible(0));
        Assert.False(binding.Eligible(1));
        Assert.True(binding.Eligible(2));

        Assert.Equal(160, equipObj.ObjectId);
        Assert.Equal(BattleEquipmentState.RoleCount, equipObj.Effects.Count);
        for (int r = 0; r < BattleEquipmentState.RoleCount; r++)
        {
            Assert.Equal(25, equipObj.Effects[r].Attack);
            Assert.Equal(10, equipObj.Effects[r].Defense);
            Assert.Equal(9999, equipObj.Effects[r].Statuses[6]);
        }
    }

    [Fact]
    public void ResolveEquipmentScript_zero_script_returns_safe_zero_effects()
    {
        string indexJson = """
            {
              "formatVersion": 1,
              "profile": "faithful",
              "source": {
                "archive": "SSS.MKF",
                "chunk": 4,
                "byteOrder": "little",
                "instructionCount": 1,
                "byteLength": 8,
                "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
              },
              "files": ["world"]
            }
            """;
        string fileJson = """
            {
              "formatVersion": 1,
              "profile": "faithful",
              "fileId": "world",
              "entries": [],
              "commands": [
                {"label":"L0000","op":"end","mode":"keep","next":null,"source":{"index":0,"opcode":0,"operands":[0,0,0]}}
              ]
            }
            """;

        var events = TriggerEventCollection.Parse(indexJson, new Dictionary<string, string> { ["world"] = fileJson });
        var (binding, equipObj) = events.ResolveEquipmentScript(objectId: 161, scriptOnEquip: 0, equipableRoleMask: 1);

        Assert.Equal(161, binding.ObjectId);
        Assert.Equal(0, binding.Part);
        Assert.Equal(0, equipObj.Effects[0].Attack);
        Assert.Equal(0, equipObj.Effects[0].Defense);
    }
}
