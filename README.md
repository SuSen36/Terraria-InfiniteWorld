# Terraria Infinite World

<p align="center">
  <img src="icon_workshop.png" alt="Terraria Infinite World" width="256" />
</p>

这是一个tModLoader原型模组，用于在Terraria中实现类似Minecraft的横向无限探索。

## 实现方式

- **固定活动窗口** - 刻意不把Terraria固定大小的`Main.tile`、`WorldMap`和`WorldFile`替换成真正无限大的数组，而是维护一个跟随玩家的原版尺寸窗口。
- **全局坐标** - 基于`long`的全局X坐标。
- **区块滑动** - 与Terraria网络section对齐的200x150图格chunk。
- **一体化持久化** - 基于`.twld`的chunk持久化。
- **窗口重定位** - 玩家接近活动窗口边缘时滑动窗口并补齐section。

## 当前范围

本仓库目前包含基础实现：

- tModLoader模组骨架；
- 纯.NET chunk坐标、存储与序列化核心；
- 世界元数据保存/加载；
- 新建无限世界时，初始区域由tModLoader按原版和已启用模组共同配置的生成步骤生成。首次保存时按全局区块坐标从实际图格捕获结果。重新创建同一种子的初始地形会随本次生成流程调整而变化；
- 离开初始区域后，已有区块优先读取快照，首次探索的远区使用项目的确定性生成器。远区与初始区域交界处的地形衔接、跨边界模组结构及模组私有数据的保存恢复仍待验证；
- 图格以及原版风格持久对象的chunk `.twld`持久化：箱子、告示牌、图格实体、加权压力板、已保存NPC/城镇NPC、地图探索、液体更新队列、模组图格/墙身份，以及人体模型装备、物品展示框等tModLoader容器扩展。物品、NPC、图格实体、地图、模组方块和容器payload通过tModLoader风格tag保存，而不是为每个模组硬编码字段；
- 单人横向流式加载的重定位/加载/生成骨架；
- 实验性多人同步：服务器拥有活动窗口原点，并同步玩家全局位置。

## tModLoader目录结构

```text
TerrariaInfiniteWorld.cs        模组入口点
Core/                          全部模组代码（命名空间 TerrariaInfiniteWorld.Core.*）
Core/World/                    坐标几何与区域地形
Core/Biomes/                   群系数据与群系流
Core/Chunks/                   chunk 模型、存储与生成管线（生成 Pass 在 Chunks/Passes/）
Core/Compat/                   可选模组兼容包
Core/Persistence/              持久化辅助
Core/Systems/                  tModLoader ModSystem 与图格/持久化适配器
```

## 路线图

| 里程碑 | 状态 | 说明 |
|---|---|---|
| M0：仓库 + tModLoader骨架 | 已完成 | 模组骨架、构建配置与本机`tModLoader.targets`绑定。 |
| M1：chunk模型、序列化器和`.twld`存储 | 已完成 | 200x150 chunk、`ChunkSerializer`、`TwldChunkStore`，格式版本`ChunkFormatVersion = 4`。 |
| M2：初始原版世界切分与重新加载 | 已完成 | 初始区域按全局区块坐标从实际图格捕获，重新加载走快照优先。 |
| M3：横向重定位MVP | 已完成 | `ActiveWindow`重定位、section补齐、单人横向流式加载。 |
| M5：脏chunk跟踪与返回已访问区域 | 进行中 | `DirtyChunkTracker`与LRU region缓存已就位，回访体验与跨region衔接仍待验证。 |
| M6：更深入的模组内容兼容 | 进行中 | 已完成项见下方「已完成的兼容性更改」，其余缺口见`DEVELOPMENT.md`功能目标对照。 |
| M7：实验性多人 | 进行中 | 服务器持有窗口原点、布局握手、section分块补发与玩家全局位置同步已实现；大型section流式、后加入压力与相反方向移窗冲突仍需联机验证。 |

### 已完成的兼容性更改
- **模组图格与墙**：模组图格/墙及其容器数据可存可取，缺失模组按本机tML占位语义恢复。
- **模组ID越界防护**：按原版/模组ID判别并补齐各索引点验长，安装其他模组时的越界风险已消除。
- **原版玩法语义**：海洋与海滩刷怪判定、钓鱼区域判定、入侵事件、敲祭坛触发困难模式、腐化与神圣蔓延、液体流动、魔法海螺/传送药水/回程药水、地牢NPC、世界地图保存均按无限世界适配。
- **晶塔与移窗**：移窗后原版晶塔列表与biome判定同步刷新，全屏地图边缘显示窗口外晶塔标记并支持点击传送；晶塔传送按原版地图交互范围检查威胁，同型晶塔按全局间隔判定放置。
- **专用模组兼容**：Magic Storage（移窗或区块重载后存储组件重连、远程访问目标保持）、ImproveGame 1.8.3定位球（按玩家所在区域查找最近有效目标、核实与找回旧存档标记、多人同步）、Better Potions（墓碑药水可返回窗口外死亡地点）。
- **附属模组地形生成接入**：附属模组可向无限世界插入地形生成步骤，新区块生成与相邻区块的前态重建使用相同规则。
- **窗口外对象适配**：住房菜单显示窗口外城镇NPC，远距离死亡复活与地图探索同步按全局坐标适配，世界保存时原版与模组数据使用同一套窗口布局。

### 尚未覆盖的兼容性工作

- 现有Infinite世界类型绕开原版`WorldGen`管线，其他模组的地形生成内容（自定义群系、矿脉、结构）不会出现，`description.txt`已声明不兼容；承载该路线的独立世界类型另立课题，见[DEVELOPMENT.md](DEVELOPMENT.md)。
- 专用模组支持（Subworld Library、Fargo's Mutant/Souls）尚未实现。

开发约束、版本门禁与功能目标对照见[DEVELOPMENT.md](DEVELOPMENT.md)，更细的后续TODO见[TODO.md](TODO.md)。
