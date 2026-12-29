# SharpFAI.Editor

SharpFAI.Editor 是《冰与火之舞》（A Dance of Fire and Ice，ADOFAI）的非官方谱面编辑器。仓库同时提供独立的 SharpFAI Player，用于播放谱面和离线渲染视频。

下载发布版后，可按中文使用手册完成第一次铺砖、试听和视频导出。 [中文使用手册与功能介绍](docs/user-guide.md) · [下载发布版](https://github.com/adofaiex/SharpFAI.Editor/releases/latest)

## 功能

- 编辑轨道、事件和装饰，支持打开 `.adofai` 文件和导入 `.zip` 谱面包。
- 主编辑器采用毛玻璃界面，支持面板拖拽停靠、浮动、标签合并和布局恢复；外观与布局统一位于「视图」菜单。背景模糊默认为 0。
- 在编辑器内预览或播放谱面，也可以用独立播放器查看效果。
- 行星拖尾默认使用原版的粒子尺寸曲线、圆形随机出生范围和颜色渐变，避免出生方向周期性偏移形成波纹；自动播放与离线导出按发射时刻求轨迹，跨砖或掉帧时仍保留中间圆弧。可在设置中切换为平滑拖尾。
- 按住 Shift 选择连续砖块会在时间轴上生成 A–B。按住 Ctrl 拖动可自由选区并预览拖动端点。右键选区可导出视频，点击区间外可清除。选区支持循环播放，导出时可预滚以保留起点附近的拖尾和滤镜历史。
- 从「工具 → 播放性能」查看实时 CPU、GPU 渲染耗时、进程内存与 GC 暂停，以及窗口帧间隔曲线、1% Low FPS、P95、P99。点击曲线上的帧可暂停并跳转到对应的谱面时间。「工具 → 实时频谱」显示当前音乐的频率分布。
- 编辑器和播放器启动时会检查 GitHub 正式版。确认后，单文件发布版会下载并校验适合当前平台的更新，安装后重启。也可在菜单中手动检查。
- 编辑器支持 C# Mod，可扩展菜单、工具窗口、谱面事件、渲染和音频处理，并支持依赖管理和热重载。
- 按指定分辨率和帧率导出视频。FFmpeg 编码 H.264 和 AAC，SharpMP4 封装最终文件。缺少 FFmpeg 时可输出 PNG 帧序列。
- 播放和导出谱面指定的背景视频。SharpMP4 读取 MP4、M4V 和 MOV 的视频信息，FFmpeg 解码画面。其他容器需要 `ffprobe` 读取视频信息。

## 从源码运行

原独立 Glass 界面已合并为主编辑器，直接运行 `src/SharpFAI.Editor`。检测到旧 Glass 工作区时会沿用其布局和配置；界面、停靠与测试说明见 [主编辑器界面说明](src/SharpFAI.Editor/README.md)。

使用 Windows x64、支持 OpenGL 4.1 的显卡驱动，以及 Git 和 .NET 10 SDK。克隆时一并获取子模块。

```powershell
git clone --recurse-submodules https://github.com/adofaiex/SharpFAI.Editor.git
cd SharpFAI.Editor
dotnet build .\SharpFAI.Editor.slnx -c Release
dotnet run --project .\src\SharpFAI.Editor -c Release
```

启动后从「文件 → 打开」选择谱面。加上 `--player` 可从同一入口启动播放器模式。

```powershell
dotnet run --project .\src\SharpFAI.Editor -c Release -- --player --open ".\example.adofai"
```

原版滤镜使用本机 ADOFAI 安装中的构建输入。完整步骤见 [构建指南](docs/build.md)。

Mod 安装、示例和热重载见 [Mod 开发指南](docs/modding.md)。SDK 接口和宿主行为见 [Mod API 参考](docs/mod-api.md)。

## 打包与测试

在仓库根目录通过 PowerShell 7 运行 [publish.ps1](publish.ps1)，可在 `publish/` 生成自包含的 Windows x64、Linux x64、macOS x64 和 macOS arm64 编辑器、Android arm64 全量 Release APK，并在 `publish/Mods/` 生成 MagicShapeMultiply、MCP、Web 镜像和彩虹 UI 的安装包和运行目录。MultiPlatforms ZIP 包含所选桌面平台的可执行文件、字体许可证和 `Mods/packages/` 下的四个 Mod。多平台包中的 Mod 默认停用，可在「设置 → Mod 管理」逐个启用。Android APK 只作为 GitHub Release 附件发布。

```powershell
pwsh -NoProfile -File .\publish.ps1
pwsh -NoProfile -File .\publish.ps1 -Runtime linux-x64
dotnet test .\SharpFAI.Editor.slnx -c Release
```

主测试项目位于 `tests/`，覆盖编辑器、播放器以及通用 Mod 宿主和 API，不引用或测试具体 Mod。桌面 GPU 集成测试单独运行，需要 OpenGL 环境；涉及视频编码的测试还需要 FFmpeg。

## 第三方库与工具

| 用途 | 项目与 NuGet 包 |
| --- | --- |
| 窗口、输入及 OpenGL / OpenAL 绑定 | [OpenTK](https://www.nuget.org/packages/OpenTK) |
| 编辑器和播放器界面 | [Dear ImGui](https://github.com/ocornut/imgui)、[ImGui4NET](https://www.nuget.org/packages/ImGui4NET)、[ImGui4NET.Backend.OpenGL3](https://www.nuget.org/packages/ImGui4NET.Backend.OpenGL3) |
| 原生文件对话框 | [NativeFileDialog](https://www.nuget.org/packages/NativeFileDialog) |
| 音频播放与 MP3、Ogg Vorbis 解码 | [OpenAL Soft](https://github.com/kcat/openal-soft)（[OpenAL.Soft](https://www.nuget.org/packages/OpenAL.Soft)）、[MP3Sharp](https://www.nuget.org/packages/MP3Sharp)、[NVorbis](https://www.nuget.org/packages/NVorbis) |
| 图像处理、字体排版和文字绘制 | [SixLabors.ImageSharp](https://www.nuget.org/packages/SixLabors.ImageSharp)、[SixLabors.ImageSharp.Drawing](https://www.nuget.org/packages/SixLabors.ImageSharp.Drawing)、[SixLabors.Fonts](https://www.nuget.org/packages/SixLabors.Fonts) |
| 内置中日韩字体 | [Noto Sans CJK](https://github.com/notofonts/noto-cjk)、[字体许可证](src/SharpFAI.Player/Resources/Fonts/NotoSansCJK-LICENSE.txt) |
| MP4 系列容器解析和封装 | [SharpMP4 源码](https://github.com/jimm98y/SharpMP4) · [NuGet](https://www.nuget.org/packages/SharpMP4) |
| 视频背景解码、媒体信息探测及导出编码 | [FFmpeg](https://ffmpeg.org/download.html)（`ffmpeg`、`ffprobe`） |
| 谱面 JSON 读写和归档校验 | [Newtonsoft.Json](https://www.nuget.org/packages/Newtonsoft.Json)、[System.IO.Hashing](https://www.nuget.org/packages/System.IO.Hashing) |
| GLSL 语法解析 | [Antlr4.Runtime.Standard](https://www.nuget.org/packages/Antlr4.Runtime.Standard) |
| 构建时提取游戏资源和转换着色器 | [AssetRipperPatcher](https://github.com/StArraySharp/AssetRipperPatcher)、[HLSLcc](https://github.com/StArraySharp/HLSLcc) |
| 滤镜绑定的源码生成 | [Microsoft.CodeAnalysis.CSharp](https://www.nuget.org/packages/Microsoft.CodeAnalysis.CSharp)、[AsmResolver.DotNet](https://www.nuget.org/packages/AsmResolver.DotNet)、[ICSharpCode.Decompiler](https://www.nuget.org/packages/ICSharpCode.Decompiler) |
| 测试、分析器及覆盖率 | [Microsoft.NET.Test.Sdk](https://www.nuget.org/packages/Microsoft.NET.Test.Sdk)、[NUnit](https://www.nuget.org/packages/NUnit)、[NUnit3TestAdapter](https://www.nuget.org/packages/NUnit3TestAdapter)、[NUnit.Analyzers](https://www.nuget.org/packages/NUnit.Analyzers)、[coverlet.collector](https://www.nuget.org/packages/coverlet.collector) |
