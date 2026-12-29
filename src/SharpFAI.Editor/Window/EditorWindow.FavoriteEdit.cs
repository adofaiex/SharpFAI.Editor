using ImGui4NET;
using OpenTK.Mathematics;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Presentation;
using SharpFAI.Editor.Storage;
using SharpFAI.Editor.Widgets;

namespace SharpFAI.Editor;

internal sealed unsafe partial class EditorWindow
{
    private sealed record FavoriteSession(TrackFavorite Favorite, EditorDocument Parent,
        EditSelection Selection, string? EventType, (Vector2 Position, float Zoom)? Camera, bool Locked,
        EditorDocument? Branch, string? BranchId, CanvasPane Pane, bool ShowBranches, bool ShowBranchCanvas);

    private FavoriteSession? _favoriteSession;
    private static string SaveFavoriteLabel => L.IsChinese ? "保存收藏" : "Save favorite";
    private static string ReturnFromFavoriteLabel => L.IsChinese ? "返回谱面" : "Back to chart";

    private void StartFavoriteEdit(TrackFavorite favorite)
    {
        if (_favoriteSession is not null || _pending is not null || _playbackView != PlaybackView.Edit || _startPlayback) return;
        FinishNumericEdit();
        EditorDocument draft;
        try { draft = EditorDocument.OpenFavorite(favorite.Track); }
        catch (Exception error) { ShowError(error); return; }
        _favoriteSession = new(favorite, _document, CaptureEditSelection(), _eventType,
            _playback is { } renderer ? (renderer.Camera.Position, renderer.Camera.Zoom) : null,
            _pathLocked, _branchEditor, _activeBranchId, _activeCanvasPane, _showBranches, _showBranchCanvas);
        _showTrackFavorites = _showBranches = _pathLocked = false;
        SetDocument(draft);
        _eventType = null;
        SelectFloor(1, true);
    }

    private void DrawFavoriteEditControls()
    {
        if (ImGui.Button(SaveFavoriteLabel, default) != 0) Save();
        WidgetDraw.ItemTooltip(L.IsChinese
            ? "Ctrl+S 保存第 1 块至末块及其事件，返回原谱。起点 #0 和谱面设置不计入收藏。"
            : "Ctrl+S saves tiles 1 through the end and their events, then returns. Pivot #0 and chart settings are excluded.");
        if (ImGui.Button(ReturnFromFavoriteLabel, default) != 0) ReturnFromFavorite();
    }

    private void ReturnFromFavorite()
    {
        if (_favoriteSession is null) return;
        FinishNumericEdit();
        ConfirmCurrent(EndFavoriteEdit);
    }

    private bool SaveFavoriteEdit(FavoriteSession session)
    {
        FinishNumericEdit();
        try
        {
            var track = _document.EditedFavorite(session.Favorite.Track);
            _favorites.Save(session.Favorite with
            {
                Track = track, IncludeEvents = session.Favorite.IncludeEvents || track.EventCount > 0
            });
        }
        catch (Exception error) { ShowError(error); return false; }
        _document.MarkSaved();
        _favoriteStatus = L.IsChinese ? "已保存收藏。" : "Favorite saved.";
        return true;
    }

    private void EndFavoriteEdit()
    {
        if (_favoriteSession is not { } session) return;
        SetDocument(session.Parent);
        _favoriteSession = null;
        _branchEditor = session.Branch;
        _branchMain = session.Branch is null ? null : session.Parent;
        _activeBranchId = session.BranchId;
        _activeCanvasPane = session.Pane;
        _showBranchCanvas = session.ShowBranchCanvas;
        _showBranches = session.ShowBranches;
        _pathLocked = session.Locked;
        _eventType = session.EventType;
        RestoreEditSelection(session.Selection);
        _playbackFloor = _floor;
        _centerEditFloor = session.Camera is null ? _floor : null;
        _savedEditCamera = session.Camera;
        _selectedFavorite = session.Favorite.Id;
        _focusTrackFavorites = _showTrackFavorites = true;
    }
}
