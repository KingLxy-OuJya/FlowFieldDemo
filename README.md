# Flow Field Crowd — 2.5D RTS 人群系统

基于流场寻路的 Unity 2.5D RTS 人群 Demo：多目标流场 + Burst Job 模拟 + 顶点动画（VAT）实例化渲染。

2000 个单位同时移动，单帧模拟耗时 **约 0.42 ms**。

## 快速开始

1. 用 **Unity 6000.3.27f1**（URP）打开本工程；
2. 打开场景 `Assets/Scenes/SampleScene.unity`；
3. 点 **Play**；
4. **左键单击**地面生成单位 → **左键拖拽**框选 → **右键**下令。

> 首次运行会在启动时烘焙 22 帧跑步动画（约 0.1–0.2 s），Console 会打印烘焙进度。
> 场景里不需要放任何角色预制体，单位由 `NewCrowdSim` 在运行时生成。

## 特性

- **多目标流场**：Dial 桶队列求积分场（octile 度量）、方向场双线性采样、斜向防穿角；最多 32 条并发命令，按引用计数自动回收。
- **Burst Job 模拟**：单位状态用 SoA `NativeArray`，分离走 1 m 网格桶，几何 `ClosestPoint` 做贴墙滑行（仅处理贴墙单位）。
- **顶点动画（VAT）**：把跑步循环烘进 `ComputeBuffer`，`RenderMeshInstanced` 每实例两帧插值，取代每角色一个 Animator。
- **RTS 交互**：2.5D 相机（平移/缩放/旋转）、框选、右键下命令、目标圈。
- **地形**：粗地减速、几何滑墙、障碍代价场（整块物理查询 + 光栅化，不逐格查询）。

## 操作

| 输入 | 行为 |
|---|---|
| 左键单击 | 在光标处生成 `spawnPerClick` 个单位 |
| 左键拖拽 | 框选单位 |
| 右键 | 给选中的单位下移动命令 |
| WASD / 方向键 | 相机平移 |
| 中键拖拽 | 抓地平移 |
| 滚轮 | 缩放（以鼠标下的地面点为锚） |
| Q / E | 旋转视角 |

## 参数速查（`NewCrowdSim`）

| 参数 | 默认 | 作用 |
|---|---|---|
| `spawnPerClick` | 100 | 一次左键生成多少单位 |
| `maxAgents` | 2000 | 单位上限 |
| `width` / `height` | 120 / 120 | 网格格数（× `cellRadius`×2 = 场地米数） |
| `cellRadius` | 0.2 | 半格宽度 |
| `agentRadius` | 0.28 | 碰撞半径 |
| `maxSpeed` | 2.2 | 最大速度 |
| `separationWeight` / `separationScale` | 1.3 / 1.15 | 分离强度 / 期望间距倍率 |
| `maxOrders` | 32 | 并发命令上限 |
| `useVat` | true | 关掉后回退到胶囊体视图 |

## 架构

```
输入(CrowdSim)
  ├─ 左键单击 → 生成 → NewAgentState
  ├─ 左键拖拽 → 框选 → selected[]
  └─ 右键     → 新建 Order → NewFlowField.build() → 方向场拷进 orderDirs

每帧:
  rebuildBuckets()        主线程, O(单位数)
  updateOrders()          主线程, 引用计数
  SimJob.Schedule()       Burst 并行: 采样/分离/到达/地形/积分/滑墙/相位/朝向
  Complete()
  geometryPass()          主线程, 只处理贴墙单位
  NewNoireVatRender       实例化绘制, 每实例两帧插值
```

| 文件 | 职责 |
|---|---|
| `NewFlowField.cs` | 网格 / 代价场 / 积分场 / 方向场 |
| `NewCell.cs` | 格子句柄 |
| `SimJob.cs` | Burst 模拟核心 |
| `NewAgentState.cs` | 单位 SoA 数据 + 空间桶 |
| `NewCrowdSim.cs` | 输入、命令、Job 调度、滑墙、HUD |
| `NewNoireVatBake.cs` / `NewNoireVatRender.cs` | 顶点动画烘焙与实例化 |
| `NewRtsCamera.cs` | 2.5D 相机 |
| `NewSelectionRing.cs` | 选中圆环 |
| `Shaders/NoireVat.shader` | 顶点动画 shader |
| `Shaders/SelectionRing.shader` | 半透明圆环 shader |

## 性能

| 指标 | 数值 |
|---|---|
| 单位数 | 2000 |
| 模拟耗时 | **0.42 ms / 帧**（Burst，单次 `IJobParallelFor`） |
| 网格 | 120 × 120 @ 0.4 m（48 × 48 m，14,400 格） |
| 流场构建 | 单条命令 0.3–0.5 ms |
| 并发命令 | 32 |

## 常见问题

| 现象 | 原因 / 处理 |
|---|---|
| 地面或角色变成**粉紫色** | URP 材质丢失，`Project Settings → Graphics` 里检查 URP Asset 是否指定 |
| 左键点了没生成单位 | 点击点不可通行（墙里/场地外），换个空地；或 `maxAgents` 已满 |
| 右键没有反应 | 先框选，`selected > 0` 才会下命令 |
| 单位只走一小段就停 | 目标圆太大或点在墙边，目标点被钳到最近可通行格 |
| 帧率低但 `sim` 很小 | 渲染是瓶颈：2000 × 10,908 顶点 ≈ 2180 万/帧；降 `maxAgents` 或换低模 |
| 运行时 Console 报 Native 内存泄漏 | 编辑器关闭了 Domain Reload 时反复进出 Play；重启 Unity 即可 |

## 环境

- Unity **6000.3.27f1**
- URP 17.3
- Job System / Burst / Collections（随工程依赖自动解析）

## 说明

- 角色模型与贴图来自 `Assets/Noire`，仅用于本地学习演示，**不随本仓库授权分发**；如需公开发布请自行替换为自己的资源。
- 动画烘焙在运行时完成（启动约 100–200 ms），不需要预制体里带 Animator。

## 许可

代码部分可自由参考学习；第三方模型/贴图版权归原作者所有。
