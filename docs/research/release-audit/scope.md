# WIN95 参考源码范围与十二域交接

研究问题：[范围核查：WIN95 参考源码如何完整归属到十二个领域？](https://github.com/fanxiao92/godot-pal/issues/534) · [Release 前全量忠实度逆向审计](https://github.com/fanxiao92/godot-pal/issues/533)

冻结树 `6d8338f7b696874680944e768514f3a918c5abc1`，以下路径除特别标注外均相对 `reference/sdlpal/`。仅静态审计 98 柔情版参考端，不判断双端一致性，也不作放行结论。

## 分母（已核实）

`git ls-tree -r 6d8338f7b696874680944e768514f3a918c5abc1 -- reference/sdlpal/` 的每个条目计一次：785 个 `100644 blob`，无另计的子模块、链接或目录。按 `--name-only` 输出移去前两段后，直接文件单列，子树按第一段递归展开；只取树中实际存在的路径，含点文件。未读取素材。

根层 100，22 个一级目录下 685。**67 组互斥展开，785/785 各分配一次，未分配 0；其中 73 条路径的实际选用仍证据不足。** 文件分配不等于每个函数都执行。文件主账与行为主责分开：例如 03 和 07 没有独占文件，不能从文件数推断缺失。交接见末表。

## 版本闸门（已核实）

- V1 数据版本不是宿主 OS。`palcfg.c:573` 先置假；`global.c:50–108,172–205` 打开必需文件后，六路各取首个至少四字节的块检查 YJ_1 签名；无候选、混合或对象块长度与判定单向冲突则失败。六路均记 WIN 才走本范围；对象长度不是单独的充分条件。保留探测失败路径，不把 DOS 专属对象转换、描述文件或 YJ1 解压当 WIN 正常路径。WIN 选择 YJ2，AVI 还须开关允许；未指定消息文件才自动探测码页。
- V2 `common.h:25–29` 在未定义 `ENABLE_REVISIED_BATTLE` 时定义 `PAL_CLASSIC`，与 V1 无关。按经典分支及公共段交接，不收仅修订战斗分支；看实际预处理条件而非注释（`battle.c:1346` 为常真）。宿主类型和 SDL 兼容层另见 `common.h:46,67–167`。

- V3 `palcfg.c:49–55,73–80,301–303,394,438–471,565–581,615–622`：配置页和触控层受宿主能力影响，AVI 初值开、GLSL 初值关，音乐 RIX、CD 无、MIDI 合成方式原生。文件解析另查能力位；找不到着色器会关 GLSL，软合成缺音色文件退回原生，未必有原生设备。SDL 低于 2 时还会取消 GLSL（`common.h:185–188`）。`docs/sdlpal.cfg.example:14–26` 所述 CD 默认值不能替代源码；平台还可再次改值（`unix/unix.cpp:195–196`）。
- V4 `main.c:22`→`main.h:25–57` 汇总接口，不能仅凭包含关系判定调用。`defines.h:25–26` 的本地化扩展名在 `winrt/SDLPal.Common/MainPage.xaml.cpp:27` 使用；`battle.h:83,116,150,214`、`global.h:43,58,516`、`fight.h:49` 也按 V2 切换。`main.c:32–34,69–70,121–122` 的版本标记依赖生成头；`android/app/src/main/cpp/Android.mk:8`、`win32/sdlpal.vcxproj:763` 有生成或引用线索，但 `generated.h` 与 `scripts/gengitrev` 不在 785 项中，不补造内容。已跟踪的内嵌表、头与汇编则照常计入（R20、R22、S11、S15）。

## 根层主账（直接文件，规则不下钻）

每行先给稳定范围键及唯一文件责任域，后列协作职责。`混` 为部分适用或多职责，按冒号后的切点交接；`入` 为直接纳入；`条` 为仅在相应构建、配置或调用成立时纳入；`排` 只排运行行为；`疑` 留给指定域核实。除明确标疑外，所列源码关系已核实，不表示所有构建都会启用。路径栏按空格拆分；头文件随声明、宏或表的使用点归账，非独立入口。

|键·文件主责|类|数|路径|职责、交接与冻结树证据|
|---|---|---:|---|---|
|R01·01|混|2|`main.c main.h`|`main.c:461–551` 平台前置、SDL、读配置、平台初始化、初始化后依次交 12 商标和片头、游戏循环；`main.c:76–111,131–171` 全局→视频→UI/文本/字体→输入/资源→音频/AVI 及回收，退出受宿主限制。`main.c:179–455` 播片优先、回落 RNG 或画面与音乐由 12 主责。|
|R02·01|混|4|`common.h defines.h palcfg.c palcfg.h`|V1/V2；`main.c:510–515` 先加载再给平台；`palcfg.c:112,223,295,628,690,747` 解析、限值、加载、持久化、访问；版本字段 `palcfg.h:213` 的最终赋值归 02。|
|R03·01|混|2|`util.c util.h`|`util.c:280–344,393–554,728,804–814,848–961` 等待中泵事件交 06，错误退出、平台与日志归 01，资源路径及打开交 02；`util.c:222,251` 随机原语交 08，调用时机归各调用者。|
|R04·12|混|2|`game.c game.h`|`game.c:48–85` 开场菜单 06→槽位交 03→每轮先加载 02，再清键等待 06、推进帧 05；12 负责这些阶段之间的切换。|
|R05·02|混|2|`global.c global.h`|V1，`global.c:269–406` 全局表与默认数据；`global.c:562,689–762,844–940` 公用及 WIN 读写、延迟重载、零槽或加载失败回落交 03，排 DOS 专用读写；`global.c:957–1372,1459–1515,1736–2048,2084–2347` 库存、生命、装备、毒、属性、法术、状态与升级归 07，装备和毒触发交 05。|
|R06·02|混|2|`res.c res.h`|`global.c:889–908` 设标记，`res.c:164–260,358–412` 消费标记、初始化数据、装地图及精灵；03 核恢复顺序，04 核地图语义。|
|R07·04|混|4|`map.c map.h scene.c scene.h`|`map.c:26,198–302,356–412` 装载、取瓦片、阻挡与高度；`scene.c:77–181,365–453` 遮挡、排序、波动和绘制交 10；`scene.c:512–636,779–851` 碰撞、队列步态及 NPC 步进归 04。|
|R08·05|混|2|`play.c play.h`|`play.c:25–218,513–591` 入场、触发、自动脚本、推离及帧调度；位移判障交 04，成像交 10；`play.c:244–362,423–499,603–663` 06 管菜单、按键和搜索发起，04 管搜索空间，05 管脚本返回地址，07 管物品效果。|
|R09·05|混|2|`script.c script.h`|`script.c:3142,3472,3484,3649` 触发与自动入口共享 `:587` 解释器，05 管指令语义和续点；`:31–310` 寻路追击交 04，`:1163–1172,3396–3426` 商店与对话交 06，`:1213,1248` 毒脚本衔接 07/08，`:1765` 重载交 03，`:3320` 起战交 08，`:1548,2203–2211,2699–2700,2994–2997,3044–3067` 过场交 12（区分 WIN 结局与仅 DOS 直调动画）。|
|R10·06|混|2|`input.c input.h`|`input.c:192–407,454,643,816,1037,1115–1175,1275–1344` 键态、事件过滤与泵；鼠标、手柄、触摸分别受能力宏约束；关窗交 01，战斗消费交 09。|
|R11·06|混|4|`ui.c ui.h uigame.c uigame.h`|`ui.c:52,119,401,640,749,864–961` 框、菜单、数字与宽度，描述文件见 V1；`ui.h:45` 版本背景。`uigame.c:83–169,516–610,654–817,944,1051,1289,1615–1794,2051–2074` 开局、系统、状态、买卖、装备；开局片交 12，存读交 03，物品法术及装备效果交 07，经脚本交 05，退出交 01。|
|R12·06|混|4|`itemmenu.c itemmenu.h magicmenu.c magicmenu.h`|`itemmenu.c:29,231–281,314,380`、`magicmenu.c:36,123–203,302,413` 选择器，WIN 描述走自动脚本（05；`script.c:3610`），战斗复用时目标与确认归 09。|
|R13·06|混|3|`text.c text.h codepage.h`|`text.c:43,154,649,966–1039,1208–1451,1616–1842` 消息、对话与等待；`:1882–2232` 编码表及转换交 02，`:1075–1156` 字形落屏交 10。|
|R14·04|条|2|`paldebug.c paldebug.h`|`scene.c:493–497` 与 `paldebug.c:24–26` 均限 `PAL_DEBUG_SHOW_SEARCH_TRIGGER_RANGE`；`paldebug.h:27–35` 默认不启用，只交 10 调试可视化；它与正常搜索均取 `play.c:362,445` 的范围（`paldebug.c:49`），不另立判据。|
|R15·08|混|2|`battle.c battle.h`|`script.c:3320`→`battle.c:1531,1782–1811` 组战、主循环、胜利；`:685–792,991–1336` 帧入口、开场/结束脚本交 05，奖励触发归 08、成长写入交 07。`:34–679,807–949,1376–1461` 组图、淡变、战斗素材、逃跑演出交 09；`:121,196` 表现也取随机数。|
|R16·08|混|2|`fight.c fight.h`|`fight.c:131–358,719–876,1073,1474–1805,1811,3249,3577,4489–4657,4931,5193,5301` 伤害、行动后检查、经典队列/毒与回合、提交校验、行动、AI、双动条件、偷窃及模拟法术；回调交 05，状态交 07。`:469–603,916,2008–3190,5001,5082` 等待、数字、动作、WIN 声画时点交 09，播放交 11；`:2681,2901` 与 R15 一并核随机消耗。|
|R17·09|混|2|`uibattle.c uibattle.h`|`fight.c:1805`→`uibattle.c:785`；`:31,272–582,624–693,1306,1770` 信息框、选单、复用 06 选择器、数字；`:722–772` 自动法术评分交 08，`:876–1704` 选定或重复后交 08 提交，不把输入有效性当执行校验。|
|R18·02|混|3|`palcommon.c palcommon.h yj1.c`|`palcommon.c:855–1132` MKF 计数、长度、读取及解压分派，V1→`yj1.c:357` YJ2；`:28–803`（`palcommon.c`）阴影、RLE、FBP 和帧提取交 10。独立例外：`video.c:286–293` 直接用 YJ1 解触控层，不受数据版分派限制。|
|R19·10|入|4|`video.c video.h palette.c palette.h`|`main.c:82,156,327–329,390,455`→`video.c:150,400,479–646,705–935,988–1130,1319–1433` 启停、呈现、窗口、截屏、震屏、切换与表面；`palette.c:25–193,262–595` 调色板及渐变。|
|R20·10|混|7|`font.c font.h ascii.h fontglyph.h fontglyph_cn.h fontglyph_jp.h fontglyph_tw.h`|`font.c:28–32,434–500,522,611–632` 引入内置表、配置字体与字宽；按选项分支而非全部同时生效；`text.c:1152–1156` 调用。|
|R21·10|条|8|`video_glsl.c video_glsl.h glslp.c glslp.h mini_glloader.c mini_glloader.h SDL_stbimage.h stb_image.h`|`video.c:48,183–184` 构建能力及配置；`video_glsl.c:26–34,278–308,1144–1163` 单着色器或预设，`glslp.c:25,333` 定位，`video_glsl.h:30–31`→`mini_glloader.c:25–26` 扩展加载；`video_glsl.c:514`→`SDL_stbimage.h:86,541` 图像适配，另有 `video.c:169–172` 平台图标调用。|
|R22·10|条|1|`overlay.c`|`overlay.c:1–10` 标明源及长度，`video.c:286–317,503–509` 消费内嵌层，`video.c:86–87` 边界交 06。|
|R23·12|混|6|`aviplay.c aviplay.h ending.c ending.h rngplay.c rngplay.h`|`main.c:197–200,237`、`uigame.c:162`、`script.c:2994–2997`→`ending.c:396–485`；4、5、6 分次尝试，5 失败可进 RNG/FBP 和 `:441` 结局动画。`aviplay.c:111,411–518,643–647,773–803` 门控、解帧、音频交 11；`rngplay.c:28,140,372–417` 是过场帧不是随机数，解压交 02、绘制交 10。|
|R24·11|混|7|`audio.c audio.h players.h sound.c resampler.c resampler.h riff.h`|`main.c:110,149`→`audio.c:81–151,177,297–364,381–433,450–679` 开关设备、按音乐/CD 类型建播放器、音量、混音、锁和释放；`players.h:47–87` 接口，`sound.c:940–990` WIN 先 WAVE 后 VOC，按能打开的库选加载器；`resampler.c:592` 重采样实例。`sound.c:30` 与 `aviplay.c:60` 共用 RIFF，`audio.c:151` 回填 12 的 AVI 音轨。|
|R25·11|条|6|`midi.c midi.h midi_timidity.c midi_tsf.c tml.h tsf.h`|`audio.c:317–320,433,561` 区分软合成与原生；`midi.c:33–100` 受 `PAL_HAS_NATIVEMIDI` 限制，`midi_timidity.c:114–143,166–170` 与 `midi_tsf.c:25–27,59–80,216` 同样保留 WIN 外部曲目和内存装载路径；音色库加载失败不能推作已播放。|
|R26·11|条|4|`rixplay.cpp mp3play.c oggplay.c opusplay.c`|`audio.c:302–364` 分派；`rixplay.cpp:29–33,401–457` OPL 工厂、RIX 播放与重采样；`mp3play.c:28–30,61–68,115,155–159`、`oggplay.c:32–35,471–513`、`opusplay.c:32–34,255,288–325` 受各自能力宏限制，禁用端有空返回，非必经。|
|R27·01|排|8|`.gitignore .gitmodules .travis.yml compile_flags.txt LICENSE AUTHORS.md README.md _config.yml`|忽略清单 `:13–27,241`、子模块声明 `:1–10`（树中没有对应 gitlink）、CI `:69–71`、编译提示 `:1–7`、许可及站点元数据（各首行）不是游戏入口。根 README 与 AUTHORS 首行是文本指向，后者写的是无扩展名的 `docs/AUTHORS`，不能当成实际链接。|
|R28·01|排|3|`sdlpal.cfg.example Icon.png sdlpal.ico`|首行指向示例；`palcfg.c:394,633` 实读写 `sdlpal.cfg` 而非示例；`unix/appimage.sh:19`、`win32/sdlpal.rc:146` 取打包图标，非剧情图像。|

## 子树主账

下表 `目录/` 表示该前缀下全部叶路径；同一前缀分行时，先取明确列出的相对路径，余集用 `其余`，不跨前缀。排除的是独立游戏职责，仍保留作为依据的构建信息。

|键·文件主责|类|数|路径|职责、交接与冻结树证据|
|---|---|---:|---|---|
|S01·01|排|4|`docs/`|`docs/README.md:55,125–130` 构建与配置说明，`docs/sdlpal.cfg.example:14–26` 示例不是运行值；作者、主题各见首行。|
|S02·01|排|5|`tests/`|`tests/test_main.cpp:7` 测试入口，其余用例 `test_rleblit.cpp:1049`、`test_swprintf.cpp:8`、`test_unescape.cpp:8` 及 `README.md:34`；`main.c:501,541` 分隔初始化和生产主循环，不作行为证据。|
|S03·10|排|2|`overlay/`|`overlay.c:1–10` 指明编辑源与许可；运行取 R22 内嵌数据而非编辑文件。|
|S04·10|条|6|`shaders/`|R21 的文件加载入口；`shaders/cartoon.glslp:3,6` 指两段子着色器，其余三份单文件可由配置选择；不能由存在推定默认启用。|
|S05·01|混|2|`sdl_compat/`|`common.h:46` 引入，`sdl_compat/sdl_compat.h:48,142–145` 和 `sdl_compat/sdl_compat.c:6,16–34,74` 按 SDL 版本提供适配，表面创建交 10；`win32/sdlpal.vcxproj:497` 收实现。|
|S06·11|条|3|`native_midi/`|R25 的原生接口；`native_midi/native_midi_common.h:65`→`native_midi/native_midi_common.c:354` 事件表由 `win32/native_midi.cpp:296`、`winrt/native_midi.cpp:238`、`unix/native_midi_alsa.c:685` 消费，不强加给其他后端。|
|S07·11|排|4|`adplug/NOTES/`|`adplug/NOTES/NOTES:1`、`adplug/NOTES/README:1–9` 说明及署名许可；`emscripten/Makefile:16–17` 取上层源码而非此处文档。|
|S08·11|条|35|`adplug/` 其余|R26→`adplug/rix.cpp:142`、`adplug/emuopls.cpp:47`；根层 23，`adplug/dosbox_opls.h:29–50`、`adplug/mame_opls.h:29–41`、`adplug/nuked_opl.c:25` 及其头 `:32` 分接 5、5、2 个子树文件；含直接引入的实现头，内核随配置。|
|S09·11|排|6|`timidity/Android.mk timidity/CHANGES timidity/COPYING timidity/FAQ timidity/README timidity/TODO`|`timidity/Android.mk:5` 模块声明，`timidity/README:14–23` 及随附文档不是播放调用；实际 Android 构建直接取 C 源（`android/app/src/main/cpp/Android.mk:28`）。|
|S10·11|条|19|`timidity/` 其余|9 C、10 头，`midi_timidity.c:119,143`→`timidity/timidity.c:474` 装歌；`unix/Makefile:28` 收入。|
|S11·11|条|30|`libmad/`|11 C、14 头、5 张编译表；`mp3play.c:115`→`libmad/music_mad.c:169`→`libmad/frame.c:436`；`libmad/layer12.c:44,271`、`libmad/layer3.c:335,388`、`libmad/synth.c:544` 直接引入全部 `.dat`，不能按后缀排。|
|S12·11|排|24|`liboggvorbis/src/vorbisenc.c liboggvorbis/src/modes/ liboggvorbis/src/books/`|1+19+4；`liboggvorbis/src/vorbisenc.c:155–157,990` 编码入口及模式，`liboggvorbis/src/modes/residue_44.h:20`、`floor_all.h:20` 等引码本；现有播放入口用合成而非编码。仅排编码职责，不否认随构建编入。|
|S13·11|混|48|`liboggvorbis/` 其余|6 接口头、42 个 src 直接文件。`oggplay.c:127,295` 用同步和合成，不据 `vorbisfile.h` 推断调用 ov_open；`liboggvorbis/src/framing.c:598` 也服务 `libopusfile/src/opusfile.c:1446`。`win32/sdlpal.vcxproj:333` 收 `vorbisfile.c` 不等于播放器走高级 API；仅交解码及共享容器，余下辅助编码不作游戏入口。|
|S14·11|排|2|`libopusfile/celt/arm/arm2gnu.pl libopusfile/celt/arm/armopts.s.in`|前者 `:136` 为汇编转换，后者 `:28–35` 是架构参数模板，不是已生效选项。|
|S15·11|疑|69|`libopusfile/celt/arm/ libopusfile/celt/mips/ libopusfile/silk/arm/ libopusfile/silk/mips/ libopusfile/silk/fixed/` 其余|17+6+14+3+29；含 `celt_pitch_xcorr_arm.s:33–37` 与 `celt_pitch_xcorr_arm-gnu.S:36–44` 条件汇编。`unix/Makefile:28,105`、`win32/Makefile:19,83` 和 `android/app/src/main/cpp/Android.mk:21–24` 取通用及 float 目录；不足以断定所有架构宏、间接头及定点实现的选用，交 11 按目标核。|
|S16·11|混|211|`libopusfile/` 其余|include 7、src 27、celt 直接 48、silk 直接 98、silk/float 31。`opusplay.c:255`→`libopusfile/src/opusfile.c:1650,2791`→`opus_multistream_decoder.c:385–402`；`opus_decoder.c:402,503–559` 分接 SILK 与 CELT。只纳本地播放依赖；`http.c:212,3513` URL 入口及仅供编码的逻辑不因同目录构建就作为播放行为。|

## 平台主账

沿用子树规则。`common.h:183–229` 先取平台 `pal_config.h`，再补能力默认值（MP3、OGG、OPUS 默认开，原生 MIDI 和 SDL CD 默认关）；平台可覆盖。`util.c:784–814` 的通用钩子受 `PAL_HAS_PLATFORM_SPECIFIC_UTILS` 限制，`main.c:487–515` 有前置与后置两处。故不能把 WIN95 缩成 win32，也不能把某平台配置推广到全部宿主。混合行的构建、工程、资源声明用于选路，不计成另一个业务入口；配置界面的实际读写、输入映射和系统回调仍须交接。

|键·文件主责|类|数|路径|职责、交接与冻结树证据|
|---|---|---:|---|---|
|P01·11|条|1|`win32/native_midi.cpp`|`:241,296` 探测及原生事件解析接 S06。|
|P02·01|混|13|`win32/` 其余|`win32/Makefile:19,22,84`、`Makefile.mingw:17`、`Makefile.sdl1:19`、`Makefile.sdl2:19` 源列表有别，`sdlpal.vcxproj:126,209,775` 区分生产、测试、资源。`win32/win32.cpp:34,192,331,430–466` 配置读写及启动退出；`sdlpal.rc:3,146` 共用资源 ID，图标不作场景。`win32/pal_config.h:41,57,78–83` CD、MIDI、GLSL 交 11/10。|
|P03·11|条|2|`unix/native_midi.cpp unix/native_midi_alsa.c`|`unix/Makefile:17–19` 检测 ALSA；探测分别 `:74`、`:641`，后者 `:685` 用 S06。|
|P04·01|混|5|`unix/` 其余|`unix/Makefile:28,106`、`unix/unix.cpp:294–299,328–362` 配置界面、平台生命周期，`unix/pal_config.h:29,33,66,71` 交 06/11/10；`unix/appimage.sh:19` 打包层不作游戏入口。|
|P05·01|排|3|`macos/PalTests/ macos/Pal.xcodeproj/xcshareddata/xcschemes/PalTests.xcscheme`|`macos/Pal.xcodeproj/project.pbxproj:1976`、测试 scheme `:21` 标识测试目标，不是正常调用。|
|P06·11|条|1|`macos/native_midi_macosx.c`|`:142,256–302` 原生探测、SDL 版本分流。|
|P07·01|混|14|`macos/` 其余|`macos/SDLMain_SDL12.m:77,303,357` 旧宿主入口和退出，`macos/util.mm:54–86` 平台钩子；`macos/pal_config.h:33,54–68` 能力交 11/10；`macos/Pal.xcodeproj/project.pbxproj:1673`、`macos/Pal_SDL12.xcodeproj/project.pbxproj:708` 图标是打包项。|
|P08·11|条|1|`ios/SDLPal/SDLPal/native_midi.m`|`:47` 探测，`ios/pal_config.h:50` 允许原生后端。|
|P09·01|混|25|`ios/` 其余|`ios/SDLPal/SDLPal.xcodeproj/project.pbxproj:1624,1673` 分资源与代理。`ios/SDLPal/SDLPal/` 下 `SDLPal_AppDelegate.m:95,133` 转入 SDL、读配置，`SettingsTableViewController.m:402` 写配置，`util.mm:112–128` 初始化及退出；本地化和 storyboard 仅宿主界面，`ios/pal_config.h:30,54,77` 触控与 GLSL 交 06/10。|
|P10·01|排|54|`winrt/SDLPal.UWP/Assets/`|`winrt/SDLPal.UWP/Package.appxmanifest:8,18,24`、`SDLPal.UWP.vcxproj:334–363` 包标识、系统启动图及设计/商店变体，不是 R01 片头调用。|
|P11·11|条|1|`winrt/native_midi.cpp`|`:208,238` 原生探测及 S06。|
|P12·01|混|28|`winrt/` 其余|`winrt/SDLPal.UWP/SDLPal.Core.vcxproj:173` 选 `__WINRT__`；`winrt/SDLPal.Common/` 下 `SDLPal.cpp:21,53`→SDL，`MainPage.xaml.cpp:198–225` 配置，`WinRTUtil.cpp:145–205` 退出及初始化；`WinRTIO.cpp:126,240–249` 文件封装编入 `winrt/SDLPal.UWP/SDLPal.Common.vcxproj:46,185`，经 `winrt/SDLPal.Common/SDLPal.Common.def:3–12` 映射打开、读写、定位和关闭，交 02/03。`winrt/pal_config.h:29–30,50,69` 路径、触控、MIDI、GLSL。|
|P13·11|条|1|`android/app/src/main/cpp/native_midi.c`|`:49` 探测，同行目录 `pal_config.h:49` 开原生支持。|
|P14·01|疑|1|`android/app/src/main/java/org/libsdl/app`|`docs/README.md:108` 要求链接，但本树为 100644 文本，首行指向树外缺失的 SDL Java 层；下行可核继承关系，不推断基类实现。|
|P15·01|混|32|`android/` 其余|相对 `android/app/src/main/`：`AndroidManifest.xml:17,34,42` 注册图标及界面；`java/com/sdlpal/sdlpal/` 下 `MainActivity.java:309–334` 分流，`SettingsActivity.java:130,220–222` 布局与启动，`PalActivity.java:24,33` 继承 SDLActivity。`cpp/android_jni.cpp:131–143,353–401` 配置、平台和文件桥；`cpp/Android.mk:32–34` C 端重定向交 02/03，`cpp/pal_config.h:31,55,78` 交 06/10。16 个 res 路径按宿主界面、图标与本地化处理，Gradle 包装不作游戏入口。|
|P16·01|排|5|`3ds/banner.bin 3ds/icon.bin 3ds/icon.png 3ds/icon_24x24.png 3ds/sdlpal.rsf`|`3ds/Makefile:38,117–118,152–156` 构包图标、横幅和描述，未见游戏循环取用小图变体。|
|P17·01|混|3|`3ds/` 其余|`3ds/Makefile:32,49` 选择平台工具，`3ds/pal_utils.c:52–63` 注册过滤器交 06；`3ds/pal_config.h:35–39` 关手柄、触控和三种压缩音乐，不能从构建列出 libmad 推断播放。|
|P18·01|混|9|`wii/`|`wii/Makefile:1,9,42–48,70` 生成宿主程序，`.travis.yml:150` 另打包图标与元数据；调试、容器与说明不作运行入口。`wii/pal_config.h:27,49–50`、`wii/pal_utils.cpp:49,172–228` 负责启动、路径、输入过滤和退出，`wii/libc.c:20,54–65` 文件适配交 02，过滤交 06。|
|P19·12|混|11|`libretro/`|`libretro/CMakeLists.txt:24–48,67–68` 配置并收兼容驱动，需树外 SDL；链接与前端描述仅宿主元信息。`libretro/libretro.c:196–211,283–308,361,420` 转 main、键盘注入、宿主拉帧、平台钩子；`libretro/sdl-libretro/` 下 `events.c:41` 交 06、`video.c:231–233` 交 10、`audio.c:125–134` 交 11；`libretro/pal_config.h:32–37` 关闭多种后端。|
|P20·01|疑|1|`emscripten/Makefile`|`:16–25,31` 改写 main 与文件函数并导出入口，但显式列出的 `emscripten_adapter.cpp` 不在本树，无法闭合 01→02/03 转接。|
|P21·01|排|1|`emscripten/icon.png`|`emscripten/Makefile:5,16–19,39–41` 构建目标及输入未列此图，不归剧情或渲染入口。|
|P22·01|排|1|`incomplete_ports/README.txt`|首行说明端口未完成。|
|P23·01|疑|2|`incomplete_ports/` 其余|`incomplete_ports/pal_utils.c:47–63` 确有平台注册、过滤与退出，配套头属 `common.h:183` 选择点；本目录无构建入口，不能确认选中，留 01/06 核。|

## 十二域交接核对

行首 D 键标识行为主责；协作域只接下游动作。计数仅汇总 R/S/P 三表的文件主责（含排除、待核），不再为每个行为拆分加数。下表的行号与上文同属冻结树，省略文件名的行号沿用同一文件。

|键·主责域|文件数|入口、责任终点和协作方|
|---|---:|---|
|D01 启动、配置与退出|227|R01–03、S05 与各宿主钩子。`main.c:487–538` 前置→初始化→配置→平台；平台失败或仍需设置时可提前返回。`input.c:407,1175`、`play.c:598`→`uigame.c:2059–2074`、`script.c:2997`、`util.c:334,344` 汇入正常或错误退出；`main.c:149–171,491–499`、`global.c:264` 管释放与宿主返回。12 只决定剧情何时结束。|
|D02 数据加载与全局状态|7|R05、R06、R18。V1、全局表、块格式、解压和资源生命周期归此；03 选恢复集和时机，04 定地图含义，10 使用解码结果。平台文件桥见 P12、P15、P18、P20。|
|D03 存读档与跨场景恢复|0|R04–06、R08–09、R11。`uigame.c:597,610` 和 `script.c:1765` 发起；`global.c:497,559,707–731,863–883` 管共享段与 WIN 对象、事件读写。`global.c:907–909` 置槽及三类加载标记→`res.c:220–236`→`global.c:933–953`；默认开局置入场，读档清入场并压库存（`:467,634–636`），装备重算交 07。区别 `script.c:1881–1882,2749` 设场景标记与全量重载；05 只在 `play.c:56–66,535` 等处决定事件推进。|
|D04 地图、移动、碰撞与 NPC|6|R07、R14，接 R08 搜索空间及 R09 移动。`script.c:88,500,660`→`scene.c:851`；`scene.c:593,818`→`map.c:262`。空间结果交 05 判触发，瓦片与遮挡交 10；不接脚本续点。|
|D05 事件调度、脚本与 opcode|4|R08–09。`play.c:64,153,183,499` 之外，移动和脚本等待也能回调更新（`script.c:191,300,2366,3367`）；描述、装备、毒、开战和战后脚本见 R05、R12、R15–16。`script.c:3316–3335` 的 0x0007 把对战交 08，按失败、逃离及操作数取续点并清自动战斗；`:3477` 对话收尾交 06。|
|D06 输入、探索菜单、商店与对话|13|R10–13。`input.c:1298,1331` 泵入过滤器；`palcommon.h:283–302` 两种等待也泵事件，供 `game.c:75`、`battle.c:782`、`rngplay.c:443` 等调用。`magicmenu.c:454` 和 `uigame.c:690,778,870` 反向复用 `uibattle.c:31` 信息框；探索选择与等待归 06，战斗选人归 09，状态改变交 07。|
|D07 角色、成长、装备、物品与法术|0|R05、R08–09、R11、R15–16。`script.c:778–805,880–944,1371,1829,2597`、`play.c:301,319`、`uigame.c:1691,1785`、`battle.c:1113,1255,1309` 进入角色规则或直接改值；07 管结果与成长随机消费点（`global.c:2384–2389`），05 管脚本调用，08 管战斗奖励触发与顺序，03 管还原。|
|D08 经典战斗流程、AI、公式与随机数|4|R15–16 与 R03。`battle.c:1778–1811,1847–1857` 标战中、执行与清理后回 05，不能把结果显示当返回。`util.c:166–218,222–276` 共用种子与整数/浮点抽取；还须纳 `main.c:282–284`、`script.c:348–353,3305`、D07、R15–17 的消费顺序，各调用域记录发生条件，不各建随机源。|
|D09 战斗交互、动画与表现时序|2|R17 加 R15–16 的 UI、构图、表现等待。`battle.h:28–29`、`battle.c:782–792` 为 25 帧基准，非 `game.h:27–28` 的 10 帧；`fight.c:529–538,2138–2143,2499–2507,2654–2677,2926–2928` 区分等待与 WIN 声画触发。提交后交 08，底层呈现和音轨交 10/11。|
|D10 渲染、调色板、字体与视觉效果|28|R19–22、S03–04 及 R07、R13、R18。`scene.c:480–486` 两层地图与波动，`battle.c:82` 也用同一波动；10 管图元、字形、色彩与呈现，04/09/12 决定场景内容与时点。|
|D11 音乐、音效与播放生命周期|475|R24–26、S06–16 与各原生后端。V3→播放器选择→混音或原生播放→关闭；`audio.c:151,297–364,381–433,561–604` 区分 AVI、音效、音乐、CD，12 管片段顺序，09 管战斗触发时点。|
|D12 片头、过场、结局与系统衔接|19|R04、R23、P19，接 R01 的开场、R11 的新游戏、R09 的剧情请求。`script.c:2994–2997` WIN 结局后接 `:504` 附加致谢再交 01；`:2699–2700` DOS 直调不代表 `ending.c:441` 的 WIN 回落不可达。宿主拉帧不是另一套游戏逻辑。|

## 复算、证据不足与未查边界

- **已核实**：按冻结树 `git ls-tree -r --name-only 6d8338f7b696874680944e768514f3a918c5abc1 -- reference/sdlpal/` 去掉统一前缀，区分大小写。依表序读 R/S/P 行路径栏的第一对反引号，空格分词，末尾 `/` 匹配前缀，否则匹配全路径；标 `其余` 的行减去此前全部已分配路径。逐行核计数并检查空选择器及重复，得 R 28 组 100、S 16 组 470、P 23 组 215，合计 67 组 785；入 4、混 465、条 121、排 122、疑 73。三表是路径分区，D 表是跨域索引，不是第二份分母。
- **证据不足**：S15 的 69 项需按目标核架构宏、汇编、定点与浮点选择；P14 的 1 项缺 SDL Java 端；P20 的 1 项缺显式转接源；P23 的 2 项缺选择端口的构建链。以上是路径级待核。另有已知入口但无法确认最终组合的情况：V4 生成内容、P19 外部 SDL、各宿主编译参数与用户配置；不能把“已找到转接点”解释为已成功链接或实际播放。
- **未查**：冻结目录没有遗留未分组路径。未穷举第三方库内部逐函数可达性、每个 opcode 的执行结果、每个构建产物或实料触发场景；未查项目端实现和测试覆盖，不判定差异、严重度或放行。后续按 D03 的存档/换场、D05↔D08 的战斗返回、D07 的状态重算、D09↔D11↔D12 的声画时序分别复核；先查静态分支与状态，再由获授权的验证层观察相应结果，本项未运行参考端、游戏或测试。
