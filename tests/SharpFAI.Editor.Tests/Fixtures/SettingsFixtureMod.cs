using System.Text.Json;
using SharpFAI.ModApi;

namespace SharpFAI.Editor.Tests.Fixtures;

public sealed class SettingsFixtureMod : ISharpFaiMod, IModSettings
{
    public const string Id = "com.sharpfai.tests.settings";

    [ModSetting]
    public int Value { get; private set; } = 1;

    public ValueTask ActivateAsync(IModContext context, CancellationToken token)
    {
        var valueAtActivation = JsonSerializer.SerializeToElement(Value);
        context.GetRequiredService<IModServices>().Publish(Id + "/activation-value",
            (_, _) => ValueTask.FromResult(valueAtActivation));
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
