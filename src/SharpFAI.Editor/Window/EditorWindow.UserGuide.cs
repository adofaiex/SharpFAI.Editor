using ImGui4NET;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Widgets;
using SharpFAI.Player;
using static SharpFAI.Editor.Widgets.WidgetDraw;

namespace SharpFAI.Editor;

internal sealed unsafe partial class EditorWindow
{
    private const string GuidePopup = "###user-guide";
    private bool _openUserGuide;
    private string _guideSearch = "";
    private UserGuide.Chapter[]? _guideResults;
    private int _guideChapter;

    private void DrawUserGuide()
    {
        if (_openUserGuide)
        {
            ImGui.OpenPopup(GuidePopup);
            _openUserGuide = false;
        }
        if (ImGui.IsPopupOpen(GuidePopup) == 0) return;

        var viewport = ImGui.GetMainViewport();
        var size = viewport->WorkSize;
        float em = ImGui.GetFontSize();
        ImGui.SetNextWindowPos(V2(viewport->WorkPos.x + size.x / 2, viewport->WorkPos.y + size.y / 2),
            (int)ImGuiCond.ImGuiCond_Always, V2(.5f, .5f));
        ImGui.SetNextWindowSize(V2(Math.Min(68 * em, size.x * .94f), Math.Min(44 * em, size.y * .92f)));
        string title = L.T("UserGuide") + GuidePopup;
        using var theme = WindowThemeRuntime.Push(title);
        // Text on the canvas or underlying panels must not bleed through the reader.
        var caption = *ImGui.GetStyleColorVec4((int)ImGuiCol.ImGuiCol_TitleBgActive);
        caption.w = 1;
        ImGui.SetNextWindowBgAlpha(1);
        ImGui.PushStyleColor((int)ImGuiCol.ImGuiCol_TitleBgActive, caption);
        ImGui.PushStyleColor((int)ImGuiCol.ImGuiCol_TitleBg, caption);
        ImGui.PushStyleVar((int)ImGuiStyleVar.ImGuiStyleVar_WindowPadding, V2(em, .85f * em));
        bool open = true;
        bool visible = ImGui.BeginPopupModal(title, ref open, (int)(ImGuiWindowFlags.ImGuiWindowFlags_NoSavedSettings |
            ImGuiWindowFlags.ImGuiWindowFlags_NoResize | ImGuiWindowFlags.ImGuiWindowFlags_NoMove)) != 0;
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
        if (!visible) return;

        WindowThemeRuntime.DrawBackground();
        _guideResults ??= UserGuide.Chapters;
        bool reset = ImGui.IsWindowAppearing() != 0;
        string clear = L.T("GuideClear");
        float clearWidth = ImGui.CalcTextSize(clear).x + 2 * ImGui.GetStyle()->FramePadding.x;
        ImGui.SetNextItemWidth(Math.Max(1, ImGui.GetContentRegionAvail().x - clearWidth - ImGui.GetStyle()->ItemSpacing.x));
        string? query = EditText("##guide-search", L.T("GuideSearch"), _guideSearch, live: true);
        ImGui.SameLine();
        ImGui.BeginDisabled((byte)(_guideSearch.Length == 0 ? 1 : 0));
        if (ImGui.Button(clear, default) != 0) query = "";
        ImGui.EndDisabled();
        if (query is not null)
        {
            string? previous = _guideResults.ElementAtOrDefault(_guideChapter)?.Title;
            _guideSearch = query;
            _guideResults = UserGuide.Search(query);
            _guideChapter = Math.Max(0, Array.FindIndex(_guideResults, c => c.Title == previous));
            reset = true;
        }
        ImGui.Separator();
        if (_guideResults.Length == 0)
            WidgetDraw.TextDisabled(L.T("GuideEmpty"));
        else
        {
            bool compact = ImGui.GetContentRegionAvail().x < 43 * em;
            if (compact)
            {
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##guide-contents", _guideResults[_guideChapter].Title, 0) != 0)
                {
                    DrawContents(0);
                    ImGui.EndCombo();
                }
            }
            else
            {
                if (reset) ImGui.SetNextWindowScroll(V2(-1, 0));
                if (ImGui.BeginChild("##guide-contents", V2(15 * em, 0),
                        (int)ImGuiChildFlags.ImGuiChildFlags_AlwaysUseWindowPadding) != 0)
                {
                    WidgetDraw.TextDisabled($"{L.T("GuideContents")}   {_guideChapter + 1} / {_guideResults.Length}");
                    ImGui.Spacing();
                    DrawContents((int)ImGuiSelectableFlags.ImGuiSelectableFlags_NoAutoClosePopups);
                }
                ImGui.EndChild();
                ImGui.SameLine();
            }
            if (reset) ImGui.SetNextWindowScroll(V2(-1, 0));
            if (ImGui.BeginChild("##guide-page", default, (int)ImGuiChildFlags.ImGuiChildFlags_Borders) != 0)
                DrawGuideChapter(_guideResults[_guideChapter]);
            ImGui.EndChild();
        }
        if (Pressed(ImGuiKey.ImGuiKey_Escape) && ImGui.GetIO()->WantTextInput == 0)
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();

        void DrawContents(int flags)
        {
            for (int i = 0; i < _guideResults.Length; i++)
                if (ImGui.Selectable(_guideResults[i].Title, (byte)(_guideChapter == i ? 1 : 0), flags,
                        V2(0, ImGui.GetFrameHeight())) != 0)
                {
                    _guideChapter = i;
                    reset = true;
                }
        }
    }

    private static void DrawGuideChapter(UserGuide.Chapter chapter)
    {
        ImGui.PushFont(null, ImGui.GetIO()->FontDefault->LegacySize * 1.35f);
        GuideText(chapter.Title);
        ImGui.PopFont();
        ImGui.Spacing();
        for (int i = 0; i < chapter.Blocks.Length; i++)
        {
            ImGui.PushID(i);
            switch (chapter.Blocks[i])
            {
                case UserGuide.Paragraph { Heading: true } heading:
                    ImGui.Spacing();
                    ImGui.SeparatorText(heading.Text);
                    break;
                case UserGuide.Paragraph p:
                    GuideText(p.Text);
                    break;
                case UserGuide.Code code:
                    if (ImGui.SmallButton(L.T("Copy")) != 0) ImGui.SetClipboardText(code.Text);
                    ImGui.PushStyleColor((int)ImGuiCol.ImGuiCol_Text, ThemeColor(ImGuiCol.ImGuiCol_CheckMark));
                    GuideText(code.Text);
                    ImGui.PopStyleColor();
                    break;
                case UserGuide.Table table:
                    DrawGuideTable(table);
                    break;
            }
            ImGui.PopID();
            ImGui.Spacing();
        }
        if (chapter.Links.Length == 0) return;
        ImGui.SeparatorText(L.T("GuideLinks"));
        foreach (var link in chapter.Links)
        {
            if (ImGui.TextLink(link.Label) != 0) ExternalUrl.Open(link.Url);
            WidgetDraw.ItemTooltip(link.Url);
        }
    }

    private static void DrawGuideTable(UserGuide.Table table)
    {
        if (ImGui.GetContentRegionAvail().x < table.Header.Length * 10 * ImGui.GetFontSize())
        {
            foreach (var row in table.Rows)
            {
                ImGui.Separator();
                for (int column = 0; column < row.Length; column++)
                    GuideText($"{table.Header[column]}  ·  {row[column]}");
            }
            return;
        }
        const ImGuiTableFlags flags = ImGuiTableFlags.ImGuiTableFlags_RowBg |
            ImGuiTableFlags.ImGuiTableFlags_BordersInnerV | ImGuiTableFlags.ImGuiTableFlags_SizingStretchProp;
        float padding = ImGui.GetFontSize() * .4f;
        ImGui.PushStyleVar((int)ImGuiStyleVar.ImGuiStyleVar_CellPadding, V2(padding, padding));
        bool visible = ImGui.BeginTable("##guide-table", table.Header.Length, (int)flags, default, 0) != 0;
        ImGui.PopStyleVar();
        if (!visible) return;
        for (int i = 0; i < table.Header.Length; i++)
            ImGui.TableSetupColumn(table.Header[i], (int)ImGuiTableColumnFlags.ImGuiTableColumnFlags_WidthStretch,
                i == table.Header.Length - 1 ? 2f : i == 0 ? 1f : 1.65f);
        ImGui.TableHeadersRow();
        foreach (var row in table.Rows)
        {
            ImGui.TableNextRow(0, 0);
            for (int i = 0; i < row.Length; i++)
                if (ImGui.TableSetColumnIndex(i) != 0) GuideText(row[i]);
        }
        ImGui.EndTable();
    }

    private static void GuideText(string text)
    {
        // Percent signs in the guide are content, never printf format directives.
        ImGui.PushTextWrapPos();
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }
}
