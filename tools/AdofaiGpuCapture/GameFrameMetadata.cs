using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AdofaiGpuCapture;

internal static class GameFrameMetadata
{
    [Serializable]
    internal sealed class Snapshot
    {
        public int schemaVersion = 1;
        public int frame;
        public double unscaledSeconds;
        public string gameVersion = "";
        public string unityVersion = "";
        public string scene = "";
        public LevelState? level;
        public AudioState? audio;
        public FloorState? floor;
        public GraphicsState graphics = new();
        public CameraState[] cameras = Array.Empty<CameraState>();
    }

    [Serializable]
    internal sealed class LevelState
    {
        public string path = "";
        public string name = "";
        public string song = "";
        public string artist = "";
        public string author = "";
        public int chartVersion;
        public int chartPitchPercent;
        public int chartOffsetMilliseconds;
        public bool editor;
        public string controllerState = "";
        public bool paused;
    }

    [Serializable]
    internal sealed class AudioState
    {
        public bool started;
        public bool playing;
        public string clip = "";
        public int timeSamples = -1;
        public int frequency;
        public double songSeconds = -1;
        public double mapInputSeconds;
        public double mapVisualSeconds;
        public double dspTime;
        public double dspTimeSong;
        public float pitch;
        public float bpm;
        public double offsetSeconds;
    }

    [Serializable]
    internal sealed class FloorState
    {
        public int sequence;
        public int highestSequence;
        public int count;
        public bool hasEntry;
        public double entrySeconds;
        public double pitchAdjustedEntrySeconds;
        public float speed;
        public Vector3 position;
    }

    [Serializable]
    internal sealed class GraphicsState
    {
        public int width;
        public int height;
        public bool fullscreen;
        public string colorSpace = "";
        public string device = "";
        public string api = "";
        public string apiVersion = "";
        public int antiAliasing;
        public int vSyncCount;
        public int targetFrameRate;
        public bool usesReversedZBuffer;
    }

    [Serializable]
    internal sealed class CameraState
    {
        public int instanceId;
        public string name = "";
        public string path = "";
        public string tag = "";
        public float depth;
        public int targetDisplay;
        public int pixelWidth;
        public int pixelHeight;
        public Rect pixelRect;
        public bool orthographic;
        public float orthographicSize;
        public float fieldOfView;
        public float nearClip;
        public float farClip;
        public Vector3 position;
        public Quaternion rotation;
        public float[] viewMatrix = Array.Empty<float>();
        public float[] projectionMatrix = Array.Empty<float>();
        public int cullingMask;
        public string cameraType = "";
        public string clearFlags = "";
        public Color backgroundColor;
        public string renderingPath = "";
        public string depthTextureMode = "";
        public bool allowHdr;
        public bool allowMsaa;
        public TargetState? target;
        public CameraComponent[] components = Array.Empty<CameraComponent>();
    }

    [Serializable]
    internal sealed class TargetState
    {
        public string name = "";
        public int width;
        public int height;
        public string format = "";
        public int antiAliasing;
        public bool sRgb;
    }

    [Serializable]
    internal sealed class CameraComponent
    {
        public string type = "";
        public bool imageEffect;
        public string gameFilter = "";
        public Parameter[] parameters = Array.Empty<Parameter>();
    }

    [Serializable]
    internal sealed class Parameter
    {
        public string name = "";
        public string value = "";
    }

    private sealed class ComponentLayout
    {
        internal bool ImageEffect;
        internal FieldInfo[] Fields = Array.Empty<FieldInfo>();
    }

    private static readonly Dictionary<Type, ComponentLayout> ComponentLayouts = new();

    internal static Camera[] GetActiveCameras() => Camera.allCameras;

    internal static string ToJson(Snapshot snapshot) =>
        JsonConvert.SerializeObject(snapshot, Formatting.Indented, new UnityValueConverter());

    private sealed class UnityValueConverter : JsonConverter
    {
        public override bool CanConvert(Type type) =>
            type == typeof(Vector3) || type == typeof(Quaternion) || type == typeof(Color) || type == typeof(Rect);

        public override bool CanRead => false;

        public override object ReadJson(JsonReader reader, Type type, object? existingValue, JsonSerializer serializer) =>
            throw new NotSupportedException();

        public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
        {
            object? fields = value switch
            {
                Vector3 v => new { v.x, v.y, v.z },
                Quaternion q => new { q.x, q.y, q.z, q.w },
                Color c => new { c.r, c.g, c.b, c.a },
                Rect r => new { r.x, r.y, r.width, r.height },
                _ => null
            };
            serializer.Serialize(writer, fields);
        }
    }

    internal static bool TryGetSongTime(out double seconds)
    {
        seconds = 0;
        var controller = scrController.instance;
        if (controller == null || controller.paused || controller.state != States.PlayerControl ||
            ADOBase.isLevelSelect)
            return false;

        var conductor = scrConductor.instance;
        if (conductor == null || !conductor.hasSongStarted)
            return false;

        var song = conductor.song;
        if (song == null || !song.isPlaying)
            return false;

        var clip = song.clip;
        if (clip == null || clip.frequency <= 0)
            return false;

        int samples = song.timeSamples;
        if (samples < 0)
            return false;

        seconds = (double)samples / clip.frequency;
        return true;
    }

    internal static Snapshot Capture(Camera[]? cameras = null)
    {
        var controller = scrController.instance;
        var conductor = scrConductor.instance;
        var snapshot = new Snapshot
        {
            frame = Time.frameCount,
            unscaledSeconds = Time.unscaledTimeAsDouble,
            gameVersion = Application.version,
            unityVersion = Application.unityVersion,
            scene = SceneManager.GetActiveScene().name,
            level = ReadLevel(controller),
            audio = conductor != null ? ReadAudio(conductor) : null,
            floor = controller != null ? ReadFloor(controller) : null,
            graphics = new GraphicsState
            {
                width = Screen.width,
                height = Screen.height,
                fullscreen = Screen.fullScreen,
                colorSpace = QualitySettings.activeColorSpace.ToString(),
                device = SystemInfo.graphicsDeviceName,
                api = SystemInfo.graphicsDeviceType.ToString(),
                apiVersion = SystemInfo.graphicsDeviceVersion,
                antiAliasing = QualitySettings.antiAliasing,
                vSyncCount = QualitySettings.vSyncCount,
                targetFrameRate = Application.targetFrameRate,
                usesReversedZBuffer = SystemInfo.usesReversedZBuffer,
            },
        };

        var filters = new Dictionary<int, string>();
        var vfx = scrVfxPlus.instance;
        if (vfx != null)
            foreach (var pair in vfx.filterToComp)
                if (pair.Value != null)
                    filters[pair.Value.GetInstanceID()] = pair.Key.ToString();

        var cameraStates = new List<CameraState>();
        foreach (var camera in cameras ?? GetActiveCameras())
            if (camera != null)
                cameraStates.Add(ReadCamera(camera, filters));
        snapshot.cameras = cameraStates.ToArray();
        return snapshot;
    }

    private static LevelState? ReadLevel(scrController? controller)
    {
        var custom = scnGame.instance;
        if (controller == null && custom == null)
            return null;

        var data = custom != null ? custom.levelData : null;
        return new LevelState
        {
            path = custom != null ? custom.levelPath ?? "" : "",
            name = GCS.internalLevelName ?? (controller != null ? controller.levelName ?? "" : ""),
            song = data?.levelSettings != null ? data.song ?? "" : "",
            artist = data?.levelSettings != null ? data.artist ?? "" : "",
            author = data?.levelSettings != null ? data.author ?? "" : "",
            chartVersion = data?.version ?? 0,
            chartPitchPercent = data?.songSettings != null ? data.pitch : 0,
            chartOffsetMilliseconds = data?.songSettings != null ? data.offset : 0,
            editor = ADOBase.isLevelEditor,
            controllerState = controller != null ? controller.state.ToString() : "",
            paused = controller != null && controller.paused,
        };
    }

    private static AudioState ReadAudio(scrConductor conductor)
    {
        var song = conductor.song;
        var clip = song != null ? song.clip : null;
        int samples = clip != null ? song!.timeSamples : -1;
        int frequency = clip != null ? clip.frequency : 0;
        return new AudioState
        {
            started = conductor.hasSongStarted,
            playing = song != null && song.isPlaying,
            clip = clip != null ? clip.name : "",
            timeSamples = samples,
            frequency = frequency,
            songSeconds = frequency > 0 && samples >= 0 ? (double)samples / frequency : -1,
            mapInputSeconds = conductor.songposition_minusi,
            mapVisualSeconds = conductor.songposition_minusv,
            dspTime = conductor.dspTime,
            dspTimeSong = conductor.dspTimeSong,
            pitch = song != null ? song.pitch : 0,
            bpm = conductor.bpm,
            offsetSeconds = conductor.addoffset,
        };
    }

    private static FloorState ReadFloor(scrController controller)
    {
        int sequence = controller.currentSeqID;
        var maker = scrLevelMaker.instance;
        var floors = maker != null ? maker.listFloors : null;
        var floor = floors != null && sequence >= 0 && sequence < floors.Count ? floors[sequence] : null;
        return new FloorState
        {
            sequence = sequence,
            highestSequence = controller.currentFloorID,
            count = floors?.Count ?? 0,
            hasEntry = floor != null,
            entrySeconds = floor != null ? floor.entryTime : 0,
            pitchAdjustedEntrySeconds = floor != null ? floor.entryTimePitchAdj : 0,
            speed = floor != null ? floor.speed : 0,
            position = floor != null ? floor.transform.position : default,
        };
    }

    private static CameraState ReadCamera(Camera camera, Dictionary<int, string> filters)
    {
        var components = new List<CameraComponent>();
        foreach (var behaviour in camera.GetComponents<MonoBehaviour>())
        {
            if (behaviour == null || !behaviour.isActiveAndEnabled || behaviour.GetType().Assembly == typeof(GameFrameMetadata).Assembly)
                continue;
            Type type = behaviour.GetType();
            ComponentLayout layout = GetLayout(type);
            filters.TryGetValue(behaviour.GetInstanceID(), out string gameFilter);
            var parameters = new List<Parameter>();
            if (layout.ImageEffect || gameFilter != null)
            {
                foreach (var field in layout.Fields)
                    if (Format(field.GetValue(behaviour)) is { } value)
                        parameters.Add(new Parameter { name = field.Name, value = value });
            }
            components.Add(new CameraComponent
            {
                type = type.FullName ?? type.Name,
                imageEffect = layout.ImageEffect,
                gameFilter = gameFilter ?? "",
                parameters = parameters.ToArray(),
            });
        }

        var target = camera.targetTexture;
        return new CameraState
        {
            instanceId = camera.GetInstanceID(),
            name = camera.name,
            path = HierarchyPath(camera.transform),
            tag = camera.tag,
            depth = camera.depth,
            targetDisplay = camera.targetDisplay,
            pixelWidth = camera.pixelWidth,
            pixelHeight = camera.pixelHeight,
            pixelRect = camera.pixelRect,
            orthographic = camera.orthographic,
            orthographicSize = camera.orthographicSize,
            fieldOfView = camera.fieldOfView,
            nearClip = camera.nearClipPlane,
            farClip = camera.farClipPlane,
            position = camera.transform.position,
            rotation = camera.transform.rotation,
            viewMatrix = MatrixRows(camera.worldToCameraMatrix),
            projectionMatrix = MatrixRows(camera.projectionMatrix),
            cullingMask = camera.cullingMask,
            cameraType = camera.cameraType.ToString(),
            clearFlags = camera.clearFlags.ToString(),
            backgroundColor = camera.backgroundColor,
            renderingPath = camera.actualRenderingPath.ToString(),
            depthTextureMode = camera.depthTextureMode.ToString(),
            allowHdr = camera.allowHDR,
            allowMsaa = camera.allowMSAA,
            target = target != null ? new TargetState
            {
                name = target.name,
                width = target.width,
                height = target.height,
                format = target.graphicsFormat.ToString(),
                antiAliasing = target.antiAliasing,
                sRgb = target.sRGB,
            } : null,
            components = components.ToArray(),
        };
    }

    private static ComponentLayout GetLayout(Type type)
    {
        if (ComponentLayouts.TryGetValue(type, out var layout))
            return layout;

        bool hasRenderCallback = false;
        const BindingFlags methodFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        for (Type? parent = type; parent != null && parent != typeof(MonoBehaviour); parent = parent.BaseType)
        {
            if (parent.GetMethod("OnRenderImage", methodFlags, null,
                new[] { typeof(RenderTexture), typeof(RenderTexture) }, null) == null)
                continue;
            hasRenderCallback = true;
            break;
        }
        layout = new ComponentLayout
        {
            ImageEffect = hasRenderCallback,
            Fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public),
        };
        ComponentLayouts.Add(type, layout);
        return layout;
    }

    private static string? Format(object? value)
    {
        switch (value)
        {
            case string text: return text;
            case bool flag: return flag ? "true" : "false";
            case Enum named: return named.ToString();
            case float number: return number.ToString("R", CultureInfo.InvariantCulture);
            case double number: return number.ToString("R", CultureInfo.InvariantCulture);
            case byte or sbyte or short or ushort or int or uint or long or ulong:
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            case Vector2 v: return Components(v.x, v.y);
            case Vector3 v: return Components(v.x, v.y, v.z);
            case Vector4 v: return Components(v.x, v.y, v.z, v.w);
            case Color color: return Components(color.r, color.g, color.b, color.a);
            case Shader shader when shader != null: return shader.name;
            case Texture texture when texture != null: return texture.name;
            default: return null;
        }
    }

    private static string Components(params float[] values) =>
        string.Join(",", Array.ConvertAll(values, value => value.ToString("R", CultureInfo.InvariantCulture)));

    private static string HierarchyPath(Transform transform)
    {
        var names = new List<string>();
        for (var current = transform; current != null; current = current.parent)
            names.Add(current.name);
        names.Reverse();
        return string.Join("/", names);
    }

    private static float[] MatrixRows(Matrix4x4 matrix)
    {
        var values = new float[16];
        for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++)
                values[row * 4 + column] = matrix[row, column];
        return values;
    }
}
