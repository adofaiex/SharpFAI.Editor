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
        ("Gameplay", ["SetSpeed", "Twirl", "Checkpoint", "SetPlanetRotation", "AutoPlayTiles", "Pause", "ScalePlanets"]),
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
                {"name":"TrackFx","events":["SetFloorIcon"]}],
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
            bool separate = type is "AddParticle" or "ChangeTrack" or "SetHitsound" or "PlaySound";
            Assert.That(palette.Count(name => name == type), Is.EqualTo(separate ? 0 : 1), type);
        }
        Assert.That(catalog.Find("ChangeTrack")!.Fields.Select(field => field.Key), Does.Contain("trackAnimation"));
        Assert.That(catalog.Find("SetHoldSound")!.Fields.Select(field => field.Key), Does.Contain("holdStartSound"));
        Assert.That(catalog.Find("Checkpoint")!.Fields.Select(field => field.Key), Is.EqualTo(new[] { "tileOffset" }));
        Assert.That(catalog.Categories.Single(category => category.Key == "Conveniences").Events, Does.Contain("Bookmark"));
        Assert.That(catalog.Categories.Single(category => category.Key == "Jank").Events, Does.Contain("MultiPlanet"));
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
