# 分轨编辑与合并完整实现方案

- 文档状态：第一阶段实施中
- 更新日期：2026-12-05
- 参考实现：`D:\Development\RiderProjects\SharpFAI.Tools\SharpFAI.TrackOverlay`
- 目标版本：SharpFAI Editor 分轨编辑第一阶段

## 当前实施进度

已落地：可逆单文件保存、`sharpFaiAuthoring` 校验、分轨创建/切换/重命名/删除、一级分轨限制、锚点插入删除重映射、独立分轨撤销历史、独立可停靠且可调整宽高的分轨画布、分轨拖尾与主轨共用摄像机/预览逻辑、分轨跟随主播放时钟在锚点后立即同步演示并在主轨结束后继续、分轨第 0 格参与打击、独立分轨打击音与音量、按时间合并时复用重合落点、分轨独立事件面板与检查器上下文、按时间与按楼层合并、压缩 Twirl、Mod 锚点和事件引用重映射、兼容导出剥离作者数据。

尚未完成：独立 3D 分轨视口、镜头跟随合并、合并统计与差异面板。

## 1. 目标与已确认决策

分轨是主谱面中的一种可编辑轨道片段。主轨中的选中砖块作为分轨锚点，分轨拥有独立的轨道形状和编辑窗口。

已确认的产品行为如下。

- 主轨允许创建任意数量的分轨。
- 分轨不能再创建分轨，分轨深度固定为一级。
- 在主轨选中单个砖块后，使用 `Ctrl+Shift+B` 创建分轨。
- 主轨和活动分轨在主窗口内并排编辑和预览。
- 分轨源数据和原始主轨保存在最终谱面的 `sharpFaiAuthoring` 作者扩展中，关闭并重新打开合并后的谱面后仍可继续编辑。
- 合并时按照 `SharpFAI.TrackOverlay` 的模型向主谱面插入 `999` 中旋。
- 插入的中旋会进入正式游玩序列，并影响自动播放、手打、判定、打击音和视频导出的输入节奏。
- 分轨砖块在合并结果中按轨道样式编译为 `AddObject` 装饰物，并按对应时间生成显隐或移动事件。
- 最终合并结果保存为普通 `.adofai` 谱面副本。
- 最终 `.adofai` 同时包含可直接游玩的外层合并结果和可继续编辑的内层作者数据。

最终文件是一个可往返的复合谱面。运行游戏和播放器只读取外层谱面，SharpFAI 识别作者扩展后进入分轨工作模式。

```text
最终谱面
├── 外层：可直接游玩的合并谱面
│   ├── 原始主轨重新映射后的砖块
│   ├── 分轨时间对应的 999 中旋
│   ├── 为时间切分生成的续轨
│   ├── 主轨和分轨的装饰副本
│   └── 按新楼层重映射后的原事件与装饰
└── sharpFaiAuthoring
    ├── main：合并前的原始主轨
    ├── branches：全部分轨源、锚点和合并设置
    └── formatVersion / kind
```

保存时会从内层源数据重新生成外层合并谱面。重新打开文件时，SharpFAI 使用内层原始主轨继续编辑，不会尝试从烘焙结果反推分轨。把一个文件单独复制到其他位置也不会丢失分轨源。

## 2. 核心约束

### 2.1 最终游玩仍是一条连续轨道

ADOFAI 的正式谱面只有一条连续的 `angleData` 砖块序列。分轨窗口展示的是编辑期轨道，合并后通过插入中旋把分轨落点纳入主轨时间序列。

分轨砖块在画面中作为装饰轨存在，实际游玩输入来自合并后的连续主轨。运行时可以出现主轨与分轨视觉并列，实际判定仍按一条连续序列处理。

### 2.2 分轨不是递归谱面

分轨源谱面不能包含 `sharpFaiAuthoring`。加载、复制、合并和 Mod 写入都必须剥离或拒绝分轨源中的作者扩展。

UI 的创建按钮和快捷键只在主轨编辑上下文中启用。分轨窗口即使收到外部命令，也必须在领域层拒绝创建分轨。

### 2.3 中旋是正式输入

合并插入的每个 `999` 都可能增加一次手打输入。部分模式还会增加隐藏续轨，续轨同样可能进入判定序列。

合并前必须显示以下统计。

- 原始主轨砖块数。
- 合并后砖块数。
- 新增 `999` 数量。
- 新增续轨数量。
- 新增手打输入数量。
- 与主轨共用落点的分轨砖块数量。
- 无法拆分或被拒绝的主轨区间。

合并预览必须允许用户直接进入手打测试。只有确认实际输入密度、判定时间和手感后才能导出。

## 3. 用户流程

### 3.1 创建分轨

1. 切换到主轨的编辑模式。
2. 选择单个主轨砖块。
3. 按 `Ctrl+Shift+B`。
4. 编辑器创建一个默认名称的分轨，例如“分轨 1”。
5. 分轨窗口自动打开并激活新分轨。
6. 主轨画布在锚点砖块上显示分轨颜色标记和数量。

创建条件如下。

- 当前文档必须是主轨工作谱面。
- 必须存在单一砖块选择。
- 当前不能处于装饰选择、A-B 选区或手打模式。
- 锚点楼层必须大于 0，避免从首砖倒推前序时间。
- 当前谱面不能处于锁定轨道状态。

创建失败时使用状态栏或短提示说明原因，不改变选择和历史。

### 3.2 编辑分轨

分轨窗口提供独立画布和分轨列表。

- 分轨列表显示颜色、名称、锚点楼层、砖块数和合并状态。
- 双击列表项切换当前编辑分轨。
- 每个窗口标签页对应一条分轨。
- 同一时间只保留一个活动分轨渲染器。
- 分轨窗口支持铺砖、选择、范围选择、删除、复制、粘贴、旋转、镜像、全旋和视角操作。
- 分轨窗口支持撤销和重做。
- 分轨窗口不显示“创建分轨”命令。
- 分轨窗口的锚点提示只显示主轨楼层和时间，不允许修改为另一主轨。

第一阶段不提供分轨自身的音频文件、手打判定或出生点。合并只使用主音频。

分轨第 0 格允许添加 `SetSpeed` 事件，用于设置分轨起始 BPM；该例外只作用于分轨文档，主轨第 0 格仍保持原有事件限制。

### 3.3 分轨演示

分轨演示由主轨播放时钟驱动，不再维护独立的播放时钟。

演示模式提供以下行为。

- 主轨到达分轨锚点前，分轨停留在第一块。
- 主轨到达锚点后，以 `主轨时间 - 锚点时间` 作为分轨局部时间。
- 使用分轨源数据计算时间。
- 显示当前分轨的星球和轨道。
- 音频使用主谱面声音，并按锚点时间定位。
- 分轨演示不执行失败判定。
- 主轨暂停、跳转和拖动时间轴时分轨同步定位。
- 主轨正常结束后，已经开始的分轨继续播放到自身结束。
- 分轨使用独立渲染器播放自己的打击音，音乐轨静音。
- 分轨第 0 格也生成一次打击音；仅分支画布启用该规则。
- 分轨落点与主轨重合时，仅将该分轨打击音延后 1 ms。
- 点击分轨画布后进入分轨静态编辑；点击主轨画布后分轨恢复跟随主轨时间。
- 分轨演示不代替合并后的手打预览。

### 3.4 合并

1. 打开“谱面 → 分轨 → 合并分轨”。
2. 选择时间模式、BPM 保留策略和可玩轨显示方式。
3. 编辑器后台生成合并计划和预检报告。
4. 用户查看新增中旋、续轨、手打输入和引用映射统计。
5. 用户进入手打预览。
6. 确认后保存当前 `.adofai`。
7. 写出外层合并谱面和内层 `sharpFaiAuthoring`。
8. 重新打开时默认继续编辑内层分轨源。

合并失败时保留当前内存中的分轨源和编辑会话，不覆盖已有的有效文件。

## 4. 分轨源数据模型

### 4.1 根字段

分轨作者数据存放在最终谱面的根扩展 `sharpFaiAuthoring` 中。外层 `settings`、`angleData`、`actions` 和 `decorations` 是已经合并的游玩结果。

```json
{
  "sharpFaiAuthoring": {
    "formatVersion": 1,
    "kind": "branchComposition",
    "main": {
      "settings": {},
      "angleData": [],
      "actions": [],
      "decorations": []
    },
    "branches": []
  }
}
```

`sharpFaiAuthoring` 使用与 `sharpFaiMods` 相同的扩展策略。普通保存保留该字段，兼容导出移除该字段。游戏忽略未知根字段，因此外层仍然是普通可游玩谱面。

### 4.2 分轨对象

```json
{
  "id": "4feb2853f3ce4b9bb15d9962fd9a25a5",
  "name": "分轨 1",
  "revision": 3,
  "anchorFloor": 12,
  "anchorValid": true,
  "color": "#63a9ff",
  "visible": true,
  "hitsoundVolume": 100,
  "startMode": "AnchorRelative",
  "presentation": {
    "x": 9.0,
    "y": -6.8,
    "opacity": 100,
    "scale": 100,
    "fadeOnPass": false,
    "cameraFollow": false
  },
  "merge": {
    "timeMode": "ByTime",
    "keepBpm": true,
    "hidePlayableTrack": true
  },
  "source": {
    "settings": {},
    "angleData": [],
    "actions": [],
    "decorations": []
  }
}
```

字段定义如下。

| 字段 | 类型 | 含义 |
|---|---|---|
| `id` | string | 稳定唯一标识，创建后不再修改 |
| `name` | string | 用户可见名称，允许重名 |
| `revision` | integer | 分轨源数据每次提交后递增 |
| `anchorFloor` | integer | 当前工作谱面中的零基主轨锚点 |
| `anchorValid` | boolean | 锚点是否仍能有效映射 |
| `color` | string | 分轨列表、标记和调试描边颜色 |
| `visible` | boolean | 是否在主轨预览中显示 |
| `hitsoundVolume` | integer | 该分轨独立打击音音量，范围 0 到 100 |
| `startMode` | string | 分轨时间定位方式 |
| `presentation` | object | 装饰轨布局和显隐参数 |
| `merge` | object | 合并策略偏好 |
| `source` | object | 可转换为 `Level` 的精简谱面根对象 |

第一阶段支持 `startMode` 的 `AnchorRelative`。该模式把分轨首块时间对齐到 `anchorFloor` 的入口时间，并保持分轨内部落点间距。

`SourceTime` 和 `ByFloor` 保留为兼容模式。它们可以从参考项目导入，但第一阶段不在主分轨窗口默认暴露。

### 4.3 分轨源谱面

`source` 是一个可以被 `SharpFAI.Serialization.Level` 读取的精简谱面对象。

允许保留的字段如下。

- `settings`
- `angleData`
- `pathData`
- `actions`
- `decorations`

读取时必须规范化。

- `pathData` 在进入内存后转换为 `angleData`。
- `songFilename` 不用于合并音频。
- `sharpFaiAuthoring` 从分轨源中移除。
- `sharpFaiMods` 仅在明确支持分轨 Mod 效果后保留。
- 相对资源路径按主谱面所在目录解析。
- `angleData[0]` 不能是 `999`。

分轨窗口的 `EditorDocument` 使用该精简谱面作为内容。分轨文档自身拥有独立的选择状态、画布视角和撤销状态。

### 4.4 初始分轨

新分轨的 `source` 从当前主谱面复制基础设置，然后清空轨道内容。

```json
{
  "settings": {
    "version": 19,
    "bpm": 120,
    "pitch": 100,
    "offset": 0,
    "countdownTicks": 4
  },
  "angleData": [],
  "actions": [],
  "decorations": []
}
```

空 `angleData` 对应分轨中的第一块锚点砖。用户在分轨窗口铺砖后，角度追加到该数组。

复制设置时移除歌曲文件、独立视频和无法在分支窗口中安全编辑的播放设置。合并时以主谱面的音乐和总时长为准。

## 5. 主轨锚点与楼层重映射

分轨的 `anchorFloor` 必须随主轨插入和删除保持正确。

### 5.1 插入砖块

设插入点为 `floor`，插入数量为 `count`。

- `anchorFloor > floor` 时增加 `count`。
- `anchorFloor <= floor` 时保持不变。

这与现有事件和装饰的楼层移动规则一致。

### 5.2 删除砖块

设删除区间为 `[first, last]`。

- 锚点在 `last` 之后时减少删除数量。
- 锚点在删除区间之前时保持不变。
- 锚点正好在删除区间内时保留分轨数据，将 `anchorValid` 设为 `false`。

无效锚点必须显示警告并阻止合并。用户可以重新选择主轨砖块并执行“重新绑定锚点”，不能自动猜测新的锚点。

### 5.3 撤销与重做

所有锚点变化必须进入现有 `EditorDocument` 历史和回放补丁。

需要接入以下入口。

- `EditorDocument.CreateTileInsertion`
- `EditorDocument.CreateTileDeletion`
- `EditorDocument.PlaybackPatchSince` 内部的 `ApplyTileInsertion`
- `EditorDocument.Mods.cs` 的全量快照替换
- 自动备份与恢复
- 主轨节点值修改

建议实现一个集中式 `BranchAnchorRemapper`，不要在四个入口分别复制规则。

```csharp
internal static void Insert(
    JObject root,
    int floor,
    int count);

internal static void Delete(
    JObject root,
    int first,
    int last);

internal static void Validate(JObject root, int lastFloor);
```

### 5.4 快照和回放

分轨扩展属于作者数据，播放快照不需要直接包含分轨源。合并预览需要先生成烘焙谱面，再将生成结果作为普通 `Level` 加载。

为减少大谱面复制，分轨编辑只让工作文档标记为修改并递增作者版本。真正的手打和视频预览使用合并计划生成的临时 `Level`。

## 6. 分轨工作区架构

### 6.1 窗口形态

主轨使用原画布窗口，活动分轨使用独立的 ImGui 画布窗口。分轨画布可自由缩放、浮动或停靠到任意 dock 位置，并与主轨共享同一个 OpenGL 上下文和主播放时钟。

不创建第二个 `GameWindow`，避免增加独立 OpenGL 上下文、事件循环、文件生命周期和跨窗口同步。

分轨管理窗口仍是一个独立 ImGui 面板：

```text
分轨###branches
分轨画布###branch-canvas
```

分轨管理窗口列出、切换、重命名、删除和重绑分轨；点击任一画布即可切换键盘编辑目标。

### 6.2 组件划分

新增以下核心类型。

```text
BranchTrackStore
BranchTrack
BranchPresentation
BranchMergeSettings
BranchWorkspace
BranchEditorSession
BranchCanvasController
BranchMergePlanner
BranchMergePreview
BranchDiagnostic
```

职责如下。

| 类型 | 职责 |
|---|---|
| `BranchTrackStore` | 读取、验证和写入 `sharpFaiAuthoring.branches` |
| `BranchTrack` | 单条分轨的不可变快照 |
| `BranchPresentation` | 颜色、位置、缩放、透明度和显隐 |
| `BranchMergeSettings` | 时间模式、BPM 保留和成品显示方式 |
| `BranchWorkspace` | 分轨列表、活动分轨和窗口状态 |
| `BranchEditorSession` | 单条分轨的文档、渲染器、选择和画布状态 |
| `BranchCanvasController` | 分轨铺砖和拾取，复用主画布基础逻辑 |
| `BranchMergePlanner` | 生成动作预览、时间映射和诊断 |
| `BranchMergePreview` | 临时烘焙谱面和手打预览状态 |

### 6.3 渲染器生命周期

主轨渲染器和当前活动分轨渲染器同时存活；其他分轨只保存源数据。

- 切换到另一条分轨时释放或复用现有分轨渲染器。
- 非活动分轨只保存源数据，不保持 GPU 资源。
- 两个渲染器共享 GL 上下文，但使用独立帧缓冲、相机和选择状态。
- 分轨渲染器禁用音频和手打判定，只跟随主播放器的时间。
- 监听窗口尺寸变化并恢复默认帧缓冲。
- 关闭分轨视图或工作谱面时释放分轨渲染器资源。
- 合并预览使用独立临时渲染器，关闭预览后立即释放。

### 6.4 编辑能力

第一阶段分轨画布支持以下操作。

- 单选和范围选择。
- 铺砖。
- 插入中旋。
- 删除。
- 复制、剪切和粘贴。
- 多边形和全旋。
- 旋转和镜像。
- 视角平移、缩放和聚焦。
- 撤销与重做。
- 轨道锁定仅作用于当前分轨。

分轨窗口不提供以下操作。

- 创建分轨。
- 打开第二个谱面。
- 合并主谱面。
- 导出视频。
- 手打正式判定。

### 6.5 撤销策略

分轨画布获得键盘焦点时，`Ctrl+Z` 和 `Ctrl+Y` 作用于当前分轨自己的历史。主轨创建分轨、删除分轨、重新绑定锚点和合并操作进入主文档历史。

分轨历史保留到工作谱面关闭为止。保存并重新打开后，分轨内容恢复，历史从当前文件状态重新开始。

每个用户动作提交后写回 `sharpFaiAuthoring`，并设置主文档为已修改。连续拖动属性使用现有属性编辑分组，一次手势只形成一个历史项。

## 7. 主轨中的分轨标记

主轨画布和时间轴显示分轨锚点，但分轨砖块不直接混入主轨选择。

每个锚点显示以下信息。

- 分轨颜色标记。
- 同一锚点的分轨数量。
- 分轨是否为无效锚点。
- 当前是否参与合并。

单击标记打开分轨窗口。按住 `Shift` 点击可切换显示状态。

主轨删除锚点砖块时弹出一次警告，说明相关分轨会失效。用户仍可先删除砖块，再通过分轨列表重新绑定。

## 8. 合并核心

### 8.1 公共合并库

参考项目目前是可执行程序，编辑器不应直接引用命令行项目。

建议在当前解决方案新增 `SharpFAI.ChartComposition` 类库，将参考项目中的纯算法整理为公共实现。

第一阶段迁移以下逻辑。

- 轨道和时间轴读取。
- 时间碰撞处理。
- 按楼层插入 `999`。
- 按时间插入 `999`。
- 保持 BPM 的角度切分。
- 主楼层映射。
- 事件和装饰楼层引用重映射。
- 装饰砖块生成。
- 分轨移动和显隐事件生成。

参考文件如下。

- `TrackOverlay.cs`
- `TimedTrackOverlay.cs`
- `CameraTrackOverlay.cs`
- `CameraOverlayOptions.cs`

`SharpFAI.TrackOverlay` 可以继续保留命令行包装，并逐步改为引用公共合并库。

### 8.2 公共 API

```csharp
public sealed record BranchCompositionRequest(
    Level Main,
    IReadOnlyList<BranchCompositionSource> Branches,
    BranchCompositionOptions Options);

public sealed record BranchCompositionSource(
    string Id,
    int AnchorFloor,
    Level Source,
    BranchPresentation Presentation,
    BranchMergeSettings Merge);

public sealed record BranchCompositionResult(
    Level Chart,
    int[] MainFloorMap,
    IReadOnlyDictionary<double, int> TimeAnchors,
    CompositionStatistics Statistics,
    IReadOnlyList<CompositionDiagnostic> Diagnostics);
```

API 必须无文件副作用。调用方负责预览、保存和取消。

### 8.3 合并选项

```csharp
public sealed record BranchCompositionOptions(
    BranchTimeMode TimeMode,
    bool KeepBpm,
    bool HidePlayableTrack,
    bool FadeOnPass,
    bool CameraFollow,
    int EarliestStartFloor);
```

`BranchTimeMode.ByTime` 是默认模式。它按音乐时间和分轨落点插入中旋。

`BranchTimeMode.ByFloor` 保留参考项目的连续槽位模式。它把分轨砖块依次映射到主轨楼层槽位，适合固定间距的视觉编排。

按时间合并通过切分主轨角度生成中旋，保留原 `SetSpeed` 事件。开启 `KeepBpm` 时还会核对原主轨楼层的 BPM，并允许分轨延长到主轨末尾之后。

### 8.4 按时间合并

实现步骤与参考项目保持一致。

1. 读取主谱面全部楼层的入口时间、BPM、偏移和倒计时。
2. 读取每条分轨的时间轴。
3. 将分轨首块时间平移到对应锚点。
4. 将重合的分轨砖块挂在原主轨落点上，用 `PlaySound` 将分轨打击音延后 1 ms。
5. 合并所有分轨时间，同一时间只生成一个共享的 `999` 锚点。
6. 切分原轨道角度生成中旋。
7. 验证所有原主轨楼层的入口时间。
8. `KeepBpm` 为 `true` 时额外验证原主轨楼层的 BPM。
9. 生成并验证所有时间锚点确实位于中旋砖。
10. 生成主轨楼层映射。
11. 重映射原事件和装饰。
12. 生成分轨装饰和显隐事件。
13. 按需要隐藏可玩轨并用主轨装饰副本替代。

### 8.5 按楼层合并

按楼层模式在每个可用主轨位置前插入两个 `999`，形成一个可返回原路径的槽位。

占用条件如下。

- 从 `startFloor` 开始计算可用槽位。
- 每条分轨砖块占用一个槽位。
- 总砖块数不能超过可用槽位。
- 所有原主轨楼层通过 `floorMap` 重映射。
- 分轨装饰锚定到对应槽位的 `midspinMap`。

该模式用于参考项目现有的 `--by-floor` 行为。

### 8.6 隐藏可玩轨

开启 `HidePlayableTrack` 时，合并结果按参考项目的方式处理。

- 为原主轨生成完整装饰副本。
- 保持原主轨的静态外观、位置、图标和轨道样式。
- 给可玩轨砖块写入透明 `PositionTrack`。
- 原主轨动画事件继续作用于可玩轨。
- 装饰副本只保留静态几何和外观。

用户必须知道可玩轨仍然存在，并继续接收手打输入。隐藏只改变视觉表现。

### 8.7 分轨装饰

每条分轨转换为带唯一标签的 `AddObject` 砖块。

标签规则如下。

```text
sharpfai_branch_<index>_tile_<floor>
sharpfai_branch_<index>_planet_red
sharpfai_branch_<index>_planet_blue
```

标签必须检查现有谱面的动作和装饰，冲突时增加前缀下划线。

装饰转换需要保留以下属性。

- 砖块类型。
- 轨道角度。
- 主副颜色。
- 颜色类型。
- 轨道风格。
- 图标和图标角度。
- 扭转方向。
- 透明度。
- 静态位置和旋转。
- 位置轨道产生的布局。

### 8.8 可见性

分轨默认按合并后的时间出现。

- `FadeOnPass = false` 时，在分轨首块前显示，经过时隐藏已通过砖块。
- `FadeOnPass = true` 时，按落点隐藏砖块。
- 所有可见性事件通过 `MoveDecorations` 写入。
- 事件时间通过 `LocateEvent` 转换为楼层的 `angleOffset`。
- 最后一砖保持可见，直到下一条显隐规则或谱面结束。

### 8.9 镜头跟随

`CameraFollow` 使用参考项目的分轨相机布局。

- 默认第一条分轨在右下角，后续分轨向上堆叠。
- 用户可指定 `x`、`y` 和 `scale`。
- 砖块、星球和间距一起缩放。
- 星球轨迹按 30 度分段生成移动事件。
- 已通过砖块和隐藏行星通过可见性事件关闭。

第一阶段可以把镜头跟随作为高级选项，默认关闭。

## 9. 事件和引用重映射

合并会改变砖块数量和楼层编号，所有指向砖块的结构都必须重映射。

必须覆盖以下引用。

- 事件和装饰自身的 `floor`。
- `startTile`。
- `endTile`。
- `PositionTrack.relativeTo`。
- `RepeatEvents` 的 `floorCount` 和 `gapLength`。
- `sharpFaiMods.events[*].anchor.floor`。
- 压缩保存的 `Twirl` 楼层 token。
- `sharpFaiAuthoring.branches[*].anchorFloor`。

### 9.1 引用数组

引用格式为 `[offset, kind]`。

```json
[2, "ThisTile"]
[0, "Start"]
-3
[1, "End"]
```

重映射时先根据原 `kind` 计算绝对目标楼层，再通过 `floorMap` 转换，最后按新的 `kind` 原点重新编码偏移。

越界引用必须保持越界，并写入诊断。静默截到有效范围会改变谱面语义。

### 9.2 RepeatEvents

楼层型 `RepeatEvents` 只有在每次重复映射后的间距保持一致时才能安全转换。

处理规则如下。

- 完整落在同一插入区间内时换算 `gapLength`。
- 跨越插入边界且间距不一致时阻止合并。
- 报告事件所在楼层、重复数、原始间距和建议拆分范围。
- 允许用户缩短重复数，但不能静默删除后续重复。

### 9.3 Twirl token

参考项目当前主要遍历 `JObject`。本编辑器还支持压缩 `Twirl` token。

公共合并库必须调用现有 `TwirlEventToken` 逻辑。

- 合并前建立原始楼层锚点。
- 插入或删除楼层后移动锚点。
- 需要修改事件属性时再物化为 `JObject`。
- 不需要修改时保留压缩形式，避免大谱面膨胀。

### 9.4 Mod 事件

`sharpFaiMods.events` 的锚点对象必须通过同一楼层映射转换。

若 Mod 自定义事件依赖砖块相对角度或连续砖块间距，公共合并库必须返回警告。第一阶段可以选择阻止带有不稳定 Mod 锚点的合并。

## 10. 合并预检

预检由纯函数完成，不修改当前文档。

### 10.1 输入验证

- 主谱面存在正 BPM。
- 所有角度和时间为有限值。
- `angleData[0]` 不是 `999`。
- 每条分轨有唯一 ID。
- 每条分轨锚点有效且大于 0。
- 分轨源不包含嵌套 `sharpFaiAuthoring`。
- 分轨源设置可以转换为 `Level`。
- 合并目标路径可写但不是当前工作文件，除非用户明确选择覆盖。

### 10.2 时间验证

- 分轨时间不得倒退。
- 重合落点复用主轨楼层，独立落点保留原时间。
- 不允许在未开启延长模式时超过主轨末尾。
- 保持 BPM 模式需要允许把主轨延伸到最后一处分轨时间。
- 暂停、Hold、FreeRoam 和三星间隙按参考项目规则拒绝不安全拆分。
- 非零 `angleOffset` 的变速事件按参考项目规则拒绝不安全拆分。

### 10.3 统计

`CompositionStatistics` 至少包含以下字段。

```text
MainFloorCountBefore
MainFloorCountAfter
BranchFloorCount
InsertedMidspins
InsertedContinuations
AddedGameplayInputs
SharedCollisionAnchors
RemappedActions
RemappedDecorations
RemappedModEvents
GeneratedDecorations
GeneratedMovementEvents
```

## 11. 合并预览

合并预览与正式保存使用同一份 `BranchCompositionResult`，避免预览通过而保存失败。

### 11.1 预览内容

- 主轨原始位置和外观。
- 合并后的可玩轨。
- 隐藏可玩轨后的主轨装饰副本。
- 全部分轨装饰。
- 镜头跟随结果。
- 按时间显示和隐藏的分轨砖块。

### 11.2 手打预览

预览创建临时 `LevelRenderer` 和临时谱面快照。

- 可以从锚点前若干拍或全曲开始。
- 显示合并后的砖块编号和时间。
- 允许自动播放和手打。
- 记录失败楼层、判定偏移和关键时间。
- 退出预览时释放临时谱面和渲染器。
- 预览结果不写回文档。

### 11.3 差异查看

第一阶段提供数据差异。

- 原主楼层数。
- 合并后楼层数。
- 原主轨砖块时间保持不变的数量。
- 共用主轨落点的分轨砖块。
- 新增输入所在楼层。
- 引用重映射失败项。

## 12. 写入当前文档与保存

### 12.1 第一阶段策略

第一阶段使用同一个 `.adofai` 文件保存外层成品和内层作者数据。

处理顺序如下。

1. 预检。
2. 生成合并结果。
3. 从原始主轨和全部分轨源重新生成外层谱面。
4. 写入临时文件。
5. 重新加载临时文件验证可解析。
6. 原子移动到目标路径。
7. 当前编辑会话继续使用内层源数据。

输出文件保留 `sharpFaiAuthoring`，并以它作为下次打开时的可编辑源。普通事件、装饰和必要 Mod 数据按重映射后的楼层保留在外层。

### 12.2 后续原位合并

后续可以把重新合并改成独立的事务化命令。

- 将完整合并结果作为一次 `EditorDocument` 事务。
- 替换 `angleData`、`actions`、`decorations`、`settings` 和扩展数据。
- 清除旧回放补丁并强制完整重建。
- 合并操作可由一次 `Ctrl+Z` 撤销。
- 撤销后恢复原主轨和工作分轨源。

原位合并只有在另存为路径和手打预览稳定后启用。

## 13. 保存和兼容性

### 13.1 作者数据

`sharpFaiAuthoring` 包含以下内容。

- 原始主轨。
- 现有事件和装饰。
- 全部分轨源、锚点、显示和合并设置。

SharpFAI 打开文件时使用这部分数据进入分轨工作模式，不会把外层烘焙结果当作新的原始主轨。

### 13.2 合并结果

合并结果包含以下内容。

- 合并后的连续主轨。
- 插入的 `999`。
- 必要时生成的续轨和变速。
- 分轨装饰。
- 重映射后的原事件和装饰。
- `sharpFaiAuthoring` 可编辑源。

合并结果对游戏和其他工具表现为普通谱面；对 SharpFAI 同时是可继续编辑的分轨工程。

### 13.3 兼容导出

现有兼容导出会移除 `sharpFai` 前缀扩展。`sharpFaiAuthoring` 自动覆盖。

合并结果中的分轨装饰使用官方 `AddObject` 和 `MoveDecorations` 字段，因此在兼容副本中可以保留视觉效果。

兼容副本不再包含分轨作者数据；原 `.adofai` 文件仍可继续回编。

### 13.4 自动备份

- 自动备份保存完整 `sharpFaiAuthoring`。
- 分轨修订号和锚点有效性参与恢复。
- 自动备份恢复时重新构建分轨索引。
- 无效分轨不能导致整个谱面无法打开。
- 单个分轨损坏时保留错误诊断和其他有效分轨。

## 14. UI 和菜单

### 14.1 菜单

在现有“谱面”菜单增加以下命令。

```text
谱面
└── 分轨
    ├── 创建分轨
    ├── 显示分轨管理窗口
    └── 返回主轨
```

“创建分轨”只在主轨有效单选时启用。

### 14.2 快捷键

| 快捷键 | 行为 |
|---|---|
| `Ctrl+Shift+B` | 从主轨选中砖块创建分轨 |
| `Ctrl+Shift+M` | 显示分轨管理窗口 |

现有 `Alt+B` 书签快捷键不受影响。

分轨画布获得键盘焦点时按下 `Ctrl+Shift+B` 仍从主轨当前选区创建同级分轨，不会在分轨内部创建嵌套分轨。

### 14.3 分轨列表

列表列包括以下内容。

| 列 | 内容 |
|---|---|
| 颜色 | 分轨标记色 |
| 名称 | 可编辑名称 |
| 锚点 | 主轨楼层和时间 |
| 砖块 | 分轨砖块数 |
| 状态 | 有效、锚点失效、合并警告 |
| 操作 | 显示、隐藏、重命名、删除 |

删除分轨需要确认。删除后进入主文档撤销历史。

### 14.4 分轨属性窗口

第一阶段提供以下属性。

- 名称。
- 颜色。
- 显示和隐藏。
- 合并时间模式。
- 是否保持 BPM。
- 是否隐藏可玩轨。
- 透明度。
- 缩放。
- 镜头位置和镜头跟随。

建筑参数分为“预览”和“合并”两组，避免用户误以为透明度会影响手打难度。

## 15. 诊断和错误处理

### 15.1 可恢复诊断

以下问题可以保持文档打开并阻止单条分轨合并。

- 锚点楼层已删除。
- 分轨源谱面为空。
- 分轨名称重复。
- 分轨颜色无效。
- 某个分轨包含不支持的扩展。

### 15.2 阻止整次合并的问题

- 同一时间无法建立稳定中旋锚点。
- Hold、暂停或三星间隔无法安全拆分。
- 非零角度偏移变速无法保持原主轨时间。
- `RepeatEvents` 跨越插入区间且映射后间距不一致。
- `floorMap` 出现越界。
- 合并后的主轨时间倒退。
- 原主楼层入口时间在保持时间模式下发生变化。
- 保持 BPM 模式下原主楼层 BPM 发生变化。

### 15.3 诊断格式

```csharp
public sealed record CompositionDiagnostic(
    CompositionSeverity Severity,
    string Code,
    string Message,
    string? BranchId,
    int? MainFloor,
    int? SourceFloor);
```

诊断代码用于测试和翻译，消息用于当前语言的用户界面。

## 16. 测试计划

### 16.1 分轨创建和限制

- 主轨单选可以使用 `Ctrl+Shift+B` 创建分轨。
- 多选、装饰选择和楼层 0 不能创建。
- 分轨文档不能创建二级分轨。
- 分轨窗口收到创建命令时不会修改数据。
- 主轨可以连续创建多条分轨。

### 16.2 锚点

- 锚点前插入砖块后锚点向后移动。
- 锚点后插入砖块后锚点保持。
- 删除锚点前砖块后锚点向前移动。
- 删除锚点砖块后分轨保留且标记无效。
- 撤销和重做恢复锚点和有效性。
- 回放补丁路径与直接编辑路径得到相同锚点。
- Mod 全量替换后锚点仍然一致。

### 16.3 持久化

- 保存和重开后分轨名称、颜色、源谱面和锚点保持。
- 分轨历史不会写入文件。
- 损坏分轨产生诊断但不阻止主谱面加载。
- 自动备份可以恢复全部有效分轨。
- 兼容导出移除 `sharpFaiAuthoring`。

### 16.4 合并算法

使用参考项目行为建立回归测试。

- `ByFloor` 双 `999` 槽位。
- `ByTime` 共享相同时间锚点。
- 主轨重合时间共用砖块落点，分轨打击音延后 1 ms。
- 独立落点通过角度切分生成中旋。
- `KeepBpm` 模式保持主轨 BPM。
- 最后一块之后的分轨按选项延长。
- 不允许的 Hold、暂停、三星和偏移变速返回错误。
- 原始主轨时间在时间保持模式下不变。
- 所有锚点确实落在中旋砖。

### 16.5 引用重映射

- 事件 `floor`。
- 装饰 `floor`。
- `startTile` 和 `endTile`。
- `PositionTrack.relativeTo`。
- `RepeatEvents` 安全和非安全间距。
- Mod 事件锚点。
- 压缩 Twirl token。
- 分轨锚点扩展。
- 越界引用保持越界。

### 16.6 装饰生成

- 砖块位置、旋转、缩放和轨道样式。
- 中旋图标角度和颜色。
- 标签冲突自动增加前缀。
- 分轨显隐时间。
- `FadeOnPass`。
- 隐藏可玩轨和主轨装饰副本。
- 镜头跟随位置和星球分段。

### 16.7 手动验收

- 合并预览可以进入手打。
- 主轨与分轨视觉位置符合预期。
- 新增中旋可以手打通过。
- 分轨经过时间与装饰隐藏时间一致。
- 视频导出的新增输入和画面一致。
- 合并结果可在官方格式环境加载。
- 保存后的复合谱面既能正常游玩，也能在 SharpFAI 中继续编辑分轨。

## 17. 分阶段实施

### 阶段 1，公共合并库

- 新建 `SharpFAI.ChartComposition` 类库。
- 迁移参考项目的纯合并算法。
- 增加 `BranchCompositionRequest` 和结果诊断。
- 补齐无效输入、引用和压缩 Twirl 测试。
- 将命令行工具作为行为基准。

### 阶段 2，分轨数据模型

- 新增 `sharpFaiAuthoring` 复合作者数据。
- 实现 `BranchTrackStore`。
- 实现锚点插入、删除和撤销重映射。
- 接入保存、自动备份和兼容导出。
- 完成持久化和锚点测试。

### 阶段 3，分轨工作区

- 增加分轨停靠窗口和布局状态。
- 增加 `Ctrl+Shift+B`。
- 增加分轨列表、重命名、显示和删除。
- 创建活动分轨 `EditorDocument`、渲染器和画布控制器。
- 实现单选、铺砖、删除、复制粘贴、变换和撤销。
- 强制一级分轨限制。

### 阶段 4，合并预检与预览

- 增加合并选项窗口。
- 在后台生成合并计划和统计。
- 增加主轨和分轨组合预览。
- 增加手打预览。
- 显示阻止合并的诊断和定位入口。

### 阶段 5，导出与收尾

- 实现原子化“重新合并并保存”。
- 重新加载并验证输出。
- 完善本地化、快捷键和帮助文本。
- 增加日志、进度和取消。
- 完成大谱面性能和资源释放测试。

### 阶段 6，后续增强

- 原位合并和单步撤销。
- 分轨动态装饰和可支持的轨道事件。
- `SourceTime` 与 `ByFloor` UI。
- 分轨镜头跟随预设。
- Mod API 开放分轨读取和合并计划。
- 从参考命令行项目共享同一合并库。

## 18. 预计代码落点

### 新增

```text
src/SharpFAI.ChartComposition/
  ChartComposer.cs
  BranchCompositionTypes.cs

src/SharpFAI.Editor/Chart/Branches/
  BranchTrack.cs
  BranchWorkspaceData.cs
  BranchAnchorRemapper.cs

src/SharpFAI.Editor/Window/
  EditorWindow.Branches.cs

tests/SharpFAI.Editor.Tests/
  BranchTrackPersistenceTests.cs
  BranchAnchorRemappingTests.cs
  BranchCompositionTests.cs
  BranchMergePreviewTests.cs
```

### 修改

- `SharpFAI.Editor.slnx`
- `src/SharpFAI.Editor/SharpFAI.Editor.csproj`
- `src/SharpFAI.Editor/Chart/EditorDocument.cs`
- `src/SharpFAI.Editor/Chart/EditorDocument.Mods.cs`
- `src/SharpFAI.Editor/Window/EditorWindow.cs`
- `src/SharpFAI.Editor/Window/EditorWindow.Layout.cs`
- `src/SharpFAI.Editor/Window/EditorWindow.Shortcuts.cs`
- `src/SharpFAI.Editor/Window/EditorWindow.Canvas.cs`
- `src/SharpFAI.Editor/Mods/CompatibleChartExport.cs`
- `src/SharpFAI.Editor/Resources/EditorStrings.resx`
- `src/SharpFAI.Editor/Resources/EditorStrings.zh-Hans.resx`

## 19. 完成标准

功能完成需要同时满足以下条件。

- 主轨单选后可以通过快捷键创建分轨。
- 主轨可以创建多条分轨。
- 分轨不能创建分轨，UI 和领域层都会拒绝。
- 分轨窗口可停靠和浮动，并可以铺砖、编辑和演示。
- 分轨源保存在最终谱面中，重开后仍可继续编辑。
- 主轨插入和删除后分轨锚点保持正确。
- 合并预检能够明确报告新增中旋和手打输入。
- 合并预览使用与实际导出相同的合并结果。
- 合并结果包含正确的 `999`、续轨、装饰和引用映射。
- 合并结果是一个普通谱面，可以重新打开。
- 兼容导出不保留 `sharpFaiAuthoring`。
- 所有新增测试通过。
- 至少完成一条包含多条分轨的实际手打验收谱面。
