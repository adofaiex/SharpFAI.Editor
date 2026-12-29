using System.Diagnostics;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SharpFAI.Player.Desktop;
using SharpFAI.Player.Engine.Play;
using SharpHook.Data;
using SharpHook.Testing;

namespace SharpFAI.Player.Tests;

public class TestManualPlayKeyboard
{
    private static void Activate(ManualPlayKeyboard keyboard)
    {
        Assert.That(SpinWait.SpinUntil(() =>
        {
            keyboard.Update(true);
            return keyboard.IsActive;
        }, TimeSpan.FromSeconds(3)), Is.True);
    }

    [Test]
    public void HookCapturesBeforeDrainAndFiltersWindowDuplicatesAndRepeats()
    {
        var clock = Stopwatch.StartNew();
        var input = new PlayInput { Enabled = true };
        var hook = new TestGlobalHook();
        using var keyboard = new ManualPlayKeyboard(clock,
            (args, down, time) => input.Push(args.Key, down, time), () => hook);
        Activate(keyboard);
        hook.SimulateKeyPress(KeyCode.VcA);
        hook.SimulateKeyPress(KeyCode.VcA);
        hook.SimulateKeyRelease(KeyCode.VcA);
        hook.SimulateKeyPress(KeyCode.VcA);
        double captured = clock.Elapsed.TotalSeconds;
        keyboard.WindowKey(new(Keys.A, 0, 0, false), true);
        keyboard.WindowKey(new(Keys.A, 0, 0, false), false);
        Assert.That(input.PendingCount, Is.Zero);
        keyboard.Drain();
        var events = input.Pending.ToArray();
        Assert.That(events.Select(e => e.Pressed), Is.EqualTo(new[] { true, false, true }));
        Assert.That(events.Select(e => e.Time), Is.Ordered);
        Assert.That(events.All(e => e.Time <= captured && e.Code == (int)Keys.A), Is.True);
    }

    [Test]
    public void OnlyForegroundSimulatedLettersBypassWindowDelivery()
    {
        bool focused = true;
        var hook = new TestGlobalHook { EventMask = _ => EventMask.SimulatedEvent };
        var input = new PlayInput { Enabled = true };
        using var keyboard = new ManualPlayKeyboard(Stopwatch.StartNew(),
            (args, down, time) => input.Push(args.Key, down, time), () => hook, () => focused);
        Activate(keyboard);
        foreach (var ch in "ASDFGHJKL")
        {
            hook.SimulateKeyPress((KeyCode)ch);
            hook.SimulateKeyRelease((KeyCode)ch);
        }
        keyboard.Drain();
        Assert.That(input.PendingCount, Is.EqualTo(18));
        Assert.That(hook.SuppressedEvents, Has.Count.EqualTo(18));
        focused = false;
        hook.SimulateKeyPress(KeyCode.VcA);
        hook.SimulateKeyRelease(KeyCode.VcA);
        keyboard.Drain();
        Assert.That(input.PendingCount, Is.EqualTo(18));
        focused = true;
        hook.SimulateKeyPress(KeyCode.VcSpace);
        hook.SimulateKeyRelease(KeyCode.VcSpace);
        hook.EventMask = _ => EventMask.SimulatedEvent | EventMask.LeftCtrl;
        hook.SimulateKeyPress(KeyCode.VcA);
        hook.SimulateKeyRelease(KeyCode.VcA);
        hook.EventMask = _ => EventMask.None;
        hook.SimulateKeyPress(KeyCode.VcA);
        hook.SimulateKeyRelease(KeyCode.VcA);
        keyboard.Drain();
        Assert.That(input.PendingCount, Is.EqualTo(24));
        Assert.That(hook.SuppressedEvents, Has.Count.EqualTo(18));
    }

    [Test]
    public void SustainsEightThousandTapsPerSecondAcrossAStalledFrame()
    {
        const int rate = 8_000, seconds = 3;
        var hook = new TestGlobalHook();
        var clock = new Stopwatch();
        var input = new PlayInput { Enabled = true };
        using var keyboard = new ManualPlayKeyboard(clock,
            (args, down, time) => input.Push(args.Key, down, time), () => hook);
        Activate(keyboard);
        var producer = Task.Run(() =>
        {
            clock.Start();
            for (int i = 0; i < rate * seconds; i++)
            {
                long due = (long)i * Stopwatch.Frequency / rate;
                while (clock.ElapsedTicks < due) Thread.SpinWait(32);
                var key = (KeyCode)((int)KeyCode.VcA + i % 8);
                hook.SimulateKeyPress(key);
                hook.SimulateKeyRelease(key);
            }
            return clock.Elapsed.TotalSeconds;
        });

        int received = 0, largestBatch = 0;
        double lastTime = 0;
        // Accumulate more than the initial buffer capacity, then resume at roughly 60 FPS.
        Thread.Sleep(1100);
        while (!producer.IsCompleted)
        {
            ReadFrame();
            Thread.Sleep(16);
        }
        double duration = producer.GetAwaiter().GetResult();
        ReadFrame();
        TestContext.Out.WriteLine($"{received / 2} taps in {duration:F4}s, largest batch: {largestBatch} events");
        Assert.That(received, Is.EqualTo(2 * rate * seconds));

        void ReadFrame()
        {
            double frameEnd = keyboard.Drain()!.Value;
            largestBatch = Math.Max(largestBatch, input.PendingCount);
            foreach (var e in input.Pending)
            {
                if (e.Pressed != (received % 2 == 0) || e.Code != (int)Keys.A + received / 2 % 8 ||
                    e.Time < lastTime || e.Time > frameEnd)
                    Assert.Fail($"Unexpected event {received} at {e.Time}, frame [{lastTime}, {frameEnd}]");
                lastTime = e.Time;
                received++;
            }
            lastTime = frameEnd;
            input.Clear();
        }
    }

    [Test]
    public void KeysArrivingDuringDrainStayQueuedForTheNextFrame()
    {
        var hook = new TestGlobalHook();
        var changes = new List<bool>();
        using var keyboard = new ManualPlayKeyboard(Stopwatch.StartNew(), (_, down, _) =>
        {
            changes.Add(down);
            if (down) hook.SimulateKeyRelease(KeyCode.VcA);
        }, () => hook);
        Activate(keyboard);
        hook.SimulateKeyPress(KeyCode.VcA);
        keyboard.Drain();
        Assert.That(changes, Is.EqualTo(new[] { true }));
        keyboard.Drain();
        Assert.That(changes, Is.EqualTo(new[] { true, false }));
    }

    [Test]
    public void HeldWindowKeyDoesNotRetriggerAndShortcutModifiersSurviveDispatch()
    {
        var hook = new TestGlobalHook();
        var changes = new List<(Keys Key, bool Down, bool Alt)>();
        using var keyboard = new ManualPlayKeyboard(Stopwatch.StartNew(),
            (args, down, _) => changes.Add((args.Key, down, args.Alt)), () => hook);
        keyboard.WindowKey(new(Keys.M, 0, 0, false), true);
        Activate(keyboard);
        hook.SimulateKeyPress(KeyCode.VcM);
        hook.SimulateKeyRelease(KeyCode.VcM);
        hook.EventMask = _ => EventMask.RightAlt;
        hook.SimulateKeyPress(KeyCode.VcN);
        keyboard.Drain();
        Assert.That(changes, Is.EqualTo(new[] { (Keys.M, true, false), (Keys.M, false, false), (Keys.N, true, true) }));
    }

    [Test]
    public void LosingFocusDiscardsQueuedKeysAndAllowsANewPressAfterRestart()
    {
        var hooks = new[] { new TestGlobalHook(), new TestGlobalHook() };
        int next = 0;
        var keys = new List<Keys>();
        using var keyboard = new ManualPlayKeyboard(Stopwatch.StartNew(),
            (args, _, _) => keys.Add(args.Key), () => hooks[next++]);
        Activate(keyboard);
        hooks[0].SimulateKeyPress(KeyCode.VcLeftShift);
        keyboard.Drain();
        hooks[0].SimulateKeyPress(KeyCode.VcB);
        keyboard.Reset();
        keyboard.Drain();
        Activate(keyboard);
        Assert.That(hooks[0].IsDisposed, Is.True);
        hooks[1].SimulateKeyPress(KeyCode.VcLeftShift);
        keyboard.Drain();
        Assert.That(keys, Is.EqualTo(new[] { Keys.LeftShift, Keys.LeftShift }));
    }

    [Test]
    public void UnavailableHookKeepsWindowInputWithoutRetryingEachFrame()
    {
        var hook = new TestGlobalHook { RunResult = UioHookResult.Failure };
        int attempts = 0;
        var changes = new List<bool>();
        using var keyboard = new ManualPlayKeyboard(Stopwatch.StartNew(),
            (_, down, _) => changes.Add(down), () => { attempts++; return hook; });
        keyboard.Update(true);
        keyboard.Update(true);
        keyboard.WindowKey(new(Keys.Space, 0, 0, false), true);
        keyboard.WindowKey(new(Keys.Space, 0, 0, true), true);
        keyboard.WindowKey(new(Keys.Space, 0, 0, false), false);
        Assert.That(attempts, Is.EqualTo(1));
        Assert.That(changes, Is.EqualTo(new[] { true, false }));
    }

    [Test]
    public void HookCoversEverySupportedWindowKey()
    {
        var mapped = Enum.GetValues<KeyCode>().Select(ManualPlayKeyboard.MapKey).ToHashSet();
        Assert.That(Enum.GetValues<Keys>().Except(mapped), Is.EquivalentTo(new[] { Keys.F25 }));
        Assert.That(ManualPlayKeyboard.MapKey(KeyCode.VcNumPadEnter), Is.EqualTo(Keys.KeyPadEnter));
        Assert.That(ManualPlayKeyboard.MapKey(KeyCode.VcUndefined), Is.EqualTo(Keys.Unknown));
    }
}
