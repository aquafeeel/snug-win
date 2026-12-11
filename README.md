<div align="center">

**简体中文** · [English](README.en.md)

<img src="Assets/snugwin-logo.png" width="128" alt="SnugWin 图标">

# SnugWin

**Make Your Remote Windows Native on Any Device**

远程 Windows 的显示与操作增强<br>每台设备专属屏幕 · 触摸与桌面两种模式 · App 资源库 · 应用内自动更新

<p>已支持的远控</p>
<p><a href="https://uuyc.163.com/"><img src="https://dl.zephyrxiang.com/snug/media/remote-uu.7b92201d.png" width="40" align="absmiddle" alt=""> <b>UU远程</b></a>&emsp;&emsp;<a href="https://github.com/kunkundi/crossdesk"><img src="https://dl.zephyrxiang.com/snug/media/remote-crossdesk.0ffdb226.png" width="40" align="absmiddle" alt=""> <b>CrossDesk</b></a>&emsp;&emsp;<a href="https://www.asklink.com"><img src="https://dl.zephyrxiang.com/snug/media/remote-asklink.3cf3e6ce.png" width="40" align="absmiddle" alt=""> <b>连连控</b></a></p>
<p><a href="https://github.com/rustdesk/rustdesk"><img src="https://dl.zephyrxiang.com/snug/media/remote-rustdesk.a7c33629.png" width="40" align="absmiddle" alt=""> <b>RustDesk</b></a> <sub>自建服务器</sub>&emsp;&emsp;<a href="https://www.todesk.com"><img src="https://dl.zephyrxiang.com/snug/media/remote-todesk.266ebfad.png" width="40" align="absmiddle" alt=""> <b>ToDesk</b></a>&emsp;&emsp;<a href="https://github.com/skyvense/snug-sunlogin"><img src="https://dl.zephyrxiang.com/snug/media/remote-sunlogin.2d91a469.png" width="40" align="absmiddle" alt=""> <b>向日葵</b></a> <sub>官方移植</sub></p>

[![最新版本](https://img.shields.io/github/v/release/nicocart/snug-win?label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC&color=blue)](https://github.com/nicocart/snug-win/releases/latest) [![CI](https://github.com/nicocart/snug-win/actions/workflows/ci.yml/badge.svg)](https://github.com/nicocart/snug-win/actions/workflows/ci.yml) [![Release](https://github.com/nicocart/snug-win/actions/workflows/release.yml/badge.svg)](https://github.com/nicocart/snug-win/actions/workflows/release.yml) ![Windows 10/11 x64](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D6) ![.NET 10 LTS](https://img.shields.io/badge/.NET-10%20LTS-512BD4) [![许可证 MIT](https://img.shields.io/badge/%E8%AE%B8%E5%8F%AF%E8%AF%81-MIT-green)](LICENSE)

[下载](#-下载) · [快速上手](#-快速上手) · [专属屏幕](#-每台设备专属屏幕) · [两种模式](#-两种模式) · [触摸模式](#-触摸模式) · [桌面模式](#-桌面模式去黑边字更大) · [对比](#-与其他方案的对比) · [限制](#-已知限制) · [安装与开发](#-安装与更新)

<br>

<img src="https://dl.zephyrxiang.com/snug/media/hero-architecture.e4ceb0af.png" width="92%" alt="原理图：SnugWin 为手机、平板、电脑分别建立专属虚拟屏幕，经远控软件推送至各设备并铺满画面">
<p><sub>▶ <a href="https://dl.zephyrxiang.com/snug/media/phone-demo.a97e46d1.mp4">观看高清演示视频</a>（本页部分示意效果图取自上游 <a href="https://github.com/zephyr4123/snug">Snug</a>，SnugWin 在 Windows 10/11 上 1:1 复刻交互体验）</sub></p>

</div>

<img src="https://dl.zephyrxiang.com/snug/media/notice-banner-zh.70ac0287.png" width="100%" alt="公告栏">

| 日期 | 公告 |
| :--- | :--- |
| **2026‑12‑10** | 🔧 **RustDesk 1.5.4+ 兼容（#90）**：1.5.4 起 RustDesk 在 Windows 与 macOS 上均强化了本机 IPC 进程校验，外部程序无法再探查询接口。SnugWin 同步移除本机 IPC 探测，改为从头全量跟读并按时间归并用户与服务目录下的 `RustDesk_rCURRENT.log` 判在场，同时兼容 1.5.3 与 1.5.4+/1.5.5，日志目录不可读或写不进时明确上报原因。致谢 xiaoyouxy（#90）。 |
| **2026‑12‑09** | 🆕 **新增 ToDesk**：新增对国内常用远控 [ToDesk](https://www.todesk.com) 的支持（上游已实测 iPhone 与安卓端，Windows 端通过 `--isVideoSession=true` 会话进程与 `ToDesk_Session` 检测连接）。连接后自动建屏、使用 App 资源库，屏幕详情中「适配远控」选 **ToDesk** 即可；手机端单指滑动用于本地平移画面，滚动请**长按约半秒再拖动**，右键用**双指轻点**，参见[原生手势与悬浮操作条](#原生手势与悬浮操作条)与[快速上手](#-快速上手)。 |
| **2026‑12‑05** | ✨ **适配远控 · CrossDesk 1.7.8**：手机、平板屏新增「适配远控」，比例按所选远控的画面区域计算（在设置「屏幕详情」或屏上「屏幕设置」更换，即时生效），用 CrossDesk、连连控、RustDesk 连接时竖屏不再上下留大片黑边，黑边最少，参见[添加屏幕](#添加屏幕)；同时适配 CrossDesk 1.7.8 每次连接认屏（无人连着时新建屏幕自动登记、无需重启 CrossDesk；`< 1.7.8` 旧版在自检标明并保留 Windows 空闲自动静默重启兼容），安卓端支持原生手势。CrossDesk 建议更新至 1.7.8 及以上。 |
| **2026‑12‑04** | 📌 **App 资源库最近使用排序与置顶**：系统级前台激活监听让「运行中」按最近使用排序（同 `Alt+Tab`），列表展开期间保持不跳动；触摸模式支持卡片「置顶 / 已置顶」按钮，桌面模式支持行与图标右键置顶且共用配置，参见[触摸模式](#-触摸模式)与[桌面模式](#-桌面模式去黑边字更大)。 |
| **2026‑12‑03** | 🆕 **新增 RustDesk（仅自建服务器）**：开源远控 [RustDesk](https://github.com/rustdesk/rustdesk) 现已支持，**须使用自建 ID / 中继服务器**。此前未计划接入，因官方公共服务器位于海外、国内直连延迟高；此次社区 PR（#80，wenghaoping）带来适配且完成自建端全流程实测，Windows 端结合 `RustDesk_rCURRENT.log` 回退判在场、`\\.\DISPLAY*` 映射与防循环注入完成适配。手机端须选「触屏模式」，拖选文字不可用，参见[原生手势与悬浮操作条](#原生手势与悬浮操作条)；搭建与实测参见[上游自建服务器说明](https://github.com/zephyr4123/snug/blob/main/docs/remotes/rustdesk/self-hosted.md)。 |
| **2026‑12‑02** | ✨ **触摸 · 桌面两种模式**：每块虚拟屏幕可独立切换「触摸」或「桌面」模式，与设备类别无关；字号放大拆为手机（默认 +2 级）与平板（默认不放大）两档；触摸屏新增「屏幕设置」「两种模式」「调整字号」页面，参见[两种模式](#-两种模式)。 |
| **2026‑11‑30** | 🆕 **新增连连控**：已支持 [连连控](https://www.asklink.com)（AskLink），屏幕、分辨率调节与 App 资源库同 UU远程；连连控移动端单指滑用于本地平移画面，滚动改为按住约半秒再拖，参见[原生手势与悬浮操作条](#原生手势与悬浮操作条)；首次使用参见[快速上手](#-快速上手)。 |
| **2026‑11‑26** | ℹ️ **关于向日葵**：上游社区另有向日葵官方适配的 [Snug · 向日葵版](https://github.com/skyvense/snug-sunlogin)（独立维护、含 Windows 端）；向日葵用户请至该仓库获取支持。 |
| **2026‑11‑23** | 🆕 **新增 CrossDesk**：已支持免费、开源的远控软件 [CrossDesk](https://github.com/kunkundi/crossdesk)，支持持久宿主日志识别、`CSDM` 隐私触控直通与空闲无感重启；首次使用参见[快速上手](#-快速上手)。 |
| **2026‑11‑18** | 💎 **致 UU远程 VIP 用户**：UU远程自 2026 年 12 月 1 日起将多屏、虚拟屏等功能纳入 VIP。SnugWin 基于虚拟屏架构，若你恰为 UU远程 VIP 用户，欢迎一试；若需免费方案，可搭配 CrossDesk、连连控或 RustDesk（自建服务器）。 |
| **2026‑11‑18** | 🤝 **立场**：SnugWin 为独立社区项目，与 UU远程、CrossDesk、连连控、RustDesk、ToDesk 均无商业关联。是否开通会员请依自身需求决定，不必为 SnugWin 专门开通。对接部分为可替换的适配层，欢迎提 PR 接入其他远控或 fork 自行适配，详见[开发](#-开发)。 |

> 1:1 承接并跟随上游 macOS 原版 [**zephyr4123/snug**](https://github.com/zephyr4123/snug)（MIT License，`v2.16.1`）的产品体验、按远控画面区域适配（「适配远控」）、触摸模式打开/存储等附属弹窗自动换档、CrossDesk 1.7.8 每次连接认屏与安卓原生手势、RustDesk 1.5.4+ 日志判在场、触摸 / 桌面双模式架构、双档字号调节、App 资源库最近使用排序与置顶、多屏相对位置善后还原及交互状态机，专为 **Windows 10 / 11 + 网易 UU远程 / CrossDesk / 连连控（AskLink）/ RustDesk（自建服务器）/ ToDesk** 原生打造。

---

## 📥 下载

<img src="Assets/snugwin-logo.png" width="88" align="left" alt="SnugWin 图标">

**SnugWin for Windows** [![最新版本](https://img.shields.io/github/v/release/nicocart/snug-win?label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC&color=blue)](https://github.com/nicocart/snug-win/releases/latest)<br>适用于 Windows 10 (2004+) / Windows 11 x64，基于 .NET 10 LTS + WPF 构建<br>CI 自动构建与 SHA-256 校验发布，提供**一键安装包**与**绿色便携包**，[前往 Releases 下载](https://github.com/nicocart/snug-win/releases/latest)

<br clear="left">

| 资产 | 适用人群 | 说明 |
| :--- | :--- | :--- |
| **`SnugWin-vX.Y.Z-win-x64-setup.exe`** | **新手推荐（一键安装）** | Inno Setup 安装包：内置 .NET 10 运行时、自动校验安装虚拟屏驱动、桌面快捷方式与可选开机静默自启 |
| `SnugWin-vX.Y.Z-win-x64-selfcontained.zip` | 绿色便携 / 免安装 | 内置 .NET 10 运行时与驱动包（`driver\`），解压即用并支持设置页一键装驱与热更新 |
| `SnugWin-vX.Y.Z-win-x64-frameworkdependent.zip` | 极小体积 | 内置驱动包（`driver\`），需本机已装 [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) |
| `virtual-display-driver-0.3.1-x64.zip` | 独立驱动包（备用） | 单独提供的虚拟显示器驱动 + `install-driver.cmd`（`setup.exe` 与便携版均已内置） |
| `checksums.txt` | 安全校验 | 所有发布资产的 SHA-256 校验和 |

> SnugWin 仅需安装于被控 Windows 电脑；控制端（iPhone、安卓手机、平板或另一台电脑）只需安装 UU远程、CrossDesk、连连控、RustDesk（自建服务器）或 ToDesk，无需额外安装任何 App。

---

## 🚀 快速上手

按所用远控操作；首次设置后，日常直接连接即可。

| 步骤 | <img src="https://dl.zephyrxiang.com/snug/media/remote-uu.7b92201d.png" width="20" align="absmiddle" alt=""> UU远程（GameViewer） | <img src="https://dl.zephyrxiang.com/snug/media/remote-crossdesk.0ffdb226.png" width="20" align="absmiddle" alt=""> CrossDesk | <img src="https://dl.zephyrxiang.com/snug/media/remote-asklink.3cf3e6ce.png" width="20" align="absmiddle" alt=""> 连连控（AskLink） | <img src="https://dl.zephyrxiang.com/snug/media/remote-rustdesk.a7c33629.png" width="20" align="absmiddle" alt=""> RustDesk（自建服务器） | <img src="https://dl.zephyrxiang.com/snug/media/remote-todesk.266ebfad.png" width="20" align="absmiddle" alt=""> ToDesk |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **1. 远控** | Windows 与手机均安装 [UU远程](https://uuyc.163.com/) | Windows 与手机均安装 [CrossDesk](https://github.com/kunkundi/crossdesk)（Windows 端建议 1.7.8 及以上） | Windows 与手机均安装 [连连控](https://www.asklink.com) | Windows 与手机均安装 [RustDesk](https://github.com/rustdesk/rustdesk)，并填入自建 ID 服务器与 Key（参见[自建服务器](https://github.com/zephyr4123/snug/blob/main/docs/remotes/rustdesk/self-hosted.md)） | Windows 与手机均安装 [ToDesk](https://www.todesk.com) |
| **2. 启动与驱动** | 安装并运行 SnugWin（首次若提示缺驱动，点击顶部「立即一键安装驱动」） | 同左 | 同左 | 同左 | 同左 |
| **3. 准备屏幕** | 无需操作，连接后自动建立虚拟屏 | 在 **设置 → 多屏管理** 开启 **「提前准备虚拟屏」**，1.7.8+ 无需重启即自动登记；屏幕详情中 **「适配远控」** 选 CrossDesk（若仍用 `< 1.7.8` 旧版，可开启空闲自动静默重启或点「一键重启远控」） | 建议在 **设置 → 多屏管理** 开启 **「提前准备虚拟屏」**，屏幕随即上线；**「适配远控」** 选连连控 | 无需操作，连接后自动建立虚拟屏；屏幕详情中 **「适配远控」** 选 RustDesk | 无需操作，连接后自动建立虚拟屏；屏幕详情中 **「适配远控」** 选 ToDesk |
| **4. 手机模式** | 开箱即用，无需切换 | 在悬浮菜单中点 **「相对鼠标」** 切换为 **「绝对鼠标」**（支持 `CSDM` 隐私触控直通）；每次连接后点 **「收起鼠标」** | 每次连接后，在控制面板将输入模式选为 **「触控」**（默认为「光标」） | 在远程画面工具栏的手形图标中选 **「触屏模式」**（默认为「鼠标模式」），选定后记住 | 默认即为 **「触摸」** 模式，无需切换 |
| **5. 连接切屏** | 连接 Windows，在屏幕列表中选择「Snug 手机屏」 | 连接 Windows，在悬浮菜单「显示器」中选择「Snug 手机屏」 | 连接 Windows，在控制面板切换显示器，选末尾一项 | 连接 Windows，在显示器菜单切换，选末尾一项（菜单仅显示序号） | 连接 Windows（「进入桌面」），在工具栏 **「屏幕」** 中切换显示器，选末尾一项（菜单仅显示序号） |
| **6. 使用与退出** | 屏幕显示 App 资源库，点击 App 或窗口即铺满全屏；右上角进入「屏幕设置」 | 同左；安卓端拖选文字不可用，参见[原生手势与悬浮操作条](#原生手势与悬浮操作条) | 同左；滚动为按住约半秒再拖，参见[原生手势与悬浮操作条](#原生手势与悬浮操作条) | 同左；拖选文字不可用，参见[原生手势与悬浮操作条](#原生手势与悬浮操作条) | 同左；滚动为按住约半秒再拖，右键用双指轻点，参见[原生手势与悬浮操作条](#原生手势与悬浮操作条) |

- **平板、电脑或横屏手机**：先在 **设置 → 多屏管理** 添加对应屏幕，连接后在远控中选择该屏；用 CrossDesk、连连控、RustDesk、ToDesk 时，在屏幕详情或屏上「屏幕设置」中把 **「适配远控」** 改成所用那家（即时生效）
- **键盘、鼠标操作**：可将任意屏幕切换为**桌面模式**，参见[两种模式](#-两种模式)
- **画质建议**：远控端画质建议调至最高；平板上仍偏软时可将分辨率调至「最清晰」
- **CrossDesk、连连控**：重连时机与旧版（`< 1.7.8`）兼容说明详见[已知限制](docs/limitations.md)
- **RustDesk**：仅支持自建 ID / 中继服务器（官方公共服务器位于海外、国内连接困难）；搭建与实测参见[上游自建服务器说明](https://github.com/zephyr4123/snug/blob/main/docs/remotes/rustdesk/self-hosted.md)

---

## 📐 每台设备，专属屏幕

远控软件默认将整块物理桌面等比缩放至控制端：比例不符即留黑边，文字与控件随之缩小。SnugWin 通过 `virtual-display-rs` 为每台控制端按机型比例新建一块专属虚拟屏幕；屏上的交互方式则由其[模式](#-两种模式)决定，与设备类别无关。

<p align="center"><img src="https://dl.zephyrxiang.com/snug/media/compare-uu-original.cf4158d1.png" width="36%" alt="UU远程 原版：整块桌面缩小显示于手机屏幕"> <img src="https://dl.zephyrxiang.com/snug/media/phone-claude-code.93e21d9d.png" width="36%" alt="Snug：窗口铺满全屏，字号放大"><br><sub>同一内容 · 左：UU远程 原版 · 右：Snug</sub></p>

| 屏幕 | 比例与尺寸 | 默认模式 |
| :--- | :--- | :--- |
| 手机 · 竖 / 横 | 按机型与所适配远控的画面区域计算，2 倍渲染适配 | 触摸 |
| 平板 · 横 / 竖 | 按机型与所适配远控的画面区域计算，字号略大于平板原生 | 触摸 |
| 电脑 · 横 | 与控制端分辨率一致，点对点显示 | 桌面 |

### 添加屏幕

最多支持同时开启 **4 块**虚拟屏幕，各自独立开关与 EDID 身份绑定；暂不使用的屏幕停用后不再在远程时建立。

| 项目 | 说明 |
| :--- | :--- |
| 设备 | 手机、平板或电脑；决定初始比例与默认模式 |
| 型号 | 内置 19 个品牌 785 款手机与 46 款平板及常见桌面分辨率；亦可自定义比例（如 `9 × 20`）或分辨率（如 `1920 × 1080`）。更换即时生效 |
| 适配远控 | 手机、平板屏按所选远控的画面区域定比例（各家工具栏、安全区不同），用这家连接时黑边最少；默认 UU远程，添加后在屏幕详情或屏上「屏幕设置」中更换，即时生效 |
| 方向 | 竖屏或横屏，添加时选定；支持在屏幕详情一键添加另一方向 |
| 名字 | 显示于远控的屏幕列表，方便识别（名字下次远程连接时生效） |
| 模式 | 「触摸」或「桌面」，可在不重连的前提下随时切换，参见[两种模式](#-两种模式) |

### 分辨率

手机、平板屏幕默认按移动端舒适阅读宽度设定基准宽度；若希望一屏装下更多代码与内容，可保持比例在线调高分辨率：

- **先预览，后生效**：拖动滑块仅实时预览排版密度；点击「应用」在线切换，屏幕不掉线
- **最清晰档位**：滑块自动标出与控制端物理像素对应的「最清晰」刻度，下方即时提示清晰度百分比
- **入口与记忆**：在设置中对应屏幕点击「分辨率…」，或直接在触摸屏「屏幕设置 → 显示 → 分辨率」调整；各屏幕按横竖屏分别记忆，更换型号后自动重置为默认
- **固定竖屏像素（可选）**：选好「小米 15 Ultra」并在 `%LocalAppData%\SnugWin\config.json` 中为对应竖屏条目添加 `"fixedNativePixels": true`，重启后虚拟屏恒定使用 **1440 × 3200**，不随窗口最小宽度自动拓宽

### 设为常驻屏（主屏）

可选，默认不启用。开启后所选虚拟屏在未连入远程时即保持在线，并可用作 UU远程、连连控、RustDesk、ToDesk 每次连接直接进入的主屏入口；断开远程时屏上窗口与各显示器相对位置自动恢复保留。随时可在设置中取消或在触摸屏「屏幕设置 → 取消主屏」一键关闭。

---

## 🔀 两种模式

每块屏幕都可以独立选择 **「触摸」** 或 **「桌面」** 模式，与设备原本是手机、平板还是电脑无关：触摸模式面向手指点按与单窗专注，桌面模式面向键盘、鼠标与多窗并行。

| | ✋ 触摸模式 | 🖥 桌面模式 |
| :--- | :--- | :--- |
| **适用场景** | 手机竖握/横握、平板手指或触控笔操控 | 电脑远程、平板接键鼠、手机外接键鼠 |
| **窗口排布** | 一次专注一个窗口，自动铺满整块屏幕 | 多个窗口自由排布，保持原有尺寸 |
| **触控与键鼠** | 单指下滑滚动 · 长按拖动划选 · 长按松开右键 | 原生鼠键交互，不转换触控手势 |
| **字号放大** | 终端与代码编辑器按设备档位自动调整（手机默认放大 +2，平板默认不放大） | 不自动调整字号，可在 App 中按 `Ctrl + +` / `Ctrl + -` 缩放 |
| **App 资源库** | 全屏首页展示，底部条随时返回 | 屏幕左边缘小竖条点击展开 |
| **屏幕截图** | 支持原图截图至剪贴板与 8 向裁剪 | 无须占用额外面板 |
| **默认设备** | 手机、平板 | 电脑 |

- **三处切换，即时生效**：可在 **设置 → 多屏管理** 各屏幕卡片、触摸模式屏幕 **「屏幕设置」**，或桌面模式 App 资源库顶部一键点击 **「切换到触摸模式」**；切换前先归位当前屏幕上的窗口并将屏幕恢复至基准宽度，无需重新连接远控。

---

## ✋ 触摸模式

### App 资源库

直接在移动端管理主机上的所有应用，无须回到电脑桌前：

- **运行中**：按应用聚合全部已打开窗口（无论位于哪块显示器、全屏或最小化），最近使用的排在最前（同 `Alt+Tab`），列表展开期间只增删不换位防止误触；窗口卡片带 **「置顶 / 已置顶」**、**「新窗口」** / **「退出」** 按钮，当前放置的窗口标有 **「正在显示」**
- **置顶**：轻点 App 卡片上的 **「置顶」**，按置顶先后固定在最上方；「全部」与横屏左栏同步分出 **「置顶」** 与 **「其他 App」** 两组
- **全部**：本机已安装应用图标网格，点击未启动应用即可拉起
- **拼音首字母搜索**：支持中文名、英文名、拼音全拼与首字母搜索（如输入 `jsb` 搜索「记事本」）
- **横屏双栏布局**：横屏手机与平板自动切换左栏应用列表、右栏窗口与控制卡片
- **顶部栏与屏幕设置**：左上角带字胶囊 **「‹ App 名」** 返回正在显示的窗口，右上角 **「屏幕设置」** 管理模式、型号、适配远控、分辨率、取消主屏与 **「退出此屏幕」**

### 窗口铺满与最小宽度适配

点击窗口或应用后，目标窗口自动移入并铺满虚拟屏幕；切换到另一个窗口时，原窗口自动还原至物理桌面原处（UWP / 最小化 / 全屏状态均自动恢复）。当应用自身限制最小宽度，或窗口弹出比当前屏幕更宽的打开、存储等附属模态弹窗时，虚拟屏会自动平滑切换至恰好容纳的清晰宽度档位，弹窗缩小或关闭后再自动切回原档。

### 原生手势与悬浮操作条

| 触屏手势 | UU远程 原版 | SnugWin · UU远程、CrossDesk | SnugWin · 连连控 | SnugWin · RustDesk | SnugWin · ToDesk |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **单指滑动** | 鼠标拖拽（易误选文本） | 平滑页面滚动 + 60fps 惯性 | 本地平移画面（请用下方长按再拖滚动） | 平滑页面滚动 + 60fps 惯性 | 本地平移画面（请用下方长按再拖滚动） |
| **长按约 0.5 秒后拖动** | 鼠标拖拽 | 划选文本（CrossDesk 安卓端不可用）；松手弹出复制 / 粘贴 / 删除操作条 | 平滑页面滚动 + 60fps 惯性 | 不可用：RustDesk 长按即发右键，之后的拖动不发送 | 平滑页面滚动 + 60fps 惯性 |
| **原地长按约 1 秒松开** | 普通左键 | 弹出右键菜单（CrossDesk 安卓端按住约 0.4 秒即弹出） | 弹出右键菜单 | 弹出右键菜单（按住约半秒即弹出） | 不可用：iPhone 不发送，安卓为单击（右键请用双指轻点） |

> 手机端须选：CrossDesk「绝对鼠标」并收起虚拟鼠标，连连控「触控」，RustDesk「触屏模式」，ToDesk 保持默认「触摸」模式即可；详见[快速上手](#-快速上手)。CrossDesk 安卓端长按即发右键（约 0.4 秒，随系统的长按时限），之后的拖动不发送；ToDesk 右键请用双指轻点。

### 双档字号放大

- **仅针对终端与代码编辑器**：支持 Windows Terminal（`WindowsTerminal.exe` / `wt.exe`）、WezTerm、Alacritty、mintty、VS Code / Insiders、Cursor、Windsurf、Zed 自动放大与记忆，并在窗口归位时按同等步数缩回。
- **手机、平板分两档记忆**：手机屏默认放大 **`+2` 级**，平板屏（含开启触摸模式的电脑屏）默认 **`0` 级不放大**；两档在 **设置 → 触控与字号** 与 `zoom.json`（`remembered` / `tablet`）中各自独立保存与清空。
- **非支持应用在位说明**：停留在不可调字号应用上时，控制区直接说明「字号调整仅支持终端与代码编辑器 · 可在 App 中按 Ctrl + + / Ctrl + - 缩放 为什么？」，点击即可打开「调整字号」说明页。

### 截图与裁剪

在设置开启「底部截图按钮」后，虚拟屏底部 Home Bar 左侧显示相机按钮：点击截取当前置顶铺满窗口的原始像素（绕过远控有损压缩）并写入 Windows 剪贴板，点击左下角缩略图可进入 **8 向拖柄裁剪框**。

---

## 🖥 桌面模式（去黑边、字更大）

### 去黑边、字更大

针对电脑控电脑、平板配妙控键盘或手机外接鼠标场景，SnugWin 为控制端生成匹配分辨率与比例的扩展显示器，彻底消除远控端上下左右黑边，多窗口自由拖动、分屏与原样尺寸排布，文字锐利清晰且键鼠操作保持零拦截原生直通。

### 左边缘 App 资源库

远控只看到单屏时，点击桌面虚拟屏左边缘 18px 触发条即可打开浮动资源库面板：

- **三组就地操作**：按位置分 **「此屏幕」**（切换 / 还原）、**「其他位置」**（显示「位于内建屏幕」或「位于「显示器名」」，一键「移到此屏幕」）、**「无窗口」**（点击打开），各组按置顶与最近使用排序（同 `Alt+Tab`），浮层打开期间不跳动；兼支持「全部」与拼音首字母搜索
- **置顶**：在任意行或「全部」图标上右键 **「置顶」/「取消置顶」**，与触摸模式共用 `pinnedApps` 配置；置顶的 App 在副标题注明 **「已置顶」**，且「全部」页单列 **「置顶」** 与 **「其他 App」** 分组
- **顶部与底部**：顶部显示屏幕名称、「桌面模式」标识及 **「切换到触摸模式」** 按钮；底部常驻提示「桌面模式不调整字号，可在 App 中按 Ctrl + + / Ctrl + - 缩放」

---

## 🆚 与其他方案的对比

| 方案 | 局限 | SnugWin |
| :--- | :--- | :--- |
| **AI 助手内置远程** | 局限于单一聊天客户端或 CLI 会话 | 适用任意原生 Windows 应用、IDE 与终端窗口 |
| **远控自带终端 / 虚拟窗** | 独立会话与本地桌面隔离，难以衔接已有 IDE 状态 | 直接操控你正在电脑上使用的本地真实窗口 |
| **固定硬件欺骗器 / 普通虚拟屏** | 单一分辨率比例，切换设备仍有黑边，无触屏手势与窗口调度 | 每台设备专属屏幕 + 触摸/桌面双模式切换 + App 资源库 + 原生手势 |

---

## 📦 安装与更新

### 方式一：一键安装包（推荐）
下载 `SnugWin-vX.Y.Z-win-x64-setup.exe`，安装向导内置 `.NET 10` 运行时、虚拟显示器驱动安装校验（`Install-VirtualDisplayDriver.ps1` 会校验 SHA-256 与签名指纹，并通过 `%ProgramData%\SnugWin\driver-ownership.json` 保护用户原有自装驱动）以及可选的任务计划开机自启。

### 方式二：绿色便携版
解压 `SnugWin-vX.Y.Z-win-x64-selfcontained.zip`，双击运行 `SnugWin.App.exe`（需 UAC 提权），若未装虚拟屏驱动可在设置页顶部点击 **「立即一键安装驱动」**，同样支持检查 GitHub Releases、SHA-256 校验与一键热更新。

---

## 🔒 隔离与还原

* **只改动 SnugWin 创建的虚拟屏**：绝不修改主显示器分辨率或用户的物理显示器配置（`OwnedDisplayBook` 独立记录身份与归属）。
* **先记账，后搬窗**：窗口原始坐标、最大化/最小化状态与字号增量持久化保存在 `%LocalAppData%\SnugWin\`，支持跨屏幕 `Lend` 无损转交与崩溃启动自动恢复（扫描全部遗留账本文件并逐一还原）。
* **隐私零上传**：仅按用户设定检查 GitHub Release 新版本，其余配置与日志均只留在本地 `%LocalAppData%\SnugWin\`，截图仅进入本机剪贴板。

---

## 🚧 已知限制

完整通用及 UU远程、CrossDesk、连连控、RustDesk、ToDesk 限制列表请参见：[docs/limitations.md](docs/limitations.md)

---

## 🔧 开发

* **技术栈**：C# / `.NET 10 LTS` / WPF (`PerMonitorV2`) + `Win32 / UIAutomation / CCD / WH_MOUSE_LL` + `Inno Setup 6`
* **三层架构**：`SnugWin.Core`（核心状态机、`DeskCore` / `TouchDesk` / `DesktopDesk`、`ScreenSet`、模式与双档缩放配置）→ `SnugWin.Windows`（IDdCx 虚拟屏、CCD 位置还原、搬窗、输入钩子、UU / CrossDesk / 连连控 / RustDesk / ToDesk 传感、自启与热更）→ `SnugWin.App`（浅/暗自适应 WPF 界面）

```powershell
# 构建（零警告门禁）并运行全部单元测试
dotnet build SnugWin.sln -c Release -warnaserror
dotnet test SnugWin.sln -c Release --no-build

# 本地发布自包含版
dotnet publish src\SnugWin.App\SnugWin.App.csproj -c Release -r win-x64 --self-contained true -o publish-out
```

* 第三方组件与开源许可详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

---

## 🧹 卸载

1. **安装包版本**：从 Windows「设置 → 应用」卸载 SnugWin，自动清理 `SnugWinAutoStart` 任务计划并按归属账本安全卸载自带驱动；
2. **绿色版**：托盘选择「退出 SnugWin（先还原窗口）」，关闭开机自启后删除程序文件夹，并可按需清理 `%LocalAppData%\SnugWin\`。

---

## 🙏 致谢

首先，谨向 **[网易 UU远程](https://uuyc.163.com/)** 致以诚挚的敬意——稳定低延迟的免费远程控制能力让移动端随时高效使用桌面主机成为可能。

同样感谢以下项目与贡献者：

* [**zephyr4123/snug**](https://github.com/zephyr4123/snug)（MIT License）：AoyamaShou 与 zephyr4123，提供产品设计、状态机模型、触摸/桌面双模式架构、双档字号逻辑、多远控适配（含 Nexmoe、李小双、11ze、rangerTao、wenghaoping（#80，RustDesk 初版适配）等上游社区改进，及 mingtian886（#75、#62、#68、#89）、willimxp（#69）、xiaoyouxy（#90，RustDesk 1.5.4+ 日志判在场）等问题反馈）与本页素材；
* [**CrossDesk**](https://github.com/kunkundi/crossdesk)（GPL-3.0）：kunkundi，免费开源跨平台远控软件；SnugWin 仅按公开可观测行为对接，不含其源码；
* [**RustDesk**](https://github.com/rustdesk/rustdesk)（AGPL-3.0）：开源远控软件；SnugWin 仅按公开可观测行为与本机接口对接，不含其源码；
* [**MolotovCherry/virtual-display-rs**](https://github.com/MolotovCherry/virtual-display-rs)（MIT License）：Windows IddCx 虚拟显示器驱动与命名管道服务；
* **社区贡献者**：感谢 [@WilliamLambertCN](https://github.com/WilliamLambertCN)（PR #1：EDID 虚拟屏身份绑定、IPC 加固、固定竖屏像素与会话采样稳定性）、[@Jym2004](https://github.com/Jym2004)（PR #2：UIA 控制端读取与离屏唤醒、桌面端筛选、虚拟屏离线恢复与超级屏让路）、[@orion-wh](https://github.com/orion-wh)（PR #3：显示拓扑竞态与幽灵容器冲突修复、连续失败熔断器、modeset 节流与开机防闪烁）与 [@NineNightMeow](https://github.com/NineNightMeow)（PR #4：建屏期间物理显示器瞬时拓扑空窗容忍、发布前安全校验与显示变更后遗留屏清理）。

---

## ⭐ Star 趋势

<p align="center"><a href="https://www.star-history.com/#nicocart/snug-win&Date"><picture><source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=nicocart/snug-win&type=Date&theme=dark"><source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/svg?repos=nicocart/snug-win&type=Date"><img src="https://api.star-history.com/svg?repos=nicocart/snug-win&type=Date" width="80%" alt="SnugWin 的 GitHub Star 趋势"></picture></a></p>

## 📄 许可证

[MIT](LICENSE) © 2026 AoyamaShou · zephyr4123 · nicocart
