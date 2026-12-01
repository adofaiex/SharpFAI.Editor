using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace AdofaiGpuCapture;

internal static class CameraPassCapture
{
    private static readonly Type[] RenderImageParameters = { typeof(RenderTexture), typeof(RenderTexture) };

    // The legacy filters are used by SetFilter. SetFilterAdvanced can use the newer variants.
    private static readonly string[] FilterPasses =
    {
        "CameraFilterPackLegacy_Blizzard",
        "CameraFilterPackLegacy_Blur_Focus",
        "CameraFilterPackLegacy_Color_Contrast",
        "CameraFilterPackLegacy_Sharpen_Sharpen",
        "CameraFilterPackLegacy_TV_80",
        "CameraFilterPack_Blizzard",
        "CameraFilterPack_Blur_Focus",
        "CameraFilterPack_Color_Contrast",
        "CameraFilterPack_Sharpen_Sharpen",
        "CameraFilterPack_TV_80",
        "Kirnu.MarvelousBloom",
        "ScreenTile",
        "VideoBloom",
    };

    private static Action<string>? _log;

    internal static void Install(Harmony harmony, Action<string> log)
    {
        _log = log;
        var prefix = new HarmonyMethod(typeof(CameraPassCapture), nameof(BeforeRenderImage))
        {
            priority = Priority.Last,
        };
        var postfix = new HarmonyMethod(typeof(CameraPassCapture), nameof(AfterRenderImage))
        {
            priority = Priority.First,
        };

        int installed = 0;
        foreach (string name in FilterPasses)
        {
            try
            {
                Type? type = Type.GetType(name + ", Assembly-CSharp", throwOnError: false)
                    ?? Type.GetType(name + ", Assembly-CSharp-firstpass", throwOnError: false);
                MethodInfo? method = type?.GetMethod("OnRenderImage",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                    binder: null, types: RenderImageParameters, modifiers: null);
                if (method == null || method.ReturnType != typeof(void) || !typeof(MonoBehaviour).IsAssignableFrom(type!))
                {
                    Log($"Camera pass unavailable in this game build: {name}");
                    continue;
                }

                harmony.Patch(method, prefix: prefix, postfix: postfix);
                installed++;
            }
            catch (Exception ex)
            {
                Log($"Camera pass setup failed for {name}: {ex.Message}");
            }
        }

        Log($"Camera pass hooks: {installed}/{FilterPasses.Length}");
    }

    private static void BeforeRenderImage(MonoBehaviour __instance, RenderTexture __0)
    {
        if (!Main.CapturePassesThisFrame)
            return;

        Capture(__instance, "input", __0);
    }

    private static void AfterRenderImage(MonoBehaviour __instance, RenderTexture? __1)
    {
        if (!Main.CapturePassesThisFrame)
            return;

        // Unity passes null when the effect writes to the backbuffer. Main captures it at the end of the frame.
        Capture(__instance, "output", __1);
    }

    private static void Capture(MonoBehaviour effect, string stage, RenderTexture? texture)
    {
        try
        {
            if (texture == null || effect == null)
                return;

            Main.TryReadTexture($"{effect.gameObject.name}-{effect.GetType().Name}-{stage}", texture);
        }
        catch (Exception ex)
        {
            Log($"Camera pass {stage} capture failed: {ex.Message}");
        }
    }

    private static void Log(string message)
    {
        try
        {
            _log?.Invoke(message);
        }
        catch (Exception)
        {
            // Diagnostics must not interrupt rendering, even if the logger fails.
        }
    }
}
