# TODO

基于 Terraria / tModLoader 源码中世界数据同步、section 流式加载、传送、地图和 worldgen 管线的接口梳理，后续完善优先级如下。

## 参考的原版接口

- 多人世界数据：`MessageID.WorldData` 会发送固定 `Main.maxTilesX/maxTilesY`、世界状态以及 `WorldIO.SendModData`；客户端在 `WorldIO.ReceiveModData` 中接收模组世界状态。
- 初始进服瓦片：客户端请求出生点附近 section 后，服务端通过 `NetMessage.SendSection` 发送 200x150 tile section。
- 运行中 section：`RemoteClient.TileSections` 记录每个客户端已加载 section；`RemoteClient.CheckSection(playerIndex, position, fluff)` 是传送或视角脱离玩家时的原版补 section 入口；`Netplay.ResetSections()` 用于大范围世界变化后让所有客户端重新接收 section。
- 玩家同步：`MessageID.PlayerControls` 同步玩家本地坐标和控制状态；`PlayerLoader.SyncPlayer` 是 tModLoader 的玩家模组数据同步入口。
- 传送同步：`MessageID.TeleportEntity` 在服务端传送玩家时会先 `RemoteClient.CheckSection` 再广播传送。
- 地图：`Main.Map` / `WorldMap` 仍按固定 `Main.maxTilesX/maxTilesY` 分配，不能直接表达无限全局 X。
- 世界生成：原版 pass 通过 `WorldGen.VanillaGenPasses`、`WorldGenerator`、`PassLegacy` 和 tModLoader worldgen task 修改点组织，后续 strip 生成应尽量复用这套管线。

## P0：多人稳定性

- [x] 为活动窗口同步建立明确握手：已实现 `LayoutHandoff` 状态机与 `PrepareLayout/LayoutPrepared/LayoutReady/LayoutAcknowledged/LayoutProjected/CancelLayout` 包，带 revision 校验、超时踢出与取消广播（`InfiniteWorldSystem.Network.cs`）。
- [x] 窗口平移后的 section 同步不再全量 `Netplay.ResetSections()`：平移走独立 `WorldSections` 管理器切换，进服/传送/重生按落位中心补齐各连接缺失的 section（`RemoteClient.CheckSection` 补发）。
- [x] 后加入玩家场景：客户端先收窗口布局，再按出生点选择首批 section；入场未完成前拦截常规布局广播，超时 boot（`AwaitingRestoreAck`/`JoinTarget`/`JoinPlaced` 状态）。
- [x] 多玩家两侧边缘冲突：`TryRecenterAroundPlayers` 只在所有活跃玩家需求方向一致时整体移窗；存在反向需求时锁定窗口，按最外侧玩家分段重定位（`TryRecenterAroundSegment`）。
- [x] 多人调试信息：`InfiniteWorldDebugOverlaySystem.DrawDebugText` 显示 `originX`、玩家 `globalX`、chunk 网格与重定位阈值。
- [ ] overlay 补充已同步 section 范围与最近一次窗口同步 revision/tick 显示。

## P1：坐标和网络包兼容

- [ ] 统一封装本地坐标与全局坐标转换（存量维护中：实体持全局坐标真值，tile X 统一走 `ToGlobalX`/`ToLocalX`，AGENTS §2 强制）；对存量调用点做一次遗漏审计（重点：直接以 tile X 参与 `Main.tile`/原版判定而未经转换的调用点），尚无专项审计输出。
- [x] 审计发送 tile 坐标的消息：`RejectWorldPacket` 已覆盖放置/破坏、液体、导线（含 MassWireOperation）、箱子开/物品/改名、告示牌、门、开关、PaintTile/Wall、TileSquare、图格实体放置与交互等消息，按当前或来源布局校验目标矩形并标脏（`ResendRejectedTiles`）。
- [x] 传送与重生先保证目标 section 已同步再落位：传送/重生先移窗再补齐 section，复活钩子覆盖局部床坐标，入场传送由 `AwaitingRestoreAck` 门控（`InfiniteWorldSystem.Respawn.cs`、`InfiniteWorldMapSystem.Teleport.cs`）。
- [x] NPC、城镇 NPC 房屋和入侵/事件位置的长期全局坐标持久化：NPC 经 `VanillaPersistenceAdapter.CaptureNpcs/SaveNpc` 按 `globalTileX`（long）+`globalData` 存取（`:700/:774/:1216`），城镇 NPC 房屋由 `InfiniteWorldTownNpcHome` 持全局真值（含 `isShimmered`），入侵目标 `_invasionTargetX`（long）与硬模式条带经 `InvasionsKey`/`StripeRangesKey` 写入 `LoadWorldData/SaveWorldData`（`InfiniteWorldSystem.cs:817/:899/:904`）；窗口平移期实体投影与在途物品重映射已完成（`InfiniteWorldSystem.SegmentEntities.cs`、`ProjectPendingItem`）。物品/弹幕原版世界存档本就不持久化，无迁移对象。
- [x] 2026-12-22 复核：图鉴与击杀计数为纯全局标量（不依赖 chunk 投影），由原版世界存档随 `.twld` 原生保存，无需 chunk 感知适配；世界事件已由入侵全局化覆盖（见上条）。
- [x] 石巨人假击杀风险：改为关联NPC整组投影（2026-12-24）。移除Boss窗口钳制，不改变窗口规划。`InfiniteWorldSystem.NpcProjection.cs`使用原槽位、`realLife`、已核对的原版部件索引和模组NPC生成父源分组，未能完整映射到同一段时挂起原实例，区块恢复后按全局X整组回投。挂起按主体剩余`timeLeft`计时，超时释放槽位，不结算击杀或进度；不跨退出存档。多人布局协议3携带实体批次，原版`SyncNPC`和ExtraAI同步完毕再放行AI。隔离测试通过，仍需游戏内实测石巨人二阶段、多人移窗、中途加入和模组Boss；仅用私有字段或自定义AI槽表达的关联需专门适配。
- [x] 服务端拒绝越界或陈旧窗口的客户端操作：`RejectWorldPacket`/`RejectPendingLayoutPacket` 拦截越界与交接期包，被拒区域按 chunk 分块重发正确投影（`ResendRejectedTiles`）。

## P1：地图和探索

- [x] 全局地图探索保存：`InfiniteWorldPlayerMapSystem.Storage` 按窗口边界存取探索数据，经 `WorldMap.Load/Save` 钩子（`InfiniteWorldPlayerMapSystem.Load`）捕获与恢复。
- [ ] 为小地图/大地图添加全局 X 偏移显示：未落地（`InfiniteWorldMapSystem.Parchment.cs` 仅有视口裁剪，无偏移标注）；窗口平移后当前窗口地图刷新已由 section 重绘与探索数据恢复覆盖。
- [ ] 多人地图同步：per-player 探索存储已实现（`InfiniteWorldPlayerMapSystem.Storage`，`WorldMap.Load/Save` 钩子）；剩余为确认服务端按玩家访问过的全局 chunk 分批同步的策略是否已由该存储覆盖。

## P1：世界生成和 chunk 生命周期

- [x] 原版 pass 重定向写入：已重构为 `PassLayer` 输入链——各 pass 经 `ChunkGenContext.GetPassInput` 与 `PassLayer.ReadOwnerInputBefore` 借用前层状态、完成后由 `RegisterSource` 登记到 `RegionalTerrain._inputs`，在 chunk 管线内按阶段推进，无独立临时世界（`RegionalMarbleVersion=32`，`GeneratorVersion=RegionalFinalCleanupVersion=115`）；原 `REDIRECTED_WORLDGEN.md` 计划被该实现取代。
- [x] 对照 `AddGenerationPass` 全列表建立清单：`tools/InitialPassInventory.md` 为历史快照，覆盖母本 107 项与当时区块注册 107 项的对照（母本序/注册序/执行序/合并职责；当前工作树为 95 个去重注册类、105 次注册调用），配套 `Test-InitialPass.ps1` 前缀逐格验收（`tools/InitialPassParity.md`）；世界边缘依赖标注见《群系判定世界边缘依赖审计_2026-12-19.md》《NPC生成世界边缘依赖审计_2026-12-19.md》，且大部分已适配落地（`OceanDepths` 运行时海岸挂钩、`PatchCoastalSpawns`）。
- [ ] 收尾两项边缘依赖适配：钓鱼链未适配、火星探测器 399 按兵不动（见《NPC生成世界边缘依赖审计_2026-12-19.md》§七）。
- [x] 将海洋、微光、猩红/腐化蔓延、硬模式 V 型转化落地为可持久化的全局状态：海洋运行时海岸（`InfiniteWorldSystem.Coast.cs`，`IsCoastColumn`/气候掩码）、微光（`ShimmerPass`，`RegionalShimmerVersion=48`，`ShimmerCenter`）、邪恶蔓延（生成期 `EvilSpread` + 运行时 `_spreadSources`）、硬模式 V 型条带（`RunHardmodeStripe` + `_stripeRanges` 持久化）；丛林神庙由 `JungleTemplePass` 覆盖；地牢入口/NPC、城镇 NPC 房屋、血肉墙已独立成系统（`InfiniteWorldSystem.DungeonEntrance/DungeonNpc`、`InfiniteWorldTownNpcHome`、`InfiniteWorldWallOfFlesh`）。
- [ ] 陨石运行时 chunk 化：仅有生成期密度常量（`GenDensity.Meteorite`），砸祭坛后的陨石坠落定位仍按原版世界宽度随机，未按全局 X 适配。
- [x] 异步/预加载 chunk 队列：`AsyncChunkGenerationPump` + `IChunkGeneratorPreloader`，预加载阈值由 `PreloadRefreshTicks` 驱动，避免主线程重 IO 与长时间 worldgen。
- [x] 脏 chunk 跟踪：`DirtyChunkTracker` + `DirtyChunkTileSystem`（GlobalTile 钩子），仅 dirty chunk 参与保存与刷新（`InfiniteWorldSystem.FlushWindowChunks`）。

## P2：存档、恢复和开放兼容性

- [ ] Better Potions 1.3.2只在`PostWorldGen`向初始窗口宝箱注入药水；远区新生成的宝箱缺少该模组的药水，合成不受影响。见[兼容评估](docs/附属模组兼容评估_BetterPotions_2026-12-25.md)。
- [ ] Grave Potion兼容包：BetterPotions的`GravePotionPlayer.gravePotionPos`在`Kill`时直接存局部`Player.position`，无持久化与网络同步；死后移窗再喝会误传到当前窗口相同局部坐标并清零真值。方案：`Core/Compat`新增`[ExtendsFromMod("BetterPotions")]`弱依赖兼容类（沿用`ImproveGameCompat`模式），死亡时经`ReturnPoint.Capture`捕获全局真值并随玩家数据持久化、联机同步；喝药生效前判`_window.ContainsGlobal`，目标列不在窗口时先按`ReturnPotion`流程`TryPrepareRespawnWindow`移窗，再`ToLocalX`投影回写`gravePotionPos`放行原`UseStyle`；不复制其源码（AGPL-3.0）。零生成风险。见[兼容评估](docs/附属模组兼容评估_BetterPotions_2026-12-25.md)。

- [x] 为 `.twld` chunk 存储增加 schema version：当前写入`ChunkFormatVersion = 4`，可读取3/4，版本不支持或校验和不符时抛 `InvalidDataException` 拒绝加载（`ChunkSerializer.LoadTag`）。
- [x] 损坏 chunk 隔离：`TwldChunkStore.LoadWorldData` 已按单个 chunk 反序列化 try/catch 跳过并计数（`skippedChunkCount`，`:166-188`），容器级损坏以 `chunksContainerCorrupted` 显式上报（`:148-162`），不再整体阻断加载。
- [ ] 旧版区块格式迁移（2026-12-24）：本机`传奇.twld`的1752个区块均为格式8，当前`ChunkSerializer`只读3/4，18:07的`WorldIOException`由版本拒读触发。旧版源码中8与4的编码一致，但校验和包含原始版本号，不能直接改存档数字。本次不做迁移。另有旧档出生点投影X=4200与`.wld`的X=6200不符的警告，需独立核对配对，不能据此自动平移。
- [ ] 增加 chunk 备份轮换与恢复命令，避免窗口平移期间崩溃导致活动窗口和 `.twld` 数据不一致。
- [ ] 增加开发者命令：跳转全局 X、强制保存/加载 chunk、打印 chunk 状态、重置客户端 sections（2026-12-22 复核：全库仍无 `ModCommand` 注册）。
- [ ] 增加可自动化的 tModLoader 集成测试脚本：单人移动、多人进服、窗口平移、传送、放置/破坏方块、重登恢复。现有基础为 worldgen 侧自动化（`Test-InitialPass.ps1`、`Stream-InitialParity.py` 断点续跑对照、`Start-Multiplayer.py`），gameplay 行为级回归仍缺。
- [ ] 晶塔跨 region 登记与命名：运行时判定（`InfiniteWorldSystem.Pylons.cs` 海岸/群落修正）与地图点击传送（`InfiniteWorldMapSystem.Teleport.cs`）已就绪，缺登记表与 `/nameworld`、`/namepylon` 命令（晶塔移窗兼容已实测，见《晶塔移窗兼容实测_2026-12-20.md》）。
- [ ] 天气按region独立（评估在案，功能扩展立项，非兼容修复，按AGENTS.md纪律不顺带做，2026-12-24记录）：一个语义级观察（不是bug，是无限世界的固有观感差异）：原版的沙尘暴和降雨本来就是全图事件，在我们的无限世界里，这个「全图」变成了「全部已生成区域」——出生点在下雨时，横向几百个region外的雪原同样处于暴风雪中。这对兼容性无影响（原版玩家也接受全图天气），但如果将来想做「天气按region独立」的设计，那是功能扩展立项，不是兼容性修复。兼容性核对口径：沙尘暴/降雨状态为原版世界文件全局计时（不进chunk存储），触发与生效判定为玩家局部（`ZoneDesert`/`ZoneSnow`），视听与事件NPC生成为屏幕局部，Core下无任何天气挂钩；破坏面外，判定为兼容。
- [ ] Thorium硬模矿石按进度补播（评估在案，功能扩展，前置依赖外部Pass注册入口恢复，不构成现阶段行动项，2026-12-24记录）：Thorium的Lodestone/Valadium矿在Coznix（堕落巨眼）死亡时按`OnBeholderDeath`算法全图播矿，Illumite在杀完全部机械Boss后由`GenerateIllumiteChunks`生成——这些是一次性事件，在「世界陆续生成」架构下（infiniteworlds按strip、本项目按region），新区域永远没有这批矿。infiniteworlds的`ThoriumCompat.cs`（760行）复刻了Thorium精确算法（每波矿脉数公式`(宽-200)×(高-150-岩层)/7500`、专家模式强度3-8）调用`WorldGen.OreRunner`补播；Illumite优先直接invoke Thorium自身方法保证1:1，读`lodestoneSpawns`/`valadiumSpawns`/`downedAllMechs`三个进度字段门控。对本项目：同类「事件只发生一次」问题以不同形式存在——`WorldGen.OreRunner`坐标上限`Main.maxTilesX`（=当前region宽）、依赖原版`WorldGen.genRand`，矿只落在打败Boss时恰好活动的region内，后续region永无此矿；但该问题前提是Thorium生成内容先能进世界（外部Pass注册入口恢复，见下条），故合并到该前置课题评估，不独立立项。
- [ ] 条带整世界生成世界类型（评估在案，独立课题，不阻塞现有管线）：每条带 = 一次完整原版 `WorldGen.GenerateWorld`（含模组 pass）+ 逐 200 tile 切片落盘 + 接缝过渡带缝合，与 Infinite 类型按世界类型分流、不共享生成后端；需处理 seam 缝合、整条带生成开销、`int` 坐标上限与环形回绕取舍、多子活动区协调。外部 Pass 注册入口恢复（`docs/扩展性评估_附属模组Pass注册_2026-12-16.md`，当前 `Mod.Call` 直接抛异常）为前置课题。落地时在 AGENTS.md §11 登记路线例外并修订 `description.txt` 不兼容声明。
- [x] tModLoader API 兼容性：工程经 ModSources 目录约定直接绑定本机 `tModLoader.targets`，源码对照口径为 tModLoader 2026.10.3.1 / 1.4.4.9（`tools/InitialPassInventory.md` 与各审计文档均按该版本核对），构建产物已产出（`dist/*.tmod`）；无独立验证脚本，按构建+源码对照口径视为已覆盖。

## P2：结构与文档一致性

- [x] 修正文档与实际布局的矛盾（路径 a，2026-12-21）：实测 248 个 .cs 全部位于 `Core/` 下（无顶级 `Systems/`），219 个引用 tModLoader 运行时（`Core/Chunks` 160/167、`Core/Systems` 45/47）——「Core 纯 .NET」从未成立。AGENTS.md §5 已改写为描述实际布局（`Core/{Biomes,Chunks,Persistence,Systems,World}`，结构生成器在 `Chunks/Passes/Structures/`，无 `Core/Structures` 目录），README 目录树同步更正。
- [ ] 目录整顿（路径 b）：把 `Core/Systems/`（ModSystem 运行时集成层）拆为顶级 `Systems/`，实现「引擎层 / 集成层」的目录级隔离（实测 249 个文件引用 `TerrariaInfiniteWorld.Core.*` 命名空间，属大 churn）；在收到首个外部 PR 前完成即可，作为独立任务立项。另：改名为社区惯例的 `Common/` 已评估否决——语义更错位（社区 `Common/` 是系统/钩子层而非内核；开源先例 CalamityModPublic 按内容域铺平、不用 Common），且 .tmod 发布物无文件夹概念、零打包收益。
- [x] 清理`PotsPass.cs`中未接入的旧逐格实现（2026-12-25）：移除`FindPotRow`等7个私有方法和专用常量。`SaltStyleBase`仅供旧`ResolveStyle`使用；在役的`Generate`内联判定样式，保留`UndergroundDecoration.Apply → Generate → TryLatePot`。
