<div align="center">
  <img src="./assets/aid-icon-dark.png" width="96" height="96" alt="AiD" />
  <h1>AiD</h1>
  <p>面向《第五人格》赛事的 Windows 导播台：窗口画面、分路音频、BP / 比分 / 地图叠层、摸金流程，以及 MP4 录制。</p>

  <p>
    <strong>简体中文</strong>
  </p>

  <p>
    <a href="https://github.com/catYumor/AiD/releases">
      <img src="https://img.shields.io/github/v/release/catYumor/AiD?style=flat-square&label=Release" alt="Release" />
    </a>
    <img src="https://img.shields.io/badge/Platform-Windows%2010%202004%2B-4a5568?style=flat-square" alt="Platform" />
    <img src="https://img.shields.io/badge/.NET-10-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET" />
    <img src="https://img.shields.io/badge/WPF-Windows-0078D4?style=flat-square" alt="WPF" />
    <img src="https://img.shields.io/badge/C%23-.NET-239120?style=flat-square&logo=c-sharp&logoColor=white" alt="C#" />
    <a href="./LICENSE">
      <img src="https://img.shields.io/badge/License-MIT-blue?style=flat-square" alt="License" />
    </a>
  </p>

  <p>
    <a href="#它做什么">它做什么</a> ·
    <a href="#快速开始">快速开始</a> ·
    <a href="#功能">功能</a> ·
    <a href="#典型流程">典型流程</a> ·
    <a href="#技术栈">技术栈</a> ·
    <a href="#本地开发">本地开发</a> ·
    <a href="#仓库结构">仓库结构</a>
  </p>
</div>

AiD 是一个按 OBS 的“源 / 场景 / 输出”思路重写的 Windows 桌面导播程序，但把赛事需要的东西直接做进了控制台：两路队伍信息、选手与监管者名单、BP 禁用与选择、地图与比分、当前上场选手、摸金模式赛后面板，以及可以独立调音量的多路音频。

它不要求用户自己编译或运行脚本。安装版从 [GitHub Releases](https://github.com/catYumor/AiD/releases) 下载后双击即可使用，数据保存在 `%APPDATA%\AiD`。

## 它做什么

- **采集**：添加窗口画面（优先 Windows.Graphics.Capture，失败自动回退 BitBlt / PrintWindow），添加麦克风、系统输出、指定应用进程的音频，并在预览里实时确认。
- **导播**：在控制台里切换 BP、地图、比分、开场、当前选手和赛后面板等叠层，支持图层显示、位置、缩放和背景替换。
- **输出**：把合成后的画面与混音送入 MP4 录制链路；H.264 + AAC 使用 Windows Media Foundation 编码，不需要额外安装 ffmpeg。

适合赛事导播、OB、解说台和需要快速搭建比赛画面的制作人员。

## 快速开始

从 [GitHub Releases](https://github.com/catYumor/AiD/releases) 下载：

```text
AiD-5.0.0-Setup.exe
```

支持 Windows 10 2004（build 19041）或更高版本，x64。

### 安装

双击安装包后选择：

- **仅为我安装**：安装到当前用户目录，不需要管理员权限
- **为所有用户安装**：安装到 `C:\Program Files\AiD`，需要管理员权限

安装器会把临时文件放在安装包旁边的 `AiD-SetupCache`，安装完成后可以删除。

> 当前安装包没有商业代码签名，Windows SmartScreen 可能提示“未知发布者”；确认来源后选择“仍要运行”。

### 第一次启动

- 用户数据目录：`%APPDATA%\AiD`
- 示例工程安装在程序目录下的 `示例项目`
- 已有 `%APPDATA%\AiD` 不会被安装器覆盖
- 首次启动会创建默认工程和资源目录

### 使用顺序

1. 在控制台里填写两支队伍、选手和监管者信息。
2. 添加窗口画面源和音频源，确认预览与电平表。
3. 根据比赛阶段切换 BP、地图、比分等叠层。
4. 需要留档时打开 MP4 录制。
5. 通过「保存工程 / 读取工程」保留赛事配置。

## 功能

### 画面采集

- 窗口枚举：只列出可捕获、有标题、未被 DWM 隐藏的窗口。
- 主捕获后端：Windows.Graphics.Capture，支持独占全屏、硬件加速画面和部分被遮挡窗口。
- 自动回退：WGC 不可用时改用 BitBlt / PrintWindow，不把 HRESULT 直接扔给用户。
- 1920×1080 画布预览，场景项保留自己的位置和缩放。

### 分路音频

- 支持音频输入设备、音频输出回环、指定进程音频捕获。
- 每一路都有独立推子、静音、post-fader 电平表。
- 内部固定 48 kHz / 立体声 / 32-bit float 混音，再送到监听输出。
- 监听输出可以单独开关，默认不启用，避免“输出回环再监听同一设备”形成啸叫。
- 支持独立预览音频，控制台切歌/试听不影响正式输出链路。

### 赛事叠层

- 队伍信息：队名、主题色、求生者与监管者名单。
- BP：全局禁用、当前局禁用、求生者/监管者选择、地图选择，支持搜索和下拉选择。
- 比分：大局比分、小局比分、BO 系列状态。
- 面板：当前上场选手、开场/暂停、赛后数据、地图 BP 总览。
- 摸金模式：当前选手指卡、平台图标、赛后得分面板。
- 图层编辑：显示/隐藏、位置、尺寸、背景图替换，全部在界面里完成。

### MP4 录制

- H.264 + AAC，使用 Windows Media Foundation 编码，不依赖 ffmpeg。
- 录制文件存放在程序目录的 `record\`，文件名带时间戳。

### 工程与可迁移性

- 工程保存为 `%APPDATA%\AiD\project.json`，关闭窗口时自动保存。
- 支持导入 / 导出 Excel 模板，批量填写队伍和选手信息。
- 示例工程随安装包提供，可直接打开学习或作为模板。
- 单实例运行：重复启动不会打开第二份窗口，而是把已有窗口恢复到前台。
- 工具栏提供「导出诊断包」，包含系统能力、音频设备、窗口列表和工程快照，方便换机排查。

### 当前范围

- 已包含：窗口/音频采集、赛事 BP 与叠层、工程存取、MP4 录制。
- 尚未包含：RTMP(S)、SRT、WHIP 等网络推流；录制文件可以后续再交给直播软件或编码工具。

## 典型流程

```mermaid
flowchart LR
  A["准备赛事信息<br/>队伍 / 选手 / 监管者"] --> B["添加画面与音频源<br/>窗口捕捉 + 分路音频"]
  B --> C["选择比赛流程<br/>BP / 地图 / 普通对局"]
  C --> D["上屏<br/>阵容 / 比分 / 地图 / 赛后面板"]
  D --> E["MP4 录制<br/>留档"]
  E --> F["保存工程<br/>导出诊断包"]
```

## 技术栈

| 模块 | 技术 |
| --- | --- |
| 桌面应用 | .NET 10、WPF、C# |
| 画面捕获 | Windows.Graphics.Capture、D3D11、BitBlt / PrintWindow 回退 |
| 音频 | NAudio / WASAPI、进程回环、48 kHz 立体声混音 |
| 合成与编码 | Vortice.Direct3D11 / DXGI、Media Foundation（H.264 / AAC） |
| 数据与模板 | JSON 工程文件、ClosedXML（Excel 导入导出） |
| 发布 | win-x64 自包含、单文件发布 |

## 本地开发

面向想修改源码的开发者；普通用户不需要看这一节。

### 环境

- Windows 10 2004 或更高
- .NET SDK 10
- Visual Studio 2022/2026 或命令行 `dotnet`

### 构建

```powershell
dotnet build AiD.csproj -c Release
```

### 发布单文件

```powershell
dotnet publish AiD.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:PublishTrimmed=false `
  -p:DebugType=none `
  -o publish
```

发布产物在 `publish\AiD.exe`。安装包不随源码提供，统一从 Releases 获取。

## 仓库结构

| 路径 | 职责 |
| --- | --- |
| `Audio/` | WASAPI 采集、音频源、混音、监听与音频文件播放 |
| `Core/` | 工程模型、场景、源、BP/地图数据、路径与迁移 |
| `Output/` | 画面合成、叠层渲染与 MP4 录制输出 |
| `UI/` | WPF 主窗口、控制台、叠层编辑器和各种对话框 |
| `Video/` | 窗口枚举、WGC 捕获与 GDI 回退 |
| `Resources/` | 字体、overlay 素材、图标等内嵌资源 |
| `examples/` | 示例工程与模板数据 |
| `App.xaml(.cs)` | 应用启动、单实例、全局异常与命令行入口 |
| `AiD.csproj` | 目标框架、内嵌资源、依赖与发布配置 |

## 文档

开发文档、设计说明、接手记录和实测证据只保留在本地开发目录，**不随本仓库发布**。

当前仓库包含：源码、示例工程、运行素材、`LICENSE` 和 `THIRD-PARTY-NOTICES.md`。

## License

源代码使用 [MIT License](./LICENSE)。

游戏角色、地图、图标等第三方素材**不适用 MIT 许可**；再分发或制作衍生版本前，请阅读 [THIRD-PARTY-NOTICES.md](./THIRD-PARTY-NOTICES.md)，并自行确认素材权利。AiD 与网易、Identity V 官方及任何赛事主办方无隶属关系。
