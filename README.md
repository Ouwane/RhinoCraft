# ⛏ RhinoCraft
<img width="1919" height="1041" alt="image" src="https://github.com/user-attachments/assets/7d07db98-c305-4191-8dde-dd722ad28452" />

**Walk, Run, Jump, Fly & Build inside Rhino 8 — Minecraft-style First/Third Person Play Mode with a Lightweight Chunked GPU Shadow Engine.**

[![Platform](https://img.shields.io/badge/Rhino-8.0%2B%20(Windows)-blue)](#)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![Zero Dependencies](https://img.shields.io/badge/Dependencies-Zero%20External%20DLLs-orange)](#)

**RhinoCraft** 是一款开源的 **Rhino 8** 交互式第一/第三人称漫游与体素建造插件。无需将模型导出到 Unreal / Unity / D5，直接在 Rhino 视窗中化身 **Steve 像素小人**，在任意 **Brep、NURBS 曲面（Surface）、挤出体（Extrusion）、网格（Mesh）、细分曲面（SubD）和嵌套图块（Block）** 上自由行走、疾跑、跳跃、爬坡、上下楼梯，内置针对**数百万面级建筑总图**深度优化的 **OpenGL 3.3 空间分块实时光影与半透明玻璃渲染引擎**。

---

## ✨ 核心特性 (Features)

- 🎮 **原汁原味的 Minecraft 漫游物理**
  - 支持所有可见 Rhino 几何体（Brep / Surface / Mesh / Extrusion / SubD / 嵌套图块），自动适配模型单位（`mm` / `cm` / `m` / `ft` 等）换算为真实 `1.80m` 人物身高。
  - **≤ 50° 斜坡攀爬**、**≤ 0.60m 台阶自动平滑拾级而上**（带相机防抖平滑过渡）、**`Shift` 潜行边缘防跌落**、**双击 `Space` 创造模式飞行**。
  - **`F5` 三视角切换**：第一人称（步伐 8 字摇晃 + 右下角手持方块挥臂） / 第三人称背视 / 第三人称正视（完整 Steve 骨骼四肢动画 + 弹簧臂相机防穿墙）。
- ⚡ **专为大型建筑模型打造的 `Turbo` 分块直绘与轻量级 GPU 阴影引擎**
  - 自动识别或一键创建 **`SunLite SketchUp`** 轻量显示模式（关闭缓慢的 Rhino 原生光线追踪/渲染阴影）。
  - **多核并行构建 + 零 `Explode` 图块模板缓存**：在多核 CPU 上毫秒级并行切分 `28m × 28m` 空间分块与两级局部 BVH。
  - **`⚡ Turbo 极速直绘模式`（大文件自动开启，可按 `F4` 切换）**：绕过 Rhino 单核逐对象 CAD 绘制瓶颈，使用合并后的 GPU VBO 配合视锥体裁剪与双级距离 LOD 批量渲染，内置**屏幕空间 1px SketchUp 折痕黑边**、**硬件 `sampler2DShadow` 双级联平滑阴影（近景 ±21m + 缓存远景 ±128m）**、**半透明 Fresnel 建筑玻璃（阳光可直接穿窗照入室内！）** 与 **Minecraft 地平线雾效**。
- 🌅 **动态日夜天空与程序化音效系统（零外部素材文件，单 `.rhp` 仅 ~210 KB）**
  - 动态天穹渐变（日出 / 白天 / 黄昏 / 星夜）、方形日月、闪烁繁星、飘动的 3D 方块云层与底部无限超平坦草地。
  - 内置 Win32 `waveOut` 低延迟多声道混音器：程序化合成草地/石头/木头/玻璃材质脚步声、落地声、高处摔落扣血音效、方块放置/破坏声，以及 C418 风格的五声音阶环境钢琴曲。
- 🧱 **在 Rhino 里实时搭方块 & 左下角视窗控制栏**
  - 视窗左下角常驻 **`[设起点]` · `[▶ 开始]` · `[■ 结束]` · `[⛶ 全屏]` · `[?]`** 快捷按钮；支持非破坏式**无边框全屏视窗（`F11`）**。
  - 游玩中滚轮或 `1`~`9` 切换 9 种经典方块（草方块、泥土、石头、圆石、木板、原木、砖块、透明玻璃、金块），右键在模型中直接搭桥垫脚，左键敲碎爆出体素粒子！

---

## 📦 安装与快速开始 (Quick Start)

1. 下载最新编译好的 **[`RhinoCraft.rhp`](bin/Release/RhinoCraft.rhp)**（或在本地运行 `.\build.ps1` 一键编译）。
2. 打开 **Rhino 8 (Windows)**，直接将 `RhinoCraft.rhp` **拖入 Rhino 视窗**完成加载。
3. 视窗左下角会立即出现快捷控制栏：
   - 点击 **`[设起点]`** 在模型任意表面点选出生位置与朝向（自动随 `.3dm` 文档保存）；
   - 点击 **`[▶ 开始]`** 立即进入游玩！
   - *(空白文档体验)*：在 Rhino 命令行输入 **`RCDemoScene`** 回车，即可一键生成包含 Brep 楼梯、斜坡、NURBS 曲面拱桥、Mesh 山丘与橡木树的测试跑酷场景！

> 💡 **双显卡笔记本 / 台式机性能提示**：如果电脑配有独立显卡（如 NVIDIA RTX 系列）同时开启了 CPU 核显，建议在 **Windows 设置 → 系统 → 屏幕 → 图形显示** 中添加 `C:\Program Files\Rhino 8\System\Rhino.exe` 并设为 **“高性能”**（游戏中按 `F3` 可查看当前实际运行的 GPU 型号）。

---

## 🎮 键位操作说明 (Controls)

| 按键 / 鼠标 | 功能说明 |
| :--- | :--- |
| **`W` `A` `S` `D` + 鼠标** | 前后左右移动 + 360° 自由视角 |
| **`Ctrl + W` / 双击 `W`** | 疾跑（动态广角 FOV 拉宽 + 脚底扬尘粒子） |
| **`Space` / 双击 `Space`** | 跳跃（约 1.25m） / 双击切换 **创造飞行模式**（`Space` 上升，`Shift` 下降） |
| **`Shift`** | 潜行（自动防止从平台边缘跌落） |
| **`F5`** | 切换：第一人称 → 第三人称（背视） → 第三人称（正视） |
| **`F4`** | 切换：`⚡ Turbo 极速直绘引擎` ↔ `SunLite SketchUp 原生模式` |
| **`F11` / 左下角 `[⛶ 全屏]`** | 一键切换无边框全屏视窗（不打乱原有四视图布局） |
| **`G`** | 开关实时 GPU 太阳阴影与大气雾效 |
| **`T` 或 `[` / `]`** | 切换 / 连续拨动昼夜时间（日出 → 正午 → 黄昏 → 星夜） |
| **`PgUp` / `PgDn`** | 增大 / 减小渲染与雾效视距（`90m ~ 650m`） |
| **左键 / 右键 / 中键** | 敲碎方块 / 放置 1m×1m 真实 Rhino 方块 / 吸取方块材质 |
| **滚轮 / `1`~`9`** | 切换快捷栏 9 种建造方块 |
| **`M` / `R` / `F3`** | 开关背景钢琴曲 / 传送回起点 / 开关调试与帧率面板 |
| **`ESC`** | 释放鼠标指针（随后可点击视窗空白处继续，或点左下角 `[■ 结束]` 退出） |

---

## ⌨️ Rhino 命令列表 (Commands)

- `RhinoCraft` / `RCPlay` — 开始游玩模式
- `RCStop` — 结束游玩模式并还原视窗与灯光状态
- `RCSetSpawn` — 交互式设定人物出生点与面向方向
- `RCFullscreen` — 切换无边框全屏视窗
- `RCButtons` — 显示 / 隐藏视窗左下角控制栏
- `RCSettings` — 打开参数设置窗口（鼠标灵敏度、FOV、身高比例、昼夜时长、主音量、脚步音量、视距、Turbo 策略等）
- `RCDemoScene` — 一键生成测试跑酷乐园

---

## 🛠 从源码编译 (Building from Source)

本项目**零第三方 NuGet 依赖**，甚至无需安装庞大的 Visual Studio——直接调用已安装的 Rhino 8 自带 Roslyn 编译器即可在 3 秒内完成构建：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

若已安装 .NET SDK 或 Visual Studio 2022，也可直接构建 `RhinoCraft.csproj`：

```powershell
dotnet build RhinoCraft.csproj -c Release
```

---

## 📄 开源协议 (License)

本项目基于 [MIT License](LICENSE) 开源，欢迎自由使用、修改、提交 Issue 与 Pull Request！

---

## 👋 关于作者与交流 (Author & Contact)

- 📢 **微信公众号**：**咕咕的建筑日记**（更多建筑数字化、Rhino 插件与好玩的精彩内容欢迎关注！）
- 📍 **日常出没 / 办公地点**：**浙江大学紫金港校区 · 月牙楼** —— 没事干欢迎随时过来串门闲聊、喝茶吹水！☕<img width="1895" height="1035" alt="30ac3cdcfb2310f20128441e9e7f9f5" src="https://github.com/user-attachments/assets/5838cf77-d4e2-4711-bbde-e5118f7298fe" />

