using Newtonsoft.Json.Linq;

namespace SharpFAI.Editor.Chart;

internal sealed partial class EditorDocument
{
    internal sealed record CameraChannelDurationEdit(JObject Source, JObject Before, JObject Remainder,
        JObject Channel, int Index);

    internal CameraChannelDurationEdit PrepareCameraChannelDurationEdit(JObject source, string field, int? axis,
        double neutralValue, double targetValue)
    {
        var before = (JObject)source.DeepClone();
        var remainder = (JObject)before.DeepClone();
        var channel = (JObject)before.DeepClone();
        channel.Remove("position");
        channel.Remove("rotation");
        channel.Remove("zoom");
        channel.Remove("relativeTo");
        if (axis is int component)
        {
            var position = (JArray)remainder["position"]!;
            position[component] = neutralValue;
            channel[field] = component == 0
                ? new JArray(new JValue(targetValue), JValue.CreateNull())
                : new JArray(JValue.CreateNull(), new JValue(targetValue));
        }
        else
        {
            remainder[field] = neutralValue;
            channel[field] = targetValue;
        }
        if (channel["disabled"] is JObject disabled)
        {
            disabled.Remove(field);
            disabled.Remove("duration");
        }
        return new(source, before, remainder, channel, _actions.IndexOf(source));
    }

    internal void SetCameraChannelDuration(CameraChannelDurationEdit edit, double beats, object group)
    {
        var updated = (JObject)edit.Channel.DeepClone();
        updated["duration"] = beats;
        Apply(new(
            () =>
            {
                Write(edit.Source, edit.Remainder);
                Write(edit.Channel, updated);
                if (edit.Channel.Parent is null) _actions.Insert(edit.Index + 1, edit.Channel);
            },
            () =>
            {
                edit.Channel.Remove();
                Write(edit.Source, edit.Before);
            }, true, Group: group));

        static void Write(JObject target, JObject value)
        {
            target.RemoveAll();
            foreach (var property in value.Properties()) target.Add(property.Name, property.Value.DeepClone());
        }
    }
}
