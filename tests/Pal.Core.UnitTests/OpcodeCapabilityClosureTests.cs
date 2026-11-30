using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Pal.Core.Tests;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class OpcodeCapabilityClosureTests
{
    private sealed class FixedRandom : IBattleRandom
    {
        public int NextInclusive(int from, int to) => from;
        public float NextInclusive(float from, float to) => from;
    }

    private static DialogueLanguagePackage MinimalLanguage() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("A")])]);

    private static TriggerEventCollection BuildSingleCommandCollection(string commandJson, bool isAutoEntry = false)
    {
        string targetLabel = isAutoEntry ? "L0002" : "L0001";
        int targetAddr = isAutoEntry ? 2 : 1;
        string sharedJson = $$$"""
        {
          "formatVersion": 1,
          "profile": "faithful",
          "fileId": "shared",
          "entries": [
            {"id":"testEntry","owner":{"type":"eventObject","id":5},"slot":"wTriggerScript","kind":"trigger","target":"{{{targetLabel}}}","sourceAddress":{{{targetAddr}}}}
          ],
          "commands": [
            {"label":"L0000","op":"raw","next":"L0001","source":{"index":0,"opcode":134,"operands":[0,65535,8]}},
            {{{commandJson}}},
            {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
          ]
        }
        """;
        const string indexJson = """
        {
          "formatVersion": 1,
          "profile": "faithful",
          "source": {"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":3,"byteLength":24,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},
          "files": ["shared"]
        }
        """;
        return TriggerEventCollection.Parse(indexJson, new Dictionary<string, string> { ["shared"] = sharedJson });
    }

    private static DynamicEventSession CreateAutoSession(TriggerEventCollection events)
    {
        var sprite = new SceneSprite(42, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24)));
        var rules = new StaticSceneRules(
            new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]),
            [
                new SceneObject(5, 304, 328, 2, 0, 0, 42, 3, 0, 0, sprite) { TriggerMode = 1, TriggerEntry = 2, AutoEntry = 1 }
            ]);
        var leader = DynamicEventSessionTests.DynamicFixture.Leader();
        var entry = events.GetEntry("shared", "testEntry");
        var roles = new RoleLiveState([
            new BattleRoleSnapshot(0, 1, 100, 100, 50, 50, new BattleExperienceSnapshot(0, 1, 0),
                new Dictionary<string, BattleExperienceSnapshot>(), new int[6], new int[32], new int[9], 0)
        ]);
        var equip = BattleEquipmentState.CreateEmpty();
        var poisons = new PartyPoisonState([0], [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()], new Dictionary<int, int>());
        return new DynamicEventSession(rules, leader, events, MinimalLanguage(), entry, 1, 0, 0,
            random: new FixedRandom(), cashLiveState: new CashLiveState(100), inventoryLiveState: new InventoryLiveState([]),
            roleLiveState: roles, equipmentState: equip, partyPoisons: poisons, storeZeroItems: [101]);
    }

    [Fact]
    public void DynamicEventSession_SupportedOpcodes_matches_real_ValidateAutoClosure_bidirectionally()
    {
        // 1. Every opcode declared in DynamicEventSession.SupportedOpcodes MUST be accepted by real ValidateAutoClosure.
        var autoSamples = new Dictionary<int, string>
        {
            [0x0000] = """{"label":"L0001","op":"end","mode":"keep","next":"L0002","source":{"index":1,"opcode":0,"operands":[0,0,0]}}""",
            [0x0001] = """{"label":"L0001","op":"end","mode":"advance","next":"L0002","source":{"index":1,"opcode":1,"operands":[0,0,0]}}""",
            [0x0002] = """{"label":"L0001","op":"end","mode":"redirect","to":"L0002","limit":0,"next":"L0002","source":{"index":1,"opcode":2,"operands":[2,0,0]}}""",
            [0x0003] = """{"label":"L0001","op":"goto","to":"L0002","limit":0,"next":"L0002","source":{"index":1,"opcode":3,"operands":[2,0,0]}}""",
            [0x0004] = """{"label":"L0001","op":"call","to":"L0002","eventObjectId":0,"next":"L0002","source":{"index":1,"opcode":4,"operands":[2,0,0]}}""",
            [0x0006] = """{"label":"L0001","op":"randomJump","rate":50,"to":"L0002","next":"L0002","source":{"index":1,"opcode":6,"operands":[50,2,0]}}""",
            [0x0009] = """{"label":"L0001","op":"waitUpdate","frames":1,"runTriggers":0,"updateGestures":0,"next":"L0002","source":{"index":1,"opcode":9,"operands":[1,0,0]}}""",
            [0x000B] = """{"label":"L0001","op":"walkStep","direction":0,"next":"L0002","source":{"index":1,"opcode":11,"operands":[0,0,0]}}""",
            [0x000C] = """{"label":"L0001","op":"walkStep","direction":1,"next":"L0002","source":{"index":1,"opcode":12,"operands":[0,0,0]}}""",
            [0x000D] = """{"label":"L0001","op":"walkStep","direction":2,"next":"L0002","source":{"index":1,"opcode":13,"operands":[0,0,0]}}""",
            [0x000E] = """{"label":"L0001","op":"walkStep","direction":3,"next":"L0002","source":{"index":1,"opcode":14,"operands":[0,0,0]}}""",
            [0x000F] = """{"label":"L0001","op":"face","direction":0,"frame":0,"next":"L0002","source":{"index":1,"opcode":15,"operands":[0,0,0]}}""",
            [0x0010] = """{"label":"L0001","op":"walkTo","x":5,"y":5,"h":0,"next":"L0002","source":{"index":1,"opcode":16,"operands":[5,5,0]}}""",
            [0x0011] = """{"label":"L0001","op":"walkToSlow","x":5,"y":5,"h":0,"next":"L0002","source":{"index":1,"opcode":17,"operands":[5,5,0]}}""",
            [0x0012] = """{"label":"L0001","op":"setObjectPositionRelativeToParty","eventObjectId":0,"xOffset":0,"yOffset":0,"next":"L0002","source":{"index":1,"opcode":18,"operands":[0,0,0]}}""",
            [0x0013] = """{"label":"L0001","op":"setObjectPosition","eventObjectId":0,"x":10,"y":10,"next":"L0002","source":{"index":1,"opcode":19,"operands":[0,10,10]}}""",
            [0x0014] = """{"label":"L0001","op":"setObjectGesture","frame":0,"next":"L0002","source":{"index":1,"opcode":20,"operands":[0,0,0]}}""",
            [0x0015] = """{"label":"L0001","op":"setPartyFacing","direction":0,"gesture":0,"memberIndex":0,"next":"L0002","source":{"index":1,"opcode":21,"operands":[0,0,0]}}""",
            [0x0016] = """{"label":"L0001","op":"setObjectFacing","eventObjectId":5,"direction":0,"frame":0,"next":"L0002","source":{"index":1,"opcode":22,"operands":[5,0,0]}}""",
            [0x0017] = """{"label":"L0001","op":"setExtraAttr","equipPartWord":11,"field":17,"value":5,"next":"L0002","source":{"index":1,"opcode":23,"operands":[11,17,5]}}""",
            [0x0018] = """{"label":"L0001","op":"equipItem","equipPartWord":11,"itemId":1,"next":"L0002","source":{"index":1,"opcode":24,"operands":[11,1,0]}}""",
            [0x0019] = """{"label":"L0001","op":"incPlayerAttr","field":17,"delta":5,"roleOperand":1,"next":"L0002","source":{"index":1,"opcode":25,"operands":[17,5,1]}}""",
            [0x001A] = """{"label":"L0001","op":"setPlayerStat","field":17,"value":5,"roleOperand":1,"next":"L0002","source":{"index":1,"opcode":26,"operands":[17,5,1]}}""",
            [0x001B] = """{"label":"L0001","op":"changeHp","scope":0,"amount":10,"next":"L0002","source":{"index":1,"opcode":27,"operands":[0,10,0]}}""",
            [0x001C] = """{"label":"L0001","op":"changeMp","scope":0,"amount":10,"next":"L0002","source":{"index":1,"opcode":28,"operands":[0,10,0]}}""",
            [0x001D] = """{"label":"L0001","op":"changeHpMp","scope":0,"amount":10,"next":"L0002","source":{"index":1,"opcode":29,"operands":[0,10,0]}}""",
            [0x001E] = """{"label":"L0001","op":"changeCash","amount":10,"to":"L0002","next":"L0002","source":{"index":1,"opcode":30,"operands":[10,2,0]}}""",
            [0x001F] = """{"label":"L0001","op":"addItem","itemId":1,"count":1,"next":"L0002","source":{"index":1,"opcode":31,"operands":[1,1,0]}}""",
            [0x0020] = """{"label":"L0001","op":"removeItem","itemId":1,"count":1,"shortageTarget":"L0002","next":"L0002","source":{"index":1,"opcode":32,"operands":[1,1,2]}}""",
            [0x0021] = """{"label":"L0001","op":"inflictDamageToEnemy","scope":0,"damage":10,"next":"L0002","source":{"index":1,"opcode":33,"operands":[0,10,0]}}""",
            [0x0022] = """{"label":"L0001","op":"revivePlayer","scope":0,"healthTenths":5,"next":"L0002","source":{"index":1,"opcode":34,"operands":[0,5,0]}}""",
            [0x0023] = """{"label":"L0001","op":"removeEquipment","playerRole":0,"partWord":0,"next":"L0002","source":{"index":1,"opcode":35,"operands":[0,0,0]}}""",
            [0x0024] = """{"label":"L0001","op":"setAutoEntry","eventObjectId":0,"entry":0,"next":"L0002","source":{"index":1,"opcode":36,"operands":[0,0,0]}}""",
            [0x0025] = """{"label":"L0001","op":"setTriggerEntry","eventObjectId":0,"entry":0,"next":"L0002","source":{"index":1,"opcode":37,"operands":[0,0,0]}}""",
            [0x0026] = """{"label":"L0001","op":"showBuyMenu","storeId":0,"next":"L0002","source":{"index":1,"opcode":38,"operands":[0,0,0]}}""",
            [0x0027] = """{"label":"L0001","op":"showSellMenu","next":"L0002","source":{"index":1,"opcode":39,"operands":[0,0,0]}}""",
            [0x0028] = """{"label":"L0001","op":"applyPoisonToEnemy","scope":0,"objectId":10,"next":"L0002","source":{"index":1,"opcode":40,"operands":[0,10,0]}}""",
            [0x0029] = """{"label":"L0001","op":"applyPoisonToPlayer","scope":0,"objectId":10,"next":"L0002","source":{"index":1,"opcode":41,"operands":[0,10,0]}}""",
            [0x002A] = """{"label":"L0001","op":"curePoisonByObjectIdForEnemy","scope":0,"objectId":10,"next":"L0002","source":{"index":1,"opcode":42,"operands":[0,10,0]}}""",
            [0x002B] = """{"label":"L0001","op":"curePoisonByObjectIdForPlayer","scope":0,"objectId":10,"next":"L0002","source":{"index":1,"opcode":43,"operands":[0,10,0]}}""",
            [0x002C] = """{"label":"L0001","op":"curePoisonsByLevel","scope":0,"maxLevel":3,"next":"L0002","source":{"index":1,"opcode":44,"operands":[0,3,0]}}""",
            [0x002D] = """{"label":"L0001","op":"setStatusPlayer","status":5,"rounds":3,"next":"L0002","source":{"index":1,"opcode":45,"operands":[5,3,0]}}""",
            [0x002E] = """{"label":"L0001","op":"setStatusEnemy","status":2,"rounds":3,"to":"L0002","next":"L0002","source":{"index":1,"opcode":46,"operands":[2,3,2]}}""",
            [0x002F] = """{"label":"L0001","op":"clearPlayerStatus","status":5,"next":"L0002","source":{"index":1,"opcode":47,"operands":[5,0,0]}}""",
            [0x0030] = """{"label":"L0001","op":"boostStat","field":17,"percent":20,"roleOperand":1,"next":"L0002","source":{"index":1,"opcode":48,"operands":[17,20,1]}}""",
            [0x0031] = """{"label":"L0001","op":"changeBattleSprite","battleSprite":2,"next":"L0002","source":{"index":1,"opcode":49,"operands":[2,0,0]}}""",
            [0x0033] = """{"label":"L0001","op":"collectEnemyForItems","to":"L0002","next":"L0002","source":{"index":1,"opcode":51,"operands":[2,0,0]}}""",
            [0x0034] = """{"label":"L0001","op":"transformCollectedEnemies","to":"L0002","next":"L0002","source":{"index":1,"opcode":52,"operands":[2,0,0]}}""",
            [0x0035] = """{"label":"L0001","op":"shakeScreen","times":1,"level":4,"next":"L0002","source":{"index":1,"opcode":53,"operands":[1,4,0]}}""",
            [0x0036] = """{"label":"L0001","op":"setPlayingRng","rngId":1,"next":"L0002","source":{"index":1,"opcode":54,"operands":[1,0,0]}}""",
            [0x0037] = """{"label":"L0001","op":"playRng","startFrame":0,"endFrame":0,"speed":0,"next":"L0002","source":{"index":1,"opcode":55,"operands":[0,0,0]}}""",
            [0x0038] = """{"label":"L0001","op":"teleportParty","to":"L0002","next":"L0002","source":{"index":1,"opcode":56,"operands":[2,0,0]}}""",
            [0x0039] = """{"label":"L0001","op":"drainHpFromEnemy","amount":10,"next":"L0002","source":{"index":1,"opcode":57,"operands":[10,0,0]}}""",
            [0x003A] = """{"label":"L0001","op":"playerFlee","to":"L0002","next":"L0002","source":{"index":1,"opcode":58,"operands":[2,0,0]}}""",
            [0x003F] = """{"label":"L0001","op":"rideEventObjectSlow","x":5,"y":5,"h":0,"next":"L0002","source":{"index":1,"opcode":63,"operands":[5,5,0]}}""",
            [0x0040] = """{"label":"L0001","op":"setTriggerMode","eventObjectId":0,"mode":1,"next":"L0002","source":{"index":1,"opcode":64,"operands":[0,1,0]}}""",
            [0x0041] = """{"label":"L0001","op":"markFailed","next":"L0002","source":{"index":1,"opcode":65,"operands":[0,0,0]}}""",
            [0x0042] = """{"label":"L0001","op":"simulateMagic","magicId":1,"baseDamage":10,"enemyOperand":0,"next":"L0002","source":{"index":1,"opcode":66,"operands":[1,10,0]}}""",
            [0x0043] = """{"label":"L0001","op":"setMusic","musicId":1,"mode":0,"next":"L0002","source":{"index":1,"opcode":67,"operands":[1,0,0]}}""",
            [0x0044] = """{"label":"L0001","op":"rideEventObject","x":5,"y":5,"h":0,"next":"L0002","source":{"index":1,"opcode":68,"operands":[5,5,0]}}""",
            [0x0045] = """{"label":"L0001","op":"setBattleMusic","battleMusicId":1,"next":"L0002","source":{"index":1,"opcode":69,"operands":[1,0,0]}}""",
            [0x0046] = """{"label":"L0001","op":"setPartyPos","x":5,"y":5,"h":0,"next":"L0002","source":{"index":1,"opcode":70,"operands":[5,5,0]}}""",
            [0x0047] = """{"label":"L0001","op":"playSound","soundId":1,"next":"L0002","source":{"index":1,"opcode":71,"operands":[1,0,0]}}""",
            [0x0049] = """{"label":"L0001","op":"setState","eventObjectId":0,"state":1,"next":"L0002","source":{"index":1,"opcode":73,"operands":[0,1,0]}}""",
            [0x004A] = """{"label":"L0001","op":"setBattlefield","battlefieldId":1,"next":"L0002","source":{"index":1,"opcode":74,"operands":[1,0,0]}}""",
            [0x004B] = """{"label":"L0001","op":"nullifyObject","next":"L0002","source":{"index":1,"opcode":75,"operands":[0,0,0]}}""",
            [0x004C] = """{"label":"L0001","op":"chasePlayer","chaseRange":8,"speed":4,"floating":0,"next":"L0002","source":{"index":1,"opcode":76,"operands":[8,4,0]}}""",
            [0x004D] = """{"label":"L0001","op":"waitForAnyKey","next":"L0002","source":{"index":1,"opcode":77,"operands":[0,0,0]}}""",
            [0x004E] = """{"label":"L0001","op":"requestReload","next":"L0002","source":{"index":1,"opcode":78,"operands":[0,0,0]}}""",
            [0x004F] = """{"label":"L0001","op":"fadeToRed","next":"L0002","source":{"index":1,"opcode":79,"operands":[0,0,0]}}""",
            [0x0050] = """{"label":"L0001","op":"fadeOut","delay":1,"next":"L0002","source":{"index":1,"opcode":80,"operands":[1,0,0]}}""",
            [0x0051] = """{"label":"L0001","op":"fadeIn","delay":1,"next":"L0002","source":{"index":1,"opcode":81,"operands":[1,0,0]}}""",
            [0x0052] = """{"label":"L0001","op":"hide","frames":0,"next":"L0002","source":{"index":1,"opcode":82,"operands":[0,0,0]}}""",
            [0x0053] = """{"label":"L0001","op":"useDayPalette","next":"L0002","source":{"index":1,"opcode":83,"operands":[0,0,0]}}""",
            [0x0054] = """{"label":"L0001","op":"useNightPalette","next":"L0002","source":{"index":1,"opcode":84,"operands":[0,0,0]}}""",
            [0x0055] = """{"label":"L0001","op":"addMagic","magicId":301,"roleOperand":1,"next":"L0002","source":{"index":1,"opcode":85,"operands":[301,1,0]}}""",
            [0x0056] = """{"label":"L0001","op":"removeMagic","magicId":301,"roleOperand":1,"next":"L0002","source":{"index":1,"opcode":86,"operands":[301,1,0]}}""",
            [0x0057] = """{"label":"L0001","op":"setMagicBaseDamageByMp","magicId":1,"mpMultiplier":8,"next":"L0002","source":{"index":1,"opcode":87,"operands":[1,8,0]}}""",
            [0x0058] = """{"label":"L0001","op":"itemShortageJump","itemId":1,"count":1,"to":"L0002","next":"L0002","source":{"index":1,"opcode":88,"operands":[1,1,2]}}""",
            [0x0059] = """{"label":"L0001","op":"changeScene","sceneId":2,"next":"L0002","source":{"index":1,"opcode":89,"operands":[2,0,0]}}""",
            [0x005A] = """{"label":"L0001","op":"halveHp","next":"L0002","source":{"index":1,"opcode":90,"operands":[0,0,0]}}""",
            [0x005B] = """{"label":"L0001","op":"halveEnemyHp","maxDamage":100,"next":"L0002","source":{"index":1,"opcode":91,"operands":[100,0,0]}}""",
            [0x005C] = """{"label":"L0001","op":"setBattleHidingTime","units":3,"next":"L0002","source":{"index":1,"opcode":92,"operands":[3,0,0]}}""",
            [0x005D] = """{"label":"L0001","op":"playerLacksPoisonJump","objectId":10,"to":"L0002","next":"L0002","source":{"index":1,"opcode":93,"operands":[10,2,0]}}""",
            [0x005E] = """{"label":"L0001","op":"enemyLacksPoisonJump","objectId":10,"to":"L0002","next":"L0002","source":{"index":1,"opcode":94,"operands":[10,2,0]}}""",
            [0x005F] = """{"label":"L0001","op":"killPlayer","next":"L0002","source":{"index":1,"opcode":95,"operands":[0,0,0]}}""",
            [0x0060] = """{"label":"L0001","op":"killEnemy","next":"L0002","source":{"index":1,"opcode":96,"operands":[0,0,0]}}""",
            [0x0061] = """{"label":"L0001","op":"notPoisonedJump","to":"L0002","next":"L0002","source":{"index":1,"opcode":97,"operands":[2,0,0]}}""",
            [0x0062] = """{"label":"L0001","op":"pauseEnemyChasing","cycles":5,"next":"L0002","source":{"index":1,"opcode":98,"operands":[5,0,0]}}""",
            [0x0063] = """{"label":"L0001","op":"speedUpEnemyChasing","cycles":5,"next":"L0002","source":{"index":1,"opcode":99,"operands":[5,0,0]}}""",
            [0x0064] = """{"label":"L0001","op":"enemyHpAboveJump","percent":50,"to":"L0002","next":"L0002","source":{"index":1,"opcode":100,"operands":[50,2,0]}}""",
            [0x0065] = """{"label":"L0001","op":"setPlayerSprite","playerRole":0,"spriteNum":2,"reload":0,"next":"L0002","source":{"index":1,"opcode":101,"operands":[0,2,0]}}""",
            [0x0066] = """{"label":"L0001","op":"throwWeapon","magicId":1,"damageUnits":10,"next":"L0002","source":{"index":1,"opcode":102,"operands":[1,10,0]}}""",
            [0x0067] = """{"label":"L0001","op":"enemyUseMagic","magicId":1,"magicRate":10,"next":"L0002","source":{"index":1,"opcode":103,"operands":[1,10,0]}}""",
            [0x0068] = """{"label":"L0001","op":"enemyTurnJump","to":"L0002","next":"L0002","source":{"index":1,"opcode":104,"operands":[2,0,0]}}""",
            [0x0069] = """{"label":"L0001","op":"enemyEscape","next":"L0002","source":{"index":1,"opcode":105,"operands":[0,0,0]}}""",
            [0x006A] = """{"label":"L0001","op":"stealFromEnemy","stealRate":5,"next":"L0002","source":{"index":1,"opcode":106,"operands":[5,0,0]}}""",
            [0x006B] = """{"label":"L0001","op":"blowAwayEnemies","strength":10,"next":"L0002","source":{"index":1,"opcode":107,"operands":[10,0,0]}}""",
            [0x006C] = """{"label":"L0001","op":"walkNpcStep","eventObjectId":0,"xOffset":0,"yOffset":0,"next":"L0002","source":{"index":1,"opcode":108,"operands":[0,0,0]}}""",
            [0x006D] = """{"label":"L0001","op":"setSceneScripts","sceneId":1,"onEnter":0,"onTeleport":0,"next":"L0002","source":{"index":1,"opcode":109,"operands":[1,0,0]}}""",
            [0x006E] = """{"label":"L0001","op":"moveParty","xOffset":0,"yOffset":0,"layerUnits":0,"next":"L0002","source":{"index":1,"opcode":110,"operands":[0,0,0]}}""",
            [0x006F] = """{"label":"L0001","op":"syncState","eventObjectId":5,"state":1,"next":"L0002","source":{"index":1,"opcode":111,"operands":[5,1,0]}}""",
            [0x0070] = """{"label":"L0001","op":"partyWalkToSlow","x":5,"y":5,"h":0,"next":"L0002","source":{"index":1,"opcode":112,"operands":[5,5,0]}}""",
            [0x0071] = """{"label":"L0001","op":"waveScreen","level":10,"progression":0,"next":"L0002","source":{"index":1,"opcode":113,"operands":[10,0,0]}}""",
            [0x0073] = """{"label":"L0001","op":"fadeScene","speed":1,"next":"L0002","source":{"index":1,"opcode":115,"operands":[1,0,0]}}""",
            [0x0074] = """{"label":"L0001","op":"partyHpNotFullJump","to":"L0002","next":"L0002","source":{"index":1,"opcode":116,"operands":[2,0,0]}}""",
            [0x0075] = """{"label":"L0001","op":"setParty","roleId0":1,"roleId1":0,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,0,0]}}""",
            [0x0076] = """{"label":"L0001","op":"showFbp","fbpId":65535,"fade":0,"next":"L0002","source":{"index":1,"opcode":118,"operands":[65535,0,0]}}""",
            [0x0077] = """{"label":"L0001","op":"stopMusic","fadeUnits":0,"next":"L0002","source":{"index":1,"opcode":119,"operands":[0,0,0]}}""",
            [0x0078] = """{"label":"L0001","op":"noop","next":"L0002","source":{"index":1,"opcode":120,"operands":[0,0,0]}}""",
            [0x0079] = """{"label":"L0001","op":"roleInPartyJump","roleNameWord":36,"to":"L0002","next":"L0002","source":{"index":1,"opcode":121,"operands":[36,2,0]}}""",
            [0x007A] = """{"label":"L0001","op":"partyWalkTo","x":5,"y":5,"h":0,"next":"L0002","source":{"index":1,"opcode":122,"operands":[5,5,0]}}""",
            [0x007B] = """{"label":"L0001","op":"partyWalkToFast","x":5,"y":5,"h":0,"next":"L0002","source":{"index":1,"opcode":123,"operands":[5,5,0]}}""",
            [0x007C] = """{"label":"L0001","op":"walkToFast","x":5,"y":5,"h":0,"next":"L0002","source":{"index":1,"opcode":124,"operands":[5,5,0]}}""",
            [0x007D] = """{"label":"L0001","op":"moveObject","eventObjectId":0,"xOffset":0,"yOffset":0,"next":"L0002","source":{"index":1,"opcode":125,"operands":[0,0,0]}}""",
            [0x007E] = """{"label":"L0001","op":"setObjectLayer","eventObjectId":0,"layer":0,"next":"L0002","source":{"index":1,"opcode":126,"operands":[0,0,0]}}""",
            [0x007F] = """{"label":"L0001","op":"moveViewport","xOffset":0,"yOffset":0,"frames":0,"next":"L0002","source":{"index":1,"opcode":127,"operands":[0,0,0]}}""",
            [0x0080] = """{"label":"L0001","op":"toggleDayNightPalette","paletteOnly":1,"next":"L0002","source":{"index":1,"opcode":128,"operands":[1,0,0]}}""",
            [0x0081] = """{"label":"L0001","op":"notFacingObjectJump","eventObjectId":5,"zoneUnits":1,"to":"L0002","next":"L0002","source":{"index":1,"opcode":129,"operands":[5,1,2]}}""",
            [0x0082] = """{"label":"L0001","op":"walkToFastest","x":5,"y":5,"h":0,"next":"L0002","source":{"index":1,"opcode":130,"operands":[5,5,0]}}""",
            [0x0083] = """{"label":"L0001","op":"objectOutOfZoneJump","eventObjectId":5,"zoneUnits":1,"to":"L0002","next":"L0002","source":{"index":1,"opcode":131,"operands":[5,1,2]}}""",
            [0x0084] = """{"label":"L0001","op":"placeUsedItem","eventObjectId":5,"state":2,"to":"L0002","next":"L0002","source":{"index":1,"opcode":132,"operands":[5,2,2]}}""",
            [0x0085] = """{"label":"L0001","op":"delay","delayUnits":1,"next":"L0002","source":{"index":1,"opcode":133,"operands":[1,0,0]}}""",
            [0x0086] = """{"label":"L0001","op":"itemNotEquippedJump","itemId":1,"count":1,"to":"L0002","next":"L0002","source":{"index":1,"opcode":134,"operands":[1,1,2]}}""",
            [0x0087] = """{"label":"L0001","op":"animateObject","eventObjectId":0,"next":"L0002","source":{"index":1,"opcode":135,"operands":[0,0,0]}}""",
            [0x0088] = """{"label":"L0001","op":"setMagicBaseDamageByCash","magicId":1,"next":"L0002","source":{"index":1,"opcode":136,"operands":[1,0,0]}}""",
            [0x0089] = """{"label":"L0001","op":"setBattleResult","result":3,"next":"L0002","source":{"index":1,"opcode":137,"operands":[3,0,0]}}""",
            [0x008A] = """{"label":"L0001","op":"enableAutoBattle","next":"L0002","source":{"index":1,"opcode":138,"operands":[0,0,0]}}""",
            [0x008B] = """{"label":"L0001","op":"setPalette","paletteId":1,"next":"L0002","source":{"index":1,"opcode":139,"operands":[1,0,0]}}""",
            [0x008C] = """{"label":"L0001","op":"colorFade","color":26,"delay":1,"fromColor":0,"next":"L0002","source":{"index":1,"opcode":140,"operands":[26,1,0]}}""",
            [0x008D] = """{"label":"L0001","op":"increaseLevel","levels":1,"next":"L0002","source":{"index":1,"opcode":141,"operands":[1,0,0]}}""",
            [0x008F] = """{"label":"L0001","op":"halveCash","next":"L0002","source":{"index":1,"opcode":143,"operands":[0,0,0]}}""",
            [0x0090] = """{"label":"L0001","op":"setObjectScript","objectId":1,"value":0,"slotIndex":0,"next":"L0002","source":{"index":1,"opcode":144,"operands":[1,0,0]}}""",
            [0x0091] = """{"label":"L0001","op":"notFirstOfKindJump","to":"L0002","next":"L0002","source":{"index":1,"opcode":145,"operands":[2,0,0]}}""",
            [0x0092] = """{"label":"L0001","op":"showMagicCastAnimation","playerOperand":0,"next":"L0002","source":{"index":1,"opcode":146,"operands":[0,0,0]}}""",
            [0x0093] = """{"label":"L0001","op":"sceneFade","step":1,"next":"L0002","source":{"index":1,"opcode":147,"operands":[1,0,0]}}""",
            [0x0094] = """{"label":"L0001","op":"stateMatchJump","eventObjectId":5,"state":1,"to":"L0002","next":"L0002","source":{"index":1,"opcode":148,"operands":[5,1,2]}}""",
            [0x0095] = """{"label":"L0001","op":"sceneMatchJump","sceneId":1,"to":"L0002","next":"L0002","source":{"index":1,"opcode":149,"operands":[1,2,0]}}""",
            [0x0096] = """{"label":"L0001","op":"showEndingAnimation","next":"L0002","source":{"index":1,"opcode":150,"operands":[0,0,0]}}""",
            [0x0097] = """{"label":"L0001","op":"rideEventObjectFast","x":5,"y":5,"h":0,"next":"L0002","source":{"index":1,"opcode":151,"operands":[5,5,0]}}""",
            [0x0098] = """{"label":"L0001","op":"setFollower","spriteNum0":0,"spriteNum1":0,"next":"L0002","source":{"index":1,"opcode":152,"operands":[0,0,0]}}""",
            [0x0099] = """{"label":"L0001","op":"changeSceneMap","sceneId":1,"mapNum":2,"next":"L0002","source":{"index":1,"opcode":153,"operands":[1,2,0]}}""",
            [0x009A] = """{"label":"L0001","op":"setStateRange","fromEventObjectId":5,"toEventObjectId":5,"state":1,"next":"L0002","source":{"index":1,"opcode":154,"operands":[5,5,1]}}""",
            [0x009B] = """{"label":"L0001","op":"fadeToScene","next":"L0002","source":{"index":1,"opcode":155,"operands":[0,0,0]}}""",
            [0x009C] = """{"label":"L0001","op":"enemyDivide","copies":1,"failTarget":"L0002","next":"L0002","source":{"index":1,"opcode":156,"operands":[1,2,0]}}""",
            [0x009E] = """{"label":"L0001","op":"enemySummon","objectId":0,"count":1,"failTarget":"L0002","next":"L0002","source":{"index":1,"opcode":158,"operands":[0,1,2]}}""",
            [0x009F] = """{"label":"L0001","op":"enemyTransform","objectId":1,"next":"L0002","source":{"index":1,"opcode":159,"operands":[1,0,0]}}""",
            [0x00A0] = """{"label":"L0001","op":"quitGame","next":"L0002","source":{"index":1,"opcode":160,"operands":[0,0,0]}}""",
            [0x00A1] = """{"label":"L0001","op":"gatherParty","next":"L0002","source":{"index":1,"opcode":161,"operands":[0,0,0]}}""",
            [0x00A2] = """{"label":"L0001","op":"randomBranch","count":1,"next":"L0002","source":{"index":1,"opcode":162,"operands":[1,0,0]}}""",
            [0x00A3] = """{"label":"L0001","op":"playCdMusic","track":2,"musicId":14,"next":"L0002","source":{"index":1,"opcode":163,"operands":[2,14,0]}}""",
            [0x00A4] = """{"label":"L0001","op":"scrollFbp","fbpId":74,"speed":15,"next":"L0002","source":{"index":1,"opcode":164,"operands":[74,0,15]}}""",
            [0x00A5] = """{"label":"L0001","op":"showFbpWithEffectSprite","fbpId":76,"effectSprite":635,"fade":7,"next":"L0002","source":{"index":1,"opcode":165,"operands":[76,635,7]}}""",
            [0x00A6] = """{"label":"L0001","op":"backupScreen","next":"L0002","source":{"index":1,"opcode":166,"operands":[0,0,0]}}""",
            [0x00A7] = """{"label":"L0001","op":"advanceEntry","next":"L0002","source":{"index":1,"opcode":167,"operands":[0,0,0]}}""",
            [0xFFFF] = """{"label":"L0001","op":"showDialog","messageId":61,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[61,0,0]}}"""
        };

        Assert.Equal(DynamicEventSession.SupportedOpcodes.Keys.Order().ToArray(), autoSamples.Keys.Order().ToArray());
        foreach (var (code, cmdJson) in autoSamples)
        {
            var events = BuildSingleCommandCollection(cmdJson, isAutoEntry: true);
            var session = CreateAutoSession(events);
            Assert.NotNull(session);
            Assert.Equal(code, DynamicEventSession.SupportedOpcodes[code].Opcode);
        }

        // 2. TriggerSwitchOnly commands MUST be rejected by real ValidateAutoClosure.
        string[] rejectedInAuto =
        [
            """{"label":"L0001","op":"advanceEntry","next":"L0002","source":{"index":1,"opcode":8,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"confirmNoJump","to":"L0002","next":"L0002","source":{"index":1,"opcode":10,"operands":[2,0,0]}}""",
            """{"label":"L0001","op":"redraw","delayUnits":1,"updateGestures":0,"next":"L0002","source":{"index":1,"opcode":5,"operands":[0,1,0]}}""",
            """{"label":"L0001","op":"setDialog","box":"upper","portraitId":0,"color":0,"rngWord":0,"next":"L0002","source":{"index":1,"opcode":60,"operands":[0,0,0]}}"""
        ];
        foreach (string cmdJson in rejectedInAuto)
        {
            var events = BuildSingleCommandCollection(cmdJson, isAutoEntry: true);
            var ex = Assert.Throws<InvalidDataException>(() => CreateAutoSession(events));
            Assert.Contains("auto", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void TriggerScriptSession_SupportedOpcodes_matches_real_ValidateCapabilityClosure_bidirectionally()
    {
        var supported = TriggerScriptSession.SupportedOpcodes;
        Assert.Equal(164, supported.Count);
        Assert.Contains(0x000A, supported.Keys);
        Assert.Contains(0x004D, supported.Keys);
        Assert.Contains(0x0085, supported.Keys);
        Assert.Contains(0x008E, supported.Keys);
        Assert.Contains(0x00A2, supported.Keys);
        Assert.DoesNotContain(0x00A7, supported.Keys);
        Assert.Equal(OpcodeSupportLevel.Full, supported[0x0030].Level);
        Assert.Equal(OpcodeSupportLevel.Full, supported[0x003E].Level);
        Assert.Equal(OpcodeSupportLevel.Full, supported[0x0045].Level);
        Assert.Equal(OpcodeSupportLevel.Full, supported[0x0047].Level);
        Assert.Equal(OpcodeSupportLevel.Full, supported[0x0077].Level);
        Assert.Equal(OpcodeSupportLevel.Full, supported[0x0092].Level);
        Assert.Equal(OpcodeSupportLevel.Full, supported[0x00A3].Level);
        Assert.Equal(OpcodeSupportLevel.Full, supported[0x001B].Level);
        Assert.Equal(OpcodeSupportLevel.Full, supported[0x001C].Level);
        Assert.Equal(OpcodeSupportLevel.Full, supported[0x0020].Level);
        Assert.Equal(OpcodeSupportLevel.Full, supported[0x0022].Level);

        foreach (var (code, cap) in supported)
        {
            Assert.Equal(code, cap.Opcode);
            Assert.False(string.IsNullOrWhiteSpace(cap.Verb));
            Assert.False(string.IsNullOrWhiteSpace(cap.FormatCell()));
        }

        // 1. Verify real TriggerScriptSession.Start (ValidateCapabilityClosure) accepts representative supported trigger commands.
        string[] acceptedTriggerCommands =
        [
            """{"label":"L0001","op":"end","mode":"keep","next":"L0002","source":{"index":1,"opcode":0,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"goto","to":"L0002","limit":0,"next":"L0002","source":{"index":1,"opcode":3,"operands":[2,0,0]}}""",
            """{"label":"L0001","op":"call","to":"L0002","eventObjectId":0,"next":"L0002","source":{"index":1,"opcode":4,"operands":[2,0,0]}}""",
            """{"label":"L0001","op":"advanceEntry","next":"L0002","source":{"index":1,"opcode":8,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"confirmNoJump","to":"L0002","next":"L0002","source":{"index":1,"opcode":10,"operands":[2,0,0]}}""",
            """{"label":"L0001","op":"setMusic","musicId":1,"mode":0,"next":"L0002","source":{"index":1,"opcode":67,"operands":[1,0,0]}}""",
            """{"label":"L0001","op":"waitForAnyKey","next":"L0002","source":{"index":1,"opcode":77,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"fadeToRed","next":"L0002","source":{"index":1,"opcode":79,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"requestReload","next":"L0002","source":{"index":1,"opcode":78,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"noop","next":"L0002","source":{"index":1,"opcode":120,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"delay","delayUnits":1,"next":"L0002","source":{"index":1,"opcode":133,"operands":[1,0,0]}}""",
            """{"label":"L0001","op":"randomBranch","count":1,"next":"L0002","source":{"index":1,"opcode":162,"operands":[1,0,0]}}""",
            """{"label":"L0001","op":"markFailed","next":"L0002","source":{"index":1,"opcode":65,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"showDialog","messageId":61,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[61,0,0]}}""",
            """{"label":"L0001","op":"setDialog","box":"upper","portraitId":0,"color":0,"rngWord":0,"next":"L0002","source":{"index":1,"opcode":60,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"setDialog","box":"centerWindow","color":0,"next":"L0002","source":{"index":1,"opcode":62,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"restoreScreen","next":"L0002","source":{"index":1,"opcode":142,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"walkStep","direction":0,"next":"L0002","source":{"index":1,"opcode":11,"operands":[0,0,0]}}""",
            """{"label":"L0001","op":"setState","eventObjectId":0,"state":1,"next":"L0002","source":{"index":1,"opcode":73,"operands":[0,1,0]}}""",
            """{"label":"L0001","op":"hide","frames":0,"next":"L0002","source":{"index":1,"opcode":82,"operands":[0,0,0]}}"""
        ];
        var lang = MinimalLanguage();
        var baseFixture = new DynamicEventSessionTests.DynamicFixture();
        foreach (string cmdJson in acceptedTriggerCommands)
        {
            var events = BuildSingleCommandCollection(cmdJson);
            var world = new DynamicEventSession(baseFixture.Rules(), DynamicEventSessionTests.DynamicFixture.Leader(),
                baseFixture.Load(), lang, baseFixture.Load().GetEntry("scene", "npc"), 1, 0, 0).World;
            var session = new TriggerScriptSession(events, lang, world, random: new FixedRandom());
            session.Start("shared", "testEntry", 5);
            Assert.NotEqual(Guid.Empty, session.CallId);
        }

        // 2. Verify real ValidateCapabilityClosure rejects an unsupported raw opcode and 0x00A7 before any state mutation.
        var unsupportedRaw = BuildSingleCommandCollection(
            """{"label":"L0001","op":"raw","next":"L0002","source":{"index":1,"opcode":139,"operands":[0,0,0]}}""");
        var badSession = new TriggerScriptSession(unsupportedRaw, lang);
        var ex = Assert.Throws<InvalidDataException>(() => badSession.Start("shared", "testEntry", 5));
        Assert.Contains("unsupported", ex.Message, StringComparison.OrdinalIgnoreCase);

        var autoOnlyA7 = BuildSingleCommandCollection(
            """{"label":"L0001","op":"advanceEntry","next":"L0002","source":{"index":1,"opcode":167,"operands":[0,0,0]}}""");
        var a7Session = new TriggerScriptSession(autoOnlyA7, lang);
        Assert.Throws<InvalidDataException>(() => a7Session.Start("shared", "testEntry", 5));

        // 3. Verify exact verb set parity against SupportedOpcodes.
        var expectedVerbs = new HashSet<string>(StringComparer.Ordinal)
        {
            "end", "goto", "call", "redraw", "randomJump", "startBattle", "advanceEntry",
            "waitUpdate", "confirmNoJump", "walkStep", "face", "walkTo", "walkToSlow",
            "setObjectPositionRelativeToParty", "setObjectPosition", "setObjectGesture",
            "setPartyFacing", "setObjectFacing", "setExtraAttr", "equipItem", "incPlayerAttr",
            "setPlayerStat", "changeHp", "changeMp", "changeHpMp", "changeCash", "addItem",
            "removeItem", "revivePlayer", "removeEquipment", "setAutoEntry", "setTriggerEntry",
            "showBuyMenu", "showSellMenu", "applyPoisonToPlayer", "curePoisonByObjectIdForPlayer",
            "curePoisonsByLevel", "setStatusPlayer", "clearPlayerStatus", "boostStat",
            "transformCollectedEnemies", "teleportParty", "setDialog", "rideEventObjectSlow",
            "setTriggerMode", "markFailed", "setMusic", "rideEventObject", "setBattleMusic",
            "setPartyPos", "playSound", "setState", "setBattlefield", "nullifyObject",
            "chasePlayer", "waitForAnyKey", "requestReload", "fadeToRed", "fadeOut", "fadeIn",
            "hide", "addMagic", "removeMagic", "itemShortageJump", "changeScene", "halveHp",
            "playerLacksPoisonJump", "killPlayer", "notPoisonedJump", "pauseEnemyChasing",
            "speedUpEnemyChasing", "setPlayerSprite", "walkNpcStep", "setSceneScripts",
            "moveParty", "syncState", "partyWalkToSlow", "fadeScene", "partyHpNotFullJump",
            "setParty", "stopMusic", "noop", "roleInPartyJump", "partyWalkTo", "partyWalkToFast",
            "walkToFast", "moveObject", "setObjectLayer", "moveViewport", "notFacingObjectJump",
            "walkToFastest", "objectOutOfZoneJump", "placeUsedItem", "delay",
            "itemNotEquippedJump", "animateObject", "increaseLevel", "halveCash",
            "setObjectScript", "showMagicCastAnimation", "sceneFade", "stateMatchJump",
            "sceneMatchJump", "rideEventObjectFast", "setFollower", "changeSceneMap",
            "setStateRange", "fadeToScene", "gatherParty", "randomBranch", "playCdMusic",
            "restoreScreen", "showDialog",
            // M8-9 combat script opcodes (28)
            "inflictDamageToEnemy", "applyPoisonToEnemy", "curePoisonByObjectIdForEnemy",
            "setStatusEnemy", "changeBattleSprite", "collectEnemyForItems", "drainHpFromEnemy",
            "playerFlee", "simulateMagic", "setMagicBaseDamageByMp", "halveEnemyHp",
            "setBattleHidingTime", "enemyLacksPoisonJump", "killEnemy", "enemyHpAboveJump",
            "throwWeapon", "enemyUseMagic", "enemyTurnJump", "enemyEscape", "stealFromEnemy",
            "blowAwayEnemies", "setMagicBaseDamageByCash", "setBattleResult", "enableAutoBattle",
            "notFirstOfKindJump", "enemyDivide", "enemySummon", "enemyTransform",
            // M9-1 palette/screen-effect/screen-buffer opcodes (8)
            "shakeScreen", "useDayPalette", "useNightPalette", "waveScreen",
            "toggleDayNightPalette", "setPalette", "colorFade", "backupScreen",
            // M9-7 cutscene/RNG/FBP/ending opcodes (7)
            "setPlayingRng", "playRng", "showFbp", "showEndingAnimation",
            "quitGame", "scrollFbp", "showFbpWithEffectSprite"
        };
        var declaredVerbs = supported.Values.Select(c => c.Verb).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(expectedVerbs, declaredVerbs);
    }

    [Fact]
    public void M9_7_cutscene_and_rng_dialog_opcodes_are_declared_as_Full_support()
    {
        int[] m9CutsceneOpcodes =
        [
            0x0036, 0x0037, 0x0076, 0x0096, 0x00A0, 0x00A4, 0x00A5
        ];

        foreach (int opcode in m9CutsceneOpcodes)
        {
            Assert.Equal(OpcodeSupportLevel.Full, TriggerScriptSession.SupportedOpcodes[opcode].Level);
            Assert.Equal(OpcodeSupportLevel.Full, DynamicEventSession.SupportedOpcodes[opcode].Level);
        }

        Assert.Equal(OpcodeSupportLevel.Full, TriggerScriptSession.SupportedOpcodes[0x003B].Level);
        Assert.Equal(OpcodeSupportLevel.Full, TriggerScriptSession.SupportedOpcodes[0x003C].Level);
        Assert.Equal(OpcodeSupportLevel.Full, TriggerScriptSession.SupportedOpcodes[0x003D].Level);
        Assert.Equal(164, TriggerScriptSession.SupportedOpcodes.Count);
        Assert.Equal(156, DynamicEventSession.SupportedOpcodes.Count);
    }

    [Fact]
    public void DynamicEventSession_executes_0x0026_and_0x0027_and_parks_PendingAutoShopRequest()
    {
        var buyEvents = BuildSingleCommandCollection(
            """{"label":"L0001","op":"showBuyMenu","storeId":3,"next":"L0002","source":{"index":1,"opcode":38,"operands":[3,0,0]}}""",
            isAutoEntry: true);
        var buySession = CreateAutoSession(buyEvents);
        buySession.Update(100);
        Assert.NotNull(buySession.PendingAutoShopRequest);
        Assert.True(buySession.PendingAutoShopRequest!.IsBuy);
        Assert.Equal(3, buySession.PendingAutoShopRequest.StoreId);
        Assert.True(buySession.BlocksSceneUpdates);
        Assert.False(buySession.AcknowledgeAutoShop(Guid.NewGuid()));
        Assert.True(buySession.AcknowledgeAutoShop(buySession.PendingAutoShopRequest.Id));
        Assert.Null(buySession.PendingAutoShopRequest);
        Assert.False(buySession.BlocksSceneUpdates);

        var sellEvents = BuildSingleCommandCollection(
            """{"label":"L0001","op":"showSellMenu","next":"L0002","source":{"index":1,"opcode":39,"operands":[0,0,0]}}""",
            isAutoEntry: true);
        var sellSession = CreateAutoSession(sellEvents);
        sellSession.Update(100);
        Assert.NotNull(sellSession.PendingAutoShopRequest);
        Assert.False(sellSession.PendingAutoShopRequest!.IsBuy);
        Assert.Equal(0, sellSession.PendingAutoShopRequest.StoreId);
        Assert.True(sellSession.AcknowledgeAutoShop(sellSession.PendingAutoShopRequest.Id));
        Assert.Null(sellSession.PendingAutoShopRequest);
    }
}
