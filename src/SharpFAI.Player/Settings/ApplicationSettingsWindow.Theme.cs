using System.Text;
using ImGui4NET;

namespace SharpFAI.Player;

public sealed unsafe partial class ApplicationSettingsWindow
{
    private string _themeSearch = "";
    private string _themeGroup = "All";
    private string _themeSection = "Colors";

    private void DrawThemeOptions(bool editor)
    {
        if (Theme is null)
        {
            Note(Tr("当前宿主尚未提供主题调色板。", "The host has not supplied a theme palette."));
            return;
        }

        if (Choice("theme-preset", Tr("基础主题", "Base theme"), ApplicationThemeColors.Presets,
                _draft.Theme.Preset, PresetTitle, out string preset))
            Change(_draft with { Theme = _draft.Theme with { Preset = preset } });
        Note(Tr("实时预览；应用保存，取消恢复。", "Live preview. Apply to save; Cancel to restore."));
        if (Choice("theme-section", Tr("编辑项目", "Customize"), ["Colors", "Metrics"], _themeSection,
                value => value == "Colors" ? Tr("颜色", "Colors") : Tr("圆角、尺寸与粗细", "Rounding, sizes and thickness"),
                out string section)) _themeSection = section;
        if (_themeSection == "Metrics") DrawThemeMetricOptions(editor);
        else DrawThemeColorOptions(editor);
    }

    private void DrawThemeColorOptions(bool editor)
    {
        ImGui.BeginDisabled((byte)(_draft.Theme.Colors.Count == 0 ? 1 : 0));
        if (ImGui.Button(Tr("重置本主题颜色", "Reset theme colors") + "###theme-reset-colors", default) != 0)
            Change(_draft with { Theme = _draft.Theme with { Colors = new(StringComparer.Ordinal) } });
        ImGui.EndDisabled();
        Note(Tr("支持 RGBA / HEX；重置后继承基础主题。", "RGBA / HEX colors. Reset to inherit the base theme."));

        Row(Tr("搜索颜色", "Find a color"));
        byte* search = stackalloc byte[256];
        var buffer = new Span<byte>(search, 256);
        buffer.Clear();
        Encoding.UTF8.GetBytes(_themeSearch.AsSpan(), buffer[..255]);
        if (ImGui.InputTextWithHint("##theme-search", Tr("名称或配置键", "Name or config key"),
                (sbyte*)search, 256, 0) != 0)
            _themeSearch = Encoding.UTF8.GetString(buffer[..buffer.IndexOf((byte)0)]);

        string[] groups = ["All", .. ApplicationThemeColors.Groups.Where(group => editor || group != "Editor")];
        if (Choice("theme-group", Tr("颜色分类", "Color group"), groups, _themeGroup,
                value => value == "All" ? Tr("全部", "All") : ApplicationThemeColors.GroupTitle(value, _chinese),
                out string groupChoice))
            _themeGroup = groupChoice;

        bool found = false;
        foreach (string group in ApplicationThemeColors.Groups)
        {
            if (_themeGroup != "All" && _themeGroup != group) continue;
            var roles = ApplicationThemeColors.All.Where(role => role.Group == group && (editor || !role.EditorOnly) &&
                (string.IsNullOrWhiteSpace(_themeSearch) || role.Id.Contains(_themeSearch, StringComparison.OrdinalIgnoreCase) ||
                 role.Chinese.Contains(_themeSearch, StringComparison.OrdinalIgnoreCase) ||
                 role.English.Contains(_themeSearch, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (roles.Length == 0) continue;
            found = true;
            if (ImGui.CollapsingHeader(ApplicationThemeColors.GroupTitle(group, _chinese) + $" ({roles.Length})###theme-group-{group}",
                    (int)ImGuiTreeNodeFlags.ImGuiTreeNodeFlags_DefaultOpen) == 0) continue;
            foreach (var role in roles) DrawThemeColor(role);
        }
        if (!found) Note(Tr("没有匹配的颜色。", "No matching colors."));
    }

    private void DrawThemeMetricOptions(bool editor)
    {
        ImGui.BeginDisabled((byte)(_draft.Theme.Metrics.Count == 0 ? 1 : 0));
        if (ImGui.Button(Tr("重置 UI 尺寸", "Reset UI sizes") + "###theme-reset-metrics", default) != 0)
            Change(_draft with { Theme = _draft.Theme with { Metrics = new(StringComparer.Ordinal) } });
        ImGui.EndDisabled();
        Note(Tr("逻辑像素；默认面板尺寸在恢复默认布局时生效。",
            "Logical pixels. Default panel sizes apply when resetting layout."));
        foreach (string group in new[] { "Rounding", "Thickness", "Spacing", "Sizes", "Workspace" })
        {
            var roles = ApplicationThemeMetrics.All.Where(role => role.Group == group && (editor || !role.EditorOnly)).ToArray();
            if (roles.Length == 0 || ImGui.CollapsingHeader(ApplicationThemeMetrics.GroupTitle(group, _chinese) +
                    $"###theme-metrics-{group}", (int)ImGuiTreeNodeFlags.ImGuiTreeNodeFlags_DefaultOpen) == 0) continue;
            foreach (var role in roles)
            {
                ImGui.PushID(role.Id);
                Row(_chinese ? role.Chinese : role.English);
                float available = ImGui.GetContentRegionAvail().x;
                string reset = Tr("重置", "Reset");
                float resetWidth = ImGui.CalcTextSize(reset).x + 2 * ImGui.GetStyle()->FramePadding.x;
                bool inline = available >= resetWidth + 80 * _layoutScale;
                ImGui.SetNextItemWidth(Math.Max(1, Math.Min(270 * _layoutScale,
                    available - (inline ? resetWidth + ImGui.GetStyle()->ItemSpacing.x : 0))));
                float value = Theme!.Metric(role.Id);
                if (ImGui.DragFloat("##metric", ref value, role.Maximum > 100 ? 1 : .1f,
                        role.Minimum, role.Maximum, "%.1f px", (int)ImGuiSliderFlags.ImGuiSliderFlags_AlwaysClamp) != 0)
                    Change(_draft with { Theme = _draft.Theme.WithMetric(role.Id, value) });
                if (ImGui.IsItemHovered() != 0) ImGui.SetTooltip(role.Id);
                if (inline) ImGui.SameLine();
                ImGui.BeginDisabled((byte)(_draft.Theme.Metrics.ContainsKey(role.Id) ? 0 : 1));
                if (ImGui.Button(reset + "##reset-metric", default) != 0)
                    Change(_draft with { Theme = _draft.Theme.WithMetric(role.Id, null) });
                ImGui.EndDisabled();
                ImGui.PopID();
            }
        }
    }

    private void DrawThemeColor(ThemeColorDefinition role)
    {
        ImGui.PushID(role.Id);
        Row(_chinese ? role.Chinese : role.English);
        float available = ImGui.GetContentRegionAvail().x;
        string reset = Tr("重置", "Reset");
        float resetWidth = ImGui.CalcTextSize(reset).x + 2 * ImGui.GetStyle()->FramePadding.x;
        bool inline = available >= resetWidth + 110 * _layoutScale;
        ImGui.SetNextItemWidth(Math.Max(1, Math.Min(270 * _layoutScale,
            available - (inline ? resetWidth + ImGui.GetStyle()->ItemSpacing.x : 0))));
        var value = role.Style is { } style ? Theme!.Color(style) : Theme!.Custom(role.Id);
        float* color = stackalloc float[4] { value.x, value.y, value.z, value.w };
        const ImGuiColorEditFlags flags = ImGuiColorEditFlags.ImGuiColorEditFlags_DisplayHex |
            ImGuiColorEditFlags.ImGuiColorEditFlags_AlphaBar | ImGuiColorEditFlags.ImGuiColorEditFlags_AlphaPreviewHalf;
        if (ImGui.ColorEdit4("##color", color, (int)flags) != 0)
            Change(_draft with { Theme = _draft.Theme.WithColor(role.Id,
                ApplicationThemeColors.Format(new() { x = color[0], y = color[1], z = color[2], w = color[3] })) });
        if (ImGui.IsItemHovered() != 0) ImGui.SetTooltip(role.Id);
        _choiceOpen |= ImGui.IsPopupOpen((string?)null, (int)ImGuiPopupFlags.ImGuiPopupFlags_AnyPopupId) != 0;
        if (inline) ImGui.SameLine();
        ImGui.BeginDisabled((byte)(_draft.Theme.Colors.ContainsKey(role.Id) ? 0 : 1));
        if (ImGui.Button(reset + "##reset-color", default) != 0)
            Change(_draft with { Theme = _draft.Theme.WithColor(role.Id, null) });
        ImGui.EndDisabled();
        ImGui.PopID();
    }

    private string PresetTitle(string preset) => preset switch
    {
        "Dark" => Tr("深色", "Dark"), "Light" => Tr("浅色", "Light"),
        "HighContrast" => Tr("高对比", "High contrast"), _ => Tr("默认", "Default"),
    };
}
