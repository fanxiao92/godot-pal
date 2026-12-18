# 地图、移动与事件脚本：十二个原疑点的静态复判

[地图、移动与事件指令的十二个疑点能否由源码裁定](https://github.com/fanxiao92/godot-pal/issues/585) · [发行前全量忠实度逆向审计](https://github.com/fanxiao92/godot-pal/issues/533)

仅研究 WIN95（98 柔情版）适用路径，版本不指定平台、编译开关或战制。源码和断言冻结于 `6d8338f7b696874680944e768514f3a918c5abc1`。只读静态推演；未运行两端、预处理、构建、导出或测试，未接触实料。下文的例子是区分条件，不是发行脚本命中记录；不作发行验证或放行判断。

## 取题与读法

**结论：三键有可区分的差异，两键在正式入口排除了原疑点，七键仍待证。** 三项重要差异分别影响末件用毕后的下一选择、投掷同拍的零伤术效和敌增援反馈。无主限次在两域各有一行，同一后果只归一次。

先按[地图原裁定](https://github.com/fanxiao92/godot-pal/blob/71e6641dd095340500cc5caab3ea4745eb0ad380/docs/research/release-audit/c04.md)第 65、135、174、189、191、243 行和[脚本原裁定](https://github.com/fanxiao92/godot-pal/blob/c10bb099526d115216f5d4d58ad2bb1d3094befb/docs/research/release-audit/c05.md)第 128、321、364、439、440、477 行定题，各自按键升序对应；沿实际入口、首个分叉、最终读者推演，再核交接。下文短码后的数字均为所链接固定文件的行号；测试仅指源码断言范围。没有定义的读写不提供可复刻的正常结果，辅助函数能接收的值不必然是入口能传的值。

## 地图与触发器证据字典

- 参考：[景](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/scene.c)、[脚](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/script.c)、[行](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/play.c)、[规](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/palcommon.h)、[表](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/global.h)、[全](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/global.c)、[载](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/res.c)、[配置例](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/win32/sdlpal.vcxproj)。
- 世界：[D](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Events/DynamicEventSession.cs)、[P](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Events/PartyMovementRules.cs)、[W](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/Main.World.cs)、[S](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Exploration/StaticSceneRules.cs)、[恢复](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Save/PlayerSaveWorldRestorePlan.cs)、[导](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tools/Pal.Extract/WorldBundleExporter.cs)、[清](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/Profiles/NativeWorldManifest.cs)。
- 执行：[T](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Events/TriggerScriptSession.cs)、[I](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Events/SharedScriptInterpreter.cs)、[B](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/BattleScriptState.cs)、[交](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Events/TriggerScriptSession.BattleSetup.cs)、[回](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Events/DynamicEventWorld.BattleResult.cs)。
- [码](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tools/Pal.Extract/OpcodeRegistry.cs)、[读](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Events/TriggerEventCollection.cs)、[战执](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/BattleExecution.cs)。

## 原键复判表

风险只给静态能定位的差异。阻断须影响继续、恢复或战果；可改变下一次确认对象、丢失完整动作反馈或演出顺序的列重要，不把未知发生率当作低风险。无差异仅指原命题在下述合法路径上成立，不给整项功能背书。

|原键|核验主责|复判|等级|原命题及参考条件|项目实际消费者及首差|对照、反证及现有断言上限|玩家影响、建议和最小补证|
|---|---|---|---|---|---|---|---|
|C04-022|O-060/D04|证据不足|待证|景27、36、67–73 精灵含遮挡第2049项触断言或越界|W1244→S73–105、152、177–181 超限先抛，不截尾|画测322–333 只保项目容量；断言开关不是版本常量|密集场景可能无法制景；保留拒绝，单元核边界，缺有效配置与安全规格|
|C04-080|O-065/D04|证据不足|待证|脚2758–2766 非空009A首零或越过实表，直接按号减一写|读783–790→I1042–1043→D1271–1280，零先拒，缺号前可能已写|物测747–753、833 只走合法号；逆序空区间不是非法写|可能留半段状态；单元核首错与通知，缺非法输入的规范结果|
|C04-112|O-067/D04|一致|无差异|景201–231 逐物理槽，有效多人不共借迹1|W1193–1244 有共借代码，但正常多人提交前已逐员建姿态，未走该后备|队测61–97 只覆盖双人；下核战后回写与回档的中间态|不据后备断言叠人；无头宿主逐次断人数与姿态，另验坐标|
|C04-120|O-069/D04|证据不足|待证|脚1874–1883 接受300，载251、267–269 还要读后继|导166–186 扣末行；清121–133 可接有独立后继的300|景测53–62 只核字段；第300条记录不等于第300个可玩场景|可能进不了末景；制备层比300和301行，缺参考安全后继|
|C04-122|O-069/D04|证据不足|待证|全346–349、402–405 独立装表，载267–279 窗尾越总数仍索引|导175、222–237 拒绝越尾，早于D413–416筛窗|表测113–121 只核对象块；尾等于总数合法|可能整包制备失败；集成核一物两终点，缺越界后行为规格|
|C04-162|O-066/D05|证据不足|待证|行63–64 首次入场FFFF无前任，脚3163–3187 归零，正限次解空|D1822–1836 新建触发会话，T488–512、1733–1738 用私计数|门测372–408 有主及零限，非冷启动入场|路线可能重走；宿主核两次入场与写回地址，不规定参考崩溃|
|C05-036|O-074/D05|证据不足|待证|脚3221–3258 真零调用字的0002或0003正限次没有对象|T1160–1173 放过有世界的零，T1322–1334、1728–1743 分流|门测437–445 仅拒缺号、零完成且不动对象；同J-027无主果|计数跨次归属未定；单元核重启和有前任对照，需定义所有者|
|C05-215|O-083/D11|证据不足|待证|脚3025–3038 有CD且试轨返回假才回落，保留曲号|I1280–1284→D1007–1010→音296–317，人工可用正轨无失败回执|音测125–147 仅状态；宿主不以轨号开流，默认无盘|缺轨可能静音；补正式可用入口和失败回执，分验回落与出声|
|C05-249|O-090/D07|行为偏差|重要|全1161–1167 当前末件恰尽、下槽在界内且零量，游标退一|W1496–1505→菜1064–1079、754–758、1283–1287，含穿戴尾使旧行仍合法|用测188–196 删首件；有尾例同扣一件却落在穿戴行|再确认对象改变；按实槽与身份迁移游标，无头核物号、星标和下一请求|
|C05-315|O-093/D08|一致|无差异|脚1634–1639 负选择先改调用字；斗5332–5334 单体只在实参−1时自动选敌|I1392–1397 同样先改，技1083–1087 的首活差别在正式单体42不可触发|术测331、360 为正选择；直接传−1可分出两函数，不证指令|不能归因错打首敌；单元从投掷入口观测实参与槽位，另控群体|
|C05-316|O-093/D08|行为偏差|重要|斗5340–5345 有效术两伤害基数皆零仍先演，不扣血|技1090–1114 记空伤害，呈346–357→宿790–798 同拍新物品动作抢先消费|术测331、360 非零；单独模拟有通道，不抵消同拍漏演|可见普通动作而缺术效；独立排队，无头核每次一次及血不动，像素另验|
|C05-353|O-093/D08|部分实现|重要|脚2876–2909 失败也有施法前摇；成功2936–2952 声212与两段淡变|I1450–1453→技1261–1286 直接判定，成功发声，无对应前摇和两段过渡指令|术测412–426 断槽，声测166–177 断声号；法术召唤不是敌人增援|失败无提示，成功缺演出；补有序反馈，无头核先后、GPU核两轮混合|

## 地图：哪些条件在正式提交前成立

**C04-022。** 景491→201–231、316、169：每次制景重置列表，人物、可见对象和由它们追加的遮挡同占容量，不是背景总命令数。[标准断言](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/common.h#L42)有效时第2049笔在写前中止；配置例136、163 有 NDEBUG，若禁断言则第一个非法写已无可靠结局。不能把显抛等同于参考必退或必截断。[画测](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Core.UnitTests/StaticSceneRulesTests.cs#L322-L333)含遮挡，证2048成功和再加对象抛错。补一组让第2049笔恰为遮挡：项目应拒绝，若静默省略或发布残表即失败；还须配置与合法场景计数证据，不能用项目单测补出参考越界后画面。

**C04-080。** 码679、读783–790 允许无符号首尾及有符号状态；D344–345、1116–1119 查全局号，不是当前活动窗。参考脚610、2762–2765 用整型逐号写连续表；不把别景号当缺号，也不把手造稀疏字典当连续表缺中号。假定前置寻址均合法，两对象初态相同，写不同值：2..1 两边不写，0..1 项目应先拒，1..3 项目应在3报错、前两项已改且未走末尾发布。若当作整段回滚、跳过缺号或发布成功均与此实现不符。参考首零访问负下标，尾越界同样不能规定后态。[物测](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Core.UnitTests/RetailVerbsTests.cs#L747-L753)配833只断合法29、30的最终状态。以上是直接世界入口；战内 B270–274 先写私有表记效果，回79–80 与交143–152 试合并副本时才可能触发世界校验，不可把直接入口的前缀留存套给正式战后世界。建议先核合法指令范围，再决定是否要求原子拒绝。

**C04-112。** 精确命题是正式渲染多人时有没有机会因姿态表空而让同伴一起取迹1，不是所有姿态、跟随算法都一致。沿写者作归纳：

1. W136–146、[过场起局](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/Main.Cutscene.cs#L369)→D97–99、306–321 默认仅队首。D224–227 复制时姿态与队列同取。恢复中 D370–385 确有先赋多人未建姿态的窗口，但 W1697–1712→恢复123–140、187–189 在候选返回前即以五迹重建；D401–407 迹数不符抛错，不是空表成功提交。
2. I1037→D1234–1242 在通知前同步；D911–918 设随从也先还原。D704–733、P14–24、33–77、121–160 要么保留成员，要么对每个队首以外的角色追加一个，再追加随从；保位不等于略去新槽。无论走停，正常多人返回至少一项。
3. 最易误读的是回49。交44–62 捕获世界队伍，B90、240–250 战内换队同时记效果，B97–103、战执365–378 同交队伍及效果。交143–165 先试副本再合并；回27–34、49、61–74、130–132 先直赋最终队伍，再按序重放含换队的效果。未换队则原姿态仍在；换队则末次换队重建。D193–196 屏蔽中途发布，交165 才通知。这里限定正常完成、同步正式调用，不把伪造无效果结算、异常中断或内部工厂半成品当提交。
4. W631、664、1169–1244 预览与常规绘制共用入口。姿态非空即按姿态逐员取；缺驻留精灵是跳过该员，不会重新落到空表分支。故此后备在上述多人路径不生效。[队测](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Game.Tests/Tests/WorldPartyFidelityTests.cs#L61-L97)核双人图号与转向后一姿态。补三人异迹、恢复、战内一变三并换图，逐次记录预览和正式计划前成员数；若多人且姿态零即推翻，坐标偶合本身不算命中。

**C04-120、C04-122。** 规69、表120、412–415、全332–349、402–405：场景定长300，窗口起点取本行，终点取下一行。号300自身的零基299存在；读300才越界，即使对象数为零也需先取终点。反之只用场景1、两条合法场景记录，起0尾2但只有一个对象，载277–279 第二次取对象即越界。两种越界互不依赖。

- 项目 D46、430–437 能挂请求不等于可切；W612–631→[选景](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/Map/ActiveSceneScope.cs#L71-L82) 要求清单内已选。其他字段有效，300行只可选至299，301行才可选300；若无后继仍成功选300，或有合法后继仅因号300拒绝，须回查。参照[景测](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Extract.IntegrationTests/SceneExportDataTests.cs#L53-L62)。
- 导222–237 在按选中状态取图前即逐景验窗。单对象起0，尾1应纳一物，尾2应拒，未选景亦然；越尾仍交包是失败。D413–416 用一基对象号大于起点、至多终点，与零基半开窗口对应。[表测](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Extract.UnitTests/EventObjectTableTests.cs#L113-L121)只拒33字节和空块。两键均需合法表约束或另定安全处理，不复刻非法访问。

## 触发器：无主与丢主分账

**C04-162、C05-036。** 脚3163–3187 的静态最近字初值零，FFFF先取最近字再回存；显式零也能清历史。零限制短路不碰对象，正限制在0002或0003都先自增对象计数，小于限制才分别改返回址停或跳转，否则清零顺行。真零时没有可用计数槽，不能推断必然卡死、成功或重进。D1713–1729、1822–1836→T488–512、1160–1173 证明带世界、有合法非零入口的项目确能执行此分支；正限的私计数每次非零地址启动重置，不是存档字段。战内独立 B129–138 走外部计数，不能套世界后备。

- 以入场0002重定向自身、限2，后一条给可识别续址。冷启动与再次新建会话都应首取重定向，记录调用字、返回入口、对象计数；若改变任意对象或第二次直接达限，项目推演不成立。另将0003跳自身、限2，应在同次第二次访问落至后继；限0改跳有效终止点，不构造无限跳转。[门测](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Core.UnitTests/TriggerScriptControlFlowTests.cs#L372-L408)及437–445未证冷启动跨次。还缺无主门合法性和计数所有者规格，项目完成不能填此空白。
- 有前任则可反证：有效对象60先留下计数1和最近字60，无插入调用，下一入场FFFF遇限2。参考读60达限、清零顺行；D1734–1744 与1832各造会话，T54–55 默认零，后者私计数首取，60仍为1。反之同一会话嵌套0004，脚3260–3266、T1336–1351、1646–1653 恢复外层调用字而不恢复最近字，不能类推跨场。此为已有前任的相邻偏差，不用它翻判无主两键。

## C05-215：能请求、返回成功和实际出声是三件事

- [设置](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/palcfg.c)301–305、438–448、567 初始 RIX、无盘；条件宏及显式配置才可能选别的后端。[原音](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/audio.c)169–174 的可用只是类型非无，328–369 才建播放器。脚3029–3037 先记 b，再把有符号 a 的 −1 改 −2；无盘或试播假才请求循环 b、淡时0。原音595–635 正轨先请求停原乐，再尝试可用后端；没有已成功的实体播放且播放器为空或返回假才落到假。−2 分支600在空检查前读播放器，不能对空播放器强判回落；有效播放器已记超过基数的号时可直接真。
- 有定义的失败例：条件允许且已建 OGG 播放器，无实体盘抢先成功，原记号不同，正轨4首次开流失败。[轨](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/oggplay.c#L411-L449)先写号、开失败回假；418–421 同号早返不能单证可听。脚本因此再请求 b=22，原音553–572 对正 b 还会先停 CD，不能把未经过此停播的同号重试强套到这条链。b 是音乐请求，不保证后端建歌或播放。
- 码640、读1098–1103→I1280–1284 同记 b；D342、1007–1010、1103→[音](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Audio/AudioStateMachine.cs)69、91–100、184–206、295–317。正常起点不可用，直接请求22并循环。即使战内走 B156–159、[音意图](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Audio/ScriptAudioIntent.cs#L24-L35)或回187–188，也没有返回试轨成败的参数。人工置可用则 −2 已有正轨才保留，否则回落；正轨无条件停普通乐并写轨4，与上述假回执分叉。
- [声宿](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/Audio/PalAudioHost.cs)192–203、234–248、276–301 同步普通乐号和循环，号零时停流；轨号可入快照，不作为 CD 建流或失败通知。检索核心及游戏脚本的 CdAvailable，未见正式世界把它置真；[音测](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Core.UnitTests/AudioStateMachineTests.cs#L125-L147)只验无盘、人工正轨和轨零。因此**状态分支缺失败输入可定，正式可用设备试轨失败的结果待证**；不能拿默认回落判整键一致，也不能把人工置真当作发行静音。
- 最小补证：先给出可把正式宿主接到可用提供者的配置及探轨回执。无头以不同旧曲、可播22，分别让4成功、明确失败及无盘；失败和无盘须保留22、清轨并请求循环22，失败后仍仅记4或不请求22即不合预期。再按设备层验提交及可听，不能用快照代替。[音频交接](https://github.com/fanxiao92/godot-pal/blob/225a27a6adff150bc3c8586a891a82cecea01602/docs/research/release-audit/sound.md#L168-L170)的补正已纳入：短头与足长坏签名不混，宏、库选用和默认无盘不互推，后块、时基、待切、设备回收均不并入本键。

## C05-249：末件交回时，原物、实槽和光标分开走

[物页](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/itemmenu.c)、[人页](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/uigame.c)、[名册](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/Profiles/NativeCampaignData.cs)、[菜](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Menu/ExplorationMenuSession.cs)、[包](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/State/InventoryLiveState.cs)、[面](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/UI/PalMenuView.cs)、[装](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/BattleEquipmentState.cs)。以下槽和行均从零起，星号标穿戴附行；合成号只表身份。

1. **同序起点。** 不换队，场外单体用物；实包101、102、103各1，均可用、零占用，103单体消耗，102也可单体使用。甲乙各穿一件可单体用的201、202，包内无同号。行264–282→物页340–375 先全1232–1250压实，再把穿戴写入实槽3、4，量0占用字全一。表248–249、508、548 与物页134–150、226、287–306：非空即占行，确认另按旗位和有符号量比较。名册421–443→W1867–1879→菜1216–1245 按物号升序绑定筛可用余量，再按队员追加穿戴视图，不写实包。两边可见101、102、103、201星、202星；选行2均为实槽2的103，选乙。
2. **唯一扣量。** 让入口正常结束、成功且不改包和队伍。行292–303→全1043–1059、1105、1151–1167 找到当前实槽2，扣至103量0，下一槽3在界内且201量0，故游标从2退1。W1478–1505→菜1064–1079→包51–55、76–100 也只扣一次，槽2仍103量0，槽3仍空，光标2没改。两边先回选人；不是立即选了新物。
3. **下一键才回列表。** 全1195–1208→人页1401–1429、1458–1471→行280–286 无量退出内圈，物页406–426、340–375 重建后实槽为101、102、201星、202星，行1选102。项目菜750–758、1283–1287 重建同样四个显示行，2小于4无需夹取，行2选201星，实槽2却仍是103零。W1328–1329、1391–1398 和面380–407 按选中物取说明、图和前八行光标，例中确在可画范围内。再确认并选人，参考可提交102，项目201无库存，经菜723–737、750–758 不提交。这是身份与下一动作差，不只是数字差。
4. **反证。** 去掉两件穿戴，项目只余两行才会夹到1；若下一实槽仍正量、非当前格、短缺而非恰尽或末槽255无后继，参考都不能套用退一。包序不升或混不可用品时须先对齐物号。行305–322 全体用毕即返，菜1073–1079 也关闭；W1063–1068 的换队重建、跨拍丢页不属于本例。单元[库存测](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Core.UnitTests/InventoryLiveStateTests.cs#L39-L55)仅证零量留号、短缺和再加；[用测](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Core.UnitTests/ExplorationMenuUseTests.cs)167–196 删的是首行，222–245 另核同号存量与纯穿戴。无头按上述前后三拍断实槽号量、菜单请求、行号、星标及再确认对象；回到201星而非102即命中。GPU另验实际高亮。

**复算装备对照，不多计发现。** 行350–357、人页1857–1859、2041–2053→脚780–809；名册695–715→菜672–694、1198–1212→装420–452、包63–73。各物有合法同部位绑定，甲穿201，实包101、201、103各1，先换103再换回。201已有副本，不能直接换槽，扣103至0、加201至2；再扣201至1、补103原槽至1（全1120–1139，包83–93）。中途不重开压实。参考起选实槽2退到1，换回后仍1是201；项目列表101、103、201，起选1，角色页两次只换待装物，取消仍1是103，**不是选2**。改旧物及副本为102，两侧起序101、102、103，换回后参考1是102、项目2才是103。与[探索交接](https://github.com/fanxiao92/godot-pal/blob/0564e07004181ff80e53b74638577ee7394ea553/docs/research/release-audit/events.md)91–93、97–117及120、128的 X06-09 勘误相符；X06-10 隔离排序，X06-21 的第九行不可见不能解释四行例。

## 战斗证据字典与真实入口

- [斗](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/fight.c)、[场](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/battle.c)、[技](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/ClassicBattleSession.CombatScripts.cs)、[队列](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/ClassicBattleSession.cs)、[生命周期](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/ClassicBattleLifecycleSession.cs)、[会话](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/BattleSession.cs)。
- [呈](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/Main.BattlePresentation.cs)、[宿](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/Main.WorldCampaign.cs)、[视](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/Battle/PalStoryBattleView.cs)、[画意图](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/BattleVisualIntent.cs)、[术测](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Core.UnitTests/CombatScriptOpcodesTests.cs)、[声测](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Core.UnitTests/BattleAudioSfxTests.cs)。

**共用入口。** 以有效对象、可执行脚本、正常战斗和完整所需图表为前提。参考投掷斗4332–4372（不处于合体跳过条件），就绪斗1225–1229或1712–1725，均调用触发脚本。项目宿1290–1341、760 从[命令](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/ClassicBattleSession.Commands.cs)38–46、77 的可投库存和目标选项交命令；战执157–168→技230–267 入队，队列433–445、542–546→技470–495、291–298 解析投掷槽2。就绪则队列379–392、599–605 交敌槽。战执73–89、228–239、262–271→T204–218、488–516、1560–1594→I512–517 绑定战斗并调用解释器，B339–340 不接的指令才进入共享分派。[依赖预查](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/BattleWorldDependencyAnalyzer.cs)81–83 的入队零不是正式投掷实参；107、293–298 的就绪与召唤分支也只用于预查。

### C05-315：自动选敌差别被哪一层挡住

1. 脚587–610、1630–1640 的局部量是整型。按[字型](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/common.h#L137-L145)的16位字解释第三字 c，正数1至32767减一为0至32766，非正数（含0、FFFF和8000）减一后全改为调用字。码233、[字段](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Events/TriggerNamedContentProfile.cs#L49)49、147–155、读1229–1234→I1392–1397 同样先改。不能把 c=0 的中间结果−1直接送进斗5301–5304。
2. 参考调用字是无符号字；只有FFFF转成目标短整型才可能为−1。即便投掷全体或攻击术成功传入FFFF（斗4265、4362），脚3163、3177–3186、3470–3473 先解为最近字。初零；每次非FFFF才可引入新值，FFFF只复用，递归0004也经同门。因此在定义良好的战内触发链上不可能遗留FFFF。项目技391–401、474–479、498–500 同样用FFFF表示全体，交59–70、战执51–52、233–235、287–288、T65–71 传最近字；T488、559、701、725、1342–1350、1646–1653 只引入解析后调用字、角色号或敌槽。前任可能不同或已丢，非负不代表同一有效敌，但不是−1。
3. 限定范围：脚3484–3510、3645–3650 的自动分派不经过最近字替换。行170–184 是世界对象号，不是战斗投掷；规76 的通常对象范围也不是FFFF。[物页说明](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/itemmenu.c#L269-L282)、[术页说明](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/reference/sdlpal/magicmenu.c#L191-L204)仅文字指令交行号，其余交0。D2105–2125 自动上下文用对象号而未绑定战斗，I1396 还要求战斗实例。未把超界对象、任造负调用者、错配存量、另一指令脚2013的直调纳入正式42。
4. 斗5328–5335、技1079–1087 的群体标志自行置−1，互斥分支不再自动选。直调单体−1、两活敌且上次为槽1，斗108–127 会选1而项目取0，辅助函数确有差别。改走投掷单体指向仍活的槽1，c=0或FFFF时两端应传1，c=1传0，c=2传1；再以有效最近字1的全体投掷调用单体术，先看解析后的调用字再看术目标。单元探针若在合法单体入口见−1即推翻本判；术测320–331、360 只断正选择的掉血。这里不保证无效高位槽的结果，也不判记忆维护是否等价。

### C05-316：同拍是同一个行动快照，不是屏幕时间凑巧相同

**参考。** 令普通单体攻击术的表伤、参数皆0，目标活，效果块有效、帧数正、延迟和震动取0。斗5340–5345 在伤害门之前进演出；2639–2675、2742–2755、2827–2833 仍组法术层并更新画面，WIN95 非零声另发。无效果块在2642–2646早返，不能拿来当漏播反例。

**可分辨的同拍。** 一件单体可投物的投掷入口只含上述42和结束；出手时目标仍活，无逃跑、对话或其他覆盖。技1069–1114 非零声可发，双零不扣血，仍写一个新 LastSimulatedMagic。返回技482–495 才扣物并写新 LastAction，只有物号没有法术号。队列642–644、813–816、855 保留两者；生命周期304–309、392–417→战执145、173–177、383–387 以同一 action 记录交出。T1306–1309、战执241–257 的 script 观察点在指令执行前，不是独立待播术队列。

- 会话79、113、146–161→呈333–357 只取下一 action，先推进序号并选中它，比较基准是同一事件图的前一 action 或起始快照。宿778–799 依次看逃跑、新动作、模拟术，命中新物品动作即退出；850–871 没有术号，898–925 清术驱动并按普通攻击反馈。宿947–956、981、1017–1029 没有把漏掉的术再排队。即使下一项空过，上一 action 已含同一模拟对象，不再是新引用。呈360–375 只收声音和明确意图，画意图6–26 没有42。故只要此合法输入到达，漏的是**一次术反馈**，不是没有产生模拟事件，也不是目标失血。
- **单独事件对照。** 已入队活敌在就绪时睡眠、队伍不隐藏且非仅傀儡，入口只做双零42，另有后续队列项。斗1714–1724、4582–4590 先就绪后跳过攻击；队列381–392、599–618、632–637 也可只新增模拟术而不写新攻击。宿827–849、1216–1223、1262–1274 在视觉可解析时即使没有数字仍建术驱动；呈94–117 注册图，宿947–956、1198–1208→视626–636 有向视图交帧的通道。对照[战斗交接](https://github.com/fanxiao92/godot-pal/blob/3bc5bbf05667905eb1dfd961385fd4cf03e68cf1/docs/research/release-audit/combat.md#L97)的旧动作复用，不把空过视作新击。
- 补证：核心断两组行动前后引用、空伤害及敌血；无头宿主记序号、术号、反馈开始和完成次数，期望两组每次各一，若同拍零次即命中；GPU另核至少一个有效效果帧。仅[调试模式](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/Main.BattlePresentationMode.cs)1、134–138 预收术号或[计划校验](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/BattlePresentationPlan.cs#L66-L69)命中事件均不证正式播出。

### C05-353：拒绝前也应演，成功后有两次不同目标的淡变

**输入配对。** 敌A就绪脚本只召一名自身同类，失败目标和正常后继可区分，A清醒、非隐藏，施法帧及每帧等待各1，素材与模板有效。场1599–1616、1716–1719 对FFFF跳过，零却占位；名册367–414 保留中间空位、裁尾。失败用全部五槽非零且全活，成功用五槽中仅第二槽真零且其后仍有活敌。避开死而未清号、尾零或中间FFFF造成的占位争议。

- 脚2872–2909 在数空位或查状态之前已将施法帧改到闲置帧数之后，斗493–498、529–538、556 不更新闲置手势而制景并刷新。失败只跳不发212。成功脚2912–2952 建敌并偏色8，备旧景、装图、制景、声212、淡到偏色景；延迟2并更新姿态，清各敌偏色，再备、制、淡至正常。场609、634–681 每次有12×6个交错更新及最终提交。施法帧或等待为零不能作为必见前摇的例子。
- 项目读1350–1355、I486–490、1450–1453 只取布尔结果选址；技65–68、1261–1286、1305–1324 失败直接退，成功填槽、发[增援声](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Core/Battle/BattleSfxModels.cs#L58-L59)并发布。声测166–177 直调验212，术测412–426 还接变形，均未验前摇和淡变。战执241–257、283–314 对照 I1285–1299：另一个显式施法指令能交暂停，9E只给下一址。画意图6–26、宿555–561、呈360–375、535–546 无从该指令或声号反建两轮备屏。视717–726、899–920 备屏看术或施法段，敌普通行动帧不等于此前的召唤动作。名册906–915 初始空槽本还可能无精灵，不依赖这个缺口才判漏段。
- 反证边界：已查战内解释、增援、行动与脚本事件、暂停、正式宿主和层提交。呈106–116、[召唤术](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/src/Pal.Game/Scripts/Battle/StoryBattleSpellPresentation.cs)164–166、247–284 和[术效测试](https://github.com/fanxiao92/godot-pal/blob/6d8338f7b696874680944e768514f3a918c5abc1/tests/Pal.Game.Tests/Tests/SpellVfxBattleViewTests.cs#L186-L205)由法术视觉类型驱动，不是敌9E。保留成功声这一已实现部分；不把缺演出升级成完全没有增援或实际无声。
- 最小验收：无头记录首个施法帧、失败址或成功槽、212次数、两次过渡与下一指令先后；失败若无先行帧或误响，成功若无两段、顺序错或过早续行即失败。GPU对有效异色区域分验两轮旧景、相0、1、71及最终帧，区别偏色和清色，另验声音实际输出；本判只到控制和呈现请求，不声称取过像。

## 回查交接与末账

**初判和修订。** [地图首查](https://github.com/fanxiao92/godot-pal/blob/84556ac11bd4b58991317ccf2368ebe35ff390ea/docs/research/release-audit/a04.md)46、274、277、279 与[地图反查](https://github.com/fanxiao92/godot-pal/blob/4ba3a7bc71af00d9381f2adcb0fb227c38035bb9/docs/research/release-audit/b04.md)173、188 分别对应四个边界、多人和无主；本次补齐多人战后发布。对照[脚本首查](https://github.com/fanxiao92/godot-pal/blob/0cf01a4bf0b3643ed4647e9d400b67ddaa4347e9/docs/research/release-audit/a05.md)74、310、341、445–450、522和[脚本反查](https://github.com/fanxiao92/godot-pal/blob/c215887dcec4ffc577ff13e5fc7e58e1e5c3ec19/docs/research/release-audit/b05.md)125、204、294；脚本原裁定541、552、558已撤回单凭直调定错敌。本次从参数域排除该分支，另从真实消费顺序定漏演；不以适用平台或战制未定抹掉条件成立时的分叉。

**核验方与后果。** [交接账](https://github.com/fanxiao92/godot-pal/blob/e1da7044eb2017d964a88e0a08e73fe3b5932a1a/docs/research/release-audit/joins.md)645–651 区分 O 主责和 J 同果。对183条完整 O 的区间按包含两端展开，按主表顺序对应行339、344、346、348、348、345、353、362、369、372、372、372。每键恰一归属，主责不符0；D04五、D05二、D07一、D08三、D11一。只按六栏完整 J 的关联键扫描127行，直接列本组的四行共六次：

- 185，J-027：C04-162 与 C05-036 保留两条来源，以脚本域无主门记一次待证；有前任丢失的对象动作、计数及自动片不并成本次新差异。
- 237，J-069：C05-215 只核脚本正轨失败，不替标题或结局轨作结论。
- 260，J-087：C05-353 只合增援演出，死槽早补位及误响不再计。261，J-088：C05-315、C05-316 由 D08 核输入，呈现交 D09；目标、同拍漏演、备屏像素各有条件，不能互作证据。
- 其余六键无 J 直接列键不等于无相邻后果；特别是 C05-249 仍属 D07，交 D06 验行与确认，沿探索交接 X06-01 归一次，不重计装备、售空或换队丢页。

[历史账](https://github.com/fanxiao92/godot-pal/blob/22c3c47ad4c401173a82850c19e91194ba9a300b/docs/research/release-audit/history.md)469、472–485、515、522–523、535–541：按六栏第三格和三栏补证第二格核，219条主行未直列本组，36条补证仅 H-191 接 C05-215。例举与同 J 不传递为历史命中，后续进展不回填冻结树。

**逐键复算。** [风险总账](https://github.com/fanxiao92/godot-pal/blob/bcbc4354d68a3fbaa98e979504e195e210fa5431/docs/research/release-audit/release.md)40–41、57–65、193–211：原裁定分母地图193、脚本370，均取完整键第三格为证据不足者作集合 C；第64、65行末格按域补前缀、闭区间展开为 R；本表首格为 M。三方各自重排后均为：

- C04：022、080、112、120、122、162。C与R、C与M、R与M每对正反差集均为空，三方各6且无重复。
- C05：036、215、249、315、316、353。315–316拆两键；三对正反差集同为空，三方各6且无重复。

七类依次为一致、完全缺失、部分实现、行为偏差、临时方案残留、有意差异、证据不足。风险依次为无差异、条件阻断、重要、低、待证。

- 地图6键：七类 **1、0、0、0、0、0、5**；风险 **1、0、0、0、5**。
- 脚本6键：七类 **1、0、1、2、0、0、2**；风险 **1、0、3、0、2**。
- 共12键：七类 **2、0、1、2、0、0、7**；风险 **2、0、3、0、7**。无主两行只在后果口径去重，不能从键分母减一。原账2808条、其中疑点162条不改；疑转差异不是额外发现数。

本组未查键0。没有对其余裁定重新评级，未验证发行操作数、场景密度、合法表分布、可选设备或任意组合故障；无定义之后需安全规格，而不是再猜一幅画面。上述单元、集成、无头、GPU及设备观察均是最小补证建议，不是已执行或相互可替代的验收。
