using System;
using OpenTK.Graphics.OpenGL4;

namespace SharpFAI.Editor.Diagnostics;

// Use and dispose on the editor GL thread with the same context current.
internal sealed class EditorGpuTiming : IDisposable
{
    private const int SlotCount = 4;

    private readonly (uint Begin, uint End)[] _slots = new (uint, uint)[SlotCount];
    private int _head;
    private int _pendingCount;
    private int _discardCount;
    private bool _frameOpen;
    private bool _hasQueryBuffer;
    private bool _disposed;

    public double? Milliseconds { get; private set; }
    public string? RendererName { get; private set; }
    public bool? IsSupported { get; private set; }

    public void BeginFrame()
    {
        if (_disposed || _frameOpen)
            return;

        if (IsSupported is null)
            Initialize();
        if (IsSupported != true)
            return;

        PollResults();
        if (_pendingCount == SlotCount)
            return;

        GL.QueryCounter(_slots[Tail].Begin, QueryCounterTarget.Timestamp);
        _frameOpen = true;
    }

    public void EndFrame()
    {
        if (!_frameOpen)
            return;

        GL.QueryCounter(_slots[Tail].End, QueryCounterTarget.Timestamp);
        _pendingCount++;
        _frameOpen = false;
    }

    // No GL calls: clear the display and let outstanding pairs retire on a later BeginFrame.
    public void Suspend()
    {
        Milliseconds = null;
        _discardCount = _pendingCount;
        _frameOpen = false;
    }

    private int Tail => (_head + _pendingCount) % SlotCount;

    private void Initialize()
    {
        RendererName = GL.GetString(StringName.Renderer);
        GL.GetQuery(QueryTarget.Timestamp, GetQueryParam.QueryCounterBits, out int bits);
        if (bits <= 0)
        {
            IsSupported = false;
            return;
        }

        _hasQueryBuffer = HasQueryBuffer();
        for (int i = 0; i < SlotCount; i++)
        {
            uint begin = unchecked((uint)GL.GenQuery());
            uint end = unchecked((uint)GL.GenQuery());
            _slots[i] = (begin, end);
            if (begin == 0 || end == 0)
            {
                ReleaseQueries();
                IsSupported = false;
                return;
            }
        }

        IsSupported = true;
    }

    private static bool HasQueryBuffer()
    {
        int major = GL.GetInteger(GetPName.MajorVersion);
        int minor = GL.GetInteger(GetPName.MinorVersion);
        if (major > 4 || (major == 4 && minor >= 4))
            return true;

        int count = GL.GetInteger(GetPName.NumExtensions);
        for (int i = 0; i < count; i++)
        {
            if (GL.GetString(StringNameIndexed.Extensions, i) is "GL_ARB_query_buffer_object" or "GL_AMD_query_buffer_object")
                return true;
        }

        return false;
    }

    private void PollResults()
    {
        // A bound query buffer makes glGetQueryObject interpret the host pointer as an offset.
        if (_pendingCount == 0 ||
            (_hasQueryBuffer && GL.GetInteger((GetPName)ArbQueryBufferObject.QueryBufferBinding) != 0))
            return;

        while (_pendingCount > 0)
        {
            var (begin, end) = _slots[_head];
            // Availability of the end timestamp guarantees the earlier timestamp is ready too.
            GL.GetQueryObject(end, GetQueryObjectParam.QueryResultAvailable, out int available);
            if (available == 0)
                break;

            if (_discardCount > 0)
            {
                _discardCount--;
            }
            else
            {
                GL.GetQueryObject(begin, GetQueryObjectParam.QueryResult, out ulong start);
                GL.GetQueryObject(end, GetQueryObjectParam.QueryResult, out ulong finish);
                if (finish >= start)
                    Milliseconds = (finish - start) / 1_000_000.0;
            }

            _head = (_head + 1) % SlotCount;
            _pendingCount--;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        ReleaseQueries();
        _pendingCount = 0;
        Suspend();
        _disposed = true;
    }

    private void ReleaseQueries()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            var (begin, end) = _slots[i];
            if (begin != 0)
                GL.DeleteQuery(begin);
            if (end != 0)
                GL.DeleteQuery(end);
            _slots[i] = default;
        }
    }
}
