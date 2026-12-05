# SharpFAI.Editor.Android

`SharpFAI.Editor.Android` 是 SharpFAI Editor 的 Android 宿主项目。它使用 `net11.0-android`，桌面编辑器、播放器和测试项目继续使用 `net10.0`。

当前目标配置如下。

- 横屏 `sensorLandscape`
- 全屏并隐藏系统状态栏、导航栏
- 最低 Android API 24
- `targetSdkVersion` 为 28
- `android-arm64`
- OpenGL ES 3.0
- Android 软键盘、硬件键盘、触摸文本选择和应用内剪贴板
- 自绘 ImGui 文件打开/保存对话框
- OpenAL Soft 1.25.2 Android arm64 音频后端，使用 OpenSL ES 输出
- 双指缩放谱面视图、时间轴和性能波形

Android 会优先创建 OpenGL ES 3.1 上下文，失败时回退到 OpenGL ES 3.0。共享着色器在编译前统一处理版本声明、桌面 `binding` 布局和浮点/整数精度。GLSL 3.30 会转换为 GLSL ES 3.00，GLSL 4.10 会转换为 GLSL ES 3.10，并强制使用 `highp` 精度。

## 构建

```powershell
dotnet build .\src\SharpFAI.Editor.Android\SharpFAI.Editor.Android.csproj -c Debug
```

Debug APK 输出位置：

```text
src\SharpFAI.Editor.Android\bin\Debug\net11.0-android\android-arm64\com.sharpfai.editor-Signed.apk
```

## 安装

连接开启 USB 调试的 arm64 Android 设备后：

```powershell
dotnet build .\src\SharpFAI.Editor.Android\SharpFAI.Editor.Android.csproj -t:Run -c Debug
```

## 文件访问

文件对话框提供以下存储入口。

- `SharpFAI`，共享存储中的 `/storage/emulated/0/SharpFAI`
- `App`，应用专属外部目录
- `Device`，设备共享存储
- `Documents`，设备文档目录

应用默认进入 `SharpFAI` 目录。访问共享目录前需要允许读写外部存储权限。对话框支持目录导航、`.adofai` 和 `.json` 过滤、新建文件名及覆盖确认。

Android 专用路径如下。

```text
/storage/emulated/0/SharpFAI/Mods
/storage/emulated/0/SharpFAI/Settings.json
/storage/emulated/0/SharpFAI/Backups
/storage/emulated/0/SharpFAI/editor-imgui.ini
```

## 当前适配范围

已完成 Android 图形宿主、输入桥接、字体加载、全屏横屏布局、自绘文件对话框、谱面文件读写、OpenAL 音频和双指缩放。

Windows 编辑器的源码会编译进 Android 应用。Android 只替换窗口、输入、ImGui 后端、OpenGL 上下文、文件对话框和音频设备，菜单、停靠面板、谱面画布、属性检查器和时间轴继续使用桌面实现。

ImGui 的窗口位置、停靠节点、面板显隐和布局大小保存在 `editor-imgui.ini`。应用暂停或关闭时会写入，重新启动时由现有 Windows 布局代码读取。设置页的“界面 → 界面缩放”可以单独调整 UI 比例。

双指向外张开会放大的谱面画布，时间轴和性能波形会缩短可见时间范围以放大细节。双指收拢会缩小画布并扩大时间范围。

## 已知构建警告

- .NET Android 37 工具链会提示 `TargetFrameworkVersion 37` 高于 `targetSdkVersion 28`。这是按 Android 9 目标要求产生的预期警告。
- ImGui4NET 1.93.1 的 Android 原生库尚未按 Android 16 的 16 KB 页面大小对齐。Android 9 设备不受影响，Google Play 发布前需要升级原生包或自行重建。
- 当前 .NET 11 Android R2R 交叉编译器在项目依赖图上会崩溃，因此暂时关闭 `PublishReadyToRun`。恢复 R2R 前需要重新验证 Release 构建和启动性能。
