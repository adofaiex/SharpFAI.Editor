using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using SharpFAI.Player.Engine.Play;
using Thrust.Graphics;

namespace SharpFAI.Player.Engine;

public sealed unsafe partial class LevelRenderer
{
    private readonly Dictionary<int, (FloorRenderTransform Transform, float Opacity)> _decorationParentStates = [];

// 渲染：每帧推进、绘制行星与拖尾、相机。
// Rendering: per-frame advance, planets and trail, camera.

    public int FloorBatchCount => _activeFloorChunks is { } chunks
        ? chunks.Sum(chunk => chunk.Renderer.BatchCount) : _officialRenderer?.BatchCount ?? 0;
    public int FloorDrawCalls => _chunkDrawCalls;

    /// <summary>
    /// 当前砖块那一拍结束时行星应到达的角度（度）。手打判定的参考角度。
    /// The angle the planet should reach at the end of the current tile's beat, in degrees.
    /// </summary>
    public double ReferenceAngleDegrees
    {
        get
        {
            if (_floors.Count == 0)
            {
                return 0.0;
            }

            int index = Math.Clamp(_currentIndex, 0, _floors.Count - 1);

            return _sweepStart.Length > index ? _sweepStart[index] + _sweepDelta[index] : 0.0;
        }
    }

    /// <summary>当前砖块的 BPM × 速度，判定窗口随它收紧。</summary>
    public double BpmTimesSpeed
    {
        get
        {
            if (_floors.Count == 0)
            {
                return 120.0;
            }

            int index = Math.Clamp(_currentIndex, 0, _floors.Count - 1);
            double bpm = _floors[index].bpm > 1e-6 ? _floors[index].bpm : 120.0;

            return bpm;
        }
    }

    /// <summary>Clear the trail state.</summary>
    private void ResetTrail()
    {
        _trail.Clear();
        _decorationRenderer?.ResetPlanetTrails();
        _previousCurrentIndex = -1;
        _previousPlayTime = _playTime;
        _trailHistoryTime = double.NaN;
        _trailHistoryFloor = -1;
    }

    /// <summary>Pan by a screen-space pixel delta.</summary>
    public void Pan(Vector2 screenDelta)
    {
        // Panning is ignored during playback so the camera is not fought over
        if (_isPlaying)
        {
            return;
        }

        PanFreely(screenDelta);
    }

    internal bool CanNavigateEditorPlayback => _isPlaying && _editorEvents is not null && !_editorHasCameraMotion;

    internal void NavigateEditorPlayback(Vector2 screenDelta, float scroll, Vector2 cursor)
    {
        if (!CanNavigateEditorPlayback)
            return;

        if (screenDelta != Vector2.Zero)
            PanFreely(screenDelta);
        // Zoom on the follow target until the user explicitly pans away.
        Zoom(scroll, _cameraFree ? cursor : new Vector2(_camera.ViewportWidth, _camera.ViewportHeight) * 0.5f);
    }

    private void PanFreely(Vector2 screenDelta)
    {
        _cameraFree = true;
        _camera.Position += _camera.ScreenToWorld(Vector2.Zero) - _camera.ScreenToWorld(screenDelta);
        _camera.MarkDirty();
    }

    /// <summary>Zoom around the cursor.</summary>
    public void Zoom(float scroll, Vector2 screenPoint)
    {
        if (MathF.Abs(scroll) < 1e-4f)
        {
            return;
        }

        // Zooming while paused also takes control; during playback the follow logic owns the camera
        if (!_isPlaying)
        {
            _cameraFree = true;
        }

        Vector2 anchor = _camera.ScreenToWorld(screenPoint);
        _camera.Zoom = Math.Clamp(_camera.Zoom * MathF.Exp(scroll * 0.15f), _camera.MinZoom, _camera.MaxZoom);
        _camera.Position += anchor - _camera.ScreenToWorld(screenPoint);
        _camera.MarkDirty();
    }

    /// <summary>Restore the initial view.</summary>
    public void ResetView()
    {
        _cameraFree = false;
        _camera.Position = _homePosition;
        _camera.Zoom = _homeZoom;
        _camera.Rotation = _homeRotation;
        _camera.MarkDirty();
    }

    /// <summary>Update the viewport size.</summary>
    public void Resize(float width, float height)
    {
        float oldHeight = _camera.ViewportHeight;
        _camera.ViewportWidth = width;
        _camera.ViewportHeight = height;
        if (_settings.CameraZoom is float zoom)
        {
            _camera.Zoom = Math.Clamp(_camera.Zoom * _camera.ViewportHeight / oldHeight, _camera.MinZoom, _camera.MaxZoom);
            _homeZoom = AuthoredZoom(_camera.ViewportHeight, zoom);
        }
    }

    /// <summary>Advance frame timing and playback.</summary>
    public void Tick(double now)
    {
        // Commit a finished background load on the main thread
        PumpLoad();

        PumpEffectWarmup();
        _imageDecorations?.PixelCache.DrainWarnings(_warnings);

        // Shader hot reload: rebuild on the next frame
        if (_shaderReloadPending)
        {
            _shaderReloadPending = false;
            ApplyShaderReload();
        }

        double delta = now - _lastFrameTime;
        _lastFrameTime = now;

        // A manual provider queues notes after the clock advances, so an empty hardware
        // queue is not a reason to discard a long frame.
        if (delta <= 0.0 || delta > 1.0 && !(_isPlaying && ManualAttemptActive))
        {
            return;
        }

        // A ring buffer keeps the FPS math allocation free
        _frameTimeSum += delta - _frameTimeRing[_frameTimeIndex];
        _frameTimeRing[_frameTimeIndex] = delta;
        _frameTimeIndex = (_frameTimeIndex + 1) % FrameTimeWindow;

        if (_frameTimeCount < FrameTimeWindow)
            _frameTimeCount++;

        Fps = _frameTimeSum > 0.0 ? _frameTimeCount / _frameTimeSum : 0.0;

        // No timeline exists during a background load, so skip the playback evaluation
        if (IsLoading || UseExternalPlaybackClock)
        {
            return;
        }

        if (SyncAudio())
            UpdatePlayback(delta);
        else
            DiscardFrozenPlayInput();
    }

    /// <summary>Submit the draw calls.</summary>
    public void Render() => Render(null);

    internal void RenderAfterClear(Vector4 background) => Render(background);

    internal bool TryRenderEditorPreview(Vector4 background) => Render(background, stageBeforeClear: true);

    internal bool ShouldStageEditorPreview => _progressScrubbing || !_isPlaying || WaitingForSeekFrame;

    private SceneRenderView? _sceneRenderView;
    private bool _lastFrameRenderedScene;
    internal (Vector2 Position, float Zoom, float Rotation) RenderedCamera { get; private set; }
    internal Matrix4 HitTextProjection { get; private set; }
    internal float PreviewZoomMultiplier { get; set; } = 1f;
    internal string? PreviewPlanetFollowTag { get; set; }
    private (ImageDecorationTimeline? Timeline, string? Tag, ImageDecorationTimeline.Item[] Items) _previewFollowPlanets;
    internal Vector2 ScenePlaybackTarget => _planetCenter;

    internal void RenderEditorScene(Vector4 background, SceneRenderView view)
    {
        _sceneRenderView = view;
        try { Render(background); }
        finally { _sceneRenderView = null; }
    }

    private bool Render(Vector4? clearedBackground, bool stageBeforeClear = false)
    {
        _lastFrameRenderedScene = _sceneRenderView is not null;
        if (_preparingLevelEffects)
        {
            UpdateFilterClock();
            DrawCalls = 0;
            DrawnTriangles = 0;
            _filterBackend?.ObserveCameraFrame(_playTime);
            return false;
        }
        if (_isPlaying)
            PlaybackPerformance.MarkScene(_playTime, _currentIndex);

        float neutralZoom = _camera.Zoom;
        Vector2 neutralPosition = _camera.Position;
        bool followingPreview = TryGetPreviewPlanetCenter(out Vector2 followCenter);
        if (followingPreview)
        {
            _camera.Position = followCenter;
            _camera.MarkDirty();
        }
        bool shake = _visualSettings.CameraShake && !_cameraFree && _cameraShake != Vector2.Zero;
        if (shake)
        {
            _camera.Position += _cameraShake;
            _camera.MarkDirty();
        }
        float renderZoom = neutralZoom * CameraPulseScale();
        if (PreviewZoomMultiplier != 1f)
            renderZoom = Math.Clamp(renderZoom * PreviewZoomMultiplier, _camera.MinZoom, _camera.MaxZoom);
        if (renderZoom != neutralZoom)
        {
            _camera.Zoom = renderZoom;
            _camera.MarkDirty();
        }

        try
        {
            bool resumeAfterSeek = WaitingForSeekFrame;
            if (stageBeforeClear || resumeAfterSeek)
            {
                if ((_sceneRenderView is not null || !_cameraRenderDisabled || _cameraFree) &&
                    PrepareDecorationFrame(prefetchUpcoming: false) is { } sprites)
                {
                    bool ready = sprites.StageVisibleTextures(_imageDecorations!, _playTime);
                    if (resumeAfterSeek && ready)
                    {
                        if (_seekLeadStarted == 0)
                            _seekLeadStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                        bool buffered = sprites.PrefetchTextures(_imageDecorations!, _playTime, requiredLead: .35);
                        // The target frame is complete. Don't pin playback on an oversized future burst.
                        ready = buffered || System.Diagnostics.Stopwatch.GetElapsedTime(_seekLeadStarted).TotalSeconds >= .20;
                    }
                    if (!ready)
                        return false;
                    _decorationFramePrepared = true;
                }
                _prepareSeekFrame = false;
            }
            if (stageBeforeClear)
            {
                Vector4 color = clearedBackground.GetValueOrDefault();
                GL.ClearColor(color.X, color.Y, color.Z, color.W);
                GL.Clear(ClearBufferMask.ColorBufferBit);
            }
            double lastRenderedFilterTime = _lastFilterTime;
            UpdateFilterClock();
            BeginModFrame();
            // Render processors still need their regular pipeline callbacks and depth every frame.
            var (frameRateStart, frameRate) = _visualSettings.ScreenEffects && _sceneRenderView is null && !_cameraFree &&
                Mods?.Entries<ModSupport.RenderProcessor>(ModTarget).Count is not > 0
                ? _sceneEffects?.FrameRateAt(_playTime) ?? default : default;
            if (frameRate > 0f)
            {
                var held = _heldCameraFrame ??= new SceneColorHistory();
                // A new event renders immediately. Between updates, composite the same camera frame.
                double earliestCapture = Math.Max(frameRateStart, _playTime - _pitch / frameRate + 1e-9);
                if (held.Restore(_playTime, earliestCapture))
                {
                    if (_offlineSubSample)
                        _lastFilterTime = lastRenderedFilterTime;
                    DrawChartText();
                    ApplyModStage(SharpFAI.ModApi.RenderStage.SceneAfterNative);
                    return true;
                }
            }
            else
                _heldCameraFrame?.Reset();
            RenderedCamera = (_camera.Position, _camera.Zoom, _camera.Rotation);
            // A restored camera frame must retain the outlines captured with that frame.
            _presentedFloorOutlines.Clear();
            if (EditorDecorationOutlineFilter is { } filter)
                (_decorationOutlineCapture ??= new()).Begin(filter);
            SceneColorHistory? history = null;
            if (_visualSettings.ScreenEffects && _backdrop?.UsesHistory == true)
                history = _colorHistory ??= new SceneColorHistory();
            else
                _colorHistory?.Reset();
            if (_backdrop?.HistoryAt(_playTime) == true && history?.Restore(_playTime) == true)
                clearedBackground = null;

            DrawCalls = 0;
            DrawnTriangles = 0;
            _chunkDrawCalls = 0;
            // Observe OFF frames too, so a seek or resize cannot revive stale filter output.
            _filterBackend?.ObserveCameraFrame(_playTime);
            bool mainCamera = _sceneRenderView is not null || !_cameraRenderDisabled || _cameraFree;
            HitTextProjection = mainCamera ? _sceneRenderView?.WorldProjection ?? _camera.ViewProjection : default;
            bool filtersDue = _visualSettings.CameraFilters && mainCamera && _filterTimeline?.HasDueEvent(_playTime) == true;
            bool backgroundDue = _visualSettings.CameraFilters && _backgroundFilterTimeline?.HasDueEvent(_playTime) == true;
            bool screenActive = _visualSettings.ScreenEffects && mainCamera && _sceneEffects?.HasScreenEffect(_playTime) == true;
            _scenePasses.Clear();
            _backgroundPasses = [];
            _fallingPetals = null;
            if (filtersDue || backgroundDue || screenActive)
            {
                using var profile = PlaybackPerformance.Measure(PlaybackPerformance.Stage.Filters);
                var backend = _filterBackend ??= new Filters.OpenGlFilterBackend();
                backend.CameraView = _camera.ViewProjection;
                if (filtersDue)
                    foreach (var entry in _filterTimeline!.Evaluate(backend, _playTime))
                    {
                        if (entry.Filter is Filters.FallingPetalsFilter petals)
                            _fallingPetals = petals;
                        else
                            _scenePasses.Add(entry);
                    }
                if (backgroundDue)
                    _backgroundPasses = _backgroundFilterTimeline!.Evaluate(backend, _playTime);
                if (screenActive)
                {
                    _sceneEffects!.AppendScreenPasses(backend, _playTime, _scenePasses);
                    _scenePasses.Sort(static (left, right) => left.Order.CompareTo(right.Order));
                }
            }

            System.Numerics.Vector4? clearSource = null;
            if (clearedBackground == new Vector4(0f, 0f, 0f, 1f) &&
                (_backgroundPasses.Count > 0 || _scenePasses.Count > 0) &&
                !GL.IsEnabled(EnableCap.ScissorTest) && !GL.IsEnabled(EnableCap.FramebufferSrgb))
                clearSource = new System.Numerics.Vector4(0f, 0f, 0f, 1f);

            if (_backgroundPasses.Count == 0 && _scenePasses.Count > 0 && clearSource is not null &&
                !HasModBackgroundPass() &&
                BackgroundPlaneIsEmpty())
            {
                // Render directly into the filter source when the viewport has
                // only its clear color. A window-to-FBO import can stall the driver.
                _filterBackend!.Draw(_playTime, _filterClock, _filterDelta, _scenePasses,
                    RenderMainCamera, clearSource: clearSource);
            }
            else
            {
                ApplyModStage(SharpFAI.ModApi.RenderStage.PrepareFrame);
                // Draw the background image or tutorial layers before compositing the main camera.
                if (_backgroundPasses.Count > 0)
                    _filterBackend!.Draw(_playTime, _filterClock, _filterDelta, _backgroundPasses,
                        DrawBackgroundPlane, background: true, clearSource: clearSource);
                else
                    DrawBackgroundPlane();

                ApplyModStage(SharpFAI.ModApi.RenderStage.BackgroundAfterNative);
                if (mainCamera)
                {
                    if (_scenePasses.Count > 0)
                        _filterBackend!.Draw(_playTime, _filterClock, _filterDelta, _scenePasses, RenderMainCamera);
                    else
                        RenderMainCamera();
                }
            }
            history?.Capture(_playTime);
            if (frameRate > 0f)
                _heldCameraFrame!.Capture(_playTime);
            DrawChartText();
            if (_decorationOutlineCapture is { Filter: not null } outlines)
                outlines.Publish();
            else
                _decorationOutlineCapture?.ClearPresented();
            ApplyModStage(SharpFAI.ModApi.RenderStage.SceneAfterNative);
            return true;
        }
        finally
        {
            _decorationOutlineCapture?.End();
            _decorationFramePrepared = false;
            ReleaseModFrame();
            if (shake || followingPreview)
            {
                _camera.Position = neutralPosition;
                _camera.MarkDirty();
            }
            if (renderZoom != neutralZoom)
            {
                _camera.Zoom = neutralZoom;
                _camera.MarkDirty();
            }
        }
    }

    private void DrawChartText()
    {
        if (!_runtimeTrackActive || _sceneRenderView is not null || _imageDecorations is not { } decorations) return;
        var style = decorations.DefaultTexts?.At(_playTime);
        string? tick = decorations.FreeRoam?.AtFloor(_currentIndex)?.CountdownAt(_playTime);
        if ((style is null && tick is null) || DecorationShader() is not { } sprites) return;
        if (tick is not null && !(ManualAttemptActive && (PlaySession.Failed || PlaySession.Countdown.HasValue)))
            DrawCalls += sprites.DrawHudText(decorations, tick, Vector2.Zero, .85f,
                style?.Color ?? Vector4.One, style?.Shadow ?? new Vector4(0, 0, 0, 80 / 255f), _camera);
        if (style is null) return;
        DrawCalls += sprites.DrawHudText(decorations, style.Title, new Vector2(0, 456) + style.Position,
            .46f, style.Color, style.Shadow, _camera);
        bool completed = ManualAttemptActive ? PlaySession.Completed : _entryTimes.Length > 0 && _playTime >= _entryTimes[^1];
        if (!completed) return;
        var stats = PlaySession.Stats;
        bool perfect = !ManualAttemptActive || stats.Total == stats[HitMargin.Perfect] + stats[HitMargin.Auto];
        DrawCalls += sprites.DrawHudText(decorations, perfect ? style.Perfect : style.Congrats, Vector2.Zero,
            .68f, style.Color, style.Shadow, _camera);
    }

    private Filters.FallingPetalsFilter? _fallingPetals;

    private bool TryGetPreviewPlanetCenter(out Vector2 center)
    {
        center = default;
        if (PreviewPlanetFollowTag is not { } tag || _imageDecorations is not { } timeline)
        {
            _previewFollowPlanets = default;
            return false;
        }
        if (!ReferenceEquals(_previewFollowPlanets.Timeline, timeline) || _previewFollowPlanets.Tag != tag)
            _previewFollowPlanets = (timeline, tag, timeline.Items.Where(item =>
                item.Kind == DecorationKinds.Planet && item.Tags.Contains(tag, StringComparer.Ordinal)).ToArray());

        int count = 0;
        foreach (var item in _previewFollowPlanets.Items)
        {
            var pose = item.At(_playTime);
            if (!pose.Visible || pose.Opacity <= 0 || ImageDecorationRenderer.IsScreenRelative(pose))
                continue;
            Matrix4 model = ImageDecorationRenderer.ModelFor(Vector2.One, item, pose, _camera, TileSpacing,
                AuthoredZoom(_camera.ViewportHeight, _settings.CameraZoom ?? 100f), DecorationFloor, DecorationPlanet);
            center += model.Row3.Xy;
            count++;
        }
        if (count == 0)
            return false;
        center /= count;
        return true;
    }

    private void UpdateFilterClock()
    {
        if (_offlineSubSample)
        {
            double step = (_playTime - _lastFilterTime) / _pitch;
            _filterDelta = double.IsFinite(step) && step >= 0 ? (float)step : 0f;
            _filterClock = _playTime / _pitch;
        }
        else
        {
            double step = _lastFrameTime - _lastFilterWallTime;
            _filterDelta = !_filterClockPaused && double.IsFinite(step) ? (float)Math.Clamp(step, 0, 1.0 / 3) : 0f;
            _liveFilterClock += _filterDelta;
            _filterClock = _liveFilterClock;
        }
        _lastFilterWallTime = _lastFrameTime;
        _lastFilterTime = _playTime;
    }

    private void RenderMainCamera() => RenderMainCameraContents(outlines:
        _decorationOutlineCapture is { Filter: not null } capture ? capture : null);

    internal void RenderEditorTiles()
    {
        _presentedFloorOutlines.Clear();
        _decorationOutlineCapture?.ClearPresented();
        _lastFrameRenderedScene = false;
        _colorHistory?.Reset();
        _heldCameraFrame?.Reset();
        _lastFilterTime = double.NaN;
        DrawCalls = 0;
        DrawnTriangles = 0;
        _chunkDrawCalls = 0;
        RenderMainCameraContents(tilesOnly: true);
    }

    private void RenderMainCameraContents(bool tilesOnly = false, DecorationOutlineCapture? outlines = null)
    {
        ImageDecorationRenderer? syncedSprites = tilesOnly ? null : PrepareAndDrawBackDecorations(outlines);

        EnsureVisibleFloors();
        if (_activeFloorChunks is null && _officialRenderer is not { HasGeometry: true } &&
            EditorInsertedFloorCount == 0 && _editorAngleTrack is not { HasGeometry: true })
        {
            if (!tilesOnly)
                DrawFlash(foreground: true);
            return;
        }

        var scene = _sceneRenderView;
        Matrix4 viewProjection = scene?.WorldProjection ?? _camera.ViewProjection;
        Matrix4 floorProjection = scene?.RelativeProjection ?? viewProjection;
        Vector2 floorOrigin = scene?.Origin ?? _camera.Position;
        DrawPositionTrackGuides(viewProjection);

        // The floors use premultiplied alpha (Blend One, OneMinusSrcAlpha), so the
        // shadows composite correctly over the dark background
        GL.Enable(EnableCap.Blend);
        GL.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);

        if (_floorVisualTime != _playTime)
        {
            UpdateTrackVisuals();
        }
        if (scene is null) CapturePresentedFloorOutlines();
        _officialRenderer?.PrepareLevelDraw(floorProjection, floorOrigin, (int)_camera.ViewportWidth,
            (int)_camera.ViewportHeight, scene is not null);

        int nextSynced = 0;
        var inserted = _editorInsertedTrack is { HasGeometry: true } ? _editorInsertedTrack : null;
        var angleTrack = _editorAngleTrack is { HasGeometry: true } ? _editorAngleTrack : null;
        int nextAngle = (angleTrack?.FloorCount ?? 0) - 1;
        if (UsingStaticTrack)
        {
            _staticTrack!.Draw(viewProjection);
            _chunkDrawCalls = 1;
            DrawCalls++;
            DrawnTriangles += 2;
        }
        else if (_activeFloorChunks is { } chunks)
        {
            for (int i = chunks.Length - 1; i >= 0; i--)
            {
                _chunkDrawCalls += DrawFloorsWithOverlays(chunks[i].Renderer, chunks[i].Floors[0], chunks[i].Floors);
            }
        }
        else if (_officialRenderer is { FloorCount: > 0 })
        {
            _chunkDrawCalls = DrawFloorsWithOverlays(_officialRenderer, _residentFloors is { Length: > 0 } resident
                ? resident[0] : 0, _residentFloors);
        }
        _chunkDrawCalls += DrawFloorsWithOverlays(null, int.MinValue + 1, null);

        GL.Disable(EnableCap.Blend);
        if (_trackGuideRenderer is { } guides && (!tilesOnly || guides.HasHolds))
        {
            guides.Draw(viewProjection, _runtimeTrackActive ? _trackRuntime : null, _playTime, tilesOnly, _hidePassedFloors);
            DrawCalls++;
        }

        if (tilesOnly)
        {
            if (!_visualSettings.HidePlanetsInTilesOnly && _circleRenderer is not null && _floors.Count > 0)
                DrawPlanets(viewProjection, showTrail: false);
            return;
        }

        // The planets draw over the track guides.
        if (_circleRenderer is not null && _floors.Count > 0)
        {
            DrawPlanets(viewProjection);
        }

        if (ShowDecorations && !_decorationShaderFailed && _imageDecorations is not null && _decorationRenderer is not null)
            DrawDecorations(background: false, outlines);
        if (_fallingPetals is { } petals && _spriteRenderer is { } particleSprites)
            DrawCalls += petals.Draw(particleSprites, _camera, _playTime, _pitch);
        DrawFlash(foreground: true);

        int DrawFloorsWithOverlays(OfficialFloorRenderer? renderer, int firstFloor, int[]? floorIndices)
        {
            int from = 0;
            int floorDraws = 0;
            // Draw replacements in the same descending floor order as the baked mesh.
            // A newly inserted run replaces its anchor with the updated turn.
            while (true)
            {
                int decorationFloor = syncedSprites is not null && nextSynced < syncedSprites.SyncedCount
                    ? syncedSprites.SyncedFloor(nextSynced) : int.MinValue;
                int angleFloor = nextAngle >= 0 ? _editorAngleAnchor + nextAngle : int.MinValue;
                int insertedFloor = inserted is not null ? _editorInsertedAnchor : int.MinValue;
                int cut = Math.Max(decorationFloor, Math.Max(angleFloor, insertedFloor));
                if (cut < firstFloor)
                    break;

                if (cut == insertedFloor)
                {
                    DrawThrough(cut + 1);
                    floorDraws += DrawFloors(inserted!, 0, int.MaxValue);
                    DrawThrough(cut, skip: true);
                    inserted = null;
                    continue;
                }

                DrawThrough(cut);
                if (cut == angleFloor)
                {
                    int start = angleTrack!.IndexAfterFloor(nextAngle + 1);
                    floorDraws += DrawFloors(angleTrack, start, angleTrack.IndexAfterFloor(nextAngle));
                    nextAngle--;
                }
                else
                {
                    DrawCalls += syncedSprites!.DrawSyncedFloor(_imageDecorations!, _camera, ref nextSynced, outlines);
                }
            }

            return floorDraws + (renderer is null ? 0 : DrawFloors(renderer, from, int.MaxValue));

            void DrawThrough(int floor, bool skip = false)
            {
                if (renderer is null) return;
                int local = floorIndices is null ? floor - firstFloor : Array.BinarySearch(floorIndices, floor);
                if (floorIndices is not null && local < 0) local = ~local;
                int end = local >= renderer.FloorCount ? 0 : renderer.IndexAfterFloor(local);
                if (end <= from) return;
                if (!skip) floorDraws += DrawFloors(renderer, from, end);
                from = end;
            }
        }

        int DrawFloors(OfficialFloorRenderer renderer, int from, int end)
        {
            if (syncedSprites is not null)
                GL.Enable(EnableCap.Blend);
            renderer.Draw(floorProjection, floorOrigin, (int)_camera.ViewportWidth, (int)_camera.ViewportHeight,
                ForceFloorIconOutlines, from, end, scene is not null);
            DrawCalls += renderer.DrawCalls;
            DrawnTriangles += renderer.DrawnTriangles;
            return renderer.DrawCalls;
        }
    }

    private bool BackgroundPlaneIsEmpty()
    {
        if (_background is null || _backdrop is not { } backdrop)
            return true;
        if (_backgroundVideo is not null && backdrop.Video is { } video && BackgroundVideoTime(video) >= 0)
            return false;
        var state = backdrop.BackgroundAt(_playTime);
        return state.Pixels is null && !state.ShowsDefaultPattern &&
            (!_visualSettings.ScreenFlash || backdrop.FlashAt(_playTime, foreground: false).W <= 0f);
    }

    private void DrawBackgroundPlane()
    {
        if (_background is { } background && _backdrop is { } backdrop)
        {
            bool videoVisible = DrawBackgroundVideo(background);
            var state = backdrop.BackgroundAt(_playTime);
            var settings = state.Settings;
            if (_uploadedBackdrop != state)
            {
                background.SetImage(state.Pixels, settings.ImageSmoothing, IsBackgroundRepeated(settings));
                _uploadedBackdrop = state;
            }
            if (state.Pixels is not null || state.ShowsDefaultPattern && !videoVisible)
            {
                DrawCalls += background.Draw(settings, _camera, _cameraOrigin, state.Pixels is null ? null : DecorationShader());
            }
        }
        DrawFlash(foreground: false);
    }

    private static bool IsBackgroundRepeated(LevelPlaybackSettings settings) =>
        settings.LoopBackground || settings.Display == BackgroundDisplay.Tiled;

    private bool _decorationFramePrepared;

    private ImageDecorationRenderer? PrepareDecorationFrame(bool prefetchUpcoming = true)
    {
        if (_imageDecorations is not { Items.Count: > 0 } decorations ||
            !ShowDecorations && decorations.FreeRoam is null || _decorationShaderFailed)
            return null;
        try
        {
            if (DecorationShader() is { } sprites)
            {
                _decorationParentStates.Clear();
                sprites.Prepare(decorations, _playTime, _camera, TileSpacing,
                    AuthoredZoom(_camera.ViewportHeight, _settings.CameraZoom ?? 100f), DecorationFloor, DecorationPlanet,
                    CollectDecorationQuads, DecorationFloorOpacity, ShowDecorations ? _visualSettings.VisibleDecorations : DecorationKinds.None,
                    ReadTrackVolume, ForceFloorIconOutlines, _runtimeTrackActive, _sceneRenderView, prefetchUpcoming,
                    planetTrailLifetime: _trail.ActiveLifetime, planetPlaybackRate: _pitch,
                    timedPlanetTrail: _trail.UseTimedEmission);
                return sprites;
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            _decorationShaderFailed = true;
            _warnings.Add($"装饰着色器不可用：{error.Message}");
        }
        return null;
    }

    private ImageDecorationRenderer? PrepareAndDrawBackDecorations(DecorationOutlineCapture? outlines)
    {
        var sprites = _decorationFramePrepared ? _decorationRenderer : PrepareDecorationFrame();
        if (sprites is null)
            return null;
        DrawDecorations(background: true, outlines);
        return sprites.SyncedCount > 0 ? sprites : null;
    }

    private ImageDecorationRenderer? DecorationShader()
    {
        if (_decorationShaderFailed)
            return null;
        try
        {
            return _decorationRenderer ??= new ImageDecorationRenderer(_officialRenderer);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
        {
            _decorationShaderFailed = true;
            _warnings.Add($"精灵着色器不可用：{error.Message}");
            return null;
        }
    }

    private void DrawFlash(bool foreground)
    {
        if (_visualSettings.ScreenFlash && _backdrop?.FlashAt(_playTime, foreground) is { W: > 0f } tint &&
            _background is { } background && DecorationShader() is { } sprites)
        {
            background.Flash(sprites, tint);
            DrawCalls++;
        }
    }

    private void DrawDecorations(bool background, DecorationOutlineCapture? outlines)
    {
        DrawCalls += _decorationRenderer!.Draw(_imageDecorations!, background, _camera, outlines);
    }

    internal readonly record struct PresentedDecorationOutline(int Index, DecorationKinds Kind, ReadOnlyMemory<Vector2> NormalizedPoints,
        string? Image = null, float Opacity = 0f);
    internal Predicate<DecorationKinds>? EditorDecorationOutlineFilter { get; set; }
    internal void RefreshHeldFrameForEditorOverlay() => _heldCameraFrame?.Reset();
    private DecorationOutlineCapture? _decorationOutlineCapture;
    internal IReadOnlyList<PresentedDecorationOutline> PresentedDecorationOutlines =>
        _decorationOutlineCapture is { } capture ? capture.Presented : [];

    public bool CollectDecorationQuads { get; set; }

    private bool CanReadDecorationQuads => CollectDecorationQuads && ShowDecorations && !_decorationShaderFailed &&
        !_preparingLevelEffects && (_lastFrameRenderedScene || !_cameraRenderDisabled || _cameraFree);

    internal IEnumerable<int> VisibleDecorationIndices => CanReadDecorationQuads && _decorationRenderer is { } renderer
        ? renderer.VisibleEditorDecorations : [];

    public bool TryGetDecorationQuad(int index, Span<Vector2> pixels)
    {
        if (pixels.Length < 4 || !CanReadDecorationQuads ||
            _decorationRenderer is not { } renderer || !renderer.TryGetEditorQuad(index, out Matrix4 clip))
            return false;
        return Project(-0.5f, -0.5f, out pixels[0]) && Project(0.5f, -0.5f, out pixels[1]) &&
            Project(0.5f, 0.5f, out pixels[2]) && Project(-0.5f, 0.5f, out pixels[3]);

        bool Project(float x, float y, out Vector2 point)
        {
            float clipX = x * clip.Row0.X + y * clip.Row1.X + clip.Row3.X;
            float clipY = x * clip.Row0.Y + y * clip.Row1.Y + clip.Row3.Y;
            float w = x * clip.Row0.W + y * clip.Row1.W + clip.Row3.W;
            point = w > 0 ? new((1 + clipX / w) * _camera.ViewportWidth * 0.5f,
                (1 - clipY / w) * _camera.ViewportHeight * 0.5f) : default;
            return w > 0;
        }
    }

    internal (Vector2 Center, Vector2 Scale, float Rotation) DecorationFloor(int index, bool dynamic)
    {
        if (_floors.Count == 0)
            return (Vector2.Zero, Vector2.One, 0f);
        index = Math.Clamp(index, 0, _floors.Count - 1);
        var position = _floors[index].position;
        var baseline = _runtimeTrackActive && _trackRuntime is { } runtime ? runtime.Baseline : _trackStates;
        var transform = dynamic ? DecorationParentState(index).Transform : baseline[index].Transform;
        return (new Vector2(position.X, position.Y) + transform.Offset, transform.Scale, transform.Rotation);
    }

    private PlanetTrackFloor PlanetRoles(int floor) => ManualAttemptActive && _imageDecorations?.FreeRoam is { } roam
        ? roam.Roles(_planetTrack[floor]) : _planetTrack[floor];

    internal Vector2 DecorationPlanet(string planet)
    {
        if ((uint)_currentIndex >= (uint)_planetTrack.Length)
            return Vector2.Zero;
        int id = planet == "RedPlanet" ? 1 : planet == "GreenPlanet" ? 2 : 0;
        var track = PlanetRoles(_currentIndex);
        if (id == track.Pivot)
            return _planetCenter;
        if (id == track.Orbit)
            return _secondaryCenter;
        return track.Count == 3 && id == track.Third ? _thirdCenter : Vector2.Zero;
    }

    private float DecorationFloorOpacity(int index)
    {
        if (_floors.Count == 0)
            return 1f;
        index = Math.Clamp(index, 0, _floors.Count - 1);
        return DecorationParentState(index).Opacity;
    }

    private (FloorRenderTransform Transform, float Opacity) DecorationParentState(int index)
    {
        if (_runtimeTrackActive && _trackRuntime is { } runtime)
        {
            if (!_decorationParentStates.TryGetValue(index, out var state))
            {
                state = runtime.TransformAt(index, _playTime, _hidePassedFloors);
                _decorationParentStates.Add(index, state);
            }
            return state;
        }
        var preview = _trackStates[index];
        return (preview.Transform, preview.Hidden ? 0f : preview.Opacity);
    }

    private static Vector4 PlanetTint(int id) => PlanetTint(id, new(1f, 0f, 0f, 1f), new(0f, 0f, 1f, 1f));

    private Vector4 PlanetBodyTint(int id) => PlanetTint(id, _firePlanetTint, _icePlanetTint);

    private static Vector4 PlanetTint(int id, Vector4 fire, Vector4 ice) => id switch
    {
        1 => fire,
        2 => (fire + ice) * .5f,
        _ => ice,
    };

    // The quad matches the game's planet scale; the shader maps the sphere's rect inside the
    // frame cell onto it, so the quad size is the sphere's diameter.
    private const float PlanetDiameter = SpriteRenderer.PlanetDiameter;

    private void DrawPlanets(in Matrix4 viewProjection, bool showTrail = true)
    {
        PlanetTrackFloor track = PlanetRoles(_currentIndex);
        Vector4 primary = PlanetBodyTint(track.Pivot);
        Vector4 onOrbit = PlanetBodyTint(track.Orbit);
        float pivotScale = _sceneEffects?.PlanetScale(track.Pivot, _playTime) ?? 1f;
        float orbitScale = _sceneEffects?.PlanetScale(track.Orbit, _playTime) ?? 1f;
        float thirdScale = track.Count == 3 ? _sceneEffects?.PlanetScale(track.Third, _playTime) ?? 1f : 1f;
        if (Environment.GetEnvironmentVariable("SHARPFAI_DEBUG_PLANET") is not null)
            Console.WriteLine($"DBG planets t={_playTime:F3} floor={_currentIndex} pivot={track.Pivot}:{pivotScale} orbit={track.Orbit}:{orbitScale} c={_planetCenter} o={_secondaryCenter}");

        if (_spriteRenderer is null)
        {
            float fallbackRadius = PlanetDiameter * .5f;
            _circleRenderer!.Draw(viewProjection, _secondaryCenter, fallbackRadius * orbitScale, onOrbit);
            _circleRenderer.Draw(viewProjection, _planetCenter, fallbackRadius * pivotScale, primary);
            if (track.Count == 3)
            {
                _circleRenderer.Draw(viewProjection, _thirdCenter, fallbackRadius * thirdScale, PlanetBodyTint(track.Third));
            }
            DrawCalls += track.Count;
            return;
        }

        SpriteRenderer sprites = _spriteRenderer;

        // Track each planet rather than its pivot/orbit role so tile handoffs preserve its path.
        // PlanetTrail samples by time for the original particles or by arc length for the smooth mode.
        //
        // 拖尾只在时间前进时记录：重复渲染同一时刻（暂停、或导出时 UI 那一帧）不该产生新点，
        // 否则同一位置会堆出重复采样，并在换砖处画出虚假的转折。
        // Record only when time advances: re-rendering the same instant (paused, or the UI frame during
        // an interactive export) must not add points, or duplicates pile up and fake corners appear at
        // tile changes.
        if (showTrail && _trail.ActiveLifetime > 0 && _playTime > _previousPlayTime)
        {
            if (!_offlineSubSample)
            {
                if (ManualAttemptActive)
                    RecordTrailPose(_currentIndex, _planetCenter, _secondaryCenter, _thirdCenter, _playTime,
                        ref _previousCurrentIndex, preserveHistory: false);
                else
                    UpdateAutomaticTrail(_playTime, rebuildHistory: false);
            }
            _previousCurrentIndex = _currentIndex;
            _previousPlayTime = _playTime;
        }

        ReadOnlySpan<PlanetTrail.Sample> samples = showTrail && _trail.ActiveLifetime > 0
            ? _trail.Build(TrailTime(_playTime), (_sceneRenderView?.Coverage ?? FloorRegion.FromView(_camera)).Expand(Vector2.One)) : [];

        if (!samples.IsEmpty)
        {
            if (_trailParticles.Length < samples.Length)
            {
                _trailParticles = new SpriteRenderer.ParticleInstance[Math.Max(samples.Length, _trailParticles.Length * 2)];
            }
            for (int i = 0; i < samples.Length; i++)
            {
                ref readonly PlanetTrail.Sample sample = ref samples[i];
                _trailParticles[i] = new SpriteRenderer.ParticleInstance
                {
                    Center = sample.Center,
                    HalfSize = new Vector2(sample.Size * .5f),
                    Tint = sample.Tint,
                };
            }

            sprites.DrawParticleInstances(viewProjection, _trailParticles.AsSpan(0, samples.Length), _sceneRenderView);
            DrawCalls += 1;
        }

        // The planets themselves
        int frame = SpriteRenderer.PlanetFrameAt(_playTime, _pitch);

        // The quad matches the game's planet scale; the shader maps the sphere's rect inside the
        // frame cell onto it, so the quad size is the sphere's diameter.
        Vector2 halfSize = new(PlanetDiameter * 0.5f);

        Span<SpriteRenderer.Planet> planets = stackalloc SpriteRenderer.Planet[track.Count];
        planets[0] = new SpriteRenderer.Planet
        {
            Center = _secondaryCenter,
            HalfSize = halfSize * orbitScale,
            Rotation = RotationRadians(_rotationAngle),
            Tint = onOrbit,
            Frame = frame,
        };
        planets[1] = new SpriteRenderer.Planet
        {
            Center = _planetCenter,
            HalfSize = halfSize * pivotScale,
            Rotation = RotationRadians(_rotationAngle),
            Tint = primary,
            Frame = frame,
        };
        if (track.Count == 3)
        {
            planets[2] = planets[0];
            planets[2].Center = _thirdCenter;
            planets[2].HalfSize = halfSize * thirdScale;
            planets[2].Tint = PlanetBodyTint(track.Third);
        }

        sprites.DrawPlanets(viewProjection, planets, _sceneRenderView);
        DrawCalls += 1;
    }

    /// <summary>
    /// 退出离线模式：恢复实时预览的拖尾记录方式并清空历史。
    /// Leave offline mode: restore real-time trail recording and clear the history.
    /// </summary>
    public void EndOfflineRender()
    {
        if (_offlineSubSample)
        {
            SetRuntimeTrackMode(_runtimeTrackBeforeOffline);
            _floorVisualTime = double.NaN;
            ResetDecorationTriggers();
        }

        _offlineSubSample = false;
        _heldCameraFrame?.Reset();
        ResetTrail();
    }

    internal void RestorePreviewAfterOfflineRender(double time)
    {
        _playTime = time;
        EndOfflineRender();
        _cameraSnap = true;
        _audioNeedsResync = true;
        ApplyTimeline(automaticConditions: true);
    }

    /// <summary>Degrees to radians.</summary>
    private static float RotationRadians(float degrees) => degrees * MathF.PI / 180f;

    /// <summary>Seconds the internal clock has been running.</summary>
    public double ElapsedSeconds => _clock.Elapsed.TotalSeconds;
}
