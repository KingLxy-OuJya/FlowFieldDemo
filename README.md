# Flow Field Crowd — 2.5D RTS 人群系统

基于流场寻路的 Unity 2.5D RTS 人群 Demo：多目标流场 + Burst Job 模拟 + 顶点动画（VAT）实例化渲染。

2000 个单位同时移动，单帧模拟耗时 **约 0.42 ms**。

## 特性

- **多目标流场**：Dial 桶队列求积分场（octile 度量）、方向场双线性采样、斜向防穿角；最多 32 条并发命令，按引用计数自动回收。
- **Burst Job 模拟**：单位状态用 SoA `NativeArray`，分离走 1 m 网格桶，几何 `ClosestPoint` 做贴墙滑行（仅处理贴墙单位）。
- **顶点动画（VAT）**：把跑步循环烘进 `ComputeBuffer`，`RenderMeshInstanced` 每实例两帧插值，取代每角色一个 Animator。
- **RTS 交互**：2.5D 相机（平移/缩放/旋转）、框选、右键下命令、选中高亮、目标圈。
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

## 环境

- Unity **6000.3.27f1**
- URP 17.3
- Job System / Burst / Collections（随工程依赖自动解析）

## 说明

- 角色模型与贴图来自 `Assets/Noire`，仅用于本地学习演示，**不随本仓库授权分发**；如需公开发布请自行替换为自己的资源。
- 动画烘焙在运行时完成（启动约 100–200 ms），不需要预制体里带 Animator。

## 许可

代码部分可自由参考学习；第三方模型/贴图版权归原作者所有。
