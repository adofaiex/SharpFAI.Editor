using System.Diagnostics;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SharpFAI.Framework;
using SharpFAI.Player.Engine;
using SharpFAI.Serialization;
using SharpFAI.Util;
using Thrust.Graphics;

namespace SharpFAI.Player.Tests;

public sealed class TestPlanetTrail
{
    [TestCase(false, 5000)]
    [TestCase(true, 5000)]
    [TestCase(false, 14000)]
    [TestCase(true, 14000)]
    public void SmoothArcBatchMatchesTheFullPoseEvaluatorForRotatingHighBpmTracks(bool clockwise, int count)
    {
        var level = new Level(new Dictionary<string, object>
        {
            ["angleData"] = new JArray(Enumerable.Range(0, count).Select(i => i * .0879 % 360)),
            ["settings"] = new JObject { ["bpm"] = 2640000, ["pitch"] = 100, ["countdownTicks"] = 1, ["offset"] = 0 },
            ["actions"] = clockwise ? JArray.Parse("""[{"floor":0,"eventType":"Twirl"}]""") : new JArray(),
        });
        var floors = level.CreateFloors();
        var timing = LevelRenderer.BuildTimeline(level, floors);
        PlanetTrail.Sample[] expected = Sample(fast: false), actual = Sample(fast: true);
        Assert.That(actual, Has.Length.EqualTo(expected.Length));
        Assert.That(actual, Is.Not.Empty);
        float deviation = 0;
        for (int i = 0; i < actual.Length; i++)
        {
            deviation = Math.Max(deviation, (actual[i].Center - expected[i].Center).Length);
            Assert.That(actual[i].Size, Is.EqualTo(expected[i].Size));
            Assert.That(actual[i].Tint, Is.EqualTo(expected[i].Tint));
        }
        Assert.That(deviation, Is.LessThan(.001f), "Batched arc samples must preserve the original smooth path.");

        PlanetTrail.Sample[] Sample(bool fast)
        {
            using var renderer = new LevelRenderer();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(LevelRenderer).GetField("_floors", flags)!.SetValue(renderer, floors);
            typeof(LevelRenderer).GetField("_runtimeTrackActive", flags)!.SetValue(renderer, true);
            // Zero easing parts leaves the reference path linear while deliberately
            // selecting the full evaluator instead of the linear-arc shortcut.
            typeof(LevelRenderer).GetField("_settings", flags)!.SetValue(renderer, new LevelPlaybackSettings
            {
                PlanetEase = fast ? EventEnums.Ease.Linear : EventEnums.Ease.InQuad, PlanetEaseParts = 0,
            });
            typeof(LevelRenderer).GetMethod("SetTimelineData", flags)!.Invoke(renderer, [timing]);
            var trail = (PlanetTrail)typeof(LevelRenderer).GetField("_trail", flags)!.GetValue(renderer)!;
            trail.UseTimedEmission = false;
            typeof(LevelRenderer).GetMethod("UpdateAutomaticTrail", flags)!.Invoke(renderer, [timing.EntryTimes[^2], true]);
            return trail.Build(timing.EntryTimes[^2]).ToArray();
        }
    }

    [TestCase(100, false)]
    [TestCase(175, false)]
    [TestCase(100, true)]
    [TestCase(175, true)]
    public void HighBpmTimedTrailKeepsItsPathAndBoundedHistoryAcrossFrameGaps(int pitch, bool thirdPlanet)
    {
        var level = new Level(new Dictionary<string, object>
        {
            ["angleData"] = new JArray(Enumerable.Repeat(0, 50000)),
            ["settings"] = new JObject
            {
                ["bpm"] = 2640000, ["pitch"] = pitch, ["countdownTicks"] = 1, ["offset"] = 0,
            },
            ["actions"] = thirdPlanet ? JArray.Parse("""
                [{"floor":10000,"eventType":"MultiPlanet","planets":"ThreePlanets"},
                 {"floor":10001,"eventType":"MultiPlanet","planets":"TwoPlanets"},
                 {"floor":10002,"eventType":"MultiPlanet","planets":"ThreePlanets"},
                 {"floor":12000,"eventType":"MultiPlanet","planets":"TwoPlanets"},
                 {"floor":12100,"eventType":"Twirl"}]
                """) : new JArray(),
        });
        var floors = level.CreateFloors();
        var timing = LevelRenderer.BuildTimeline(level, floors);
        using var renderer = new LevelRenderer();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(LevelRenderer).GetField("_floors", flags)!.SetValue(renderer, floors);
        typeof(LevelRenderer).GetMethod("SetTimelineData", flags)!.Invoke(renderer, [timing]);
        var trail = (PlanetTrail)typeof(LevelRenderer).GetField("_trail", flags)!.GetValue(renderer)!;
        trail.UseTimedEmission = true;
        var update = typeof(LevelRenderer).GetMethod("UpdateAutomaticTrail", flags)!;
        var reset = typeof(LevelRenderer).GetMethod("ResetTrail", flags)!;
        const double end = .9;
        update.Invoke(renderer, [end, true]);
        var coarse = trail.Build(end / timing.Pitch).ToArray();
        foreach (string name in new[] { "_red", "_blue", "_third" })
        {
            object history = typeof(PlanetTrail).GetField(name, flags)!.GetValue(trail)!;
            var times = (double[])history.GetType().GetField("_times", flags)!.GetValue(history)!;
            Assert.That(times.Length, Is.LessThanOrEqualTo(4096),
                "Timed history must scale with emissions rather than crossed tile boundaries.");
        }

        reset.Invoke(renderer, null);
        update.Invoke(renderer, [0d, true]);
        for (int frame = 1; frame <= 900; frame++)
            update.Invoke(renderer, [frame / 1000d, false]);
        var fine = trail.Build(end / timing.Pitch).ToArray();
        Assert.That(coarse, Is.Not.Empty);
        Assert.That(fine, Has.Length.EqualTo(coarse.Length));
        for (int i = 0; i < coarse.Length; i++)
        {
            Assert.That((coarse[i].Center - fine[i].Center).Length, Is.LessThan(.001f));
            Assert.That(coarse[i].Tint, Is.EqualTo(fine[i].Tint));
            Assert.That(coarse[i].Size, Is.EqualTo(fine[i].Size));
        }
    }

    [TestCase(false), TestCase(true)]
    public void PaletteChangesRecolorExistingTrailsWithoutChangingTheirShape(bool timed)
    {
        using var renderer = new LevelRenderer();
        var defaults = ApplicationSettings.PlayerDefaults with { UseOriginalPlanetTrail = timed };
        renderer.ApplyVisualSettings(defaults);
        var trail = (PlanetTrail)typeof(LevelRenderer).GetField("_trail", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(renderer)!;
        trail.RecordPlanet(1, new Vector2(0, 0), PlanetTrail.RedTint, .1);
        trail.RecordPlanet(1, new Vector2(10, 0), PlanetTrail.RedTint, .2);
        trail.RecordPlanet(0, new Vector2(0, 20), PlanetTrail.BlueTint, .1);
        trail.RecordPlanet(0, new Vector2(10, 20), PlanetTrail.BlueTint, .2);
        var thirdTint = new Vector4(.5f, 0, .5f, 1f);
        trail.RecordPlanet(2, new Vector2(0, 40), thirdTint, .1);
        trail.RecordPlanet(2, new Vector2(10, 40), thirdTint, .2);
        var original = trail.Build(.25).ToArray();

        renderer.ApplyVisualSettings(defaults with
        {
            FirePlanetColor = "#00FF00",
            IcePlanetColor = "#FF00FF",
        });
        var recolored = trail.Build(.25).ToArray();

        Assert.That(recolored.Select(sample => (sample.Center, sample.Size, sample.Tint.W)),
            Is.EqualTo(original.Select(sample => (sample.Center, sample.Size, sample.Tint.W))));
        // Original particles spawn within ten pixels of the recorded path; compare matching emissions.
        var fire = recolored.Where(sample => sample.Center.Y < 10).ToArray();
        var ice = recolored.Where(sample => sample.Center.Y is >= 10 and < 30).ToArray();
        var third = recolored.Where(sample => sample.Center.Y >= 30).ToArray();
        Assert.That(fire, Is.Not.Empty);
        Assert.That(ice, Has.Length.EqualTo(fire.Length));
        Assert.That(third, Has.Length.EqualTo(fire.Length));
        for (int i = 0; i < fire.Length; i++)
        {
            Assert.That(fire[i].Tint.Xyz, Is.EqualTo(Vector3.UnitY * fire[i].Tint.Y));
            Assert.That(ice[i].Tint.Xyz, Is.EqualTo(new Vector3(ice[i].Tint.X, 0, ice[i].Tint.X)));
            // The original particle shader multiplies its start and lifetime colours.
            Assert.That(third[i].Tint.Xyz, Is.EqualTo(new Vector3(fire[i].Tint.Y * (timed ? .25f : .5f))));
        }

        renderer.ApplyVisualSettings(defaults);
        Assert.That(trail.Build(.25).ToArray(), Is.EqualTo(original));
    }

    [TestCase(0, 0)]
    [TestCase(50, 6)]
    [TestCase(100, 1)]
    [TestCase(200, 0)]
    public void TrailLengthControlsRetainedHistory(int percent, int firstPosition)
    {
        var trail = new PlanetTrail { ActiveLifetime = PlanetTrail.Lifetime * percent / 100d };
        for (int i = 0; i <= 10; i++)
            trail.RecordPlanet(1, new Vector2(i, 0), PlanetTrail.RedTint, i / 10d);

        var samples = trail.Build(1);
        if (percent == 0)
            Assert.That(samples.Length, Is.Zero);
        else
            Assert.That(samples[0].Center.X, Is.EqualTo(firstPosition));
    }

    [Test]
    public void DenseUniformRampMatchesVaryingTintPathAfterPaletteAndHistoryChanges()
    {
        var cached = new PlanetTrail();
        var reference = new PlanetTrail();
        foreach (Vector4 tint in new[] { PlanetTrail.RedTint, PlanetTrail.BlueTint })
        {
            cached.Clear();
            reference.Clear();
            // This expired point forces the reference to keep evaluating authored
            // tints individually, while the remaining visible histories are equal.
            reference.RecordPlanet(1, new Vector2(-1000, 0), Vector4.Zero, -2);
            for (int i = 0; i < 2000; i++)
            {
                Vector2 position = new(i * 300, i % 2 * 40);
                double time = .2 + i / 10000d;
                cached.RecordPlanet(1, position, tint, time);
                reference.RecordPlanet(1, position, tint, time);
            }
            foreach (Vector3? color in new Vector3?[] { null, new(.2f, .7f, .4f), null })
            {
                cached.FireColorOverride = reference.FireColorOverride = color;
                foreach (double now in new[] { .5, .7 })
                {
                    PlanetTrail.Sample[] expected = reference.Build(now).ToArray();
                    Assert.That(expected, Has.Length.EqualTo(32768));
                    Assert.That(cached.Build(now).ToArray(), Is.EqualTo(expected));
                }
            }
        }
    }

    [Test]
    public void DenseTrailViewportKeepsTheSameVisibleSamplesInOrder()
    {
        var trail = new PlanetTrail();
        trail.RecordPlanet(0, new Vector2(-200000, 0), PlanetTrail.BlueTint, .1);
        trail.RecordPlanet(0, new Vector2(200000, 0), PlanetTrail.BlueTint, .4);
        var view = new FloorRegion(new Vector2(-1000), new Vector2(1000));
        PlanetTrail.Sample[] full = trail.Build(.5).ToArray();
        var expected = full.Where(sample =>
        {
            Vector2 half = new(sample.Size * .5f);
            return view.Intersects(new FloorRegion(sample.Center - half, sample.Center + half));
        }).ToArray();

        Assert.That(full, Has.Length.EqualTo(32768));
        Assert.That(expected, Is.Not.Empty);
        Assert.That(trail.Build(.5, view).ToArray(), Is.EqualTo(expected));
    }

    [Test]
    public void DenseOfflineHistoryKeepsUnexpiredPointsAfterGrowing()
    {
        var trail = new PlanetTrail();
        for (int i = 0; i < 7000; i++)
            trail.RecordPlanet(1, new Vector2(i, 0), PlanetTrail.RedTint, i * .0002, preserveHistory: true);
        var samples = trail.Build(1.4);
        Assert.That(samples[0].Center.X, Is.EqualTo(2300).Within(1));
        Assert.That(samples[^1].Center.X, Is.EqualTo(6999).Within(.01));
    }

    [Test]
    public void TimedEmissionKeepsTheSameRateAtDifferentTravelSpeeds()
    {
        PlanetTrail.Sample[] idle = Emit(0);
        PlanetTrail.Sample[] moving = Emit(500);

        Assert.That(moving, Has.Length.EqualTo(471));
        Assert.That(idle, Has.Length.EqualTo(moving.Length));
        Assert.That(idle.All(sample => sample.Center.LengthSquared <= 100.001f), Is.True);
        for (int i = 0; i < moving.Length; i++)
        {
            Vector2 travel = moving[i].Center - idle[i].Center;
            Assert.That(travel.X, Is.EqualTo(500 * (31 + i) / 501.2).Within(.0001));
            Assert.That(travel.Y, Is.Zero);
        }
        Assert.That(moving[0].Size, Is.LessThan(moving[^1].Size));
        Assert.That(moving[0].Tint.W, Is.LessThan(moving[^1].Tint.W));

        static PlanetTrail.Sample[] Emit(float pathLength)
        {
            var trail = new PlanetTrail { UseTimedEmission = true };
            trail.RecordPlanet(1, Vector2.Zero, PlanetTrail.RedTint, 0);
            trail.RecordPlanet(1, new Vector2(pathLength, 0), PlanetTrail.RedTint, 1);
            var samples = trail.Build(1).ToArray();
            Assert.That(trail.Build(1).ToArray(), Is.EqualTo(samples));
            Assert.That(trail.Build(1.95).IsEmpty, Is.True);
            return samples;
        }
    }

    [TestCase(0, 80)]
    [TestCase(.25, 30.31188f)]
    [TestCase(.503937, 0)]
    [TestCase(.75, 0)]
    public void TimedEmissionUsesTheOriginalSizeOverLifetimeCurve(double age, float expectedSize)
    {
        var trail = new PlanetTrail { UseTimedEmission = true };
        trail.RecordPlanet(1, Vector2.Zero, new Vector4(1, 0, 0, 1), 0);
        trail.RecordPlanet(1, new Vector2(100, 0), new Vector4(1, 0, 0, 1), 1);

        var samples = trail.Build(age * PlanetTrail.Lifetime);

        Assert.That(samples[0].Size, Is.EqualTo(expectedSize).Within(.002));
    }

    [Test]
    public void TimedEmissionUsesTheOriginalSpawnDiskAndMultipliedColorGradients()
    {
        var color = new Vector4(.2f, .5f, .8f, 1f);
        var trail = new PlanetTrail { UseTimedEmission = true };
        trail.RecordPlanet(1, Vector2.Zero, color, 0);
        trail.RecordPlanet(1, Vector2.Zero, color, .1);
        var samples = trail.Build(.1).ToArray();

        Assert.That(samples.Select(sample => sample.Center).Distinct().Count(), Is.GreaterThan(40));
        for (int i = 0; i < samples.Length; i++)
        {
            var sample = samples[i];
            float age = (float)((.1 - i / 501.2) / PlanetTrail.Lifetime);
            float variation = (sample.Tint.W / (1 - age) - .4f) / .2f;
            Assert.That(sample.Center.LengthSquared, Is.LessThanOrEqualTo(100.001f));
            Assert.That(variation, Is.InRange(-.00001f, 1.00001f));
            Vector3 expected = color.Xyz * color.Xyz * (.5f * (1 - .4f * variation) * (1 - .4f * age));
            Assert.That((sample.Tint.Xyz - expected).Length, Is.LessThan(.00001f));
        }
        Assert.That(trail.Build(.1).ToArray(), Is.EqualTo(samples));
    }

    [TestCase(1d)]
    [TestCase(60d)]
    public void TimedEmissionSpawnDirectionsDoNotFormAPeriodicWave(double now)
    {
        var trail = new PlanetTrail { UseTimedEmission = true };
        trail.RecordPlanet(1, Vector2.Zero, PlanetTrail.RedTint, now - PlanetTrail.Lifetime);
        trail.RecordPlanet(1, Vector2.Zero, PlanetTrail.RedTint, now);
        var samples = trail.Build(now).ToArray();
        Assert.That(samples.Length, Is.GreaterThan(450));

        foreach (int lag in new[] { 1, 2 })
        {
            double correlation = 0;
            for (int i = lag; i < samples.Length; i++)
                correlation += Vector2.Dot(samples[i].Center.Normalized(), samples[i - lag].Center.Normalized());
            correlation /= samples.Length - lag;
            Assert.That(Math.Abs(correlation), Is.LessThan(.15),
                $"Spawn directions at lag {lag} must not repeatedly align or alternate across the trail.");
        }
        Assert.That(trail.Build(now).ToArray(), Is.EqualTo(samples));
    }

    [TestCase(false, 100, false)]
    [TestCase(true, 100, false)]
    [TestCase(true, 175, false)]
    [TestCase(true, 175, true)]
    [Explicit("Requires desktop OpenGL."), NonParallelizable, Apartment(ApartmentState.STA)]
    public void RealtimeAndOfflineTrailsFollowTheSamePathAcrossFrameGaps(bool timedEmission, int pitch, bool externalClock)
    {
        bool checkMainThread = GLFWProvider.CheckForMainThread;
        var resolve = Shader.SourceResolver;
        GLFWProvider.CheckForMainThread = false;
        try
        {
            using var window = new NativeWindow(new NativeWindowSettings
            {
                ClientSize = new(640, 480), StartVisible = false, StartFocused = false,
                APIVersion = new(4, 1), Profile = ContextProfile.Core,
            });
            window.MakeCurrent();
            Shader.SourceResolver = ShaderLibrary.ResolveForEngine;
            using var renderer = new LevelRenderer { SkipAudio = true, UseExternalPlaybackClock = externalClock };
            renderer.ApplyVisualSettings(ApplicationSettings.PlayerDefaults with { UseOriginalPlanetTrail = timedEmission });
            var level = new Level(new Dictionary<string, object>
            {
                ["angleData"] = new JArray(new[] { 0, 0, 90, 999 }.Concat(Enumerable.Repeat(0, 16))),
                ["settings"] = new JObject
                {
                    ["version"] = 19, ["bpm"] = 1200, ["offset"] = 0, ["pitch"] = pitch,
                    ["countdownTicks"] = 1, ["songFilename"] = "", ["zoom"] = 100,
                },
                ["actions"] = JArray.Parse("""[{"floor":2,"eventType":"Twirl"}]"""),
                ["decorations"] = new JArray(),
            });
            var floors = level.CreateFloors();
            var timeline = LevelRenderer.BuildTimeline(level, floors);
            renderer.Resize(640, 480);
            Assert.That(renderer.Load(level, Path.Combine(Path.GetTempPath(), "trail-frame-gaps.adofai")), Is.True);
            var clock = Stopwatch.StartNew();
            while (renderer.IsLoading && clock.Elapsed < TimeSpan.FromSeconds(20))
            {
                renderer.Tick(clock.Elapsed.TotalSeconds);
                Thread.Sleep(1);
            }
            Assert.That(renderer.LoadError, Is.Null);
            Assert.That(renderer.IsLoading, Is.False);
            var trail = (PlanetTrail)typeof(LevelRenderer).GetField("_trail", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(renderer)!;

            foreach (double frameSeconds in new[] { .08, 1d / 60, 1d / 240 })
            {
                renderer.EndOfflineRender();
                renderer.Restart();
                if (externalClock)
                    renderer.FollowPreviewClock(0, playing: true, discontinuity: true, runtimeTrack: true);
                else
                    renderer.Play();
                int initialSeek = renderer.PlaybackSeekRevision;
                double start = (double)typeof(LevelRenderer).GetField("_lastFrameTime", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(renderer)!;
                for (double elapsed = frameSeconds; elapsed < .24; elapsed += frameSeconds)
                {
                    renderer.Tick(start + elapsed);
                    if (externalClock)
                        renderer.FollowPreviewClock(elapsed * pitch / 100d, playing: true, discontinuity: false, runtimeTrack: true);
                    renderer.Render();
                }
                renderer.Tick(start + .24);
                if (externalClock)
                {
                    Assert.That(renderer.PlayTime, Is.LessThan(.24 * pitch / 100d));
                    renderer.FollowPreviewClock(.24 * pitch / 100d, playing: true, discontinuity: false, runtimeTrack: true);
                    Assert.That(renderer.PlayTime, Is.EqualTo(.24 * pitch / 100d));
                    Assert.That(renderer.PlaybackSeekRevision, Is.EqualTo(initialSeek));
                }
                renderer.Render();
                double time = renderer.PlayTime;
                double particleTime = timedEmission ? time / (pitch / 100d) : time;
                var realtime = trail.Build(particleTime).ToArray();
                renderer.Pause();
                renderer.Render();
                Assert.That(trail.Build(particleTime).ToArray(), Is.EqualTo(realtime));

                renderer.SeekForOfflineRender(time);
                var offline = trail.Build(particleTime).ToArray();
                Assert.That(realtime, Is.Not.Empty, $"Frame interval {frameSeconds} lost its path.");
                if (timedEmission)
                {
                    var stationary = new PlanetTrail { UseTimedEmission = true };
                    stationary.RecordPlanet(1, Vector2.Zero, PlanetTrail.RedTint, 0);
                    stationary.RecordPlanet(1, Vector2.Zero, PlanetTrail.RedTint, particleTime);
                    var offsets = stationary.Build(particleTime).ToArray();
                    foreach (int id in new[] { 0, 1 })
                    {
                        var particles = realtime.Where(sample => (sample.Tint.X > 0 ? 1 : 0) == id).ToArray();
                        Assert.That(particles, Has.Length.EqualTo(offsets.Length));
                        for (int i = 0; i < particles.Length; i++)
                        {
                            double emissionTime = i / 501.2 * pitch / 100d;
                            int floor = LevelRenderer.FloorAtTime(timeline.EntryTimes, emissionTime);
                            Vector2 pivot = new(floors[floor].position.X, floors[floor].position.Y);
                            float radius = (particles[i].Center - offsets[i].Center - pivot).Length;
                            float expected = timeline.PlanetTrack[floor].Pivot == id ? 0 : Floor.length * 2;
                            Assert.That(radius, Is.EqualTo(expected).Within(.001f), "The path must stay on the planet's orbit.");
                        }
                    }
                    int common = Math.Min(realtime.Length, offline.Length);
                    float deviation = Enumerable.Range(1, common)
                        .Max(i => (realtime[^i].Center - offline[^i].Center).Length);
                    Assert.That(deviation, Is.LessThan(.001f), $"Frame interval {frameSeconds} changed the particle path.");
                    Assert.That(realtime, Has.Length.EqualTo(offline.Length));
                }
                else
                {
                    foreach (var sample in realtime)
                    {
                        var path = offline.Where(other => (other.Tint.Z > 0) == (sample.Tint.Z > 0)).ToArray();
                        float distance = float.PositiveInfinity;
                        for (int i = 1; i < path.Length; i++)
                        {
                            Vector2 from = path[i - 1].Center, delta = path[i].Center - from;
                            float progress = delta.LengthSquared > 0
                                ? Math.Clamp(Vector2.Dot(sample.Center - from, delta) / delta.LengthSquared, 0, 1) : 0;
                            distance = Math.Min(distance, (sample.Center - from - delta * progress).Length);
                        }
                        Assert.That(distance, Is.LessThan(2f), $"Frame interval {frameSeconds} cut across an orbit.");
                    }
                }
                renderer.EndOfflineRender();
                renderer.Seek(time / 2);
                renderer.Render();
                Assert.That(trail.SampleCount, Is.Zero, "Seeking must not connect to the previous path.");
            }
            Assert.That(GL.GetError(), Is.EqualTo(ErrorCode.NoError));
        }
        finally
        {
            Shader.SourceResolver = resolve;
            GLFWProvider.CheckForMainThread = checkMainThread;
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    [Explicit("Requires desktop OpenGL."), NonParallelizable, Apartment(ApartmentState.STA)]
    public void OfflineFramesKeepTheTrailWhenThePlanetsReturnToTheirStartingPositions(bool timedEmission)
    {
        bool checkMainThread = GLFWProvider.CheckForMainThread;
        var resolve = Shader.SourceResolver;
        GLFWProvider.CheckForMainThread = false;
        try
        {
            using var window = new NativeWindow(new NativeWindowSettings
            {
                ClientSize = new(640, 480), StartVisible = false, StartFocused = false,
                APIVersion = new(4, 1), Profile = ContextProfile.Core,
            });
            window.MakeCurrent();
            Shader.SourceResolver = ShaderLibrary.ResolveForEngine;
            using var renderer = new LevelRenderer { SkipAudio = true };
            var settings = ApplicationSettings.PlayerDefaults with { UseOriginalPlanetTrail = timedEmission };
            renderer.ApplyVisualSettings(settings);
            var level = new Level(new Dictionary<string, object>
            {
                ["angleData"] = new JArray(Enumerable.Range(0, 400).Select(i => i % 2 * 180)),
                ["settings"] = JObject.Parse("""
                    {"version":19,"bpm":14400,"offset":0,"countdownTicks":1,"songFilename":"","zoom":100}
                    """),
                ["actions"] = new JArray(),
                ["decorations"] = new JArray(),
            });
            renderer.Resize(640, 480);
            Assert.That(renderer.Load(level, Path.Combine(Path.GetTempPath(), "offline-trail-loop.adofai")), Is.True);
            var clock = Stopwatch.StartNew();
            while (renderer.IsLoading && clock.Elapsed < TimeSpan.FromSeconds(20))
            {
                renderer.Tick(clock.Elapsed.TotalSeconds);
                Thread.Sleep(1);
            }
            Assert.That(renderer.LoadError, Is.Null);
            Assert.That(renderer.IsLoading, Is.False);

            PlanetTrail trail = (PlanetTrail)typeof(LevelRenderer)
                .GetField("_trail", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(renderer)!;
            renderer.SeekForOfflineRender(0);
            renderer.Render();
            Assert.That(trail.SampleCount, Is.Zero, "No trail has formed at the start of the chart.");
            for (int frame = 1; frame <= 12; frame++)
            {
                renderer.SeekForOfflineRender(frame / 60.0);
                renderer.Render();
                Assert.That(trail.SampleCount, Is.GreaterThan(0), $"Frame {frame} lost its trail.");
            }

            renderer.EndOfflineRender();
            renderer.SeekForOfflineRender(1.25);
            renderer.Render();
            int samples = trail.SampleCount;
            Assert.That(samples, Is.GreaterThan(0), "A late initial frame needs its recent trail history.");
            renderer.SeekForOfflineRender(1.25);
            renderer.Render();
            Assert.That(trail.SampleCount, Is.EqualTo(samples));
            renderer.ApplyVisualSettings(settings with
            {
                FirePlanetColor = "#00FF00", IcePlanetColor = "#FF00FF",
            });
            renderer.Render();
            Assert.That(trail.SampleCount, Is.EqualTo(samples));
            var recolored = trail.Build(1.25).ToArray();
            Assert.That(recolored.Any(sample => sample.Tint.Y > 0f && sample.Tint.X == 0f), Is.True);
            Assert.That(recolored.Any(sample => sample.Tint.X > 0f && sample.Tint.X == sample.Tint.Z), Is.True);

            renderer.ApplyVisualSettings(settings with { PlanetTrailPercent = 0 });
            renderer.SeekForOfflineRender(1.25);
            renderer.Render();
            Assert.That(trail.SampleCount, Is.Zero);
            renderer.ApplyVisualSettings(settings);
            renderer.SeekForOfflineRender(1.25);
            renderer.Render();
            Assert.That(trail.SampleCount, Is.EqualTo(samples));
            Assert.That(GL.GetError(), Is.EqualTo(ErrorCode.NoError));
        }
        finally
        {
            Shader.SourceResolver = resolve;
            GLFWProvider.CheckForMainThread = checkMainThread;
        }
    }
}
