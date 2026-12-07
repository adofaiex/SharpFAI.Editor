using ImGui4NET;

namespace SharpFAI.Player;

public sealed record ThemeMetricDefinition(string Id, string Chinese, string English, string Group,
    float Default, float Minimum, float Maximum, bool Native = true, bool EditorOnly = false);

public static unsafe class ApplicationThemeMetrics
{
    public static readonly ThemeMetricDefinition[] All =
    [
        new("WindowRounding", "窗口／玻璃面板圆角", "Window / glass rounding", "Rounding", 14, 0, 40),
        new("ChildRounding", "子面板圆角", "Child rounding", "Rounding", 8, 0, 40),
        new("PopupRounding", "弹窗圆角", "Popup rounding", "Rounding", 12, 0, 40),
        new("FrameRounding", "按钮／输入框圆角", "Button / input rounding", "Rounding", 8, 0, 30),
        new("TabRounding", "标签圆角", "Tab rounding", "Rounding", 8, 0, 30),
        new("ScrollbarRounding", "滚动条圆角", "Scrollbar rounding", "Rounding", 6, 0, 30),
        new("GrabRounding", "滑块圆角", "Slider grab rounding", "Rounding", 4, 0, 30),
        new("WindowBorderSize", "窗口／玻璃边框粗细", "Window / glass border", "Thickness", 1, 0, 8),
        new("ChildBorderSize", "子面板边框粗细", "Child border", "Thickness", 0, 0, 8),
        new("PopupBorderSize", "弹窗边框粗细", "Popup border", "Thickness", 1, 0, 8),
        new("FrameBorderSize", "控件边框粗细", "Control border", "Thickness", 1, 0, 8),
        new("TabBarBorderSize", "标签栏边线粗细", "Tab bar border", "Thickness", 0, 0, 8),
        new("SeparatorSize", "分隔线粗细", "Separator thickness", "Thickness", 1, 1, 8),
        new("DockingSeparatorSize", "停靠分界线宽度", "Dock divider width", "Thickness", 4, 1, 16),
        new("WindowPaddingX", "窗口左右内边距", "Window padding X", "Spacing", 12, 0, 40),
        new("WindowPaddingY", "窗口上下内边距", "Window padding Y", "Spacing", 10, 0, 40),
        new("FramePaddingX", "控件左右内边距", "Control padding X", "Spacing", 8, 0, 30),
        new("FramePaddingY", "控件上下内边距／高度", "Control padding Y / height", "Spacing", 5, 0, 30),
        new("ItemSpacingX", "控件水平间距", "Item spacing X", "Spacing", 7, 0, 30),
        new("ItemSpacingY", "控件垂直间距", "Item spacing Y", "Spacing", 7, 0, 30),
        new("ItemInnerSpacingX", "标签与控件水平间距", "Inner spacing X", "Spacing", 6, 0, 30),
        new("ItemInnerSpacingY", "控件内部垂直间距", "Inner spacing Y", "Spacing", 5, 0, 30),
        new("CellPaddingX", "表格左右内边距", "Table padding X", "Spacing", 6, 0, 30),
        new("CellPaddingY", "表格上下内边距", "Table padding Y", "Spacing", 4, 0, 30),
        new("IndentSpacing", "树形缩进宽度", "Tree indentation", "Spacing", 21, 0, 60),
        new("ScrollbarSize", "滚动条宽度", "Scrollbar width", "Sizes", 18, 8, 50),
        new("GrabMinSize", "滑块最小尺寸", "Minimum slider grab", "Sizes", 10, 6, 50),
        new("SettingsWidth", "设置窗口宽度", "Settings width", "Sizes", 820, 400, 1800, Native: false),
        new("SettingsHeight", "设置窗口高度", "Settings height", "Sizes", 530, 300, 1400, Native: false),
        new("WorkspaceMargin", "工作区外边距", "Workspace margin", "Workspace", 14, 0, 40, false, true),
        new("WorkspaceGap", "菜单与工作区间距", "Menu / workspace gap", "Workspace", 10, 0, 40, false, true),
        new("MenuHeight", "菜单栏高度", "Menu height", "Workspace", 38, 24, 120, false, true),
        new("MenuRounding", "菜单栏圆角", "Menu rounding", "Rounding", 14, 0, 40, false, true),
        new("LeftPanelWidth", "默认左侧面板宽度", "Default left panel width", "Workspace", 285, 140, 800, false, true),
        new("RightPanelWidth", "默认右侧面板宽度", "Default right panel width", "Workspace", 265, 140, 800, false, true),
        new("FooterHeight", "默认底部面板高度", "Default bottom panel height", "Workspace", 290, 100, 800, false, true),
        new("CanvasPadding", "窗口画布内边距", "Windowed canvas padding", "Workspace", 6, 0, 30, false, true),
        new("TouchResizeSize", "触摸缩放手柄尺寸", "Touch resize handle size", "Sizes", 28, 20, 80, false, true),
        new("TimelinePlayheadWidth", "时间轴播放线粗细", "Timeline playhead width", "Thickness", 1.5f, .5f, 8, false, true),
        new("TimelineRangeWidth", "时间轴范围边线粗细", "Timeline range edge width", "Thickness", 2, .5f, 8, false, true),
    ];
    private static readonly Dictionary<string, ThemeMetricDefinition> ById = All.ToDictionary(role => role.Id, StringComparer.Ordinal);
    public static ThemeMetricDefinition? Find(string id) => ById.GetValueOrDefault(id);
    public static string GroupTitle(string group, bool chinese) => !chinese ? group : group switch
    {
        "Rounding" => "圆角", "Thickness" => "边框与线条", "Spacing" => "内边距与间距",
        "Sizes" => "窗口与控件尺寸", "Workspace" => "编辑器布局尺寸", _ => group,
    };

    internal static float Read(ImGuiStyle* s, string id) => id switch
    {
        "WindowRounding" => s->WindowRounding, "ChildRounding" => s->ChildRounding,
        "PopupRounding" => s->PopupRounding, "FrameRounding" => s->FrameRounding, "TabRounding" => s->TabRounding,
        "ScrollbarRounding" => s->ScrollbarRounding, "GrabRounding" => s->GrabRounding,
        "WindowBorderSize" => s->WindowBorderSize, "ChildBorderSize" => s->ChildBorderSize,
        "PopupBorderSize" => s->PopupBorderSize, "FrameBorderSize" => s->FrameBorderSize,
        "TabBarBorderSize" => s->TabBarBorderSize, "SeparatorSize" => s->SeparatorSize,
        "DockingSeparatorSize" => s->DockingSeparatorSize, "WindowPaddingX" => s->WindowPadding.x,
        "WindowPaddingY" => s->WindowPadding.y, "FramePaddingX" => s->FramePadding.x, "FramePaddingY" => s->FramePadding.y,
        "ItemSpacingX" => s->ItemSpacing.x, "ItemSpacingY" => s->ItemSpacing.y,
        "ItemInnerSpacingX" => s->ItemInnerSpacing.x, "ItemInnerSpacingY" => s->ItemInnerSpacing.y,
        "CellPaddingX" => s->CellPadding.x, "CellPaddingY" => s->CellPadding.y,
        "IndentSpacing" => s->IndentSpacing, "ScrollbarSize" => s->ScrollbarSize, "GrabMinSize" => s->GrabMinSize,
        _ => throw new ArgumentOutOfRangeException(nameof(id)),
    };

    internal static void Write(ImGuiStyle* s, string id, float value)
    {
        switch (id)
        {
            case "WindowRounding": s->WindowRounding = value; break;
            case "ChildRounding": s->ChildRounding = value; break;
            case "PopupRounding": s->PopupRounding = value; break;
            case "FrameRounding": s->FrameRounding = value; break;
            case "TabRounding": s->TabRounding = value; break;
            case "ScrollbarRounding": s->ScrollbarRounding = value; break;
            case "GrabRounding": s->GrabRounding = value; break;
            case "WindowBorderSize": s->WindowBorderSize = value; break;
            case "ChildBorderSize": s->ChildBorderSize = value; break;
            case "PopupBorderSize": s->PopupBorderSize = value; break;
            case "FrameBorderSize": s->FrameBorderSize = value; break;
            case "TabBarBorderSize": s->TabBarBorderSize = value; break;
            case "SeparatorSize": s->SeparatorSize = value; break;
            case "DockingSeparatorSize": s->DockingSeparatorSize = value; break;
            case "WindowPaddingX": s->WindowPadding.x = value; break;
            case "WindowPaddingY": s->WindowPadding.y = value; break;
            case "FramePaddingX": s->FramePadding.x = value; break;
            case "FramePaddingY": s->FramePadding.y = value; break;
            case "ItemSpacingX": s->ItemSpacing.x = value; break;
            case "ItemSpacingY": s->ItemSpacing.y = value; break;
            case "ItemInnerSpacingX": s->ItemInnerSpacing.x = value; break;
            case "ItemInnerSpacingY": s->ItemInnerSpacing.y = value; break;
            case "CellPaddingX": s->CellPadding.x = value; break;
            case "CellPaddingY": s->CellPadding.y = value; break;
            case "IndentSpacing": s->IndentSpacing = value; break;
            case "ScrollbarSize": s->ScrollbarSize = value; break;
            case "GrabMinSize": s->GrabMinSize = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(id));
        }
    }
}
