using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SharpFAI.Editor.Chart;
using SharpFAI.Editor.Inspector;
using SharpFAI.Serialization;

namespace SharpFAI.Editor.Tests;

public sealed class EditorEventCatalogTests
{
    private static readonly string[] ProEvents = ["Multitap", "KillPlayer", "TileDimensions", "CallMethod", "AddComponent", "SetFloorIcon"];
    private static readonly (string Key, string[] Events)[] OriginalCategories =
    [
        ("Gameplay", ["SetSpeed", "Twirl", "Checkpoint", "SetHitsound", "SetPlanetRotation", "AutoPlayTiles", "Pause",
            "PlaySound", "ScalePlanets"]),
        ("TrackFx", ["ColorTrack", "AnimateTrack", "RecolorTrack", "MoveTrack", "PositionTrack"]),
        ("DecorationFx", ["AddDecoration", "AddText", "MoveDecorations", "SetText", "AddObject", "SetObject",
            "SetDefaultText", "SetParticle", "EmitParticle"]),
        ("VisualFx", ["CustomBackground", "Flash", "MoveCamera", "SetFilter", "SetFilterAdvanced", "HallOfMirrors",
            "ShakeScreen", "Bloom", "ScreenTile", "ScreenScroll", "SetFrameRate"]),
        ("FxModifiers", ["RepeatEvents", "SetConditionalEvents", "SetInputEvent"]),
        ("Jank", ["Hold", "SetHoldSound", "MultiPlanet", "ScaleMargin", "ScaleRadius", "FreeRoam", "FreeRoamTwirl",
            "FreeRoamRemove", "FreeRoamWarning", "Hide"]),
        ("Conveniences", ["EditorComment", "Bookmark"])
    ];

    [TestCase(false), TestCase(true)]
    public void ProEventsAreUnavailableAndNonProEventsFollowTheOriginalCategories(bool externalSchema)
    {
        var catalog = externalSchema ? EditorCatalog.FromSchema(JObject.Parse("""
            {"levelEvents":[
                {"name":"Multitap","pro":true,"properties":[{"name":"taps","type":"Int","default":3}]},
                {"name":"SetFloorIcon","pro":true,"properties":[]},
                {"name":"Checkpoint","properties":[
                    {"name":"tileOffset","type":"Int","default":0},
                    {"name":"premiumOption","type":"Bool","default":true,"pro":true}]}],
             "categories":[
                {"name":"Gameplay","events":["Multitap","Checkpoint","SetHitsound","PlaySound"]},
                {"name":"TrackFx","events":["SetFloorIcon"]},
                {"name":"Audio","events":["PlaySound","SetHitsound"]}],
             "settings":[]}
            """)) : new EditorCatalog(null);
        Assert.That(catalog.Categories.Select(category => category.Key), Is.EqualTo(OriginalCategories.Select(category => category.Key)));
        for (int i = 0; i < OriginalCategories.Length; i++)
            Assert.That(catalog.Categories[i].Events, Is.EqualTo(OriginalCategories[i].Events), OriginalCategories[i].Key);
        string[] palette = catalog.Categories.SelectMany(category => category.Events).ToArray();
        string[] types = Enum.GetNames<EventType>().Where(type => type != "None" && !type.EndsWith("Settings")).ToArray();
        foreach (string type in types)
        {
            if (ProEvents.Contains(type))
            {
                Assert.That(catalog.Find(type), Is.Null, type);
                Assert.That(palette, Does.Not.Contain(type), type);
                continue;
            }
            Assert.That(catalog.Find(type), Is.Not.Null, type);
            bool separate = type is "AddParticle" or "ChangeTrack";
            Assert.That(palette.Count(name => name == type), Is.EqualTo(separate ? 0 : 1), type);
        }
        Assert.That(catalog.Find("ChangeTrack")!.Fields.Select(field => field.Key), Does.Contain("trackAnimation"));
        Assert.That(catalog.Find("SetHoldSound")!.Fields.Select(field => field.Key), Does.Contain("holdStartSound"));
        Assert.That(catalog.Find("Checkpoint")!.Fields.Select(field => field.Key), Is.EqualTo(new[] { "tileOffset" }));
        Assert.That(catalog.Categories.Single(category => category.Key == "Conveniences").Events, Does.Contain("Bookmark"));
        Assert.That(catalog.Categories.Single(category => category.Key == "Jank").Events, Does.Contain("MultiPlanet"));
    }

    [Test]
    public void AdditionalSoundChoiceTravelsWithTheChartAsAnOriginalGameCompatibleFile()
    {
        var catalog = new EditorCatalog(null);
        var field = catalog.Find("PlaySound")!.Fields.Single(f => f.Key == "hitsound");
        const string cue = "SharpFAI-sounds/sndCymbalCrash.ogg";
        using var prepared = SharpFAI.Player.Engine.Audio.EventSoundBank.OpenBundled(cue);
        if (prepared is null) Assert.Ignore("Requires prepared event sounds.");
        Assert.That(EditorCatalog.Options(field), Does.Contain(cue));
        using var folder = Directory.CreateTempSubdirectory("sharpfai-sound-chart-").AsScope();
        var doc = new EditorDocument();
        string chart = Path.Combine(folder.Path, "test.adofai");
        doc.Save(chart);
        var play = catalog.Create("PlaySound", 1);
        doc.Add(play, false);
        doc.Set(play, "hitsound", cue);
        doc.Save(chart);
        using var expected = new MemoryStream();
        prepared!.CopyTo(expected);
        string copy = Path.Combine(Directory.CreateDirectory(Path.Combine(folder.Path, "copy")).FullName, "copy.adofai");
        doc.Save(copy);
        Assert.That(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(copy)!, cue)).AsSpan().SequenceEqual(expected.ToArray()), Is.True);
        Assert.That(new EditorDocument(copy).Events(1).Single()["hitsound"]?.Value<string>(), Is.EqualTo(cue));
    }

    [Test]
    public void SoundEventsRoundTripWithStackedPresetsAndACustomFile()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-sound-events-").AsScope();
        var catalog = new EditorCatalog(null);
        var document = new EditorDocument();
        document.Save(Path.Combine(root.Path, "source.adofai"));
        string asset = "fx/落点.wav";
        Directory.CreateDirectory(Path.Combine(root.Path, "fx"));
        byte[] bytes = [12, 34, 56, 78];
        File.WriteAllBytes(Path.Combine(root.Path, asset), bytes);
        File.WriteAllText(Path.Combine(root.Path, "Kick"), "Not a referenced file");

        JObject set = catalog.Create("SetHitsound", 1);
        Assert.That(document.Add(set, false), Is.True);
        document.Set(set, "gameSound", "Midspin");
        document.Set(set, "hitsound", "Hat");
        document.Set(set, "hitsoundVolume", 63);
        JObject preset = catalog.Create("PlaySound", 1);
        JObject sample = catalog.Create("PlaySound", 1);
        Assert.That(document.Add(preset, false), Is.True);
        Assert.That(document.Add(sample, false), Is.True);
        document.Set(sample, "hitsound", asset);
        document.Set(sample, "offset", -25);
        document.Set(sample, "playDuration", 240);
        document.Set(sample, "pitch", 120);
        document.Set(sample, "hitsoundVolume", 48);
        document.Set(sample, "angleOffset", 22.5);
        document.Set(sample, "eventTag", "accent");
        document.Remove(sample);
        document.Undo();
        Assert.That(document.Events(1), Does.Contain(sample));
        document.Redo();
        Assert.That(document.Events(1), Does.Not.Contain(sample));
        document.Undo();

        string destination = Directory.CreateDirectory(Path.Combine(root.Path, "export")).FullName;
        string path = Path.Combine(destination, "chart.adofai");
        document.Save(path);
        Assert.That(JToken.DeepEquals(new JArray(new EditorDocument(path).Events(1)), new JArray(set, preset, sample)), Is.True);
        Assert.That(File.ReadAllBytes(Path.Combine(destination, asset)), Is.EqualTo(bytes));
        Assert.That(File.Exists(Path.Combine(destination, "Kick")), Is.False);
    }

    [Test]
    public void AddedEventsPreserveDefaultsEditsUndoAndSavedData()
    {
        using var root = Directory.CreateTempSubdirectory("sharpfai-event-catalog-").AsScope();
        var catalog = new EditorCatalog(null);
        var document = new EditorDocument();
        string[] added = ["Checkpoint", "SetPlanetRotation", "AutoPlayTiles", "ScalePlanets", "AddDecoration", "AddText",
            "AddObject", "SetDefaultText", "ShakeScreen", "ScreenScroll", "SetFrameRate", "SetConditionalEvents",
            "SetInputEvent", "SetHoldSound", "ScaleMargin", "FreeRoam", "FreeRoamTwirl", "FreeRoamRemove",
            "FreeRoamWarning", "Hide"];
        foreach (string type in added)
        {
            Assert.That(catalog.Find(type)!.Fields, Is.Not.Empty, type);
            JObject action = catalog.Create(type, 1);
            bool decoration = catalog.Find(type)!.Decoration;
            Assert.That(document.Add(action, decoration), Is.True, type);
            string key = catalog.Find(type)!.Fields.First(field => !field.Hidden).Key;
            JToken? before = action[key]?.DeepClone();
            document.Set(action, key, new JValue("edited"));
            document.Undo();
            Assert.That(JToken.DeepEquals(action[key], before), Is.True, type);
        }
        string path = Path.Combine(root.Path, "all-events.adofai");
        document.Save(path);
        var reopened = new EditorDocument(path);
        Assert.That(reopened.Events(1).Select(EditorDocument.Type), Is.EquivalentTo(added.Where(type => catalog.Find(type)!.Decoration is false)));
        Assert.That(reopened.Decorations.Select(item => EditorDocument.Type((JObject)item!)),
            Is.EquivalentTo(added.Where(type => catalog.Find(type)!.Decoration)));
        Assert.That(JToken.DeepEquals(new JArray(reopened.Events(1)), new JArray(document.Events(1))), Is.True);
        Assert.That(JToken.DeepEquals(new JArray(reopened.Decorations), new JArray(document.Decorations)), Is.True);
        foreach (string type in ProEvents) Assert.That(catalog.Find(type), Is.Null, type);
        Assert.That(catalog.Find("Multitap"), Is.Null);
        Assert.That(EditorCatalog.Options(catalog.Find("SetInputEvent")!.Fields.Single(field => field.Key == "target")),
            Does.Contain("Any"));
    }
}
