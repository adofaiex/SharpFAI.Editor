using ImGui4NET;
using Newtonsoft.Json;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Storage;
using SharpFAI.Editor.Widgets;
using SharpFAI.Player;
using static SharpFAI.Editor.Widgets.WidgetDraw;

namespace SharpFAI.Editor;

internal sealed unsafe partial class EditorWindow
{
    private static string TrackFavoritesWindow => L.T("Name_TrackSettings") + "###track-favorites";
    private const string FavoritePopup = "###track-favorite-dialog";
    private enum FavoriteAction { Add, Rename, Replace, Delete }

    private readonly TrackFavorites _favorites = new(Path.Combine(EditorFileStorage.DataDirectory, "TrackFavorites"));
    private bool _showTrackFavorites, _focusTrackFavorites, _openFavoriteDialog;
    private Guid _selectedFavorite;
    private string? _favoriteStatus, _favoriteDialogError;
    private TrackFavorite? _favoriteDraft;
    private FavoriteAction _favoriteAction;
    private readonly TrackThumbnail _favoritePreview = new();
    private readonly TrackThumbnail _draftPreview = new();

    private void OpenTrackFavorites()
    {
        bool reload = !_showTrackFavorites;
        _focusTrackFavorites = _showTrackFavorites = true;
        if (!reload) return;
        _favoriteStatus = null;
        try
        {
            int skipped = _favorites.Load();
            if (skipped > 0) _favoriteStatus = L.IsChinese ? $"无法读取 {skipped} 个收藏。" : $"Failed to load {skipped} favorites.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _favoriteStatus = e.Message;
        }
    }

    private void StartTrackFavorite(EditorDocument document, (int First, int Last) range)
    {
        BeginFavoriteDialog(FavoriteAction.Add, new("", document.CopyFavoriteTiles(range.First, range.Last)));
    }

    private void BeginFavoriteDialog(FavoriteAction action, TrackFavorite favorite)
    {
        _favoriteDraft = favorite;
        _favoriteAction = action;
        _favoriteDialogError = null;
        _openFavoriteDialog = true;
    }

    private bool CanUseFavoriteSelection => _playbackView == PlaybackView.Edit && !_startPlayback &&
        _playback?.IsPlaying != true && (BranchEditTarget is not null
            ? _branchHasFloorSelection && _branchPlayback?.IsPlaying != true
            : _hasFloorSelection && !_inspectDecoration);

    private (int First, int Last) FavoriteRange => BranchEditTarget is not null ? BranchFloorRange : FloorRange;

    private bool HasFavoriteRange => CanUseFavoriteSelection && FavoriteRange.First < FavoriteRange.Last &&
        FavoriteRange.Last <= (BranchEditTarget ?? _document).LastFloor;

    private void DrawTrackFavorites()
    {
        if (!_showTrackFavorites || _favorites.Items.Count == 0) _favoritePreview.Dispose();
        if (_favoriteDraft is null) _draftPreview.Dispose();
        if (_showTrackFavorites)
        {
            float em = ImGui.GetFontSize();
            var size = ImGui.GetMainViewport()->WorkSize;
            ImGui.SetNextWindowSize(V2(Math.Min(size.x * .95f, 27 * em), Math.Min(size.y * .9f, 32 * em)),
                (int)ImGuiCond.ImGuiCond_FirstUseEver);
            if (_focusTrackFavorites)
            {
                ImGui.SetNextWindowFocus();
                ImGui.SetNextWindowCollapsed(0);
            }
            using var theme = WindowThemeRuntime.Push(TrackFavoritesWindow);
            bool visible = BeginPanel(TrackFavoritesWindow, ref _showTrackFavorites);
            if (visible) DrawFavoritesList(em);
            ImGui.End();
            _focusTrackFavorites = false;
        }
        if (_favoriteDraft is not null) DrawFavoriteDialog();
    }

    private void DrawFavoritesList(float em)
    {
        bool branch = BranchEditTarget is not null;
        int floor = branch ? _branchFloor : _floor;
        bool selected = CanUseFavoriteSelection;
        ImGui.BeginDisabled((byte)(HasFavoriteRange ? 0 : 1));
        if (ImGui.Button(L.IsChinese ? "收藏选区…" : "Favorite selection…", default) != 0)
            StartTrackFavorite(BranchEditTarget ?? _document, FavoriteRange);
        ImGui.EndDisabled();
        ImGui.SameLine();
        TextDisabled(L.IsChinese ? $"已收藏 {_favorites.Items.Count} 段" : $"{_favorites.Items.Count} saved");
        if (_favorites.Items.Count == 0)
        {
            ImGui.Separator();
            ImGui.TextWrapped(L.IsChinese ? "在画布上多选砖块，右键单击选区内的砖块，选择「收藏轨道」。"
                : "Select multiple tiles, right-click a selected tile and choose Favorite track.");
            if (_favoriteStatus is not null) ImGui.TextWrapped(_favoriteStatus);
            return;
        }

        TrackFavorite current = _favorites.Items.FirstOrDefault(x => x.Id == _selectedFavorite) ?? _favorites.Items[0];
        float listHeight = Math.Max(4 * em, ImGui.GetContentRegionAvail().y - 10 * em - 3 * ImGui.GetFrameHeightWithSpacing());
        if (ImGui.BeginChild("##favorites-list", V2(0, listHeight), (int)ImGuiChildFlags.ImGuiChildFlags_Borders) != 0)
        {
            foreach (var item in _favorites.Items)
            {
                bool active = current.Id == item.Id;
                ImGui.PushID(item.Id.ToString("N"));
                if (ImGui.Selectable(item.Name.Replace("#", "#\u200B"), (byte)(active ? 1 : 0), 0,
                        V2(0, ImGui.GetFrameHeight())) != 0)
                {
                    current = item;
                    _favoriteStatus = null;
                }
                if (active && _focusTrackFavorites) ImGui.SetScrollHereY(.5f);
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
        _selectedFavorite = current.Id;
        var track = current.Track;
        TextDisabled(L.IsChinese
            ? $"{track.Angles.Length} 砖   ·   {track.EventCount} 事件   ·   {track.Decorations.Length} 装饰"
            : $"{track.Angles.Length} tiles   ·   {track.EventCount} events   ·   {track.Decorations.Length} decorations");
        _favoritePreview.Draw(_trackPreviews, _eventPaletteIcons, track, 8 * em);
        string target = branch ? (L.IsChinese ? "分轨" : "Branch") : (L.IsChinese ? "主轨" : "Main");
        string paste = !selected ? (L.IsChinese ? "请在编辑模式选择砖块" : "Select a tile in edit mode")
            : _pathLocked ? (L.IsChinese ? "轨道已锁定" : "Track locked")
            : L.IsChinese ? $"粘贴到{target} #{floor} 之后" : $"Paste after {target} #{floor}";
        ImGui.BeginDisabled((byte)(selected && !_pathLocked ? 0 : 1));
        if (ImGui.Button(paste, V2(-1, 0)) != 0) PasteFavorite(current);
        ImGui.EndDisabled();
        if (_favoriteSession is not null)
        {
            if (_favoriteStatus is not null) ImGui.TextWrapped(_favoriteStatus);
            return;
        }
        if (ImGui.Button(L.IsChinese ? "重命名" : "Rename", default) != 0) BeginFavoriteDialog(FavoriteAction.Rename, current);
        ImGui.SameLine();
        ImGui.BeginDisabled((byte)(_playbackView == PlaybackView.Edit && !_startPlayback ? 0 : 1));
        if (ImGui.Button(L.IsChinese ? "编辑轨道" : "Edit track", default) != 0) StartFavoriteEdit(current);
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button(L.T("DeleteEvent"), default) != 0) BeginFavoriteDialog(FavoriteAction.Delete, current);
        if (HasFavoriteRange && _favoriteSession is null && ImGui.Button(
                L.IsChinese ? "用当前选区替换整段…" : "Replace with current selection…", default) != 0)
        {
            var range = FavoriteRange;
            BeginFavoriteDialog(FavoriteAction.Replace, current with
            {
                Track = (BranchEditTarget ?? _document).CopyFavoriteTiles(range.First, range.Last)
            });
        }
        if (_favoriteStatus is not null) ImGui.TextWrapped(_favoriteStatus);
    }

    private void PasteFavorite(TrackFavorite favorite)
    {
        if (!CanUseFavoriteSelection || _pathLocked) return;
        WithActiveTrack(() =>
        {
            if (_document.PasteTiles(_floor, _floor, favorite.Track, includeDecorations: true, _catalog) is not int end)
            {
                _favoriteStatus = L.IsChinese ? "无法连接，请检查首砖方向或换一个粘贴位置。"
                    : "Cannot connect here. Check the first angle or select a different tile.";
                return;
            }
            if (!_document.IsBranchDocument) _pendingTiles.Clear();
            SelectFloor(end, true);
            _favoriteStatus = null;
        });
    }

    private void DrawFavoriteDialog()
    {
        if (_openFavoriteDialog)
        {
            ImGui.OpenPopup(FavoritePopup);
            _openFavoriteDialog = false;
        }
        string title = _favoriteAction switch
        {
            FavoriteAction.Add => L.IsChinese ? "收藏轨道" : "Favorite track",
            FavoriteAction.Rename => L.IsChinese ? "重命名" : "Rename",
            FavoriteAction.Replace => L.IsChinese ? "替换收藏轨道" : "Replace favorite track",
            _ => L.IsChinese ? "删除收藏" : "Delete favorite"
        };
        title += FavoritePopup;
        using var theme = WindowThemeRuntime.Push(title);
        float em = ImGui.GetFontSize();
        ImGui.SetNextWindowSize(V2(Math.Min(ImGui.GetMainViewport()->WorkSize.x * .94f, 27 * em), 0));
        bool open = true;
        bool visible = ImGui.BeginPopupModal(title, ref open, (int)(ImGuiWindowFlags.ImGuiWindowFlags_AlwaysAutoResize |
            ImGuiWindowFlags.ImGuiWindowFlags_NoBackground)) != 0;
        if (!visible)
        {
            _favoriteDraft = null;
            return;
        }
        DrawGlassPanelBackdrop();
        WindowThemeRuntime.DrawBackground();
        var draft = _favoriteDraft!;
        bool delete = _favoriteAction == FavoriteAction.Delete;
        bool submit = false;
        if (delete)
            ImGui.TextWrapped(L.IsChinese ? $"确定删除「{draft.Name}」？已粘贴的砖块会保留。" :
                $"Delete “{draft.Name}”? Previously pasted tiles will be kept.");
        else if (_favoriteAction == FavoriteAction.Replace)
            ImGui.TextWrapped(L.IsChinese ? $"用当前选区替换「{draft.Name}」？" : $"Replace “{draft.Name}” with the current selection?");
        else
        {
            if (ImGui.IsWindowAppearing() != 0) ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            if (EditText("##track-name", L.IsChinese ? "轨道名称" : "Track name", draft.Name, true,
                    (int)ImGuiInputTextFlags.ImGuiInputTextFlags_AutoSelectAll) is { } name)
                draft = draft with { Name = name };
            submit = Pressed(ImGuiKey.ImGuiKey_Enter) || Pressed(ImGuiKey.ImGuiKey_KeypadEnter);
        }
        if (!delete) _draftPreview.Draw(_trackPreviews, _eventPaletteIcons, draft.Track, 7 * em, draft.IncludeEvents);
        if (_favoriteAction is FavoriteAction.Add or FavoriteAction.Replace)
        {
            bool include = draft.IncludeEvents;
            int count = draft.Track.EventCount;
            if (ImGui.Checkbox(L.IsChinese ? $"包含事件（{count}）" : $"Include events ({count})", ref include) != 0)
                draft = draft with { IncludeEvents = include };
            if (!include && count > 0 && _favoriteAction == FavoriteAction.Replace)
                ImGui.TextWrapped(L.IsChinese ? "保存后将从收藏中移除这些事件。" : "Saving will remove these events from the favorite.");
        }
        _favoriteDraft = draft;
        if (_favoriteDialogError is not null) ImGui.TextWrapped(_favoriteDialogError);
        bool valid = !string.IsNullOrWhiteSpace(draft.Name);
        ImGui.BeginDisabled((byte)(valid ? 0 : 1));
        if ((ImGui.Button(L.T(delete ? "DeleteEvent" : "Save"), default) != 0 || submit) && valid)
        {
            try
            {
                if (delete) _favorites.Delete(draft);
                else
                {
                    _favorites.Save(draft);
                    _selectedFavorite = draft.Id;
                }
                _favoriteStatus = null;
                OpenTrackFavorites();
                open = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                _favoriteDialogError = e.Message;
            }
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button(L.T("Cancel"), default) != 0 || Pressed(ImGuiKey.ImGuiKey_Escape)) open = false;
        if (!open)
        {
            _favoriteDraft = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }
}
