using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;
using UnityModManagerNet;
using Object = UnityEngine.Object;

namespace AdofaiGpuCapture;

public static class Main
{
    private static CaptureDriver? driver;
    private static Harmony? harmony;

    public static bool Load(UnityModManager.ModEntry entry)
    {
        entry.OnToggle = (_, enabled) =>
        {
            if (enabled && !driver)
            {
                var owner = new GameObject(entry.Info.Id);
                Object.DontDestroyOnLoad(owner);
                driver = owner.AddComponent<CaptureDriver>();
                driver.Initialize(entry);
            }
            else if (!enabled && driver)
            {
                driver!.Shutdown();
                Object.Destroy(driver.gameObject);
                driver = null;
            }
            return true;
        };
        entry.OnGUI = _ => driver?.DrawGui();
        entry.OnUnload = _ =>
        {
            harmony?.UnpatchAll(entry.Info.Id);
            harmony = null;
            return true;
        };
        return true;
    }

    internal static void InstallPasses(UnityModManager.ModEntry entry)
    {
        if (harmony != null)
            return;

        var owner = new Harmony(entry.Info.Id);
        try
        {
            CameraPassCapture.Install(owner, entry.Logger.Log);
            harmony = owner;
        }
        catch
        {
            owner.UnpatchAll(entry.Info.Id);
            throw;
        }
    }

    internal static bool CapturePassesThisFrame => driver?.CapturePassesThisFrame == true;

    internal static bool TryReadTexture(string label, RenderTexture source) =>
        driver?.TryReadTexture(label, source) == true;
}

internal sealed class CaptureDriver : MonoBehaviour
{
    private const int MaxPassImages = 24;
    private const long MaxPassPixels = 40_000_000;
    private UnityModManager.ModEntry entry = null!;
    private string requestPath = "";
    private string outputRoot = "";
    private string status = "F9: GPU frame / Shift+F9: include camera passes";
    private string songTimeText = "";
    private bool includePasses;
    private bool includeRenderDoc;
    private Request? queued;
    private Capture? active;
    private float nextRequestPoll;

    [Serializable]
    private sealed class Request
    {
        public double songSeconds = -1;
        public bool passes = false;
        public bool renderDoc = false;
    }

    [Serializable]
    private sealed class ImageResult
    {
        public string label = "";
        public string file = "";
        public int width;
        public int height;
        public string graphicsFormat = "";
        public int msaa;
        public bool srgb;
    }

    [Serializable]
    private sealed class Manifest
    {
        public int schemaVersion = 1;
        public int unityFrame;
        public string utc = "";
        public double requestedSongSeconds;
        public bool passesRequested;
        public bool renderDocRequested;
        public int renderDocTriggerUnityFrame = -1;
        public string renderDocFile = "";
        public List<ImageResult> images = new();
        public List<string> notes = new();
    }

    private sealed class Capture
    {
        public readonly Manifest Manifest = new();
        public readonly string Directory;
        public int UnityFrame;
        public long PassPixels;
        public int PassAttempts;
        public bool PassLimitReached;
        public RenderDocCapture? RenderDoc;
        public uint InitialRenderDocCount;
        public bool SidecarsWritten;

        public Capture(string directory, int unityFrame)
        {
            Directory = directory;
            UnityFrame = unityFrame;
        }
    }

    internal void Initialize(UnityModManager.ModEntry mod)
    {
        entry = mod;
        requestPath = Path.Combine(mod.Path, "capture-request.json");
        outputRoot = Path.Combine(mod.Path, "Captures");
        StartCoroutine(AtEndOfFrame());
        entry.Logger.Log(status);
    }

    internal void Shutdown()
    {
        StopAllCoroutines();
        if (active != null)
        {
            active.Manifest.notes.Add("Mod disabled before the capture could finish.");
            Complete(active);
        }
        queued = null;
        enabled = false;
    }

    internal bool CapturePassesThisFrame =>
        active is { Manifest.passesRequested: true } capture && capture.UnityFrame == Time.frameCount;

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.F9))
        {
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            Queue(new Request { passes = shift || includePasses, renderDoc = includeRenderDoc });
        }

        if (queued != null || active != null || Time.realtimeSinceStartup < nextRequestPoll)
            return;
        nextRequestPoll = Time.realtimeSinceStartup + 0.25f;
        if (!File.Exists(requestPath))
            return;

        try
        {
            var fileInfo = new FileInfo(requestPath);
            if (fileInfo.Length > 4096)
                throw new InvalidDataException("Capture request exceeds 4096 bytes.");
            var json = File.ReadAllText(requestPath).Trim();
            var request = new Request();
            JsonUtility.FromJsonOverwrite(json, request);
            File.Delete(requestPath);
            Queue(request);
        }
        catch (IOException ex)
        {
            status = "Could not read request: " + ex.Message;
        }
        catch (Exception ex)
        {
            status = "Invalid capture request: " + ex.Message;
            nextRequestPoll = Time.realtimeSinceStartup + 5f;
            entry.Logger.Log(status);
        }
    }

    private void Queue(Request request)
    {
        if (active != null || queued != null)
        {
            status = "Capture already armed. Cancel a pending request in UMM.";
            return;
        }
        if (double.IsNaN(request.songSeconds) || double.IsInfinity(request.songSeconds) ||
            (request.songSeconds < 0 && request.songSeconds != -1))
        {
            status = "Expected songSeconds >= 0, or -1 for the next frame.";
            entry.Logger.Log(status);
            return;
        }

        queued = request;
        status = request.songSeconds < 0
            ? "Capture armed."
            : "Waiting for song time " + request.songSeconds.ToString("0.000", CultureInfo.InvariantCulture) + " s.";
        entry.Logger.Log(status);
    }

    internal void DrawGui()
    {
        GUILayout.Label(status);
        GUILayout.Label(outputRoot);
        includePasses = GUILayout.Toggle(includePasses, "Include camera effect inputs and outputs");
        includeRenderDoc = GUILayout.Toggle(includeRenderDoc, "Record a RenderDoc capture (launch game through RenderDoc)");
        if (GUILayout.Button("Capture next frame"))
            Queue(new Request { passes = includePasses, renderDoc = includeRenderDoc });

        GUILayout.BeginHorizontal();
        GUILayout.Label("Song seconds", GUILayout.Width(110));
        songTimeText = GUILayout.TextField(songTimeText, 24, GUILayout.Width(100));
        if (GUILayout.Button("Arm capture"))
        {
            if (double.TryParse(songTimeText, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
                Queue(new Request { songSeconds = seconds, passes = includePasses, renderDoc = includeRenderDoc });
            else
                status = "Enter a nonnegative time in seconds, for example 82.0.";
        }
        GUILayout.EndHorizontal();

        if (queued != null && GUILayout.Button("Cancel pending capture"))
        {
            queued = null;
            status = "Capture cancelled.";
        }
    }

    private void LateUpdate()
    {
        if (queued is not { } request || active != null)
            return;
        if (request.songSeconds >= 0 &&
            (!GameFrameMetadata.TryGetSongTime(out var songTime) || songTime < request.songSeconds))
            return;

        queued = null;
        try
        {
            var utc = DateTime.UtcNow;
            var directory = Path.Combine(outputRoot,
                utc.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-f" + Time.frameCount);
            Directory.CreateDirectory(directory);
            var capture = new Capture(directory, Time.frameCount);
            capture.Manifest.utc = utc.ToString("O", CultureInfo.InvariantCulture);
            capture.Manifest.requestedSongSeconds = request.songSeconds;
            capture.Manifest.passesRequested = request.passes;
            capture.Manifest.renderDocRequested = request.renderDoc;
            if (request.passes)
            {
                try
                {
                    Main.InstallPasses(entry);
                }
                catch (Exception ex)
                {
                    capture.Manifest.passesRequested = false;
                    capture.Manifest.notes.Add("Camera pass hooks could not start: " + ex.Message);
                }
            }
            if (request.renderDoc)
            {
                capture.RenderDoc = RenderDocCapture.TryCreate(out var error);
                if (capture.RenderDoc == null)
                    capture.Manifest.notes.Add(error ?? "RenderDoc unavailable.");
            }
            active = capture;
        }
        catch (Exception ex)
        {
            status = "Could not start capture: " + ex.Message;
            entry.Logger.Log(status);
        }
    }

    private IEnumerator AtEndOfFrame()
    {
        var wait = new WaitForEndOfFrame();
        while (true)
        {
            yield return wait;
            if (active is { } capture)
                ProcessFrame(capture);
        }
    }

    private void ProcessFrame(Capture capture)
    {
        try
        {
            if (capture.RenderDoc is { } doc)
            {
                if (capture.Manifest.renderDocTriggerUnityFrame < 0)
                {
                    capture.InitialRenderDocCount = doc.CaptureCount;
                    doc.TriggerFrame(Path.Combine(capture.Directory, "gpu.rdc"));
                    capture.Manifest.renderDocTriggerUnityFrame = Time.frameCount;
                    capture.UnityFrame = Time.frameCount + 1;
                    return;
                }

                if (capture.SidecarsWritten)
                {
                    for (uint index = capture.InitialRenderDocCount; index < doc.CaptureCount; index++)
                    {
                        var path = doc.GetCapturePath(index);
                        if (path != null && string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), capture.Directory,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            capture.Manifest.renderDocFile = Path.GetFileName(path);
                            Complete(capture);
                            return;
                        }
                    }
                    if (Time.frameCount - capture.UnityFrame < 180)
                        return;
                    capture.Manifest.notes.Add("RenderDoc did not report a capture in the requested folder.");
                    Complete(capture);
                    return;
                }
            }

            capture.Manifest.unityFrame = Time.frameCount;
            try
            {
                var metadata = GameFrameMetadata.ToJson(GameFrameMetadata.Capture());
                File.WriteAllText(Path.Combine(capture.Directory, "frame.json"), metadata);
            }
            catch (Exception ex)
            {
                capture.Manifest.notes.Add("Metadata could not be written: " + ex.Message);
            }
            try
            {
                SaveScreen(capture);
            }
            catch (Exception ex)
            {
                capture.Manifest.notes.Add("Screen capture failed: " + ex.Message);
            }
            if (capture.PassLimitReached)
                capture.Manifest.notes.Add("Camera pass capture hit the limit of 24 images or 40 million pixels.");
            if (capture.Manifest.passesRequested && capture.PassAttempts == 0)
                capture.Manifest.notes.Add("No hooked image effects produced textures in this frame.");
            capture.SidecarsWritten = true;
            if (capture.RenderDoc == null)
                Complete(capture);
        }
        catch (Exception ex)
        {
            capture.Manifest.notes.Add(ex.Message);
            Complete(capture);
        }
    }

    internal bool TryReadTexture(string label, RenderTexture source)
    {
        var capture = active;
        if (!CapturePassesThisFrame || capture == null || !source || !source.IsCreated())
            return false;
        // The first frame only triggers RenderDoc. Capture its matching Unity frame after Present.
        if (capture.RenderDoc != null && capture.Manifest.renderDocTriggerUnityFrame < 0)
            return false;

        var pixels = (long)source.width * source.height;
        if (capture.PassAttempts >= MaxPassImages || pixels > MaxPassPixels - capture.PassPixels)
        {
            capture.PassLimitReached = true;
            return false;
        }

        int index = ++capture.PassAttempts;
        capture.PassPixels += pixels;
        var file = index.ToString("D2", CultureInfo.InvariantCulture) + "-" + SafeName(label) + ".png";
        try
        {
            SaveRenderTexture(source, Path.Combine(capture.Directory, file));
            capture.Manifest.images.Add(new ImageResult
            {
                label = label, file = file, width = source.width, height = source.height,
                graphicsFormat = source.graphicsFormat.ToString(), msaa = source.antiAliasing, srgb = source.sRGB
            });
            return true;
        }
        catch (Exception ex)
        {
            capture.Manifest.notes.Add(label + ": " + ex.Message);
            return false;
        }
    }

    private static void SaveScreen(Capture capture)
    {
        var texture = ScreenCapture.CaptureScreenshotAsTexture();
        if (!texture)
            throw new InvalidOperationException("Unity could not read the game framebuffer.");
        try
        {
            File.WriteAllBytes(Path.Combine(capture.Directory, "screen.png"), texture.EncodeToPNG());
            capture.Manifest.images.Add(new ImageResult
            {
                label = "screen", file = "screen.png", width = texture.width, height = texture.height,
                graphicsFormat = texture.graphicsFormat.ToString(), msaa = 1
            });
        }
        finally
        {
            Object.Destroy(texture);
        }
    }

    private static void SaveRenderTexture(RenderTexture source, string path)
    {
        var previousActive = RenderTexture.active;
        bool previousSrgb = GL.sRGBWrite;
        var target = RenderTexture.GetTemporary(source.width, source.height, 0,
            RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        Texture2D? texture = null;
        try
        {
            GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Graphics.Blit(source, target);
            RenderTexture.active = target;
            texture = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            texture.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
            File.WriteAllBytes(path, texture.EncodeToPNG());
        }
        finally
        {
            RenderTexture.active = previousActive;
            GL.sRGBWrite = previousSrgb;
            RenderTexture.ReleaseTemporary(target);
            if (texture)
                Object.Destroy(texture);
        }
    }

    private void Complete(Capture capture)
    {
        active = null;
        try
        {
            var manifest = Path.Combine(capture.Directory, "manifest.json");
            File.WriteAllText(manifest + ".tmp", JsonConvert.SerializeObject(capture.Manifest, Formatting.Indented));
            File.Move(manifest + ".tmp", manifest);
            status = "Captured " + capture.Manifest.images.Count + " images: " + capture.Directory;
            if (capture.Manifest.notes.Count > 0)
                status += " See manifest.json for details.";
        }
        catch (Exception ex)
        {
            status = "Could not save capture manifest: " + ex.Message;
        }
        entry.Logger.Log(status);
    }

    private static string SafeName(string label)
    {
        var safe = label.ToCharArray();
        for (int i = 0; i < safe.Length; i++)
        {
            char c = safe[i];
            if (!char.IsLetterOrDigit(c) && c != '-' && c != '_' && c != '.')
                safe[i] = '_';
        }
        return new string(safe, 0, Math.Min(safe.Length, 96));
    }
}
