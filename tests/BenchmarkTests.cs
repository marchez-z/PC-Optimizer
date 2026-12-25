// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using PCOptimizer;

static partial class Tests
{
    static void BenchmarkTests()
    {
        Check(Benchmark.Middle(new List<double> { 3, 1, 2 }) == 2, "benchmark: the middle value");
        Check(Benchmark.Middle(new List<double> { 4, 1, 2, 3 }) == 2.5 && Benchmark.Middle(new List<double>()) == 0, "benchmark: the middle of an even number of values, and of none");
        CompareTests();
        RunTests();
        DamagedTests();
        ThreadTests();
    }

    static List<double> Rounds(params double[] v) { return v.ToList(); }

    static Benchmark.Measure Made(string id, bool less, Func<double> run)
    {
        return new Benchmark.Measure { Id = id, Name = new Txt(id, id), Note = new Txt(id, id), Unit = "x", LessIsBetter = less, Noise = 5, Run = t => run() };
    }

    static void CompareTests()
    {
        Benchmark.Measure more = Made("more", false, null), less = Made("less", true, null);
        List<double> low = Rounds(100, 101, 99, 100, 102), high = Rounds(110, 111, 109, 110, 112);
        Check(Benchmark.Compare(more, low, high) == Benchmark.Change.Better && Benchmark.Compare(more, high, low) == Benchmark.Change.Worse, "benchmark: more is better, both ways");
        Check(Benchmark.Compare(less, low, high) == Benchmark.Change.Worse && Benchmark.Compare(less, high, low) == Benchmark.Change.Better, "benchmark: less is better, both ways");
        Check(Benchmark.Gain(more, low, high) == 10 && Benchmark.Gain(less, low, high) == -10, "benchmark: above zero always means better");
        Check(Benchmark.Compare(more, low, Rounds(104, 105, 103.5, 104, 104.5)) == Benchmark.Change.Same, "benchmark: clearly apart but below the noise is no difference");
        Check(Benchmark.Compare(more, Rounds(100, 101, 99, 100, 109.5), high) == Benchmark.Change.Same, "benchmark: one round that reaches the other side is enough for no difference");
        Check(Benchmark.Compare(more, low, Rounds(110, 111, 109, 60, 112)) == Benchmark.Change.Same, "benchmark: one disturbed round gives no verdict, and does not count as unsteady");
        Check(Benchmark.Compare(more, low, Rounds(150, 170, 110, 190, 130)) == Benchmark.Change.Unsteady && Benchmark.Compare(more, Rounds(150, 170, 110, 190, 130), low) == Benchmark.Change.Unsteady, "benchmark: rounds far apart on either side are not steady enough");
        Check(Benchmark.Compare(more, low, Rounds(150, 142, 158, 142, 158)) == Benchmark.Change.Unsteady && Benchmark.Compare(more, low, Rounds(150, 143, 157, 143, 157)) == Benchmark.Change.Better, "benchmark: steady enough means no further apart than twice the noise");
        Check(Benchmark.Compare(more, null, high) == Benchmark.Change.Same && Benchmark.Compare(more, low, null) == Benchmark.Change.Same && Benchmark.Compare(more, Rounds(1, 1), Rounds(9, 9)) == Benchmark.Change.Same && Benchmark.Compare(more, low, Rounds(200, 200)) == Benchmark.Change.Same && Benchmark.Compare(more, Rounds(50, 50), high) == Benchmark.Change.Same, "benchmark: too few rounds give no verdict");

        // An unchanged PC: 2 % between the rounds, 1 % between two measurements.
        Random random = new Random(5);
        Func<double> bell = () => Enumerable.Range(0, 12).Sum(x => random.NextDouble()) - 6;
        Func<double, List<double>> side = middle => { double run = middle * (1 + bell() * 0.01); return Enumerable.Range(0, Benchmark.Rounds).Select(x => run * (1 + bell() * 0.02)).ToList(); };
        int wrong = 0, seen = 0;
        for (int i = 0; i < 4000; i++)
        {
            Benchmark.Change same = Benchmark.Compare(more, side(100), side(100));
            if (same == Benchmark.Change.Better || same == Benchmark.Change.Worse) wrong++;
            if (Benchmark.Compare(more, side(100), side(110)) == Benchmark.Change.Better) seen++;
        }
        Check(wrong < 4000 * 0.02, "benchmark: an unchanged PC gets a verdict in less than 2 of 100 cases (" + wrong + " of 4000)");
        Check(seen > 4000 * 0.9, "benchmark: a real 10 % is seen in more than 90 of 100 cases (" + seen + " of 4000)");

        Func<Benchmark.Result> made = () => new Benchmark.Result { When = 1, Version = Benchmark.Version, Pc = "a", Busy = 5 };
        Func<Action<Benchmark.Result>, string> differs = change => { Benchmark.Result a = made(); change(a); string one = Benchmark.Differs(made(), a), two = Benchmark.Differs(a, made()); return one == two ? one : "not the same both ways"; };
        Check(differs(r => { }) == null && differs(r => r.Busy = 14) == null && Benchmark.Differs(null, made()) == null && Benchmark.Differs(made(), null) == null, "benchmark: results of the same PC can be compared");
        string[] why = { differs(r => r.Version = 0), differs(r => r.Pc = "b"), differs(r => r.Pc = null), differs(r => r.Battery = true), differs(r => r.Busy = 15), differs(r => r.Busy = int.MinValue) };
        Check(why.All(w => w != null) && why[0].Contains("version") && why[1].Contains("hardware") && why[2] == why[1] && why[3].Contains("battery") && why[4].Contains("Other programs") && why[5] == why[4], "benchmark: another version, PC, power source or much busier programs are named");
        Txt.Italian = true;
        Check(differs(r => r.Version = 0) != why[0] && differs(r => r.Pc = "b") != why[1] && differs(r => r.Battery = true) != why[3] && differs(r => r.Busy = 40) != why[4], "benchmark: the reasons exist in Italian");
        Txt.Italian = false;
    }

    static void RunTests()
    {
        List<string> order = new List<string>();
        List<int> steps = new List<int>();
        Dictionary<string, int> turn = new Dictionary<string, int>();
        // 1000 in the warm-up round, then 1, 2, 3...
        Func<string, Func<double>> count = id => () => { int n; turn.TryGetValue(id, out n); turn[id] = n + 1; order.Add(id); return n == 0 ? 1000 : n; };
        Benchmark.Result r = Benchmark.Run(new List<Benchmark.Measure> { Made("a", false, count("a")), Made("b", false, count("b")) }, 3, (text, now, all) => { steps.Add(now * 100 / all); });
        Check(string.Join("", order) == "abababab", "benchmark: the measures take turns: " + string.Join("", order));
        Check(r.Values["a"].SequenceEqual(new double[] { 1, 2, 3 }) && r.Values["b"].Count == 3, "benchmark: the warm-up round does not count");
        Check(steps.SequenceEqual(steps.OrderBy(x => x)) && steps.Last() == 100, "benchmark: progress only goes forward, up to the end");
        Check(Math.Abs((DateTime.UtcNow - new DateTime(r.When)).TotalMinutes) < 5 && r.Version == Benchmark.Version && r.Battery == Native.OnBattery() && r.Busy >= 0 && r.Busy <= 100, "benchmark: a result knows when and how it was measured");
        string cpu = Hardware.Cpu;
        List<string> gpus = Hardware.Gpus;
        double ram = Hardware.RamGb;
        int build = Hardware.Build;
        try
        {
            Hardware.Cpu = "Ryzen";
            Hardware.Gpus = new List<string> { "RTX", "Microsoft Remote Display Adapter", "Intel", "DisplayLink USB Device", "Parsec Virtual Display Adapter" };
            Hardware.RamGb = 31.8;
            Hardware.Build = 26200;
            r = Benchmark.Run(new List<Benchmark.Measure> { Made("a", false, () => 1) }, 1, (text, now, all) => { });
            Check(r.Pc == "Ryzen | Intel, RTX | 32 GB | 26200", "benchmark: a result knows the parts it was measured with, in a fixed order, and no names: " + r.Pc);
        }
        finally { Hardware.Cpu = cpu; Hardware.Gpus = gpus; Hardware.RamGb = ram; Hardware.Build = build; }

        int tries = 0, later = 0;
        List<Benchmark.Measure> some = new List<Benchmark.Measure>
        {
            Made("never", false, () => { tries++; throw new NotSupportedException(); }), Made("good", false, () => 7),
            Made("nothing", false, () => 0), Made("strange", false, () => double.NaN), Made("late", false, () => { if (later++ == 2) throw new TimeoutException(); return 7; })
        };
        r = Benchmark.Run(some, 3, (text, now, all) => { });
        Check(r.Values.Count == 1 && r.Values["good"].Count == 3 && tries == 1, "benchmark: a measure that fails is left out, also when it fails later, and the others go on");

        bool wrong = false;
        try { Benchmark.Run(new List<Benchmark.Measure> { Made("bug", false, () => { throw new InvalidOperationException(); }) }, 1, (text, now, all) => { }); } catch (InvalidOperationException) { wrong = true; }
        Check(wrong, "benchmark: a mistake in the app is not hidden");
        int ran = 0;
        bool stopped = false;
        try { Benchmark.Run(new List<Benchmark.Measure> { Made("one", false, () => ++ran) }, 5, (text, now, all) => { if (now == 2) throw new OperationCanceledException(); }); } catch (OperationCanceledException) { stopped = true; }
        Check(stopped && ran == 2, "benchmark: can be stopped before every measure");
        // Other programs that keep half of the processor busy, none, and more than there is.
        Func<long> others = Benchmark.Others;
        Func<double, int> busy = part =>
        {
            Stopwatch time = Stopwatch.StartNew();
            Benchmark.Others = () => (long)(time.Elapsed.Ticks * Environment.ProcessorCount * part);
            try { return Benchmark.Run(new List<Benchmark.Measure> { Made("one", false, () => { Thread.Sleep(150); return 1; }) }, 1, (text, now, all) => { }).Busy; } finally { Benchmark.Others = others; }
        };
        int half = busy(0.5);
        Check(half > 30 && half < 70 && busy(0) == 0 && busy(-1) == 0 && busy(9) == 100, "benchmark: a result knows how busy other programs were: " + half + " %");

        Func<bool> unplugged = Benchmark.Unplugged;
        try { Benchmark.Unplugged = () => true; Check(Benchmark.Run(new List<Benchmark.Measure> { Made("one", false, () => 1) }, 1, (text, now, all) => { }).Battery, "benchmark: a result knows that it was measured on battery"); } finally { Benchmark.Unplugged = unplugged; }
        string pulled = null;
        int looks = 0;
        try { Benchmark.Unplugged = () => ++looks > 3; Benchmark.Run(new List<Benchmark.Measure> { Made("one", false, () => 1) }, 5, (text, now, all) => { }); } catch (InvalidOperationException e) { pulled = e.Message; } finally { Benchmark.Unplugged = unplugged; }
        Check(pulled != null && pulled.Contains("power cable"), "benchmark: a laptop unplugged in the middle gives no result: " + pulled);
        TimeSpan longest = Benchmark.Longest;
        string slept = null;
        try { Benchmark.Longest = TimeSpan.FromMilliseconds(-1); Benchmark.Run(new List<Benchmark.Measure> { Made("one", false, () => 1) }, 1, (text, now, all) => { }); } catch (TimeoutException e) { slept = e.Message; } finally { Benchmark.Longest = longest; }
        Check(slept != null && slept.Contains("sleep"), "benchmark: a run that took too long is thrown away: " + slept);

        Func<Txt, bool> both = t => { string en = t.ToString(); Txt.Italian = true; string it = t.ToString(); Txt.Italian = false; return en != it; };
        Check(Benchmark.All.Select(m => m.Id).Distinct().Count() == Benchmark.All.Count && Benchmark.All.All(m => m.Noise > 0 && both(m.Name) && both(m.Note)), "benchmark: every measure has its own id, a limit and both languages");
    }

    static void DamagedTests()
    {
        Benchmark.Measure m = Benchmark.All[0];
        Func<List<double>, Benchmark.Result> with = v => new Benchmark.Result { When = 1, Values = new Dictionary<string, List<double>> { { m.Id, v } } };
        Check(Benchmark.Usable(with(Rounds(1, 2, 3))), "benchmark: a whole result can be used");
        Check(new[] { null, Rounds(), Rounds(1, -2, 3), Rounds(1, 0, 3), Rounds(1, double.NaN), Rounds(1, double.PositiveInfinity), Rounds(1, 1e300), Enumerable.Repeat(1.0, 100000).ToList() }.All(v => !Benchmark.Usable(with(v)) && Benchmark.Of(with(v), m) == null), "benchmark: missing, negative, impossible and far too many values are ignored");
        Check(!Benchmark.Usable(null) && !Benchmark.Usable(new Benchmark.Result()) && !Benchmark.Usable(new Benchmark.Result { When = 1, Values = null }) && Benchmark.Of(null, m) == null, "benchmark: an empty result is ignored");
        Check(new[] { 0L, -5, long.MaxValue }.All(when => { Benchmark.Result r = with(Rounds(1, 2, 3)); r.When = when; return !Benchmark.Usable(r); }), "benchmark: a result without a real date is ignored");
        Check(!Benchmark.Usable(new Benchmark.Result { When = 1, Values = new Dictionary<string, List<double>> { { "other", Rounds(1, 2, 3) } } }), "benchmark: a result with unknown measures only is ignored");
    }

    static void ThreadTests()
    {
        int sum = 0;
        Benchmark.Together(4, (n, start) => { if (start > 0) Interlocked.Add(ref sum, 1 << n); });
        Check(sum == 15, "benchmark: every thread runs once");
        Exception seen = null;
        try { Benchmark.Together(3, (n, start) => { if (n == 1) throw new OutOfMemoryException("made up"); }); } catch (OutOfMemoryException e) { seen = e; }
        Check(seen != null && seen.Message == "made up", "benchmark: an error on another thread comes back instead of ending the app");
        // A command prompt that waits for a key, as where a company forbids it.
        Stopwatch time = Stopwatch.StartNew();
        bool given = false;
        try { Benchmark.Start(1, "/d /c pause", 300); } catch (TimeoutException) { given = true; }
        Check(given && time.ElapsedMilliseconds < 5000, "benchmark: a program that hangs is given up");
        // Not at reduced speed while measuring, and back to normal afterwards.
        int[] during = { 1, 9, 9 }, after = { 1, 9, 9 };
        Benchmark.Run(new List<Benchmark.Measure> { Made("one", false, () => { GetProcessInformation(new IntPtr(-1), 4, during, 12); return 1; }) }, 1, (text, now, all) => { });
        bool known = GetProcessInformation(new IntPtr(-1), 4, after, 12);
        Check(!known || during[1] == 1 && during[2] == 0 && after[1] == 0, "benchmark: Windows does not slow the measurement down, and decides again afterwards" + (known ? "" : " (not known to this Windows)"));
    }

    [DllImport("kernel32.dll")] static extern bool GetProcessInformation(IntPtr process, int kind, [In, Out] int[] state, int size);

    /// A made-up result. Gain is what each test gained compared with the first, in percent.
    static Benchmark.Result Made(DateTime when, Func<Benchmark.Measure, double> gain)
    {
        Dictionary<string, double> usual = new Dictionary<string, double> { { "cpu-one", 272 }, { "cpu-all", 3274 }, { "memory", 89.4 }, { "graphics", 29.3 }, { "drive-small", 40.2 }, { "drive-large", 2270 }, { "wake", 3.9 }, { "start", 18.3 } };
        Benchmark.Result r = new Benchmark.Result { When = when.ToUniversalTime().Ticks, Pc = "made up | 32 GB | 26200", Version = Benchmark.Version };
        double[] rounds = { 1, 1.004, 0.995, 1.007, 0.998 };
        foreach (Benchmark.Measure m in Benchmark.All)
        {
            double much = usual.ContainsKey(m.Id) ? usual[m.Id] : 5, g = gain(m) / 100;
            r.Values[m.Id] = rounds.Select(x => much * x * (m.LessIsBetter ? 1 - g : 1 + g)).ToList();
        }
        return r;
    }

    static async Task BenchmarkPageTests(string shots)
    {
        Txt.Italian = false;
        Engine e = NewEngine();
        List<Tweak> tweaks = new List<Tweak> { Reg("one", "B1", 1, false) };
        tweaks[0].Restart = true;
        string file = Path.Combine(dir, "bench.json"), asked = null, copied = null;
        bool answer = false, battery = false;
        int runs = 0, load = 3;
        // Two minutes of the same day, with a restart in between.
        DateTime early = DateTime.Today.AddMinutes(1), later = DateTime.Today.AddMinutes(3), started = DateTime.Today.AddMinutes(2).ToUniversalTime();
        Benchmark.Measure one = Benchmark.All.First(x => !x.LessIsBetter), less = Benchmark.All.First(x => x.LessIsBetter), other = Benchmark.All.Last();
        Ram.State mem = new Ram.State { Total = 16L << 30, Free = 8L << 30 };
        Func<Action<string, int, int>, Benchmark.Result> measure = step => Made(early, x => 0);
        Func<string, MainWindow> window = settings =>
        {
            MainWindow n = new MainWindow(e, () => Scan.Of(tweaks, e.Journal), new Settings(settings));
            n.RunBenchmark = step => { runs++; return measure(step); };
            n.PcLoad = () => load; n.OnBattery = () => battery; n.PcStarted = () => started; n.LookAtRam = () => mem;
            n.Question = (t, y, no) => { asked = t; return answer; };
            n.Copy = t => copied = t; n.AskPoint = () => false;
            n.Window.ShowActivated = false; n.Window.ShowInTaskbar = false; n.Window.WindowStartupLocation = WindowStartupLocation.Manual; n.Window.Left = -5000; n.Window.Top = 0;
            return n;
        };
        MainWindow m = window(file);
        m.Window.Show();
        await m.Refresh();
        ContentControl page = (ContentControl)m.Window.FindName("Page");
        TextBlock msg = (TextBlock)m.Window.FindName("Message");
        StackPanel nav = (StackPanel)m.Window.FindName("Nav");
        Func<string, Button> tagged = tag => All<Button>(page).SingleOrDefault(b => (string)b.Tag == tag);
        Func<string, bool> says = text => Words(page).Any(w => w.Contains(text));
        Func<Settings.Data> saved = () => new Settings(file).Now;
        Func<string, Task> press = async tag => { Click(tagged(tag)); await Until(() => nav.IsEnabled); m.Window.UpdateLayout(); };
        // Puts results straight into the file and opens a new window on it, as after a restart.
        Func<Benchmark.Result, Benchmark.Result, Task> reopen = async (b, a) =>
        {
            m.Window.Close();
            Settings s = new Settings(file); s.Now.BenchBefore = b; s.Now.BenchAfter = a; s.Save();
            m = window(file);
            m.Window.Show();
            await m.Refresh();
            page = (ContentControl)m.Window.FindName("Page"); msg = (TextBlock)m.Window.FindName("Message"); nav = (StackPanel)m.Window.FindName("Nav");
            Open(m, "benchmark");
        };

        // Home says it before the first Apply, when it is not too late.
        Open(m, "Fps"); All<CheckBox>(page).Single(c => c.Tag == null && c.IsEnabled).IsChecked = true;
        Open(m, "home");
        Check(says("To see whether it helps, measure first: Tools > Benchmark."), "bench page: Home says to measure before applying");
        Shot(m.Window, Path.Combine(shots, "home-measure-first.png"), 840);
        Open(m, "Fps"); All<CheckBox>(page).Single(c => c.Tag == null && c.IsEnabled).IsChecked = false;

        Open(m, "benchmark");
        Check(says("Takes about 45 seconds. Close other programs and do not use the PC meanwhile. Writes a 256 MB temporary file") && tagged("bench-before") != null && tagged("bench-after") == null && tagged("bench-reset") == null && says("not the FPS inside a game"), "bench page: the first visit offers only Measure before");
        Check(runs == 0, "bench page: opening it measures nothing");
        Shot(m.Window, Path.Combine(shots, "bench-en-first.png"), 840);

        // Before it starts.
        mem.Games.Add("Dota 2");
        await press("bench-before");
        Check(runs == 0 && msg.Text == "A game is running, so nothing was measured. Close it first: Dota 2.", "bench page: does not start while a game runs, and names it");
        mem.Games.Clear();
        load = 42; await press("bench-before");
        Check(runs == 0 && asked.StartsWith("Other programs are using 42 % of the processor.") && msg.Text == "Cancelled. Nothing was saved." && saved().BenchBefore == null, "bench page: asks on a busy PC, and no means no");
        load = 25; battery = true; asked = null; await press("bench-before");
        Check(runs == 0 && asked.StartsWith("The PC runs on battery"), "bench page: asks on battery");
        battery = false; started = DateTime.UtcNow.AddMinutes(-1); asked = null; await press("bench-before");
        Check(runs == 0 && asked.StartsWith("The PC has just started"), "bench page: advises to wait right after the start");
        started = DateTime.Today.AddMinutes(2).ToUniversalTime().AddDays(-1);

        // A run that is cancelled, fails, takes too long or meets a game leaves nothing behind.
        ManualResetEvent go = new ManualResetEvent(false);
        measure = step => { step("Memory delay", 11, 54); go.WaitOne(5000); step("Memory delay", 12, 54); return Made(early, x => 0); };
        Button pressed = tagged("bench-before");
        int before = runs;
        // Twice at once, before the page has changed.
        Click(pressed); Click(pressed);
        await Until(() => says("12 of 54: Memory delay"));
        m.Window.UpdateLayout();
        Check(!nav.IsEnabled && says("Please do not use the PC meanwhile") && tagged("bench-cancel").IsEnabled && !((Button)m.Window.FindName("Apply")).IsEnabled, "bench page: shows the progress, and only Cancel can be pressed");
        Shot(m.Window, Path.Combine(shots, "bench-en-working.png"), 700);
        Click(pressed); await Task.Delay(60);
        Check(runs == before + 1, "bench page: a second press during a run does nothing");
        Click(tagged("bench-cancel"));
        Check(says("Stopping. This can take a few seconds.") && !nav.IsEnabled, "bench page: Cancel answers at once, also while a test still runs");
        go.Set();
        await Until(() => nav.IsEnabled);
        Check(msg.Text == "Cancelled. Nothing was saved." && saved().BenchBefore == null && tagged("bench-before") != null, "bench page: Cancel stops it and saves nothing");
        measure = step => { throw new InvalidOperationException("made-up trouble."); };
        await press("bench-before");
        Check(msg.Text == "Could not measure: made-up trouble." && saved().BenchBefore == null, "bench page: an error is told and nothing is saved");
        measure = step => new Benchmark.Result { When = 1 };
        await press("bench-before");
        Check(msg.Text.Contains("no test could run on this PC") && saved().BenchBefore == null, "bench page: a result without any value is not saved");
        measure = step => { mem.Games.Add("Late game"); return Made(early, x => 0); };
        await press("bench-before");
        Check(msg.Text.EndsWith("Late game.") && saved().BenchBefore == null, "bench page: a game that started meanwhile spoils it");
        mem.Games.Clear();
        measure = step => Made(early, x => 0);

        // Before.
        load = 80; answer = true; await press("bench-before");
        Check(msg.Text.StartsWith("Done and saved. Now apply your level on Home and restart the PC, then open this page again") && saved().BenchBefore != null && saved().BenchAfter == null, "bench page: after a yes it measures, and saves at once");
        load = 3; answer = false;
        Check(tagged("bench-after") != null && tagged("bench-before") == null && tagged("bench-reset") != null && says(one.Name.ToString()) && Words(page).Any(w => w.EndsWith(" " + one.Unit)) && !says("No clear difference") && says("Not a score."), "bench page: lists the values and offers Measure after");
        Shot(m.Window, Path.Combine(shots, "bench-en-before.png"), 1140);
        asked = null; await press("bench-reset");
        Check(asked == null && saved().BenchBefore == null && tagged("bench-before") != null, "bench page: Start over needs no question for one measurement");
        await press("bench-before");
        // Applying something that needs a restart, without restarting.
        Open(m, "Fps"); All<CheckBox>(page).Single(c => c.Tag == null && c.IsEnabled).IsChecked = true;
        Open(m, "home");
        Check(says("What will change (1)") && !says("measure first"), "bench page: Home is silent once there is a first measurement");
        Click((Button)m.Window.FindName("Apply")); await Until(() => nav.IsEnabled && msg.Text.StartsWith("Applied"));
        Open(m, "benchmark");
        Check(says("Restart the PC first"), "bench page: reminds of the restart that is still needed");
        // After the restart Home leads back here.
        DateTime was = started;
        await m.Refresh(); Open(m, "home");
        Check(!says("Did it help?"), "bench page: Home does not ask before the restart");
        started = DateTime.Today.AddMinutes(2).ToUniversalTime(); await m.Refresh(); Open(m, "home");
        Check(says("You measured this PC before the restart.") && tagged("to-benchmark") != null, "bench page: Home asks for the second measurement after the restart");
        Shot(m.Window, Path.Combine(shots, "home-measure-after.png"), 840);
        Click(tagged("to-benchmark")); m.Window.UpdateLayout();
        Check(tagged("bench-after") != null, "bench page: and leads to it");
        started = was; await m.Refresh(); Open(m, "benchmark");

        // One measurement can be shared too, with the parts it was made on.
        Click(tagged("bench-copy"));
        Check(copied.Contains("PC: made up | 32 GB | Windows build 26200") && copied.Contains("Measured: ") && copied.Contains(one.Name + ": 272 " + one.Unit) && !copied.Contains("Before") && !copied.Contains("clear") && copied.IndexOf(Environment.MachineName, StringComparison.OrdinalIgnoreCase) < 0 && msg.Text.StartsWith("Result copied"), "bench page: one measurement can be copied, with the parts of the PC: " + copied);

        // After: better, worse, both, nothing.
        measure = step => Made(later, x => x == one ? 8 : x == less ? 12 : 0.4);
        await press("bench-after");
        Check(Words(page).Contains("Clearly better in 2 of " + Benchmark.All.Count + " tests") && Words(page).Contains("Better: " + one.Name + "; " + less.Name + ".") && Words(page).Contains("Better +8 %") && Words(page).Contains("Better +12 %") && Words(page).Count(w => w == "No clear difference") == Benchmark.All.Count - 2 && saved().BenchAfter != null, "bench page: says what is clearly better, also where less is better");
        Check(says("The PC was not restarted in between"), "bench page: says when the PC was not restarted");
        started = DateTime.Today.AddMinutes(2).ToUniversalTime();
        measure = step => { throw new InvalidOperationException("x"); };
        await press("bench-after");
        Check(saved().BenchAfter != null && Words(page).Contains("Better +8 %"), "bench page: an error keeps the earlier results");
        Check(says("not restarted in between"), "bench page: a restart after the second measurement does not make up for the missing one");
        Open(m, "home");
        Check(!says("Did it help?"), "bench page: Home does not ask again after the second measurement");
        measure = step => Made(later, x => x == one ? 8 : x == less ? 12 : 0.4);
        Open(m, "benchmark"); await press("bench-after");
        Check(!says("not restarted in between"), "bench page: no such warning when there was a restart");
        Shot(m.Window, Path.Combine(shots, "bench-en-result.png"), 1240);
        List<MainWindow.Dots> strips = All<MainWindow.Dots>(page).ToList();
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(strips[0]);
        Check(strips.Count == Benchmark.All.Count && strips[0].Children.OfType<System.Windows.Shapes.Ellipse>().Count() == 10 && peer.GetName().StartsWith("Rounds before: ") && peer.GetName().Contains(", after: ") && peer.IsControlElement(), "bench page: every round is a dot, with words for screen readers");
        Check(All<TextBlock>(page).Any(t => (t.ToolTip as string ?? "").Contains("Less is better.")), "bench page: units are explained");
        List<double> low = new List<double> { 100, 100 }, high = new List<double> { 100.1, 100.1 }, far = new List<double> { 200, 200 };
        Check(MainWindow.Dots.Place(one, low, far, 200) == 1 && MainWindow.Dots.Place(one, low, far, 100) == 0 && MainWindow.Dots.Place(less, low, far, 200) == 0 && MainWindow.Dots.Place(one, low, high, 100.1) - MainWindow.Dots.Place(one, low, high, 100) < 0.05, "bench page: better is to the right, and a tiny change looks tiny");

        Click(tagged("bench-copy"));
        Check(copied.Contains("Clearly better in 2 of") && copied.Contains(one.Name + ": ") && copied.Contains(one.Unit + " (Better +8 %)") && copied.Contains("not the FPS inside a game") && copied.Contains("PC: made up | 32 GB | Windows build 26200") && copied.Contains("This app changed no settings in between.") && new[] { Environment.UserName, Environment.MachineName, dir, ":\\" }.All(x => copied.IndexOf(x, StringComparison.OrdinalIgnoreCase) < 0) && msg.Text.StartsWith("Result copied"), "bench page: the copied text has values and verdicts, no names or paths");
        Action<string> copy = m.Copy; m.Copy = t => { throw new InvalidOperationException("in use"); }; Click(tagged("bench-copy")); m.Copy = copy;
        Check(msg.Text == "Could not copy: in use", "bench page: says when copying fails");

        // What the app did between the two, from its history: not what came before or after, failed, or was taken back again.
        Func<int, string, string[], string> entry = (minute, action, items) => DateTime.Today.AddMinutes(minute).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "\t" + action + "\t\r\n" + string.Concat(items.Select(i => "\t" + (i[0] == '!' ? "Failed" : "Done") + "\t" + i.TrimStart('!') + "\t\t\r\n"));
        Func<string, Task> history = async text => { File.WriteAllText(e.LogFile, text, Encoding.UTF8); Benchmark.Result b = saved().BenchBefore, a = saved().BenchAfter; b.When = DateTime.Today.AddMinutes(1).ToUniversalTime().Ticks; a.When = DateTime.Today.AddMinutes(9).ToUniversalTime().Ticks; await reopen(b, a); };
        string logged = File.Exists(e.LogFile) ? File.ReadAllText(e.LogFile, Encoding.UTF8) : "";
        tweaks.Add(Reg("two", "B2", 1, false)); tweaks.Add(Reg("three", "B3", 1, false)); tweaks.Add(Reg("gpu|c:\\games\\secret.exe", "B4", 1, false));
        await history(entry(0, "apply", new[] { "three" }) + entry(3, "apply", new[] { "one", "two", "!three", "gpu|c:\\games\\secret.exe" }) + entry(4, "undo", new[] { "two" }) + entry(12, "undo", new[] { "one" }));
        Check(Words(page).Contains("Applied in between: one; gpu|c:\\games\\secret.exe.") && !says("Undone in between") && !says("changed no settings"), "bench page: names what was applied in between");
        Click(tagged("bench-copy"));
        Check(copied.Contains("Applied in between: one and 1 more.") && !copied.Contains("secret"), "bench page: the copied text only counts games and startup apps");
        await history(entry(3, "undo", new[] { "one" }) + entry(4, "apply", Enumerable.Range(0, 30).Select(i => "gone" + i).ToArray()));
        Check(Words(page).Contains("Applied in between: 30 settings. History has them all.") && Words(page).Contains("Undone in between: one."), "bench page: undone ones are named too, and unknown ones counted");
        for (int i = 0; i < 12; i++) tweaks.Add(Reg("Setting number " + i, "B1" + i, 1, false));
        await history(entry(3, "apply", tweaks.Select(t => t.Id).ToArray()));
        Check(says("; Setting number 3 and ") && says(" more. History has them all.") && !says("Setting number 5"), "bench page: a long list is cut short");
        Shot(m.Window, Path.Combine(shots, "bench-en-between.png"), 1240);
        Txt.Italian = true;
        await reopen(saved().BenchBefore, saved().BenchAfter);
        Check(says("Applicato nel frattempo: one; two; three; ") && says(" altre. Le trovi tutte nella Cronologia."), "bench page: what was applied, in Italian");
        Shot(m.Window, Path.Combine(shots, "bench-it-between.png"), 1240);
        Txt.Italian = false;
        tweaks.RemoveRange(1, tweaks.Count - 1);
        File.WriteAllText(e.LogFile, logged, Encoding.UTF8);
        await reopen(Made(early, x => 0), Made(later, x => x == one ? 8 : x == less ? 12 : 0.4));

        measure = step => Made(later, x => x == other ? -30 : 0);
        await press("bench-after");
        Check(Words(page).Contains("Clearly worse in 1 of " + Benchmark.All.Count + " tests") && Words(page).Contains("Worse -30 %") && says("This app applied nothing in between") && !says("Undo everything"), "bench page: says what is worse, and does not blame settings from before the first measurement");
        await history(entry(2, "undo", new[] { "one" }));
        Check(says("the cause may be what you undid") && !says("Undo everything"), "bench page: worse after an undo does not ask to undo more");
        await history(entry(2, "apply", new[] { "one" }));
        Check(says("Measure after again to be sure.") && says("Undo everything at the bottom of Home") && All<Button>(page).Any(b => (string)b.Content == "Measure after again"), "bench page: worse after applying says how to go back");
        Shot(m.Window, Path.Combine(shots, "bench-en-worse.png"), 700);
        File.WriteAllText(e.LogFile, logged, Encoding.UTF8);
        await reopen(Made(early, x => 0), Made(later, x => 0));
        measure = step => Made(later, x => x == other ? -30 : x == one ? 20 : 0);
        await press("bench-after");
        Check(Words(page).Contains("Better in 1, worse in 1 of " + Benchmark.All.Count + " tests"), "bench page: better and worse together");
        measure = step => Made(later, x => 0);
        await press("bench-after");
        Check(says("That is a normal result") && All<TextBlock>(page).Any(t => t.Text == "No clear difference" && t.FontSize == 24 && t.Foreground == Brushes.White) && msg.Text == "Done. No clear difference.", "bench page: and says when nothing changed clearly");

        answer = false; asked = null; Click(tagged("bench-reset"));
        Check(asked == "Delete both measurements and start over?" && saved().BenchAfter != null, "bench page: Start over asks when there are two");
        answer = true; Click(tagged("bench-reset")); m.Window.UpdateLayout();
        Check(saved().BenchBefore == null && saved().BenchAfter == null && tagged("bench-before") != null, "bench page: and deletes both after a yes");

        // Applied first, measured later: that is no real before.
        Check(says("The app has already changed settings here.") && says("press Undo everything at the bottom of Home and restart, then measure before"), "bench page: says when the first measurement would come too late");
        Txt.Italian = true; await reopen(null, null);
        Shot(m.Window, Path.Combine(shots, "bench-it-late.png"), 700);
        mem.Games.Add("Dota 2"); await press("bench-before"); mem.Games.Clear();
        Shot(m.Window, Path.Combine(shots, "bench-it-game.png"), 700);
        Txt.Italian = false; await reopen(null, null);

        // As after a restart, with other conditions.
        Benchmark.Result a1 = Made(early, x => 0), b1 = Made(later, x => x == one ? 8 : 0);
        await reopen(a1, b1);
        Check(Words(page).Contains("Better +8 %"), "bench page: a new window still knows both");
        await press("bench-swap");
        Check(saved().BenchBefore.When == b1.When && saved().BenchAfter == null && tagged("bench-after") != null, "bench page: the second can become the new before");
        a1.When = early.AddDays(-2).ToUniversalTime().Ticks; await reopen(a1, null);
        Check(says("That was another day"), "bench page: says when before is from another day");
        await reopen(a1, b1);
        Check(says("Measured on different days"), "bench page: says when the two are from different days");
        foreach (Action<Benchmark.Result> change in new Action<Benchmark.Result>[] { r => r.Pc = "another", r => r.Battery = true, r => r.Version++ })
        {
            Benchmark.Result r = Made(later, x => 30); change(r);
            await reopen(a1, r);
            Check(says("These two cannot be compared") && says(Benchmark.Differs(a1, r)) && !says("Better") && !says("No clear difference") && !All<MainWindow.Dots>(page).Any() && Words(page).Count(w => w.Contains("\u2192")) == Benchmark.All.Count, "bench page: both values but no verdict: " + Benchmark.Differs(a1, r));
        }
        // Then it names the button that helps, and that button is there.
        Func<Action<Benchmark.Result>, Action<Benchmark.Result>, string, Task> next = async (first, second, button) =>
        {
            Benchmark.Result b = Made(early, x => 0), r = Made(later, x => 0); first(b); second(r);
            await reopen(b, r);
            Check(says("press " + button) || says("Press " + button), "bench page: cannot be compared, press " + button);
            Check(All<Button>(page).Any(x => (string)x.Content == button), "bench page: and there is a button " + button);
            Check(button == "Start over" || (string)All<Button>(page).First(x => (string)x.Tag == "bench-after" || (string)x.Tag == "bench-swap").Content == button, "bench page: and it comes first");
        };
        Action<Benchmark.Result> same = r => { };
        await next(same, r => r.Pc = "another", "Use this as the new before");
        await next(same, r => r.Battery = true, "Measure after again");
        Check(says("Plug the PC in"), "bench page: says to plug in");
        await next(r => r.Battery = true, same, "Measure after again");
        Check(says("Unplug the power cable"), "bench page: says to unplug");
        await next(same, r => r.Busy = 60, "Measure after again");
        await next(r => r.Busy = 60, same, "Use this as the new before");
        await next(r => r.Version = 0, same, "Use this as the new before");
        await next(same, r => r.Version = 0, "Start over");
        Txt.Italian = true;
        Benchmark.Result moved = Made(later, x => 0); moved.Pc = "another"; await reopen(Made(early, x => 0), moved);
        Check(says("Premi Usa come nuovo \"prima\" per") && All<Button>(page).Any(x => (string)x.Content == "Usa come nuovo \"prima\""), "bench page: the same in Italian");
        Shot(m.Window, Path.Combine(shots, "bench-it-other-pc.png"), 700);
        Txt.Italian = false;
        a1.Version = 0; await reopen(a1, null);
        Check(says("Measured with another version of this benchmark. Measure before again.") && tagged("bench-before") != null && tagged("bench-after") == null, "bench page: an old test cannot be continued");
        a1.Version = Benchmark.Version;

        // A test missing on one side, on both, and damaged files.
        a1.When = early.ToUniversalTime().Ticks; b1.Values.Remove(less.Id); a1.Values.Remove(other.Id); b1.Values.Remove(other.Id);
        await reopen(a1, b1);
        Check(Words(page).Count(w => w == "Not measured") == 1 && says("the test could not run on this PC: " + other.Name + ".") && says(" of " + (Benchmark.All.Count - 2) + " tests"), "bench page: not measured is not the same as no difference");
        Shot(m.Window, Path.Combine(shots, "bench-en-missing.png"), 1140);
        await reopen(new Benchmark.Result { When = 0, Values = null }, b1);
        Check(tagged("bench-before") != null && tagged("bench-reset") == null, "bench page: a damaged first result counts as none");
        measure = step => Made(early, x => 0);
        await press("bench-before");
        Check(saved().BenchBefore != null && saved().BenchAfter == null && tagged("bench-after") != null, "bench page: a new first measurement is never compared with an older second one");
        Benchmark.Result bad = Made(later, x => 0); foreach (List<double> v in bad.Values.Values) v[0] = -1;
        await reopen(a1, bad);
        Check(tagged("bench-after") != null && tagged("bench-swap") == null, "bench page: a damaged second result counts as none");

        // Rounds far apart from each other prove nothing, whatever the middle says.
        a1 = Made(early, x => 0); b1 = Made(later, x => x == one ? 8 : 0);
        a1.Values[less.Id] = new List<double> { 100, 900, 20, 300, 1500 }; b1.Values[less.Id] = new List<double> { 10, 90, 2, 30, 150 };
        await reopen(a1, b1);
        Check(Words(page).Contains("Too uneven to tell") && Words(page).Contains("Too uneven to tell: " + less.Name + ".") && says("Clearly better in 1 of"), "bench page: uneven rounds count neither as better nor as worse");
        Shot(m.Window, Path.Combine(shots, "bench-en-uneven.png"), 1240);
        a1 = Made(early, x => 0);
        await reopen(a1, Made(later, x => 0));
        Shot(m.Window, Path.Combine(shots, "bench-en-same.png"), 700);

        // Everything better, with numbers as large and as small as they get.
        a1 = Made(early, x => 0); b1 = Made(later, x => 60);
        Benchmark.Measure drive = Benchmark.All.First(x => x.Id == "drive-small"), card = Benchmark.All.First(x => x.Id == "graphics");
        a1.Values[drive.Id] = Rounds(12040.2, 12041, 12042); b1.Values[drive.Id] = Rounds(98765.4, 98765.5, 98766);
        a1.Values[card.Id] = Rounds(0.04, 0.04, 0.04); b1.Values[card.Id] = Rounds(129.42, 129.42, 129.42);
        Txt.Italian = true;
        await reopen(a1, b1);
        Check(Words(page).Contains("Nettamente meglio in " + Benchmark.All.Count + " prove su " + Benchmark.All.Count) && !Words(page).Any(w => w.StartsWith("Meglio: ")) && !says("Nelle altre"), "bench page: when all are better, the headline is enough");
        Check(says("12.041 \u2192 98.766 MB/s") && says("0,04 \u2192 129,4 TFLOPS") && Fits(page), "bench page: huge and tiny numbers fit");
        Shot(m.Window, Path.Combine(shots, "bench-it-numbers.png"), 1240);
        await reopen(a1, null);
        Shot(m.Window, Path.Combine(shots, "bench-it-before.png"), 1160);
        await reopen(null, null);
        Check(Words(page).Contains("Misura il prima") && Words(page).Contains("Misura il dopo"), "bench page: the Italian buttons cannot be read as measure later");
        Shot(m.Window, Path.Combine(shots, "bench-it-first.png"), 840);

        // Italian, and small windows.
        Txt.Italian = true;
        await reopen(Made(early, x => 0), Made(later, x => x == one ? 8 : x == less ? 12 : x == other ? -30 : 0.4));
        Check(Words(page).Contains("Meglio in 2 prove su " + Benchmark.All.Count + ", peggio in 1") && Words(page).Contains("Nessuna differenza netta") && says("89,"), "bench page: Italian, with a comma");
        Click(tagged("bench-copy"));
        Check(copied.Contains("Prima: ") && copied.Contains("(Meglio +8 %)"), "bench page: Italian copy");
        Shot(m.Window, Path.Combine(shots, "bench-it-result.png"), 1260);
        foreach (bool it in new[] { true, false })
            foreach (Benchmark.Result second in new[] { null, saved().BenchAfter })
            {
                Txt.Italian = it;
                await reopen(saved().BenchBefore ?? Made(early, x => 0), second);
                m.Window.MinWidth = 0; m.Window.Width = 910; m.Window.UpdateLayout();
                List<string> outside = All<FrameworkElement>(page).Where(x => x.IsVisible && (x is TextBlock || x is Button || x is MainWindow.Dots)).Where(x => { Rect r = x.TransformToAncestor(page).TransformBounds(new Rect(x.RenderSize)); return r.Right > page.ActualWidth + 1 || r.Left < -5; }).Select(x => x + "").ToList();
                Check(outside.Count == 0, "bench page: fits 910 pixels: " + string.Join(", ", outside));
                if (second != null && it) Shot(m.Window, Path.Combine(shots, "bench-it-910.png"), 1500);
                if (second == null) Shot(m.Window, Path.Combine(shots, it ? "bench-it-910-before.png" : "bench-en-910-before.png"), 700);
                if (second != null && !it) { m.Window.Width = 960; Shot(m.Window, Path.Combine(shots, "bench-en-small.png"), 1300); }
            }
        Check(All<Button>(page).All(b => b.Focusable && b.IsTabStop), "bench page: every button works from the keyboard");

        // The folder of the settings cannot be written to: here a file has its name.
        Txt.Italian = false;
        string closedOff = Path.Combine(dir, "bench-blocked");
        File.WriteAllText(closedOff, "");
        measure = step => Made(early, x => 0);
        MainWindow lost = window(Path.Combine(closedOff, "settings.json"));
        lost.Window.Show(); await lost.Refresh(); Open(lost, "benchmark"); lost.Window.UpdateLayout();
        Click(All<Button>((ContentControl)lost.Window.FindName("Page")).Single(b => (string)b.Tag == "bench-before"));
        await Until(() => ((StackPanel)lost.Window.FindName("Nav")).IsEnabled);
        Check(((TextBlock)lost.Window.FindName("Message")).Text.StartsWith("Measured, but the result could not be saved."), "bench page: says when a result could not be saved, before the PC is restarted");
        lost.Window.Close();

        // Closing the window in the middle is allowed, and keeps what was there.
        long kept = saved().BenchAfter.When; go.Reset();
        measure = step => { go.WaitOne(5000); return Made(later.AddMinutes(1), x => 0); };
        bool closed = false; m.Window.Closed += (s, e1) => closed = true;
        before = runs; Click(tagged("bench-after")); await Until(() => runs > before);
        m.Window.Close();
        Check(closed && saved().BenchAfter.When == kept, "bench page: the window can be closed meanwhile");
        go.Set(); await Task.Delay(100);
        Check(saved().BenchAfter.When == kept, "bench page: and nothing half is saved");
        Txt.Italian = false;
    }
}
