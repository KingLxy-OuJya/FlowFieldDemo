# 诺瓦露（Noire）模型与跑步动画

本目录是 `D:\games\test` 工程中的诺瓦露角色资源。移动动画为游戏原版跑步循环，
**没有走路动画**：任何移动输入都直接播放跑步。

## 来源

全部资源取自 `E:\2026-11-08`：

| 用途 | 源文件 |
| --- | --- |
| 模型 + 待机 | `wan\outputs\Noire_ReferenceWalk\Noire_ReferenceWalk.fbx` |
| 跑步动画 | `ba-w\outputs\Noire_GameRun_004\Noire_GameRun_004.fbx`（来自游戏 `chara/015/motion/004.cl3`） |
| 贴图 | `ba-w\outputs\NeptuniaReBirth2_Converted\Textures\data\GAME200000\model\chara\015\texture\001..004` |

游戏本体 `data/GAME200000/model/chara/015/motion/` 下共 63 个动作容器，其中只有
`004.cl3` 是循环跑步，没有独立走路循环，所以走路是用跑步替代的。

## 目录结构

```
Assets/Noire/
  Model/Noire.fbx              角色模型（10,908 顶点，3 个子网格：身体/脸/头发）
  Animation/Noire_Run.anim     跑步循环（0.7 秒 / 21 帧 @30fps，原地）
  Animation/Noire.controller   Idle + Run 状态机（只有 Speed 一个参数）
  Animation/Source/Noire_Run.fbx  跑步动画的原始 FBX（溯源用）
  Materials/                   3 个 URP Lit 材质
  Textures/001..004/           4 套贴图（当前使用 001）
  Noire.prefab                 可直接拖入场景的成品预制体
  Demo/NoireMoveDemo.cs        WASD 移动演示脚本
Assets/Editor/NoireSetup.cs    导入/重建自动化
```

## 骨架说明

模型是游戏原始骨架：**104 根骨骼，Generic 类型**。它没有脚掌/脚趾骨，无法映射为
Humanoid Avatar，因此按 Generic 导入——这也保证跑步动画按原始关键帧播放，不被重定向。

## 动画

- `Noire_Idle`：8 秒待机循环。
- `Noire_Run`：来自 `004.cl3`，0.7 秒原地跑步循环，左右腿交替驱动、手臂弯曲前后摆动。
  原始片段带有约 17° 的躯干摆动，属于跑步时的正常骨盆/胸腔反转，已保留。
- 走路（`Noire_Custom_Walk` / `Noire_Walk`）**已从导入列表和状态机中移除**，
  `Noire.fbx` 现在只导入 Idle 一个 take。

## 控制器

`Noire.controller` 只有两个状态：

- `Idle`：`Speed < 0.05`
- `Run`：`Speed > 0.05`

参数只有 `Speed`（float，0 表示静止，1 表示全速）。根运动关闭，位移由控制器负责。

## 使用方法

1. 把 `Noire.prefab` 拖进任意场景，或者直接打开 `Assets/Scenes/SampleScene.unity`
   （Noire 已放在地面上）。
2. 运行后按 **WASD / 方向键** 移动，角色朝移动方向转身并播放跑步动画。

`NoireMoveDemo` 只负责示范，接入自己的游戏逻辑时可以删掉它，改为自己设置
`Animator.SetFloat("Speed", ...)`。

移动速度默认 `2.2 m/s`：实测跑步循环单步足部位移 0.76 m、周期 0.7 秒，
`2 × 0.76 / 0.7 ≈ 2.18 m/s`，按此设置可减少脚底打滑。若想改变速度，
同步调整 `NoireMoveDemo.moveSpeed` 即可。

## 重建

改动或重新导入资源后，可以用菜单命令重建整套配置：

- `Tools > Noire > Rebuild everything`（依次导入模型、抽取跑步片段、重建控制器、
  重建预制体、放回场景并校验）
- `Tools > Noire > Validate setup`（只校验，成功时输出 `NOIRE_RUN_SETUP_OK`）

## 贴图变体

`Textures/001..004` 是游戏里诺瓦露的 4 套身体/脸/头发贴图。默认材质引用 `001`；
想换装只需把材质里的 Base Map 指向其它变体目录下的同名贴图。

## 已知细节

- **脚底高度**：待机时模型原点≈脚底（全片段最低点 −0.003 ~ +0.012 m）；跑步片段支撑腿
  最低点会到 −0.036 m，腾空帧抬到 +0.097 m（跑姿本身的腾空阶段）。当前俯视镜头看不出差别；
  如果改成侧视/特写镜头觉得鞋底啃地，可以把 `Noire` 下的 `Noire_Root` 抬高约 0.036 m。
- **原地动画**：`Noire_Run` 不带动画位移，根运动已关闭，位移完全由 `CharacterController` 负责，
  所以步速要和 `moveSpeed` 匹配，否则会滑步。
- **骨架**：Generic 104 骨骼，没有脚掌骨，因此没有做脚部 IK；上下坡/台阶只靠
  `CharacterController` 的 `stepOffset`（0.25 m）和 `slopeLimit`（45°）。

