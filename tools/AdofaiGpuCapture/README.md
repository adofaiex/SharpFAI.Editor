# ADOFAI GPU Capture

这是一个独立的 Unity Mod Manager 模组。将发行包中的 `AdofaiGpuCapture` 文件夹解压到 ADOFAI 的 `Mods` 目录。重启游戏后，UMM 会显示 **ADOFAI GPU Capture**。

- **F9** 采集下一帧的游戏画面和运行状态。
- **Shift+F9** 同时读取当前帧相机特效的输入和输出。UMM 面板也可以开启此选项。
- **Song seconds** 可以预约采集歌曲到达指定秒数的第一帧。建议在播放前预约，并关闭 UMM 面板，以免面板出现在截图里。使用自动播放即可按时间复现。
- 要抓取 GPU 绘制调用、管线状态和纹理资源，用 RenderDoc 启动游戏，并在 UMM 面板勾选 **Record a RenderDoc capture**。也可以用下面的请求文件触发。RenderDoc 模式会在触发后的下一帧保存 Unity 截图和状态。只需检查绘制调用时，可以关闭相机特效截图，避免抓到截图用的额外 GPU 操作。

可以把下列 JSON 保存到 `Mods/AdofaiGpuCapture/capture-request.json`。模组读取并消费有效请求后会删除该文件。每次只预约一帧，等上一帧的 `manifest.json` 出现后可提交下一次请求。省略 `songSeconds` 或指定 `-1` 会在下一帧采集。

```json
{
  "songSeconds": 82.0,
  "passes": true,
  "renderDoc": false
}
```

每次采集保存在模组下的 `Captures` 目录。

- `screen.png` 是最终画面。
- `frame.json` 记录歌曲和谱面时钟、地板、关卡、相机、活动特效及 GPU 信息。
- `01-*.png` 等文件是相机特效实际收到的中间纹理。PNG 会转成 8 位颜色，每帧最多读取 24 张或 4000 万像素。直接输出到屏幕的最后一步由 `screen.png` 提供。
- `gpu_frame*.rdc` 可在 RenderDoc 里检查 GPU 状态。
- `manifest.json` 列出文件、纹理格式和捕获异常。检查文件时以它的出现为采集完成信号。

需要正在出图的游戏进程。普通隐藏窗口可以参与截图，Unity 的 `-nographics` 模式没有 GPU 帧。读取中间纹理会在采集帧同步读回 GPU 数据，可能出现短暂停顿。

在本仓库根目录构建，需要 .NET SDK 和已安装 UMM 的 ADOFAI。

```powershell
dotnet build tools/AdofaiGpuCapture/AdofaiGpuCapture.csproj -c Release "-p:AdofaiDir=E:/SteamLibrary/steamapps/common/A Dance of Fire and Ice"
```

把输出目录中的 `Info.json` 和 `AdofaiGpuCapture.dll` 放进同一个 `Mods/AdofaiGpuCapture` 目录。
