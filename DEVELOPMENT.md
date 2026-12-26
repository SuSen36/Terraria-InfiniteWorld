# 开发计划

## 已实现基础

- tModLoader 模组骨架。
- 用于确定性 chunk 坐标的 chunk 模型。
- 与 Terraria section 对齐的 200x150 chunk 几何；全局横向坐标为 `long`，`ActiveWindow` 是唯一运行时视图与坐标权威。
- 基于 `.twld + TagCompound` 的 chunk 序列化与存储：`ChunkFormatVersion = 4`（`LegacyLiquidFormat = 3` 为旧液体编码，仅加载兼容读取），版本不匹配或校验和不符时抛 `InvalidDataException` 拒绝加载（`ChunkSerializer` 的加载校验）。
- 原版风格持久世界对象的 chunk `.twld` 数据：箱子物品/名称、告示牌文本、图格实体、加权压力板、已保存 NPC/城镇 NPC、地图探索、液体更新队列、模组图格/墙身份，以及人体模型装备、物品展示框等 tModLoader 容器扩展。物品、NPC、图格实体、地图、模组方块和容器 payload 通过 tModLoader 风格 tag 保存，从而在不为每个模组硬编码字段的情况下保留模组数据。
- 原版 worldgen 重定向：生成 pass 已重构为 `PassLayer` 输入链——各 pass 在 `Apply` 内经 `ChunkGenContext.GetPassInput` 与 `PassLayer.ReadOwnerInputBefore` 借用前层状态、完成后由 `RegisterSource` 登记到 `RegionalTerrain._inputs`，在 chunk 管线内按阶段推进，无独立临时世界（`RegionalMarbleVersion=32`，`GeneratorVersion=RegionalFinalCleanupVersion=115`）。
- 原版 segment 生成器架构已删除：其文件仅存于 git 历史，当前代码无对应实现。
- 异步/预加载 chunk 队列：`AsyncChunkGenerationPump` + `IChunkGeneratorPreloader`，预加载阈值由 `PreloadRefreshTicks` 驱动列级预取。
- 脏 chunk 跟踪：`DirtyChunkTracker` + `DirtyChunkTileSystem`（GlobalTile 钩子），仅 dirty chunk 参与保存与刷新。
- 地图：全局地图探索按 chunk 边界存储（`InfiniteWorldPlayerMapSystem.Storage`），经 `WorldMap.Load/Save` 钩子捕获与恢复；`InfiniteWorldMapSystem` 处理窗口平移后的地图刷新。
- 游戏内调试覆盖层：`InfiniteWorldDebugOverlaySystem` 显示 `originX`、玩家 `globalX`、chunk 网格与重定位阈值；另有 `InfiniteWorldDebugMapLayer` 与 `InfiniteWorldInfoDisplay`。
- `ModSystem` 集成：
  - 在 tModLoader 世界数据中保存 `originX` 与窗口布局；
  - 将活动世界切分到 chunk 文件；
  - 把已保存/已生成 chunk 重新加载到活动窗口；
  - 单人与服务器的横向重定位与预加载。
- 多人同步层：
  - 窗口布局握手：`LayoutHandoff` 状态机与 `PrepareLayout/LayoutPrepared/LayoutReady/LayoutAcknowledged/LayoutProjected/CancelLayout` 包，revision 校验、超时踢出与取消广播；
  - 窗口平移走独立 `WorldSections` 管理器切换，进服/传送/重生按落位中心补齐各连接缺失的 section，不使用 `Netplay.ResetSections()`；
  - 服务端按当前或来源布局校验 tile 坐标消息（`RejectWorldPacket` 覆盖放置/破坏、液体、导线、箱子、告示牌、门、开关、PaintTile/Wall、图格实体等），越界操作拒绝并按 chunk 分块重发正确投影；
  - 后加入玩家先收窗口布局再按出生点选择首批 section；
  - 多玩家边缘冲突：`TryRecenterAroundPlayers` 仅在所有活跃玩家需求方向一致时整体移窗，否则按最外侧玩家分段重定位；
  - 传送与重生先移窗再落位，复活钩子覆盖局部床坐标。

## 版本号体系

所有存档与协议版本号演进均连续递增，无跳号；后续修订（含新世界类型）从当前值继续 +1，不得跳号。

| 版本 | 当前值 | 落盘位置 | 说明 |
|---|---|---|---|
| chunk 格式 `ChunkFormatVersion` | 4 | chunk tag `chunkFormatVersion` | 当前格式；`LegacyLiquidFormat = 3` 为旧液体编码，仅加载兼容读取 |
| 世界主数据 `DataVersion` | 3 | 世界数据 `tag["version"]`（magic `"TIW"`） | 演进 1→2→3 |
| 窗口布局 `LayoutVersion` | 4 | 世界数据 key `saveFormatVersion` | 加载时不等即抛 `InvalidDataException`，是世界加载的格式门禁 |
| 玩家地图 | `DeflateVersion = 2`、`ChunkedMapVersion = 3` | `.map` 存档头 | 压缩与分块格式 |
| 窗口同步协议 | `ProtocolVersion = 2`、`VanillaProtocolVersion = 1` | 握手包 | 区分无限世界与原版世界 |
| 生成器层链 | `RegionalMarbleVersion = 32` 起、`GeneratorVersion = 115` | chunk tag `generatorVersion` | 84 个 Pass 层的确定性序号，非存档格式版本 |

0.1.3 及更早的旧二进制格式（`FormatVersion = 6`、magic `"TIWC"`）属已废弃路线，当前代码不读取。

## 功能目标与现状

状态分三档：已覆盖、部分覆盖、未覆盖。

| 功能目标 | 状态 | 本项目对应实现与缺口 |
|---|---|---|
| Seamless Exploration（东西无限、无闪烁切换） | 已覆盖 | chunk 滑动 + `ActiveWindow` 重定位 + 按落位补齐 section，不使用 `Netplay.ResetSections()`。 |
| Full-Size Continents（完整大陆、平滑连接的海洋/洞穴/地狱） | 部分覆盖 | region 宽 = `Main.maxTilesX`、高 = `Main.maxTilesY`，地形/洞穴/海洋/地狱 pass 已注册；跨 region 边界的海岸与地狱路径连续性未实测（里程碑 4、5）。 |
| Working Oceans Everywhere（海洋音乐/背景/敌人/钓鱼/晶塔/鱼王） | 部分覆盖 | 群系样式按气候来源隔离（`BiomeVisuals.cs`、`InfiniteWorldSystem.Visuals.cs`）、海岸判定（`IsCoastColumn`、`RuntimeProfile`）、晶塔 biome 判定（`InfiniteWorldSystem.Pylons.cs`）、魔海螺落点（`ConchPositionDetour`）已实现；各大陆的音乐、钓鱼与 Duke Fishron 可用性未专项验证。 |
| Multiplayer Exploration（玩家分散探索、安全战斗/战利品/箱子） | 部分覆盖 | 布局握手、section 分块补发、越界拒绝已实现；大型 section 流式、后加入压力与相反方向移窗仍需联机验证（里程碑 12）。 |
| Mod Compatibility（模组方块/结构/存储/进度；不含地形生成） | 部分覆盖 | 模组图格/墙调色板 + chunk-local tag + 缺失模组按本机 tML 占位语义恢复；`跨模组自然兼容性审计_2026-12-19.md` 已完成通用审计，专用模组兼容见里程碑 19。地形生成兼容另见下一行。 |
| Other-mod terrain generation（其他模组地形内容：自定义群系、矿脉、结构） | 未覆盖（现有 Infinite 类型） | 现有 Infinite 类型走确定性 region 管线、不经过原版 `WorldGen`，模组 GenPass 与生成期挂钩不运行，模组读 `GenVars.*` 得默认值（`跨模组自然兼容性审计_2026-12-19.md` §三.1），`description.txt` 已对外声明不兼容。用户决策：以独立新世界类型承载整世界生成路线（里程碑 14），现有 Infinite 类型维持不兼容并保留该声明。 |
| Global Pylons & World Atlas（全屏地图传送任意晶塔、Atlas 栏、世界/晶塔命名） | 部分覆盖 | 晶塔 housing/biome 判定（`InfiniteWorldSystem.Pylons.cs`）与地图点击传送跟踪（`InfiniteWorldMapSystem.Teleport.cs`）已实现；全局晶塔列表、Atlas 栏、`/nameworld`、`/namepylon` 未实现（里程碑 13、14）。 |
| Multiplayer Travel（虫洞药水、`/regroup`） | 部分覆盖 | 虫洞跨段跟踪（`OnWormholeRequest`）与队友指示（`InfiniteWorldMapSystem.Team.cs`）已实现；`/regroup` 未实现（里程碑 15）。 |
| Town NPCs & Dungeons（持久城镇家园无重复、每大陆地牢可用） | 部分覆盖 | `InfiniteWorldTownNpcHome`、`DungeonEntranceIndex`、`InfiniteWorldSystem.DungeonNpc.cs` 按全局 home 与可见入口配对；多窗口/多人下的无重复性与地牢跨 region 写入范围仍需验证。 |
| Beds & Travel Items（远床、Magic Conch、Demon Conch、Shellphone、回归药水） | 部分覆盖 | 回归药水全流程（`InfiniteWorldSystem.ReturnPotion.cs`）、床全局 home（`MigrateLegacyBedSpawn`/`TryGetInfiniteBedSpawn`）、魔海螺落点已实现；恶魔海螺与 Shellphone 未专项核查（里程碑 18）。 |
| Full World Saving（地图、群系背景与 Dryad Globe 样式、箱子、告示牌、人体模型、展示框、模组存储） | 部分覆盖 | 地图探索、箱子、告示牌、人体模型、展示框、模组容器已实现；群系背景与树冠样式按气候来源隔离保存（`InfiniteWorldSystem.Visuals.cs`），Dryad Globe 样式未纳入全局持久化（里程碑 2、6）。 |
| Progression-Aware Worlds（按 Hardmode/BOSS 后进度生成新大陆的 Hallow/Evil、硬模式矿石、叶绿、生命果） | 部分覆盖 | Hardmode 事件与 V 型转化已投影到活动窗口（`InfiniteWorldSystem.Events.cs`）；新访问 region 按当前进度生成尚未实现（里程碑 5、16）。 |
| Config & Variety（Generate New Worlds、Loop World Edges、交替邪恶与矿石层级、8 种特殊种子、BOSS 战暂停生成、空闲预生成） | 部分覆盖 | 双邪恶/醉酒等种子参数与异步预生成泵（`AsyncChunkGenerationPump`）承载部分行为；无显式 `ModConfig` 配置项与相关命令（里程碑 17）。 |
| Commands & Languages（`/towns`、`/regroup`、`/namepylon`、`/nameworld`、`/infinity`、`/tp`、`/gen`，9 种语言） | 未覆盖 | 当前无 `ModCommand` 注册，`Localization/` 仅 2 个 hjson（里程碑 14）。 |
| Dedicated Mod Support（Magic Storage、Subworld Library、Fargo's Mutant Mod、Fargo's Souls Mod） | 未覆盖 | 通用模组数据保存已就绪，专项兼容未验证（里程碑 19）。 |

## 已知限制

- 这还不是完整可玩的无限世界版本。
- 多人握手、section 补发与越界拒绝已实现，但大型 section 流式加载、后加入压力场景和相反方向移窗冲突仍需要游戏内多人验证；发布前必须在 tModLoader 实际联机测试。
- NPC、物品、弹幕、城镇 NPC 房屋和入侵/事件位置的长期全局坐标持久化尚未迁移；窗口平移期的实体投影与在途物品重映射已实现（`InfiniteWorldSystem.SegmentEntities.cs`、`ProjectPendingItem`）。
- 活动窗口之外的图鉴/世界事件状态仍需要专门的序列化流程。
- tModLoader `TileIO` 是 internal 且以整个世界为单位，因此 chunk 持久化会为模组图格/墙身份以及可限定到图格/实体的世界保存容器扩展保存等价的 chunk-local tag。模组图格实体仍使用自己的 `SaveData`/`LoadData`。
- 原版 worldgen 重定向已由`PassLayer`输入链取代临时世界沙盒方案（独立生成会产生拼接 seam 与加载问题）。剩余工作为对照 `SRC/1.4.4.9/Terraria/WorldGen.cs` 的 `AddGenerationPass` 全列表补齐遗漏或降级实现的 pass。
- 小地图/大地图尚无全局 X 偏移显示；多人地图同步策略尚未确认。
- 功能目标中标为部分覆盖/未覆盖的晶塔列表与世界命名、命令系统、进度感知新大陆与专用模组兼容尚未实现。
- 连续性口径由本项目路线决定：现有 Infinite 类型不采用"每条带 = 完整原版世界 + 拼接"，完整大陆与跨 region 的海岸/地狱路径连续性必须按 region 边界单独验证。
- 其他模组的地形生成内容（自定义群系、矿脉、结构）不会出现在现有 Infinite 世界类型的窗口中，`description.txt` 已声明不兼容。成因是绕开原版 `WorldGen` 管线；模组自写系统按 `maxTilesX` 中心计算落点会在无限世界错位，不可修（`跨模组自然兼容性审计_2026-12-19.md` §三）。经原版 `NPC.SpawnNPC` / `Player.FishingCheck` 链的模组刷怪与钓鱼可继承本项目修复，模组自写刷怪系统不受益。承载模组地形内容的新世界类型尚未实现（里程碑 14）。

## 下一步实现里程碑

1. 验证与目标稳定版 tModLoader API 的兼容性。
2. 在需要 chunk 感知行为的全局状态上，添加图鉴、击杀计数和世界事件 `.twld` 持久化。
3. 将 NPC、物品、弹幕、城镇 NPC 房屋和入侵/事件位置迁移为全局坐标持久化；窗口平移时只投影当前活动窗口内实体。
4. 对照 1.4.4.9 `AddGenerationPass` 全列表，为尚未覆盖或降级实现的 pass 建立清单并补齐；为每个 pass 标注全局结构状态与世界边缘依赖。
5. 将海洋、丛林神庙、微光、猩红/腐化蔓延、陨石和硬模式 V 型转化抽象为可持久化的全局 world feature；地牢入口/NPC、城镇 NPC 房屋、血肉墙已独立成系统。
6. 为小地图/大地图添加全局 X 偏移显示；确认多人地图同步按玩家访问过的全局 chunk 分批同步的策略。
7. 调试 overlay 补充已同步 section 范围与最近一次窗口同步 revision/tick 显示。
8. 审计存量代码中直接使用 `player.position.X`、`npc.position.X`、tile X 的坐标转换遗漏 `originX` 的调用点。
9. 为 chunk 存储补充旧版本迁移入口与损坏 chunk 隔离（当前仅整体拒绝加载）；添加 chunk 备份轮换与恢复命令。
10. 添加开发者命令：跳转全局 X、强制保存/加载 chunk、打印 chunk 状态（当前无 `ModCommand` 注册）。
11. 添加可自动化的 tModLoader 集成测试：单人移动、多人进服、窗口平移、传送、放置/破坏方块、重登恢复（`tools/` 已有脚本基础）。
12. 强化多人 section 流式加载、后加入和相反方向移窗冲突的游戏内验证。
13. 全局晶塔列表与命名：在 `InfiniteWorldSystem.Pylons.cs` 现有判定与 `InfiniteWorldMapSystem.Teleport.cs` 地图点击传送之上，增加跨 region 晶塔登记、Atlas 栏入口与 `/nameworld`、`/namepylon`。
14. 新增独立世界类型承载其他模组地形内容：该类型走"每条带 = 一次完整原版 `WorldGen.GenerateWorld`（含模组 pass）+ 逐 200 tile 切片落盘 + 接缝过渡带缝合"路线，与现有 Infinite 类型的确定性 region 管线并列、按世界类型分流，不共享同一套生成后端；现有 Infinite 类型继续遵守 AGENTS §2/§3，不受影响。该类型需处理已知成本：seam 缝合、整条带生成开销、`int` 坐标上限与环形回绕取舍、多子活动区协调。外部 Pass 注册入口恢复（`扩展性评估_附属模组Pass注册_2026-12-16.md`）作为独立课题评估，不阻塞本类型。同步在 `AGENTS.md` §11 登记路线例外与 `description.txt` 的不兼容声明修订。
