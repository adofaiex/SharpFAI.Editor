using System.Text.Json;
using Newtonsoft.Json.Linq;
using SharpFAI.ModApi;
using SharpFAI.Editor.Chart.Branches;

namespace SharpFAI.Editor.Chart;

internal sealed partial class EditorDocument
{
    private readonly Guid _modDocumentId = Guid.NewGuid();
    internal ChartRevision ModRevision => new(_modDocumentId, ChangeVersion);
    internal JArray? ModEvents => (_level.root["sharpFaiMods"] as JObject)?["events"] as JArray;
    internal double ModViewAngle(int floor) => _angles[floor - 1]!.Value<double>();

    private bool CanAppendModEvents => _level.root["sharpFaiMods"] is null or JObject &&
        _level.root["sharpFaiMods"]?["events"] is null or JArray;

    internal void AddModEvent(string type, CustomEventSchema schema, int floor)
    {
        if (IsBranchDocument || !CanAppendModEvents) return;
        var payload = new JObject();
        foreach (var field in schema.Fields) payload.Add(field.Key, JToken.Parse(field.Default.GetRawText()));
        var item = new JObject
        {
            ["id"] = Guid.NewGuid().ToString("N"), ["type"] = type, ["schemaVersion"] = schema.Version,
            ["anchor"] = new JObject { ["floor"] = floor, ["angleOffsetDegrees"] = 0 }, ["payload"] = payload,
        };
        Apply(CreateModEventAppend([item]));
    }

    private Edit WithModEvents(Edit insertion, JObject[] items, int offset, int lastSourceFloor)
    {
        if (items.Length == 0) return insertion;
        if (!CanAppendModEvents) throw new InvalidDataException("Invalid sharpFaiMods event collection.");
        foreach (var item in items)
        {
            if (item["anchor"] is not JObject anchor || anchor["floor"] is not { Type: JTokenType.Integer } ||
                (uint)Floor(anchor) > (uint)lastSourceFloor)
                throw new InvalidDataException("Invalid Mod event anchor.");
            anchor["floor"] = checked(offset + Floor(anchor));
            item["id"] = Guid.NewGuid().ToString("N");
        }
        var append = CreateModEventAppend(items);
        return insertion with
        {
            Redo = () => { insertion.Redo(); append.Redo(); },
            Undo = () => { append.Undo(); insertion.Undo(); }
        };
    }

    private Edit CreateModEventAppend(JObject[] items)
    {
        var root = _level.root["sharpFaiMods"] as JObject ?? new JObject { ["formatVersion"] = 1 };
        var events = root["events"] as JArray ?? new JArray();
        bool addRoot = root.Parent is null, addList = events.Parent is null;
        return new(() =>
        {
            if (addRoot) _level.root["sharpFaiMods"] = root;
            if (addList) root["events"] = events;
            foreach (var item in items) events.Add(item);
        }, () =>
        {
            foreach (var item in items) item.Remove();
            if (addList)
            {
                root["events"] = JValue.CreateNull();
                root.Remove("events");
            }
            if (addRoot)
            {
                _level.root["sharpFaiMods"] = JValue.CreateNull();
                _level.root.Remove("sharpFaiMods");
            }
        }, Events: false);
    }

    internal void RemoveModEvent(JObject item)
    {
        if (ModEvents is not { } events || item.Parent != events) return;
        int index = events.IndexOf(item);
        Apply(new(() => item.Remove(), () => events.Insert(index, item), Events: false));
    }

    internal ChartView ModView(int selected, bool snapshot, (int First, int Last)? range = null)
    {
        ChartRevision revision = ModRevision;
        EditorDocument source = snapshot ? new(Path, _level.CreateSnapshot(PlaybackPath)) : this;
        return new(revision, System.IO.Path.GetFileName(Path), source.LastFloor, selected,
            floor => floor > 0 && floor <= source.LastFloor ? source.IncomingAngle(floor) : null,
            name => source.Settings[name] is { } setting ? ToElement(setting) : null,
            floor => source.Events(floor).Select(ToElement).ToArray())
        {
            SelectedRange = range,
            ReadRawAngle = floor => floor > 0 && floor <= source.LastFloor ? source.ModViewAngle(floor) : null,
        };
    }

    internal static JsonElement ToElement(JToken source)
    {
        using var json = JsonDocument.Parse(source.ToString(Newtonsoft.Json.Formatting.None));
        return json.RootElement.Clone();
    }

    internal EditResult ApplyModEdits(ChartRevision expected, ChartEditRequest request)
    {
        if (expected != ModRevision) return EditResult.RevisionConflict;
        if (request.Operations.Count == 0) return EditResult.Applied;
        var staged = StageModEdits(request, null, out _);
        if (staged is null) return EditResult.Invalid;
        if (!staged.Modified) return EditResult.Applied;

        var before = Capture(this);
        var after = Capture(staged);
        Apply(new(() => Replace(after), () => Replace(before), Events: true, DecorationList: true));
        return EditResult.Applied;

        static (JToken[] Angles, JToken[] Events, JToken[] Decorations, JProperty[] Settings, JToken? Extensions,
            JToken? BranchAuthoring) Capture(
            EditorDocument document) => (document._angles.ToArray(), document._actions.ToArray(), document._decorations.ToArray(),
            document.Settings.Properties().ToArray(), document._level.root["sharpFaiMods"],
            document._level.root[BranchWorkspaceData.RootKey]);

        void Replace((JToken[] Angles, JToken[] Events, JToken[] Decorations, JProperty[] Settings, JToken? Extensions,
            JToken? BranchAuthoring) data)
        {
            _angles.ReplaceAll(data.Angles);
            _actions.ReplaceAll(data.Events);
            _decorations.ReplaceAll(data.Decorations);
            Settings.ReplaceAll(data.Settings);
            _level.root["sharpFaiMods"] = data.Extensions;
            if (data.Extensions is null) _level.root.Remove("sharpFaiMods");
            _level.root[BranchWorkspaceData.RootKey] = data.BranchAuthoring;
            if (data.BranchAuthoring is null) _level.root.Remove(BranchWorkspaceData.RootKey);
            _branchWorkspace = BranchWorkspaceData.TryRead(_level.root);
        }
    }

    internal EditorDocument? StageModEdits(ChartEditRequest request, List<ChartEditChange>? changes, out int rejected)
    {
        SyncBranchAuthoring();
        var staged = EditorDocument.FromRoot(Path, _level.CreateSnapshot(PlaybackPath).root, IsBranchDocument);
        for (int index = 0; index < request.Operations.Count; index++)
        {
            var operation = request.Operations[index];
            var before = changes is null ? default : staged.DescribeModOperation(operation);
            if (!staged.ApplyModOperation(operation))
            {
                rejected = index;
                return null;
            }
            if (changes is not null)
            {
                var after = staged.DescribeModOperation(operation, after: true);
                changes.Add(new(index, operation.GetType().Name, before.Floor, after.Index ?? before.Index,
                    before.Value, after.Value, (operation as SetChartSetting)?.Key));
            }
        }
        rejected = -1;
        return staged;
    }

    private (int? Floor, int? Index, JsonElement? Value) DescribeModOperation(ChartOperation operation, bool after = false)
    {
        JsonElement? Read(JToken? value) => value is null ? null : ToElement(value);
        JsonElement? Event(int floor, int index) => Read(Events(floor).ElementAtOrDefault(index));
        JsonElement? Decoration(int index) => Read(_decorations.ElementAtOrDefault(index));
        return operation switch
        {
            InsertAngles insert => (insert.AfterFloor, null, JsonSerializer.SerializeToElement(new
                { LastFloor, Angles = after ? insert.Angles : [] })),
            ReplaceAngles replace => (replace.FirstFloor, null, JsonSerializer.SerializeToElement(new
                { Angles = _angles.Skip(Math.Max(0, replace.FirstFloor - 1)).Take(Math.Min(replace.Angles.Count, 512)).ToArray() })),
            DeleteAngles delete => (delete.FirstFloor, null, JsonSerializer.SerializeToElement(new
                { LastFloor, delete.Count, Angles = after ? [] : _angles.Skip(Math.Max(0, delete.FirstFloor - 1)).Take(Math.Min(delete.Count, 512)).ToArray() })),
            SetChartSetting setting => (null, null, Read(Settings[setting.Key])),
            AddChartEvent add => (add.Floor, after ? Events(add.Floor).Count - 1 : Events(add.Floor).Count,
                after ? Read(Events(add.Floor).LastOrDefault()) : null),
            UpdateChartEvent update => (update.Floor, update.Index, Event(update.Floor, update.Index)),
            RemoveChartEvent remove => (remove.Floor, remove.Index, after ? null : Event(remove.Floor, remove.Index)),
            AddChartDecoration add => (add.Floor, after ? _decorations.Count - 1 : _decorations.Count,
                after ? Read(_decorations.LastOrDefault()) : null),
            UpdateChartDecoration update => (null, update.Index, Decoration(update.Index)),
            RemoveChartDecoration remove => (null, remove.Index, after ? null : Decoration(remove.Index)),
            _ => default,
        };
    }

    private bool ApplyModOperation(ChartOperation operation)
    {
        switch (operation)
        {
            case InsertAngles insertion when insertion.Angles.All(double.IsFinite):
                double[] angles = insertion.Angles.ToArray();
                if (!CanInsertTiles(insertion.AfterFloor, angles)) return false;
                InsertTiles(insertion.AfterFloor, angles);
                return true;
            case ReplaceAngles replacement when replacement.FirstFloor > 0 && replacement.Angles.Count > 0 &&
                                                replacement.Angles.Count <= LastFloor - replacement.FirstFloor + 1:
                int start = replacement.FirstFloor - 1;
                double[] updated = replacement.Angles.ToArray();
                if (updated.Any(angle => !double.IsFinite(angle)) || start == 0 && updated[0] == 999) return false;
                var original = _angles.Skip(start).Take(updated.Length).Values<double>().ToArray();
                if (!original.SequenceEqual(updated))
                    Apply(new(() => Write(updated), () => Write(original), false));
                return true;

                void Write(double[] values)
                {
                    for (int i = 0; i < values.Length; i++) _angles[start + i] = values[i];
                }
            case DeleteAngles deletion when deletion.FirstFloor > 0 && deletion.Count > 0 &&
                                             deletion.FirstFloor <= LastFloor - deletion.Count + 1:
                DeleteTiles(deletion.FirstFloor, deletion.FirstFloor + deletion.Count - 1);
                return true;
            case SetChartSetting setting when !string.IsNullOrWhiteSpace(setting.Key) &&
                                              setting.Value.ValueKind != JsonValueKind.Undefined:
                if (setting.Key is "bpm" or "pitch" &&
                    (setting.Value.ValueKind != JsonValueKind.Number || !setting.Value.TryGetDouble(out var number) ||
                     !double.IsFinite(number) || number <= 0))
                    return false;
                Set(Settings, setting.Key, JToken.Parse(setting.Value.GetRawText()));
                return true;
            case AddChartEvent addition when addition.Floor >= 0 && addition.Floor <= LastFloor &&
                                             !string.IsNullOrWhiteSpace(addition.Type) &&
                                             addition.Fields.ValueKind == JsonValueKind.Object:
                var item = JObject.Parse(addition.Fields.GetRawText());
                item["floor"] = addition.Floor;
                item["eventType"] = addition.Type;
                return item.Properties().All(property => ModFieldValueValid(item, property)) && Add(item, decoration: false);
            case UpdateChartEvent update when update.Fields.ValueKind == JsonValueKind.Object &&
                                              Events(update.Floor).ElementAtOrDefault(update.Index) is { } target:
                return SetModFields(target, update.Fields);
            case RemoveChartEvent removal when Events(removal.Floor).ElementAtOrDefault(removal.Index) is { } target:
                Remove(target);
                return true;
            case AddChartDecoration addition when addition.Floor >= 0 && addition.Floor <= LastFloor &&
                                                   addition.Type is "AddDecoration" or "AddObject" or "AddText" &&
                                                   addition.Fields.ValueKind == JsonValueKind.Object:
                var addedDecoration = JObject.Parse(addition.Fields.GetRawText());
                addedDecoration["floor"] = addition.Floor;
                addedDecoration["eventType"] = addition.Type;
                return Add(addedDecoration, decoration: true);
            case UpdateChartDecoration update when update.Fields.ValueKind == JsonValueKind.Object &&
                update.Index >= 0 && update.Index < _decorations.Count && _decorations[update.Index] is JObject decoration:
                return SetModFields(decoration, update.Fields);
            case RemoveChartDecoration removal when removal.Index >= 0 && removal.Index < _decorations.Count &&
                                                      _decorations[removal.Index] is JObject decoration:
                Remove(decoration);
                return true;
            default: return false;
        }
    }

    private bool SetModFields(JObject target, JsonElement fields)
    {
        foreach (var property in JObject.Parse(fields.GetRawText()).Properties())
        {
            if (property.Name is "floor" or "eventType" || !ModFieldValueValid(target, property)) return false;
            Set(target, property.Name, property.Value);
        }
        return true;
    }

    private static bool ModFieldValueValid(JObject target, JProperty property)
    {
        if (Type(target) != "SetSpeed") return true;
        double minimum = property.Name switch
        {
            "beatsPerMinute" => .001,
            "bpmMultiplier" => 1e-7,
            _ => 0,
        };
        if (minimum == 0) return true;
        if (property.Value.Type is not (JTokenType.Integer or JTokenType.Float)) return false;
        double value = property.Value.Value<double>();
        return double.IsFinite(value) && value >= minimum;
    }
}
