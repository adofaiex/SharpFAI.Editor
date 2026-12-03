using System.Collections.Frozen;
using System.Numerics;
using SharpFAI.ModApi;

namespace SharpFAI.RainbowUi;

public sealed class RainbowUiMod : ISharpFaiMod, IModSettings
{
    private enum RainbowTarget { Both = 0, UIOnly = 1, TextOnly = 2 }
    private enum GradientAxis { Rotating = 0, Horizontal = 1, Vertical = 2, Diagonal = 3 }

    [ModSettingLabel("Rainbow Target"), ModSettingOrder(0)]
    [ModSettingTooltip("Both colors UI and text. UIOnly excludes text; TextOnly colors only text.")]
    private RainbowTarget _target = RainbowTarget.Both;

    [ModSettingLabel("Gradient Direction"), ModSettingOrder(1)]
    [ModSettingTooltip("Rotating turns the gradient over time. Horizontal, Vertical, and Diagonal keep a fixed axis with moving colors.")]
    private GradientAxis _direction = GradientAxis.Rotating;

    [ModSettingLabel("Animation Speed"), ModSettingOrder(2), ModSettingRange(0, 3)]
    [ModSettingTooltip("0 freezes the gradient; 1 is normal speed; 3 is triple speed.")]
    private float _animationSpeed = 1f;

    [ModSettingLabel("Saturation (%)"), ModSettingOrder(3), ModSettingRange(0, 100)]
    [ModSettingTooltip("Direct HSV saturation from 0% to 100%; default 82%.")]
    private float _saturation = 82f;

    private const string Shader = """
        vec4 modUiEffect(vec2 uv, vec4 color)
        {
            bool text = _ModIsText;
            if ((text && _ModParams.x == 1.0) || (!text && _ModParams.x == 2.0))
                return color;

            const float tau = 6.2831853;
            float time = _ModTime * _ModParams.z;
            float angle = tau * (0.125 + fract(time * 0.05));
            if (_ModParams.y == 1.0) angle = 0.0;
            else if (_ModParams.y == 2.0) angle = tau * 0.25;
            else if (_ModParams.y == 3.0) angle = tau * 0.125;
            vec2 axis = vec2(cos(angle), sin(angle));
            vec2 viewSize = max(_ModViewSize, vec2(1.0));
            float along = dot((uv - 0.5) * viewSize, axis);
            float wavelength = text ? 120.0 : dot(abs(axis), viewSize);
            float hue = fract(along / wavelength - fract(time * (text ? 0.45 : 0.12)));
            vec3 rgb = clamp(abs(fract(hue + vec3(0.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0) - 1.0, 0.0, 1.0);
            return vec4(mix(vec3(1.0), rgb, _ModParams.w), color.a);
        }
        """;

    [ModSettingHidden] private string[]? _antennaEventTypes;
    [ModSettingHidden] private string[]? _antennaDecorationTypes;

    private static readonly ToolWindowId AntennaWindow = new("com.sharpfai.rainbow-ui/antennas");
    private ChartAntennaFilter _antennaFilter = new();
    private IToolWindowRegistry _windows = null!;
    private IModSettingsStore _settings = null!;

    public ValueTask ActivateAsync(IModContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _settings = context.GetRequiredService<IModSettingsStore>();
        _windows = context.GetRequiredService<IToolWindowRegistry>();
        var antennas = context.GetRequiredService<IChartAntennaRegistry>();
        _antennaFilter = new(EventTypes: SnapshotTypes(_antennaEventTypes),
            DecorationTypes: SnapshotTypes(_antennaDecorationTypes));
        context.GetRequiredService<IUiShaderRegistry>().Register(new(context.Id + "/rainbow", UiHost.Editor), Shader, SampleParameters);
        antennas.Register(new(context.Id + "/antennas", UiHost.Editor), SampleAntennaFilter);
        _windows.Register(new(AntennaWindow, "Chart Antennas", UiHost.Editor, ToolWindowKind.Floating,
            ToolWindowScope.Application, ShowInWindowMenu: false, MinimumSize: new(440, 360)),
            () => new AntennaFilterWindow(context, antennas, SampleAntennaFilter, SaveAntennaTypes));
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [MenuItem("Mod/Rainbow UI/Chart Antennas", SnapshotChart = false)]
    private async ValueTask OpenAntennas(CancellationToken cancellationToken) =>
        await _windows.OpenAsync(AntennaWindow, cancellationToken);

    private Vector4 SampleParameters() => new((int)_target, (int)_direction, _animationSpeed,
        Math.Clamp(_saturation, 0f, 100f) / 100f);

    private ChartAntennaFilter SampleAntennaFilter() => Volatile.Read(ref _antennaFilter);

    private static IReadOnlySet<string>? SnapshotTypes(string[]? types) =>
        types?.Where(static id => !string.IsNullOrWhiteSpace(id)).ToFrozenSet(StringComparer.Ordinal);

    private void SaveAntennaTypes(bool decorations, IReadOnlySet<string>? types)
    {
        ref string[]? stored = ref (decorations ? ref _antennaDecorationTypes : ref _antennaEventTypes);
        string[]? previous = stored;
        stored = types?.Order(StringComparer.Ordinal).ToArray();
        try { _settings.Save(); }
        catch
        {
            stored = previous;
            throw;
        }

        var current = SampleAntennaFilter();
        Volatile.Write(ref _antennaFilter, decorations
            ? current with { DecorationTypes = types }
            : current with { EventTypes = types });
    }
}
