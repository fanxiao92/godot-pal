# M10 C1–C8 Sparse `PlayerSaveV2` Templates

De-copyrighted sparse `PlayerSaveV2` JSON checkpoint templates for M10-B1 (#342) and M10-B5 (#346).
Each file contains only numeric IDs, coordinates, stats, and canonical schema keys (zero copyrighted dialogue or asset text), and uses `"contentIdentity": "__ACTIVE_MANIFEST_SHA256__"`.

At runtime, the E2E `seed_save` step replaces `"__ACTIVE_MANIFEST_SHA256__"` with the live `Main.SaveContentIdentity` (or an explicit mismatched hash for negative fail-closed tests), validates the payload via `PlayerSaveJson.Decode`, and writes it to the target slot via `PlayerSaveStorage` so the scenario loads it through the real Title Menu or System Menu Load flow.

| Chapter | Template File | Starting State | Target Observable Outcome |
| --- | --- | --- | --- |
| C1 余杭／仙灵岛 | `c1-yuhang.json` | Scene 2 (Yuhang Inn 2F), party `[0]`, Lv 1, daytime palette | Real Title/System Menu load succeeds; exploration & cross-scene transition to Scene 4 observable |
| C2 苏州／林家堡 | `c2-suzhou.json` | Scene 40, multi-member party `[0, 1]`, Lv 8, cash 2500 | Multi-member following, town interaction, tournament battle & post-battle continuation |
| C3 白河／鬼阴山／扬州 | `c3-baihe-yangzhou.json` | Scene 76, party `[0, 1, 2]`, Lv 14, `nightPalette: true`, cash 6000 | Night palette, maze scene switch, shop/inn interaction & control recovery |
| C4 京城／尚书府 | `c4-jingcheng.json` | Scene 120, party `[0, 2]`, Lv 20, sparse `objects` delta | Visible `0x000A` confirm branch, object state mutation, save/load round-trip |
| C5 蜀山／锁妖塔 | `c5-shushan-suoyaota.json` | Scene 160, party `[0, 2]`, Lv 28, sparse `sceneScripts` dynamic map | `0x0099` dynamic map reload, multi-floor exit & boss battle progression |
| C6 圣姑／大理／试炼窟 | `c6-shenggu-dali.json` | Scene 205, party `[0, 4]`, Lv 35, spell & summon magics | Spell/summon battle presentation & RNG cutscene control handback |
| C7 苗疆／拜月最终战 | `c7-miaojiang-final.json` | Scene 260, endgame party `[0, 1, 3]`, Lv 56, high stats/spells/items | Endgame battle commands, victory settlement & transition toward ending |
| C8 WIN95 结局／回标题 | `c8-ending.json` | Scene 280, endgame party `[0, 1, 3]`, Lv 60, `savedTimes: 8` | `0x00A0` ending completion -> return to Title Menu -> fresh New Game reset |
