// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
// The pages together with the real engines behind them. Only the hardware, the network and the registry are made up.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PCOptimizer;

static partial class Tests
{
    /// Out of sight, and without taking the keyboard from whoever is using the PC.
    static void Hide(MainWindow m)
    {
        m.Window.ShowActivated = false; m.Window.ShowInTaskbar = false; m.Window.WindowStartupLocation = WindowStartupLocation.Manual; m.Window.Left = -5000; m.Window.Top = 0;
    }

    /// Presses Enter on it, as somebody without a mouse does.
    static void Enter(Button b)
    {
        KeyEventArgs key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(b), 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent };
        if (b.IsEnabled) b.RaiseEvent(key);
    }

    /// Goes through the page with the Tab key's own order, and says where it stops.
    static List<string> Tabs(ContentControl page)
    {
        List<string> stops = new List<string>();
        page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        FrameworkElement first = Keyboard.FocusedElement as FrameworkElement, on = first;
        while (on != null && stops.Count < 100 && page.IsAncestorOf(on))
        {
            stops.Add(on.Tag as string ?? on.GetType().Name);
            on.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            on = Keyboard.FocusedElement as FrameworkElement;
            if (on == first) break;
        }
        return stops;
    }

    static List<string> Shown(ContentControl page) { page.UpdateLayout(); return All<Button>(page).Where(b => b.IsVisible && b.IsEnabled).Select(b => (string)b.Tag).ToList(); }

    static async Task BenchmarkJoinTests()
    {
        Txt.Italian = false;
        string file = Path.Combine(dir, "bench-join.json"), folder = Path.Combine(dir, "bench-drive");
        Directory.CreateDirectory(folder);
        Dictionary<string, double> speed = Benchmark.All.ToDictionary(x => x.Id, x => 100.0);
        ManualResetEvent go = new ManualResetEvent(false);
        string slow = null;
        int asked = 0;
        bool drive = false;
        TimeSpan longest = Benchmark.Longest;
        Dictionary<string, Func<Benchmark.Tools, double>> before = Benchmark.All.ToDictionary(x => x.Id, x => x.Run);
        foreach (Benchmark.Measure x in Benchmark.All)
        {
            string id = x.Id;
            x.Run = t =>
            {
                // The file a real run holds open, only smaller.
                if (drive && id == "drive-small") { FieldInfo held = typeof(Benchmark.Tools).GetField("drive", BindingFlags.Instance | BindingFlags.NonPublic); if (held.GetValue(t) == null) held.SetValue(t, new Benchmark.DriveFile(folder, 1, 8000)); }
                if (slow == id) { asked++; go.WaitOne(15000); }
                if (speed[id] < 0) throw new NotSupportedException();
                return speed[id];
            };
        }
        Engine e = NewEngine();
        Func<MainWindow> window = () =>
        {
            MainWindow n = new MainWindow(e, () => Scan.Of(new List<Tweak> { Reg("one", "J1", 1, false) }, e.Journal), new Settings(file));
            // The real run, except how busy this PC is meanwhile: that would be a matter of luck.
            Func<Action<string, int, int>, Benchmark.Result> real = n.RunBenchmark;
            n.RunBenchmark = step => { Benchmark.Result r = real(step); r.Busy = 5; return r; };
            n.PcLoad = () => 3; n.OnBattery = () => false; n.PcStarted = () => DateTime.UtcNow.AddHours(-1); n.LookAtRam = () => new Ram.State { Total = 16L << 30, Free = 8L << 30 };
            n.Question = (t, y, no) => true; n.AskPoint = () => false;
            Hide(n);
            return n;
        };
        MainWindow m = window();
        m.Window.Show();
        await m.Refresh();
        ContentControl page = (ContentControl)m.Window.FindName("Page");
        TextBlock msg = (TextBlock)m.Window.FindName("Message");
        Func<string, Button> tagged = tag => { m.Window.UpdateLayout(); return All<Button>(page).SingleOrDefault(b => (string)b.Tag == tag); };
        Func<Settings.Data> saved = () => new Settings(file).Now;
        Func<bool> idle = () => ((StackPanel)m.Window.FindName("Nav")).IsEnabled;
        Func<string, Task> press = async tag => { Click(tagged(tag)); await Until(idle); m.Window.UpdateLayout(); };
        // Scan again and the other language, twice: the page must show the same as before.
        Func<Task<bool>> stays = async () =>
        {
            List<string> was = Shown(page), all = Words(page).ToList();
            foreach (string button in new[] { "Rescan", "Language", "Language" }) { Click((Button)m.Window.FindName(button)); await Until(idle); }
            return Shown(page).SequenceEqual(was) && Words(page).SequenceEqual(all) && !Txt.Italian;
        };
        try
        {
            Open(m, "benchmark");
            Check(await stays(), "bench joined: Scan again and the other language change nothing before the first measurement");

            // Cancel in the middle of a real run.
            drive = true; slow = "drive-small";
            Click(tagged("bench-before"));
            await Until(() => asked == 1);
            Check(Temporary(folder).Length == 1 && !idle(), "bench joined: the run holds its file");
            Click(tagged("bench-cancel")); go.Set();
            await Until(idle);
            Check(msg.Text == "Cancelled. Nothing was saved." && Temporary(folder).Length == 0 && asked == 1 && saved().BenchBefore == null, "bench joined: Cancel ends a real run at the next test, which cleans up and saves nothing");
            int[] state = { 1, 9, 9 };
            Check(!GetProcessInformation(new IntPtr(-1), 4, state, 12) || state[1] == 0, "bench joined: after Cancel Windows decides about the speed again");

            // A test that never comes back, as with a drive or driver that hangs.
            go.Reset(); Benchmark.Longest = TimeSpan.FromMilliseconds(300); m.BenchPatience = TimeSpan.FromMilliseconds(200);
            Click(tagged("bench-before"));
            await Until(idle);
            Check(asked == 2 && msg.Text.StartsWith("Could not measure: it took too long.") && msg.Text.Contains("did not answer") && saved().BenchBefore == null && tagged("bench-before").IsEnabled, "bench joined: a test that hangs is given up, and the page can be used again");
            Click(tagged("bench-before"));
            Check(idle() && asked == 2 && msg.Text.StartsWith("The last measurement is still stuck"), "bench joined: no second one while the first still hangs");
            go.Set(); await Until(() => !m.BenchStuck);
            Check(Temporary(folder).Length == 0 && asked == 2 && saved().BenchBefore == null, "bench joined: if it ever goes on, it stops, cleans up and saves nothing");
            go.Reset(); Benchmark.Longest = longest;
            Click(tagged("bench-before"));
            await Until(() => asked == 3);
            Click(tagged("bench-cancel"));
            await Until(idle);
            Check(msg.Text == "Cancelled. Nothing was saved." && m.BenchStuck, "bench joined: Cancel works also while a test hangs");
            go.Set(); await Until(() => !m.BenchStuck);
            slow = null; drive = false; m.BenchPatience = TimeSpan.FromSeconds(15);

            // Escape reaches Cancel without the mouse.
            go.Reset(); slow = "memory"; asked = 0;
            Enter(tagged("bench-before"));
            await Until(() => asked == 1);
            Check(Tabs(page).SequenceEqual(new[] { "bench-cancel" }), "bench keyboard: while it measures, Tab reaches Cancel and nothing else");
            AccessKeyManager.ProcessKey(PresentationSource.FromVisual(page), "\x001B", false);
            go.Set(); await Until(idle);
            Check(msg.Text == "Cancelled. Nothing was saved.", "bench keyboard: Enter starts it and Escape cancels it");
            slow = null;

            // Before, a restart of the app, after.
            speed["wake"] = -1;
            await press("bench-before");
            Benchmark.Result first = saved().BenchBefore;
            Check(first != null && first.Values.Count == Benchmark.All.Count - 1 && first.Values.Values.All(v => v.Count == Benchmark.Rounds) && Words(page).Any(w => w.StartsWith("Not measured, because the test could not run")), "bench joined: a real run is saved, without the test that this PC cannot do");
            Check(!m.MayCloseWhileBusy, "bench joined: after it the window is again kept open while settings are changed");
            Check(await stays(), "bench joined: Scan again and the other language keep the first measurement");
            m.Window.Close();
            m = window(); m.Window.Show(); await m.Refresh();
            page = (ContentControl)m.Window.FindName("Page"); msg = (TextBlock)m.Window.FindName("Message");
            Open(m, "benchmark");
            speed["cpu-one"] = 150; speed["memory"] = 200; speed["wake"] = 5;
            await press("bench-after");
            Check(msg.Text == "Done. Better in 1, worse in 1 of " + (Benchmark.All.Count - 1) + " tests." && Words(page).Contains("Better +50 %") && Words(page).Contains("Worse -100 %") && Words(page).Count(w => w == "Not measured") == 1, "bench joined: before, the app closed and opened, after, and what became of each test: " + msg.Text);
            Check(await stays(), "bench joined: Scan again and the other language keep the comparison");
            List<string> buttons = Shown(page);
            Check(Tabs(page).SequenceEqual(buttons) && buttons.Count == 4, "bench keyboard: Tab goes through every button, from first to last: " + string.Join(", ", buttons));
            Enter(tagged("bench-swap"));
            Check(saved().BenchAfter == null && saved().BenchBefore.Values["cpu-one"][0] == 150 && tagged("bench-after") != null, "bench keyboard: Enter presses them");
            Enter(tagged("bench-reset"));
            Check(saved().BenchBefore == null, "bench keyboard: also Start over");
            m.Window.Close();
        }
        finally { go.Set(); Benchmark.Longest = longest; foreach (Benchmark.Measure x in Benchmark.All) x.Run = before[x.Id]; }
    }

    /// What Windows would say about the made-up PC of DnsLab right now. Without a DNS of its own an adapter uses the router.
    static Dns.Now SeenBy(DnsLab lab)
    {
        Dns.Facts f = HomeNet();
        f.Adapter = lab.Now.Adapter; f.Name = "My Wi-Fi";
        foreach (bool v6 in new[] { false, true }) f.Hand.AddRange((lab.Read(lab.Now.Adapter, v6) ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
        f.Servers.AddRange(f.Hand.Any(a => !a.Contains(":")) ? f.Hand : new List<string> { "192.168.1.1" });
        return Dns.Look(f);
    }

    static async Task DnsJoinTests(string shots)
    {
        Txt.Italian = false;
        DnsLab lab = new DnsLab();
        Engine e = lab.Engine;
        lab.Pc.Look = () => SeenBy(lab);
        List<Tweak> tweaks = new List<Tweak> { Reg("one", "J2", 1, false), lab.Tweak() };
        string asked = null, copied = null, file = Path.Combine(dir, "dns-join.json");
        bool answer = true;
        FakeNet net = new FakeNet { Speed = { { "192.168.1.1", new double[] { 40, 90 } }, { "1.1.1.1", new double[] { 12, 40 } }, { "8.8.8.8", new double[] { 14, 45 } }, { "9.9.9.9", new double[] { 25, 60 } } } };
        Func<string, byte[], int, byte[]> ask = Dns.Ask;
        Func<double> clock = Dns.Clock;
        int looks = 0;
        Dns.Now latest = null;
        Func<MainWindow> window = () =>
        {
            // The setter stays the real one, down to the made-up registry.
            MainWindow n = new MainWindow(e, () => Scan.Of(tweaks, e.Journal), new Settings(file));
            n.LookAtDns = () => { Dns.Now read = SeenBy(lab); latest = read; looks++; return read; };
            n.ScanDns = step => Dns.Scan(SeenBy(lab), step, () => false);
            n.Question = (t, y, no) => { asked = t; return answer; };
            n.Copy = t => copied = t; n.AskPoint = () => false;
            Hide(n);
            return n;
        };
        MainWindow m = window();
        m.Window.Show();
        await m.Refresh();
        ContentControl page = (ContentControl)m.Window.FindName("Page");
        TextBlock msg = (TextBlock)m.Window.FindName("Message");
        Button undo = (Button)m.Window.FindName("UndoAll");
        Func<List<string>> words = () => { m.Window.UpdateLayout(); return Words(page).ToList(); };
        Func<string, Button> tagged = tag => { m.Window.UpdateLayout(); return All<Button>(page).SingleOrDefault(b => (string)b.Tag == tag); };
        Func<int, int, Task> seen = (from, times) => Until(() => page.IsEnabled && looks >= from + times && m.DnsOnScreen == latest);
        Func<Task> open = async () => { int from = looks; Open(m, "dns"); await seen(from, 1); };
        Func<string, Task> press = async tag => { int from = looks; Click(tagged(tag)); await seen(from, tag == "dns-scan" ? 1 : 2); };
        Func<Task<bool>> stays = async () =>
        {
            List<string> was = Shown(page), all = words();
            foreach (string button in new[] { "Rescan", "Language", "Language" }) { int from = looks; Click((Button)m.Window.FindName(button)); await seen(from, 1); }
            return Shown(page).SequenceEqual(was) && words().SequenceEqual(all) && !Txt.Italian;
        };
        // An address of the network, an address of a server, or the adapter.
        string[] secret = { "192.168", "1.1.1.1", "8.8.8.8", "2606:", "2001:", "0A0A0A0A", "My Wi-Fi" };
        Func<string, bool> clean = text => secret.All(x => text.IndexOf(x, StringComparison.OrdinalIgnoreCase) < 0);
        Func<Task<string>> report = async () => { copied = null; Open(m, "history"); Click(tagged("copy")); await Until(() => copied != null); return copied ?? ""; };
        try
        {
            Dns.Ask = net.Ask;
            Dns.Clock = () => { lock (net) return net.Now; };
            await open();
            Check(net.Asked.Count == 0 && await stays(), "dns joined: nothing is asked before the scan, nor by Scan again or the other language");
            await press("dns-scan");
            Check(words().Contains("Cloudflare is clearly faster") && words().Contains("Known sites: 12 ms instead of 40 ms. New sites: 40 ms instead of 90 ms.") && string.Join(",", Shown(page)) == "dns-scan,dns-copy,dns:cloudflare,dns:google,dns:quad9" && words().Count(w => w == "No answer.") == 2, "dns joined: a real scan and what the page makes of it");
            int questions = net.Asked.Values.Sum();
            Check(await stays() && net.Asked.Values.Sum() == questions, "dns joined: Scan again and the other language keep the result and ask nothing");
            List<string> buttons = Shown(page);
            Check(Tabs(page).SequenceEqual(buttons), "dns keyboard: Tab goes through every button, from first to last");

            // Cancel in the middle of the real scan, and another one after it.
            using (System.Threading.ManualResetEventSlim gate = new System.Threading.ManualResetEventSlim(), middle = new System.Threading.ManualResetEventSlim())
            {
                List<string> was = words();
                int until = net.Asked.Values.Sum() + 40;
                Dns.Ask = (server, q, ms) => { byte[] reply = net.Ask(server, q, ms); lock (net) if (net.Asked.Values.Sum() < until) return reply; middle.Set(); gate.Wait(5000); return reply; };
                Click(tagged("dns-scan"));
                await Until(() => middle.IsSet && tagged("dns-cancel") != null);
                Click(tagged("dns-cancel")); gate.Set();
                await Until(() => page.IsEnabled && tagged("dns-scan") != null);
                Dns.Ask = net.Ask;
                int after = net.Asked.Values.Sum();
                Check(msg.Text == "Cancelled." && words().SequenceEqual(was) && after < until + 60, "dns joined: Cancel ends a real scan and keeps the earlier result");
                await press("dns-scan");
                Check(net.Asked.Values.Sum() > after + 100 && words().Contains("Cloudflare is clearly faster"), "dns joined: and the next scan is a whole one");
            }

            // Declined, then moved, then refused by the server: nothing changes, and there is nothing to undo.
            e.Elevate = j => Engine.Cancelled;
            await press("dns:cloudflare");
            Check(msg.Text == "You declined, so the DNS was not changed." && lab.All == "- - - -" && !lab.Saved && tagged("dns-undo") == null, "dns joined: a declined prompt changes nothing");
            e.Elevate = lab.Elevated; lab.Dead.Add("1.1.1.1"); lab.Dead.Add("1.0.0.1");
            await press("dns:cloudflare");
            Check(msg.Text == "Changing the DNS did not work. The new DNS did not answer here, so your old one is back." && lab.All == "- - - -" && tagged("dns-undo") == null, "dns joined: a server that does not answer is told from the real setter to the page");
            lab.Dead.Clear();

            // The window stays open while the DNS is being set.
            ManualResetEvent go = new ManualResetEvent(false);
            bool began = false, closed = false;
            m.Window.Closed += (s, e1) => closed = true;
            e.Elevate = j => { began = true; go.WaitOne(15000); return lab.Elevated(j); };
            int read = looks;
            Enter(tagged("dns:cloudflare"));
            await Until(() => began);
            m.Window.Close();
            Check(!closed && msg.Text.StartsWith("Still working."), "dns joined: the window cannot be closed while the DNS is being set");
            go.Set(); await seen(read, 2);
            e.Elevate = lab.Elevated;
            Check(msg.Text == "Done: this PC now uses Cloudflare. If sites stop opening, press Undo DNS change." && lab.All.StartsWith("1.1.1.1,1.0.0.1 2606:4700:4700::1111") && lab.Saved && asked.StartsWith("Use Cloudflare?"), "dns joined: Enter on a server sets it, through the real setter");
            Check(words().Contains("The DNS changed after this scan") && string.Join(",", Shown(page)) == "dns-undo,dns-scan,dns-copy,dns:google,dns:quad9" && await stays(), "dns joined: Scan again and the other language keep the changed state and the way back");
            await press("dns-scan");
            Check(words().Contains("Your DNS is already fine") && words().Contains("It answered fastest. There is nothing to change.") && words().Count(w => w == "In use") == 1 && tagged("dns-undo") != null, "dns joined: a new scan finds the new DNS in use and keeps the way back");
            Shot(m.Window, Path.Combine(shots, "dns-joined.png"), 1120);

            // History and report, with the row in the network section.
            string text = await report();
            Check(text.Contains("dns: changed by this app, now Cloudflare") && text.Contains("  Done dns") && clean(text), "dns joined: the copied report names the provider and no address");
            string shown = string.Join("\n", words().Concat(All<TextBlock>(page).Select(t => t.ToolTip as string ?? "")));
            Check(words().Count(w => w == "Applied") == 3 && shown.Contains("DNS server") && clean(shown) && clean(File.ReadAllText(e.LogFile)), "dns joined: the history on the screen and on the drive has no address either");
            Open(m, "Network");
            Check(words().Contains("DNS server") && words().Contains("Cloudflare. Choose the server on the DNS page.") && !m.Ticked().Any(x => x.Id == "dns"), "dns joined: the network section shows it, unticked");

            // Closed and opened again, with one more setting: Undo everything takes both back.
            m.Window.Close();
            m = window(); m.Window.Show(); await m.Refresh();
            page = (ContentControl)m.Window.FindName("Page"); msg = (TextBlock)m.Window.FindName("Message"); undo = (Button)m.Window.FindName("UndoAll");
            Click((Button)m.Window.FindName("Apply"));
            await Until(() => msg.Text.StartsWith("Applied: 1."));
            Check(undo.IsVisible && Get("J2") != null && lab.All.StartsWith("1.1.1.1"), "dns joined: after a new start Undo everything is there, and applying leaves the DNS alone");
            answer = false; asked = null; Click(undo);
            Check(asked != null && asked.Contains(": 2.") && asked.EndsWith("automatic, from the router") && lab.Saved, "dns joined: Undo everything counts the DNS and asks first");
            answer = true; Click(undo);
            await Until(() => msg.Text.StartsWith("Restored"));
            Check(msg.Text.StartsWith("Restored: 2.") && lab.All == "- - - -" && !lab.Saved && Get("J2") == null, "dns joined: Undo everything brings the old DNS back: " + msg.Text);
            Shot(m.Window, Path.Combine(shots, "dns-undo-everything.png"), 700);
            await open();
            Check(tagged("dns-undo") == null && words().Contains("Your router") && string.Join(",", Shown(page)) == "dns-scan", "dns joined: afterwards the page is as at the beginning");
            text = await report();
            Check(text.Contains("dns: not changed by this app") && clean(text), "dns joined: and so is the report");

            // Typed in by hand before, and the page's own way back after a new start.
            lab.Write(DnsLab.Wifi, false, "192.168.1.1"); lab.Write(DnsLab.Wifi, true, "2001:db8::5");
            await open(); await press("dns-scan");
            await press("dns:google");
            Check(lab.All.StartsWith("8.8.8.8,8.8.4.4 2001:4860"), "dns joined: another one, over a DNS typed in by hand");
            m.Window.Close();
            m = window(); m.Window.Show(); await m.Refresh();
            page = (ContentControl)m.Window.FindName("Page"); msg = (TextBlock)m.Window.FindName("Message"); undo = (Button)m.Window.FindName("UndoAll");
            await open();
            lab.Online = false; asked = null;
            await press("dns-undo");
            Check(asked != null && asked.Contains("IPv4: 192.168.1.1; IPv6: 2001:db8::5") && msg.Text == "Your old DNS is back." && lab.All == "192.168.1.1 2001:db8::5 - -" && !lab.Saved, "dns joined: the page's Undo works after a new start and without internet, and names what comes back");
            lab.Online = true;
            Check(clean(await report()) && clean(File.ReadAllText(e.LogFile)), "dns joined: an address typed in by hand stays out of the history and the report");

            // A router that answers for everyone.
            foreach (string a in new[] { "192.0.2.1", "198.51.100.7", "203.0.113.9" }) net.Speed[a] = new double[] { 1, 1 };
            await open(); await press("dns-scan");
            Check(words().Contains("Changing the DNS here changes nothing") && string.Join(",", Shown(page)) == "dns-scan,dns-copy" && await stays(), "dns joined: a router that answers for everyone gives no choice, also after Scan again");
            net.Speed.Clear();
            await press("dns-scan");
            Check(words().Contains("No server answered") && string.Join(",", Shown(page)) == "dns-scan" && await stays(), "dns joined: offline is said, also after Scan again");
            m.Window.Close();

            // Closing the window ends a scan. This one starts by reading this PC, but only the made-up network is asked.
            bool ended = false;
            net.Asked.Clear();
            try { Dns.Scan((t, done, all) => Dns.Stop()); } catch (OperationCanceledException) { ended = true; }
            Check(ended || net.Asked.Count == 0, "dns joined: a scan ends when the app says so");
        }
        finally { Dns.Ask = ask; Dns.Clock = clock; }
    }

    /// The two texts of every Txt and Txt.T that is written out in the app, read from the compiled program: load, load, call.
    static List<string[]> Texts(out int all)
    {
        List<string[]> found = new List<string[]>();
        all = 0;
        Module app = typeof(Txt).Module;
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (Type t in app.GetTypes().Where(t => t.Namespace == "PCOptimizer"))
            foreach (MethodBase m in t.GetMethods(any).Cast<MethodBase>().Concat(t.GetConstructors(any)))
            {
                MethodBody body = m.GetMethodBody();
                if (body == null) continue;
                byte[] code = body.GetILAsByteArray();
                for (int i = 0; i + 5 <= code.Length; i++)
                {
                    // 0x28 call, 0x73 new, 0x72 load a text. The tables: 6 the methods of this program, 0x70 its texts.
                    if ((code[i] != 0x28 && code[i] != 0x73) || code[i + 4] != 6) continue;
                    MethodBase to;
                    try { to = app.ResolveMethod(BitConverter.ToInt32(code, i + 1)); } catch (ArgumentException) { continue; }
                    if (to.DeclaringType != typeof(Txt) || to.GetParameters().Length != 2) continue;
                    all++;
                    if (i < 10 || code[i - 10] != 0x72 || code[i - 5] != 0x72 || code[i - 6] != 0x70 || code[i - 1] != 0x70) continue;
                    found.Add(new[] { app.ResolveString(BitConverter.ToInt32(code, i - 9)), app.ResolveString(BitConverter.ToInt32(code, i - 4)) });
                }
            }
        return found;
    }

    static void LanguageTests()
    {
        int all;
        List<string[]> texts = Texts(out all);
        Check(texts.Count > 900 && texts.Count > all * 0.9, "languages: nearly every text of the app is looked at (" + texts.Count + " of " + all + ")");
        // A space at one end in one language, and a letter there in the other one.
        Func<string, string, bool> glued = (a, b) => a.StartsWith(" ") && char.IsLetterOrDigit(b[0]) || a.EndsWith(" ") && char.IsLetterOrDigit(b[b.Length - 1]);
        List<string> wrong = texts.Where(t => (t[0].Trim() == "") != (t[1].Trim() == "") || t[0] != "" && t[1] != "" && (glued(t[0], t[1]) || glued(t[1], t[0]))).Select(t => t[0] + " | " + t[1]).ToList();
        Check(wrong.Count == 0, "languages: no text is missing in one of them, or lacks a space next to a value: " + string.Join("  //  ", wrong));
        // Three words that are the same in both are most likely forgotten; names and units are shorter.
        List<string> same = texts.Where(t => t[0] == t[1] && System.Text.RegularExpressions.Regex.Matches(t[0], @"[A-Za-z]{2,}").Count > 2).Select(t => t[0]).ToList();
        Check(same.Count == 0, "languages: nothing is left in English: " + string.Join("  //  ", same));
    }
}

namespace PCOptimizer
{
    public partial class MainWindow
    {
        // What the pages are doing, so that a test can wait for it instead of guessing how long it takes.
        internal Dns.Now DnsOnScreen { get { return dns; } }
        internal bool MayCloseWhileBusy { get { return scanning; } }
        internal bool BenchStuck { get { return benchRun != null && !benchRun.IsCompleted; } }
    }
}
