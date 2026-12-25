// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
// Runs the engine and the real window against scratch data. It never applies a real tweak.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using PCOptimizer;

static partial class Tests
{
    static string Scratch;
    static int failed, passed;
    static string dir;

    static void Check(bool ok, string what) { if (ok) passed++; else failed++; Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); }
    /// Each in a folder of its own, because the history file lies next to it: no test reads what another one wrote.
    static Journal NewJournal(string folder = null) { return new Journal(Path.Combine(dir, folder ?? Guid.NewGuid().ToString("N").Substring(0, 8), Guid.NewGuid().ToString("N").Substring(0, 8))); }

    /// The first real thing that a test reached. The end of every part checks that there was none, also when the app caught the error.
    static string reached;
    static T Real<T>(string what) { reached = reached ?? what; throw new InvalidOperationException("a test reached " + what); }

    /// An engine that asks nobody for permission. A test that needs the administrator part puts its own there.
    static Engine NewEngine(string folder = null) { return new Engine(NewJournal(folder)) { Elevate = j => Real<int>("the administrator prompt"), MakeDns = () => Real<DnsTweak>("the real DNS setter") }; }

    /// Whatever a test forgets to replace fails: it does not go online, measure this PC or ask for an administrator.
    static void NothingReal(string folder)
    {
        Dns.Ask = (server, question, ms) => Real<byte[]>("a DNS server");
        Updates.Download = address => Real<string>("the internet");
        foreach (Benchmark.Measure m in Benchmark.All) m.Run = t => Real<double>("the real measurement");
        // Next to a file of this name the app refuses to ask for an administrator, whichever engine it is. Moved there whole, because other parts are starting too.
        string guard = System.Reflection.Assembly.GetExecutingAssembly().Location + ".config", made = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        if (File.Exists(guard)) return;
        File.WriteAllText(made, "<configuration />");
        try { File.Move(made, guard); } catch (IOException) { File.Delete(made); }
    }

    static RegTweak Reg(string id, string name, int target, bool admin)
    {
        return new RegTweak { Id = id, Admin = admin, Restart = admin, Section = admin ? Section.Power : Section.Fps, Level = admin ? Level.Ultra : Level.Basic, Title = new Txt(id, id), Why = new Txt("test", "test"),
            Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = name, Target = target } } };
    }

    static object Get(string name) { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Scratch)) return k == null ? null : k.GetValue(name); }
    static void Put(string name, object v, RegistryValueKind kind) { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Scratch)) k.SetValue(name, v, kind); }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibrary(string file);
    [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr library);
    class Careful : RegTweak { public override string Warning() { return "Careful?"; } }
    class Throws : RegTweak { public override void Apply() { base.Apply(); throw new Exception("boom"); } }
    class DeniedTweak : RegTweak { public override void Apply() { throw new System.ComponentModel.Win32Exception(5); } }
    class Declines : RegTweak { public override void Apply() { throw new DeclinedException(); } }

    static void EngineTests()
    {
        Engine e = NewEngine("one-history");
        e.Elevate = j => { throw new Exception("must not elevate"); };
        RegTweak a = Reg("a", "A", 1, false), b = Reg("b", "B", 0, false);
        Put("B", 7, RegistryValueKind.DWord);
        List<Tweak> ab = new List<Tweak> { a, b };
        RunReport r = e.Apply(ab, false);
        Check(r.Count(Outcome.Done) == 2 && (int)Get("A") == 1 && (int)Get("B") == 0, "applies every selected tweak in one call");
        Check(r.Results[0].Proof == "A: not set → 1" && r.Results[1].Proof == "B: 7 → 0", "proof shows the value before and after");
        e.Apply(ab, false);
        r = e.Undo(ab);
        Check(r.Count(Outcome.Done) == 2 && Get("A") == null && (int)Get("B") == 7, "undo after applying twice restores the first originals, including a missing value");
        Check(r.Results[1].Proof == "B: 0 → 7", "proof of undo");
        Check(!e.Journal.Has("a") && !e.Journal.Has("b"), "undo clears the journal");

        foreach (KeyValuePair<object, RegistryValueKind> p in new Dictionary<object, RegistryValueKind> { { "x:y;z", RegistryValueKind.String }, { "%TEMP%\\q", RegistryValueKind.ExpandString }, { new byte[] { 2, 0, 255 }, RegistryValueKind.Binary }, { 5000000000L, RegistryValueKind.QWord }, { -1, RegistryValueKind.DWord } })
        {
            Put("K", p.Key, p.Value);
            RegTweak k = Reg("k", "K", 1, false);
            k.Values[0].Kind = p.Value;
            k.Values[0].Target = p.Value == RegistryValueKind.Binary ? new byte[] { 1 } : p.Value == RegistryValueKind.QWord ? 1L : p.Value == RegistryValueKind.DWord ? (object)1 : "1";
            string before = k.Values[0].Encode();
            e.Apply(new List<Tweak> { k }, false); e.Undo(new List<Tweak> { k });
            Check(k.Values[0].Encode() == before, "round trip " + p.Value);
        }

        // Cancelled administrator prompt: nothing changes, nothing to undo.
        RegTweak adm = Reg("adm", "ADM", 1, true);
        e = new Engine(NewJournal("one-history")) { Elevate = j => Engine.Cancelled };
        r = e.Apply(new List<Tweak> { a, adm }, true);
        Check(r.Cancelled && Get("A") == null && Get("ADM") == null && !e.Journal.Has("a") && !e.Journal.Has("adm"), "declined administrator prompt changes nothing");

        // The elevated side, run in-process against the same scratch tweak.
        List<Tweak> known = new List<Tweak> { a, adm };
        e = NewEngine("one-history");
        e.Elevate = j => Engine.Execute(j, known);
        r = e.Apply(new List<Tweak> { a, adm }, false);
        Check(r.Count(Outcome.Done) == 2 && r.NeedsRestart && (int)Get("ADM") == 1, "administrator and normal tweaks apply together");
        List<string> steps = new List<string>();
        e.Progress = (text, done, total) => steps.Add(done + "/" + total + " " + text);
        e.Undo(new List<Tweak> { a, adm });
        e.Elevate = j => { j.Started(); return Engine.Execute(j, known); };
        steps.Clear();
        e.Apply(new List<Tweak> { a, adm }, false);
        Check(string.Join(", ", steps.Distinct()) == "0/2 Waiting for your permission, 0/2 adm, 1/2 a, 2/2 Checking the result", "progress names every step in order");
        r = e.Undo(new List<Tweak> { a, adm });
        Check(r.Count(Outcome.Done) == 2 && Get("ADM") == null, "administrator tweak undone");
        Check((Engine.Execute(new Job { Ids = new List<string> { "a", "nope" }, JournalDir = dir }, known) & 7) == Engine.BitTweakFailed && Get("A") == null, "elevated side refuses unknown and non-administrator ids");

        Journal evil = NewJournal();
        evil.Save("adm", new Dictionary<string, string> { { "CurrentUser\\" + Scratch + "|EVIL", "DWord:1" } });
        Engine.Execute(new Job { Undo = true, Ids = new List<string> { "adm" }, JournalDir = evil.Dir }, known);
        Check(Get("EVIL") == null, "a tampered undo file cannot write elsewhere");

        RegTweak t = new Throws { Id = "t", Title = new Txt("t", "t"), Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "T", Target = 1 } } };
        RegTweak d = new Declines { Id = "d", Title = new Txt("d", "d"), Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "D", Target = 1 } } };
        r = e.Apply(new List<Tweak> { t, d, a }, false);
        Check(r.Count(Outcome.Failed) == 1 && r.Count(Outcome.Declined) == 1 && r.Count(Outcome.Done) == 1, "one failure does not stop the others");
        Check(e.Journal.Has("t") && !e.Journal.Has("d"), "a half-applied tweak keeps its undo; a declined one leaves none");
        e.Undo(new List<Tweak> { t, a });
        Check(Get("T") == null && Get("A") == null, "half-applied tweak undone");

        RegTweak denied = new DeniedTweak { Id = "denied", Admin = true, Title = new Txt("denied", "denied"), Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "DEN", Target = 1 } } };
        Engine e2 = NewEngine("one-history");
        e2.Elevate = j => Engine.Execute(j, new List<Tweak> { denied });
        r = e2.Apply(new List<Tweak> { denied }, false);
        Check(r.Results[0].Outcome == Outcome.Failed && r.Results[0].Error.Contains("Windows error: 5 (access denied)"), "an administrator failure reports the Windows error");
        string log = File.ReadAllText(e2.LogFile);
        Check(log.Contains("Failed\tdenied") && log.Contains("Windows error: 5"), "history records failures");
        Check(Engine.WindowsError(new System.Security.SecurityException()) == 5 && Engine.WindowsError(new System.ComponentModel.Win32Exception(1223)) == 1223 && Engine.WindowsError(new UnauthorizedAccessException()) == 5
            && Engine.WindowsError(new InvalidOperationException()) == 0 && Engine.WindowsError(new InvalidDataException()) == 0, "only real Windows errors are reported as such");

        List<History.Entry> h = History.Read(e2.LogFile);
        Check(h.Any(x => x.Action == "apply" && x.Items.Any(i => i.Id == "a" && i.Outcome == "Done" && i.Proof == "A: not set → 1")) && h.Any(x => x.Action == "undo") && h.Any(x => x.Note == "declined"), "history reads back what was applied, undone and declined");
        Check(h[0].Items[0].Id == "denied" && h.SequenceEqual(h.OrderByDescending(x => x.When)), "history shows the newest first");

        // A step that fails on a value that never changed must not make undo fail for ever.
        Tweak grumpy = new GrumpyTweak { Id = "grumpy", Title = new Txt("g", "g"), Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "GRUMPY", Target = 1 } } };
        Engine e3 = NewEngine();
        e3.Apply(new List<Tweak> { grumpy }, false);
        r = e3.Undo(new List<Tweak> { grumpy });
        Check(r.Count(Outcome.Done) == 1 && Get("GRUMPY") == null && !e3.Journal.Has("grumpy"), "undo counts as done when Windows holds the original values");
        RegTweak covered = Reg("covered", "COVERED", 1, false); covered.Covered = () => true;
        Check(covered.IsOn(), "a setting that another one already covers counts as active");

        RegTweak blocked = Reg("bl", "BL", 1, false); blocked.BlockedBy = () => "no";
        Check(e.Apply(new List<Tweak> { blocked }, false).Count(Outcome.Failed) == 1 && Get("BL") == null, "blocked tweak is never applied");
        Check(!Native.HasPackage("PCOptimizer.NotThere_cw5n1h2txyewy") && Native.HasPackage("Microsoft.WindowsStore_8wekyb3d8bbwe") && Native.HasPackage("not a family name"), "a missing Windows component is noticed, an unclear answer is not");
        Check(Catalogue.WidgetsBlocked(false, true, null).Contains("not installed") && Catalogue.WidgetsBlocked(true, true, null).Contains("Do it yourself") && Catalogue.WidgetsBlocked(true, true, 1) != null && Catalogue.WidgetsBlocked(true, true, 0) == null && Catalogue.WidgetsBlocked(true, false, null) == null, "widgets: skipped where Windows guards them, offered where it does not");
    }

    static bool Throws_(Action a) { try { a(); return false; } catch (Exception) { return true; } }

    static void ToolTests()
    {
        // The elevated copy reports each step through a semaphore; an unknown id changes nothing.
        string name = @"Local\PCOptimizer-" + Guid.NewGuid().ToString("N"), sid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        using (System.Threading.Semaphore s = new System.Threading.Semaphore(0, 10, name))
        {
            Job job = new Job { Ids = new List<string> { "nope", "nope2" }, JournalDir = dir, Sid = sid, Signal = name };
            string arg = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(job)));
            int code = 0, signals = 0;
            try { code = Engine.ExecuteArgument(arg); } finally { RegValue.UserSid = null; }
            while (s.WaitOne(0)) signals++;
            Check(signals == 2, "the elevated copy signals each finished step" + (signals == 2 ? "" : ": " + signals + " signals, code " + code));
        }

        string file = Path.Combine(dir, "settings", "s.json");
        Settings a = new Settings(file);
        Check(a.Level == Level.Basic, "settings: starts on Basic");
        a.Save();
        Check(!File.Exists(file), "settings: nothing written when nothing changed");
        a.Level = Level.Ultra; a.Now.Language = "it"; a.Save();
        Settings b = new Settings(file);
        Check(b.Level == Level.Ultra && b.Now.Language == "it", "settings: remembered");
        Check(Directory.GetFiles(Path.GetDirectoryName(file)).Single() == file, "settings: no second file stays behind");
        // A power cut while saving leaves half a file next to the good one.
        File.WriteAllText(file + ".new", "{\"Lang");
        Check(new Settings(file).Level == Level.Ultra, "settings: half a file from a power cut does not matter");
        b.Level = Level.Advanced;
        Check(b.Save() && new Settings(file).Level == Level.Advanced && !File.Exists(file + ".new"), "settings: and the next save clears it away");
        File.WriteAllText(file, "{broken");
        Check(new Settings(file).Level == Level.Basic, "settings: a damaged file starts fresh");

        // Neither an old file, nor a newer one, nor damaged measurements may cost the other choices.
        Func<string, Settings.Data> with = more => { File.WriteAllText(file, "{\"Language\":\"it\",\"Level\":\"Ultra\",\"Ticked\":[\"one\"],\"RamKeep\":[\"x\"]" + more + "}"); return new Settings(file).Now; };
        Func<Settings.Data, bool> kept = d => d.Language == "it" && d.Level == "Ultra" && d.Ticked.Single() == "one" && d.RamKeep.Single() == "x";
        Settings.Data old = with("");
        Check(kept(old) && old.BenchBefore == null && old.BenchAfter == null, "settings: a file from before the benchmark is read");
        const string good = "{\"When\":638000000000000000,\"Pc\":\"16\",\"Values\":{\"cpu-one\":[100,101,102,103,104]}}";
        Settings.Data fine = with(",\"BenchBefore\":" + good + ",\"Tomorrow\":{\"a\":[1,{}]}");
        Check(kept(fine) && fine.BenchBefore.Values["cpu-one"].Count == 5, "settings: measurements are kept, and what only a newer version knows is left out");
        string[] damaged = { "5", "\"x\"", "[]", "[1,2]", "{}", "true", "{\"When\":\"soon\"}", "{\"When\":1,\"Values\":7}", "{\"When\":1,\"Values\":{\"cpu-one\":\"x\"}}", "{\"When\":1,\"Values\":{\"cpu-one\":[1,null,{}]}}", "{\"When\":-1,\"Values\":{\"cpu-one\":[1]}}",
            "{\"When\":99999999999999999999,\"Values\":{\"cpu-one\":[1]}}", "{\"When\":1,\"Values\":{\"cpu-one\":[NaN,1,2]}}", "{\"When\":1,\"Values\":{\"cpu-one\":[Infinity]}}", "{\"When\":1,\"Values\":{\"cpu-one\":[1e300]}}", "{\"When\":1,\"Values\":{\"cpu-one\":[-5]}}", "{\"When\":1,\"Values\":{\"nobody-knows\":[5]}}" };
        List<string> lost = damaged.Where(x => { Settings.Data d = with(",\"BenchBefore\":" + good + ",\"BenchAfter\":" + x); return !kept(d) || d.BenchBefore == null || d.BenchAfter != null; }).ToList();
        Check(lost.Count == 0, "settings: a damaged measurement is dropped alone: " + string.Join("  ", lost));
        Settings.Data huge = with(",\"BenchAfter\":{\"When\":1,\"Pc\":\"" + new string('p', 5000) + "\",\"Values\":{\"memory\":[5,5,5,5,5],\"cpu-one\":[" + string.Join(",", Enumerable.Repeat("123456", 400000)) + "]}}");
        Check(kept(huge) && huge.BenchAfter.Values.Count == 1 && huge.BenchAfter.Values["memory"].Count == 5 && huge.BenchAfter.Pc == null, "settings: a huge list is left out and costs nothing else");
        Settings.Data types = with(",\"Closed\":\"x\",\"ClosedAt\":[],\"CacheKeep\":{\"a\":1}");
        Check(kept(types) && types.Closed == null && types.ClosedAt == 0, "settings: the same for every other value");

        Func<Benchmark.Result, Benchmark.Result, string, string> report = (x, y, dns) => Report.Of(new Scan(), new List<History.Entry>(), new Settings.Data { BenchBefore = x, BenchAfter = y }, dns);
        Func<long, string, double, Benchmark.Result> result = (when, id, value) => new Benchmark.Result { When = 638000000000000000 + when, Values = { { id, Enumerable.Repeat(value, 5).ToList() }, { "memory", new List<double> { 80, 80, 80, 80, 80 } } } };
        string compared = report(result(0, "cpu-one", 100), result(1, "cpu-one", 150), null);
        Check(compared.Contains("  cpu-one: 100 -> 150 M/s, better") && compared.Contains("  memory: 80.0 -> 80.0 ns, no clear difference") && report(result(0, "cpu-one", 100), result(1, "cpu-one", 50), null).Contains(", worse"), "report: both measurements and what they mean");
        Benchmark.Result other = result(1, "cpu-one", 150); other.Pc = "8 cores";
        string apart = report(result(0, "cpu-one", 100), other, null);
        Check(apart.Contains("cannot be compared") && apart.Contains("100 -> 150 M/s") && !apart.Contains("better"), "report: no verdict when the PC itself is another one");
        string single = report(result(0, "cpu-one", 100), null, null);
        Check(single.Contains("not measured again yet") && single.Contains("  cpu-one: 100 M/s") && !single.Contains("->") && !report(result(5, "cpu-one", 100), result(1, "cpu-one", 150), null).Contains("->"), "report: one measurement, or a second one that is older, compares nothing");
        Check(!report(null, result(1, "cpu-one", 1), null).Contains("benchmark") && !report(new Benchmark.Result { When = 5, Values = null }, null, null).Contains("benchmark") && report(result(0, "cpu-one", 100), new Benchmark.Result { When = long.MaxValue }, null).Contains("not measured again"), "report: damaged measurements are left out");
        Check(compared.Contains("dns: not changed by this app") && report(null, null, "quad9").Contains("dns: changed by this app, now Quad9") && report(null, null, "").Contains("now another one") && report(null, null, "10.1.2.3").Contains("now another one") && !report(null, null, "10.1.2.3").Contains("10.1"), "report: who runs the DNS, never an address");
        History.Entry changed = new History.Entry { Action = "apply", Note = "error: 192.168.1.7 and fe80::1:2%5 on {01234567-89AB-CDEF-0123-456789ABCDEF} at 12.5 ms", Items = { new History.Item { Outcome = "Done", Id = "dns", Proof = "Home Net: 192.168.1.1 → 9.9.9.9", Error = "10.0.0.138" } } };
        Tweak row = Reg("dns", "Dns", 1, true);
        string safe = Report.Of(new Scan { Rows = { new Scan.Row { Tweak = row, Current = "Home Net, 192.168.1.1", HasUndo = true } } }, new List<History.Entry> { changed });
        Check(new[] { "192.168", "10.0.0", "fe80", "9.9.9.9", "456789", "Home Net" }.All(x => !safe.Contains(x)) && safe.Contains("  Done dns") && safe.Contains("*** and *** on *** at 12.5 ms"), "report: no address or network name, wherever it stands: " + safe);

        string p = Path.Combine(dir, "p.pcoprofile");
        Profile.Save(p, new List<string> { "one", "two" });
        Check(Profile.Load(p).SequenceEqual(new[] { "one", "two" }), "profile: round trip");
        File.WriteAllText(p, "{\"App\":\"Other\",\"Settings\":[]}");
        Check(Throws_(() => Profile.Load(p)), "profile: another program's file is refused");
        File.WriteAllText(p, new string('x', 70000));
        Check(Throws_(() => Profile.Load(p)), "profile: an oversized file is refused");

        string v;
        Updates.Address = "https://example.com/v.txt";
        Updates.Download = u => "{\"Version\":\"0.7\",\"Page\":\"https://example.com/get\"}";
        Check(Updates.Newer(new Version(0, 6, 0, 0), out v) == "https://example.com/get" && v == "0.7", "update: newer version found");
        Check(Updates.Newer(new Version(0, 7, 0, 0), out v) == null, "update: same version is not an update");
        Updates.Download = u => "{\"Version\":\"9.0\",\"Page\":\"https://evil.test/get\"}";
        Check(Throws_(() => Updates.Newer(new Version(0, 6), out v)), "update: a page on another site is refused");
        Updates.Download = u => "<html>";
        Check(Throws_(() => Updates.Newer(new Version(0, 6), out v)), "update: nonsense is refused");
        Updates.Address = "http://example.com/v.txt";
        Check(Throws_(() => Updates.Newer(new Version(0, 6), out v)), "update: needs a secure address");
    }

    /// A stand-in for monitors, which come and go.
    /// What another program on the PC could prepare for the moment this app works as administrator.
    static void MisuseTests()
    {
        string work = Path.Combine(dir, "links"), away = Path.Combine(dir, "linksaway"), here = Path.Combine(work, "own");
        Directory.CreateDirectory(here); Directory.CreateDirectory(away);
        File.WriteAllText(Path.Combine(here, "x.txt"), "x"); File.WriteAllText(Path.Combine(away, "x.txt"), "x");
        using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c mklink /J \"" + Path.Combine(work, "link") + "\" \"" + away + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })) p.WaitForExit();
        // In a process of its own, because it cannot be switched off again.
        using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, "helper links") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work }))
        {
            p.WaitForExit();
            Check(p.ExitCode == 7, "administrator work follows no folder link that another program made: " + p.ExitCode);
        }
        Directory.Delete(Path.Combine(work, "link"));

        List<Tweak> all = Catalogue.Build(), admin = Catalogue.Build(true);
        Check(all.Where(t => t.Admin).All(t => admin.Any(a => a.Id == t.Id)) && !admin.Any(t => t.Id.StartsWith("startup|CurrentUser|") || t.Id.StartsWith("startup|store|")), "the elevated copy knows every administrator setting and leaves the user's startup programs alone");

        System.Diagnostics.ProcessStartInfo normal = Program.Link("https://example.com/a", false), asAdmin = Program.Link("https://example.com/a", true);
        Check(normal.FileName == "https://example.com/a" && asAdmin.FileName.EndsWith(@"\explorer.exe") && Path.IsPathRooted(asAdmin.FileName) && !asAdmin.UseShellExecute && asAdmin.Arguments == "\"https://example.com/a\"", "a link never opens the browser as administrator");
        Ram.App steam = new Ram.App { Exe = "x", Known = Ram.Apps.Single(k => k.Name == "Steam") };
        Check(Ram.QuitCommand(steam, false) == "-shutdown" && Ram.QuitCommand(steam, true) == null && Ram.QuitCommand(new Ram.App(), false) == null, "Steam is not started as administrator to close it");

        string shown = Report.Redact(@"Access to C:\Users\ZQXWVU~1\AppData\Local\Temp\a.tmp and d:\users\Zoe Q\b is denied, S-1-5-21-111-222-333-1001, C:\Users\Public\c, C:\Windows\d");
        Check(shown == @"Access to C:\Users\***\AppData\Local\Temp\a.tmp and d:\users\***\b is denied, ***, C:\Users\Public\c, C:\Windows\d", "report: no short names, other accounts or account numbers: " + shown);
    }

    class Plugs : Tweak
    {
        public Dictionary<string, string> Now = new Dictionary<string, string>();
        public override bool IsOn() { return Now.Values.All(v => v == "144"); }
        public override string Current() { return ""; }
        public override Dictionary<string, string> Capture() { return new Dictionary<string, string>(Now); }
        public override void Apply() { foreach (string k in Now.Keys.ToList()) Now[k] = "144"; }
        public override void Restore(Dictionary<string, string> saved) { foreach (string k in Now.Keys.ToList()) if (saved.ContainsKey(k)) Now[k] = saved[k]; }
    }

    static void UnpluggedTests()
    {
        Plugs t = new Plugs { Id = "plugs", Title = new Txt("p", "p") };
        List<Tweak> one = new List<Tweak> { t };
        t.Now["M1"] = "60"; t.Now["M2"] = "75";
        Engine e = new Engine(NewJournal()) { Elevate = j => { throw new Exception("must not elevate"); } };
        e.Apply(one, false);
        t.Now.Remove("M2");
        RunReport u = e.Undo(one);
        Check(u.Count(Outcome.Done) == 1 && t.Now["M1"] == "60" && !e.Journal.Has("plugs") && u.Results[0].Proof.EndsWith("not restored: M2 (75)."), "undo names what is unplugged, with its original value");
        t.Now["M2"] = "75";
        e.Apply(one, false);
        t.Now["M1"] = "60"; t.Now.Remove("M2");
        string saved = Directory.GetFiles(e.Journal.Dir, "*.json").Single();
        File.Move(saved, saved + ".old");
        Check(e.Journal.Has("plugs") && e.Journal.Load("plugs")["M2"] == "75", "undo data survives a power cut while it is written");
        e.Undo(one);

        t.Admin = true;
        t.Now.Clear(); t.Now["M1"] = "60";
        e.Elevate = j => { t.Apply(); return Engine.BitFinished; };
        e.Apply(one, false);
        t.Now["M2"] = "75";
        e.Elevate = j => Engine.Cancelled;
        Check(e.Apply(one, false).Cancelled && e.Journal.Load("plugs").Count == 1 && e.Journal.Load("plugs")["M1"] == "60", "declining leaves the earlier undo data exactly as it was");

        Put("LONG", new string('x', 300), RegistryValueKind.String);
        RegTweak l = Reg("long", "LONG", 1, false);
        l.Values[0].Kind = RegistryValueKind.String; l.Values[0].Target = "1";
        e = NewEngine();
        Check(e.Apply(new List<Tweak> { l }, false).Count(Outcome.Failed) == 1 && ((string)Get("LONG")).Length == 300 && !e.Journal.Has("long"), "text too long to undo is never replaced");
        Put("BIG", new byte[250], RegistryValueKind.Binary);
        l = Reg("big", "BIG", 1, false);
        l.Values[0].Kind = RegistryValueKind.Binary; l.Values[0].Target = new byte[] { 1 };
        Check(e.Apply(new List<Tweak> { l }, false).Count(Outcome.Failed) == 1 && ((byte[])Get("BIG")).Length == 250, "binary data too long to undo is never replaced");
        Put("A", 7, RegistryValueKind.DWord);
        RegTweak a = Reg("a", "A", 1, false);
        e.Apply(new List<Tweak> { a }, false);
        e.Journal.Write("a", new Dictionary<string, string> { { a.Values[0].Key, "String:5" } });
        Check(e.Undo(new List<Tweak> { a }).Count(Outcome.Failed) == 1 && !e.Journal.Has("a"), "undo data that can never be used does not block the setting");
        Check(e.Apply(new List<Tweak> { new RegTweak { Id = "none", Title = new Txt("n", "n") } }, false).Count(Outcome.Failed) == 1 && !e.Journal.Has("none"), "nothing to change is not reported as done");
    }

    /// Works on a real plan under a throwaway id. The switch itself is only pretended, so the plan in use never changes.
    static void PlanTests()
    {
        Guid real = Native.GetPowerPlan(), balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"), now = balanced;
        if (!PowerSettingTweak.Plans().Contains(PowerTweak.High) || !PowerSettingTweak.Plans().Contains(balanced)) { Console.WriteLine("  no standard power plans here: skipped"); return; }
        List<Guid> plans = PowerSettingTweak.Plans();
        PowerTweak t = new PowerTweak { Id = "plan", Title = new Txt("p", "p"), Plan = Guid.NewGuid(), InUse = () => now };
        t.Use = g => now = g;
        List<Tweak> one = new List<Tweak> { t };
        Engine e = new Engine(NewJournal()) { Elevate = j => { throw new Exception("must not elevate"); } };
        try
        {
            RunReport r = e.Apply(one, false);
            Check(r.Count(Outcome.Done) == 1 && now == t.Plan && Native.PowerPlanName(t.Plan) == "PC Optimizer" && r.Results[0].Proof.EndsWith("→ PC Optimizer"), "power plan: made, named and switched to " + r.Results[0].Error);
            uint a, b;
            Check(PowerTweak.Options.All(o => !o.TryRead(PowerTweak.High, out b) || o.TryRead(t.Plan, out a) && a == o.Target), "power plan: drives never sleep, no wake timers");
            Check(PowerTweak.Kept.All(o => !o.TryRead(balanced, out b) || o.TryRead(t.Plan, out a) && a == b), "power plan: screen and sleep times are kept");
            r = e.Undo(one);
            Check(r.Count(Outcome.Done) == 1 && now == balanced && PowerSettingTweak.Plans().SequenceEqual(plans) && r.Results[0].Proof.Contains("PC Optimizer →"), "power plan: undo goes back and deletes it");

            t.Use = g => { throw new System.ComponentModel.Win32Exception(5); };
            Check(e.Apply(one, false).Count(Outcome.Failed) == 1 && PowerSettingTweak.Plans().SequenceEqual(plans) && !e.Journal.Has("plan"), "power plan: nothing is left behind when switching fails");
            t.Use = g => now = g;
            e.Apply(one, false);
            e.Journal.Write("plan", new Dictionary<string, string> { { "plan", Guid.NewGuid().ToString() } });
            Check(e.Undo(one).Count(Outcome.Done) == 1 && now == balanced && !e.Journal.Has("plan") && PowerSettingTweak.Plans().SequenceEqual(plans), "power plan: when the earlier plan was deleted, undo goes to Balanced");
            e.Apply(one, false);
            now = PowerTweak.High;
            Check(e.Undo(one).Count(Outcome.Done) == 1 && now == PowerTweak.High && !e.Journal.Has("plan") && PowerSettingTweak.Plans().SequenceEqual(plans), "power plan: undo keeps a plan chosen since, and still removes ours");
            now = real;
            bool standard = real == balanced || real == PowerTweak.High || real == new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");
            Check(standard ? !t.IsOn() : t.IsOn() || t.Blocked() != null, "power plan: a plan somebody chose is left alone");
            now = Guid.NewGuid();
            Check(!t.IsOn() && t.Blocked() != null, "power plan: an unknown plan is neither called active nor replaced");
        }
        finally { now = balanced; if (PowerSettingTweak.Plans().Contains(t.Plan)) t.Restore(new Dictionary<string, string> { { "plan", balanced.ToString() } }); }
        Check(Native.GetPowerPlan() == real && PowerSettingTweak.Plans().SequenceEqual(plans), "power plan: the tests changed nothing");
    }

    /// The mode is only pretended, so the real one never changes.
    static void PowerModeTests()
    {
        Guid now = PowerModeTweak.Saving;
        bool balanced = true;
        string cpu = Hardware.Cpu;
        PowerModeTweak t = new PowerModeTweak { Id = "mode", Title = new Txt("m", "m"), Read = () => now, Write = g => now = g, Balanced = () => balanced };
        List<Tweak> one = new List<Tweak> { t };
        Engine e = new Engine(NewJournal()) { Elevate = j => { throw new Exception("must not elevate"); } };
        try
        {
            Hardware.Cpu = "AMD Ryzen 7 7840HS";
            RunReport r = e.Apply(one, false);
            Check(r.Count(Outcome.Done) == 1 && now == PowerModeTweak.Best && r.Results[0].Proof == "Power mode: Best power efficiency → Best performance", "power mode: switched, and the proof names both modes");
            e.Apply(one, false);
            Check(e.Undo(one).Count(Outcome.Done) == 1 && now == PowerModeTweak.Saving && !e.Journal.Has("mode"), "power mode: undo after applying twice brings the first one back");

            now = PowerModeTweak.Middle;
            t.Write = g => { throw new System.ComponentModel.Win32Exception(5); };
            Check(e.Apply(one, false).Count(Outcome.Failed) == 1 && !e.Journal.Has("mode"), "power mode: a refusal by Windows is reported and leaves no undo data");
            t.Write = g => now = g;
            e.Apply(one, false);
            e.Journal.Write("mode", new Dictionary<string, string> { { "mode", Guid.NewGuid().ToString() } });
            Check(e.Undo(one).Count(Outcome.Failed) == 1 && now == PowerModeTweak.Best, "power mode: an edited undo file cannot set anything else");
            now = Guid.NewGuid();
            Guid odd = now;
            Check(e.Apply(one, false).Count(Outcome.Failed) == 1 && now == odd, "power mode: a mode undo could not put back is left alone");

            now = PowerModeTweak.Best; balanced = false;
            Check(!t.IsOn() && t.Blocked() != null, "power mode: not called active with a plan that ignores it");
            now = PowerModeTweak.Middle; balanced = true;
            Hardware.Cpu = "AMD Ryzen 9 7945HX3D";
            Check(t.Blocked() != null && e.Apply(one, false).Count(Outcome.Failed) == 1 && now == PowerModeTweak.Middle, "power mode: left alone on Ryzen X3D");
        }
        finally { Hardware.Cpu = cpu; }
        Check(PowerTweak.IsBalanced(PowerTweak.Balanced) && !PowerTweak.IsBalanced(PowerTweak.High), "power mode: tells a balanced plan from High performance");
        Tweak real = Catalogue.Build().Single(x => x.Id == "power-mode");
        Check(real.Level == Level.Extra && real.Capture().Count == 1, "power mode: outside the levels, and readable on this PC");
    }

    static void FailureTests()
    {
        RegTweak adm = Reg("adm", "ADM", 1, true), a = Reg("a", "A", 1, false);
        foreach (int code in new[] { -1, 1, unchecked((int)0xE0434352) })
        {
            Put("ADM", 7, RegistryValueKind.DWord);
            Engine k = NewEngine();
            k.Elevate = j => { adm.Apply(); return Engine.ExitFlags(code); };
            RunReport x = k.Apply(new List<Tweak> { adm }, false);
            Check(k.Journal.Has("adm") && !x.Cancelled && !x.RestoreRecent && !x.RestoreFailed, "a killed or crashed administrator part keeps the undo data: " + code);
        }
        Put("ADM", 7, RegistryValueKind.DWord);
        Engine e = NewEngine();
        e.Elevate = j => Engine.ExitFlags(-1);
        Check(e.Apply(new List<Tweak> { adm }, true).RestoreFailed, "a killed administrator part is not trusted to have made a restore point");
        e.Elevate = j => { adm.Apply(); throw new Exception("lost"); };
        bool thrown = false;
        try { e.Apply(new List<Tweak> { adm }, false); } catch (Exception) { thrown = true; }
        Check(thrown && e.Journal.Has("adm"), "an error after a change keeps the undo data");

        RegTweak older = Reg("grow", "G1", 1, false), newer = Reg("grow", "G1", 1, false);
        newer.Values.Add(new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "G2", Target = 1 });
        Put("G1", 7, RegistryValueKind.DWord); Put("G2", 8, RegistryValueKind.DWord);
        e = NewEngine();
        e.Apply(new List<Tweak> { older }, false); e.Apply(new List<Tweak> { newer }, false);
        e.Undo(new List<Tweak> { newer });
        Check((int)Get("G1") == 7 && (int)Get("G2") == 8, "a value added by a newer version is restored too");

        foreach (string bad in new[] { "", "{broken", "{\"Id\":\"a\",\"Values\":{}}" })
        {
            Put("A", 7, RegistryValueKind.DWord);
            e = NewEngine();
            e.Apply(new List<Tweak> { a }, false);
            File.WriteAllText(Directory.GetFiles(e.Journal.Dir, "*.json").Single(), bad);
            Check(e.Undo(new List<Tweak> { a }).Count(Outcome.Failed) == 1 && !e.Journal.Has("a"), "a damaged undo file is reported once: " + bad);
        }

        RegValue s = new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "DX", Kind = RegistryValueKind.String };
        TokenTweak v = new TokenTweak { Id = "v", Store = s, Token = "V", Target = "1", Title = new Txt("v", "v") };
        Put("DX", "V=abc;", RegistryValueKind.String);
        e = NewEngine();
        e.Apply(new List<Tweak> { v }, false);
        Check((string)Get("DX") == "V=abc;", "a value that undo could not restore is left alone");
        Put("S", "1", RegistryValueKind.String);
        Check(!Reg("s", "S", 1, false).IsOn(), "text is not a number");
        Check(!new RegTweak { Id = "none", Title = new Txt("n", "n") }.IsOn(), "a setting with nothing to change is not active");

        e = NewEngine();
        Directory.CreateDirectory(Path.GetDirectoryName(e.LogFile));
        File.WriteAllLines(e.LogFile, Enumerable.Range(0, 30000).Select(i => new DateTime(2026, 1, 1).AddMinutes(i).ToString("yyyy-MM-dd HH:mm:ss") + "\tapply\t"));
        Put("A", 7, RegistryValueKind.DWord);
        e.Apply(new List<Tweak> { a }, false);
        List<History.Entry> kept = History.Read(e.LogFile);
        Check(kept.Count == 15001 && kept[0].Items.Count == 1 && kept[1].When == new DateTime(2026, 1, 1).AddMinutes(29999), "a very long history loses its oldest half, not everything");
        File.Delete(e.LogFile);
    }

    static void NewTweakTests()
    {
        // Another account's elevated copy must reach the right user's settings.
        RegValue v = new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "SID", Target = 1 };
        try
        {
            RegValue.UserSid = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
            v.Write(1, RegistryValueKind.DWord);
            Check((int)v.Read() == 1 && v.Encode() == "DWord:1", "user settings reached through the user's id");
            v.Decode(RegValue.Missing);
            Check(v.Read() == null, "and removed again");
        }
        finally { RegValue.UserSid = null; }
        Check(Get("SID") == null, "same place as the normal user settings");

        string bad = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{\"Ids\":[],\"JournalDir\":\"x\",\"Sid\":\"..\\\\Evil\"}"));
        Check(Engine.ExecuteArgument(bad) == Engine.BitTweakFailed && RegValue.UserSid == null, "elevated side refuses a made-up user id");
        string far = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{\"Ids\":[],\"JournalDir\":\"\\\\\\\\pc\\\\share\",\"Sid\":\"S-1-5-21-1-2-3-1001\"}"));
        Check(Engine.ExecuteArgument(far) == Engine.BitTweakFailed && RegValue.UserSid == null, "elevated side refuses an undo folder on another computer");
        Put("KIND", "text", RegistryValueKind.String);
        RegTweak kind = Reg("kind", "KIND", 1, false);
        RunReport odd = NewEngine().Apply(new List<Tweak> { kind }, false);
        Check(odd.Count(Outcome.Failed) == 1 && (string)Get("KIND") == "text", "a value of another type is refused, not overwritten");
        bool refused = false;
        try { kind.Restore(new Dictionary<string, string> { { kind.Values[0].Key, "String:x" } }); } catch (InvalidDataException) { refused = true; }
        Check(refused && (string)Get("KIND") == "text", "an edited undo file cannot store another type");

        int calls = 0;
        RegTweak t = Reg("after", "AFTER", 1, false); t.After = () => calls++;
        Engine e = NewEngine();
        e.Apply(new List<Tweak> { t }, false); e.Undo(new List<Tweak> { t });
        Check(calls == 2, "open windows are told on apply and on undo");

        // Like the classic right-click menu: the key itself counts, so undo must remove it, but never a key somebody else uses.
        RegTweak menu = new RegTweak { Id = "menu", Section = Section.Lighter, Title = new Txt("menu", "menu"), Why = new Txt("", ""), Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch + @"\Class\{id}\Server", Name = "", Kind = RegistryValueKind.String, Target = "", Prune = 2 } } };
        Func<string, bool> exists = p => { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Scratch + p)) return k != null; };
        RunReport done = e.Apply(new List<Tweak> { menu }, false);
        Check(menu.IsOn() && done.Results[0].Proof == "Entry: not set → empty", "an entry without a name is set and shown readably");
        e.Undo(new List<Tweak> { menu });
        Check(!menu.IsOn() && !exists(@"\Class\{id}") && exists(@"\Class"), "undo removes the keys it made and nothing above them");
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Scratch + @"\Class\{id}")) k.SetValue("other", 1);
        e.Apply(new List<Tweak> { menu }, false); e.Undo(new List<Tweak> { menu });
        Check(exists(@"\Class\{id}") && !exists(@"\Class\{id}\Server"), "undo keeps a key that something else uses");
    }

    static void TokenTests()
    {
        RegValue s = new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "DX", Kind = RegistryValueKind.String };
        TokenTweak v = new TokenTweak { Id = "v", Store = s, Token = "VRROptimizeEnable", Target = "1", Title = new Txt("v", "v") };
        TokenTweak w = new TokenTweak { Id = "w", Store = s, Token = "SwapEffectUpgradeEnable", Target = "1", Title = new Txt("w", "w") };
        Engine e = NewEngine();
        Put("DX", "SwapEffectUpgradeEnable=0;Other=5;", RegistryValueKind.String);
        e.Apply(new List<Tweak> { v, w }, false);
        Check((string)Get("DX") == "SwapEffectUpgradeEnable=1;Other=5;VRROptimizeEnable=1;", "shared string: both parts set, the rest kept");
        e.Undo(new List<Tweak> { w });
        Check((string)Get("DX") == "SwapEffectUpgradeEnable=0;Other=5;VRROptimizeEnable=1;", "shared string: undoing one leaves the other");
        e.Undo(new List<Tweak> { v });
        Check((string)Get("DX") == "SwapEffectUpgradeEnable=0;Other=5;", "shared string: fully restored");
        s.Decode(RegValue.Missing);
        e.Apply(new List<Tweak> { v }, false); e.Undo(new List<Tweak> { v });
        Check(Get("DX") == null, "shared string: missing stays missing");
    }

    static void StartupTests()
    {
        StartupTweak t = new StartupTweak { Id = "s", Title = new Txt("s", "s"), Command = "x", Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "APP", Kind = RegistryValueKind.Binary, Target = StartupTweak.DisabledMark() } } };
        Engine e = NewEngine();
        byte[] on = { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
        Put("APP", on, RegistryValueKind.Binary);
        Check(!t.IsOn(), "startup entry reads as enabled");
        e.Apply(new List<Tweak> { t }, false);
        Check(t.IsOn() && ((byte[])Get("APP")).Length == 12, "startup entry disabled");
        e.Undo(new List<Tweak> { t });
        Check(((byte[])Get("APP")).SequenceEqual(on), "startup entry restored");
        StoreStartupTweak st = new StoreStartupTweak { Id = "st", Title = new Txt("st", "st"), Command = "x", Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "State", Target = 1 } } };
        Func<int, bool> off = v => { Put("State", v, RegistryValueKind.DWord); return st.IsOn(); };
        Check(off(0) && off(1) && off(3) && !off(4) && st.Blocked() != null && !off(2) && st.Blocked() == null, "Store app: its startup state is read right");
        RunReport sr = e.Apply(new List<Tweak> { st }, false);
        Check(st.IsOn() && (int)Get("State") == 1 && sr.Results[0].Proof == "Starts with Windows: yes → no", "Store app no longer starts");
        e.Undo(new List<Tweak> { st });
        Check((int)Get("State") == 2, "Store app starts again after undo");
        Check(Native.PackageName("PCOptimizer.NotThere_cw5n1h2txyewy") == null && Native.PackageFolder(Native.PackageName("Microsoft.WindowsStore_8wekyb3d8bbwe")).Contains("WindowsStore"), "Store app: found by its family name");
        Func<string, string> care = p => Catalogue.Caution(p).ToString().Split(' ')[0];
        Check(care(@"Riot Vanguard C:\Program Files\Riot Vanguard\vgtray.exe") == "Better" && care(@"RtkAudUService C:\Windows\RtkAudUService64.exe") == "Runs" && care(@"OneDrive C:\x\OneDrive.exe") == "Your"
            && new[] { "Discord Update.exe", "Steam steam.exe", "RiotClient RiotClientServices.exe", "Spotify", "Reset helper.exe" }.All(p => care(p) == ""), "startup: antivirus, hardware and cloud programs carry a warning, others do not");
    }

    static void RealScan()
    {
        Check(Marshal.SizeOf(typeof(DEVMODE)) == 220, "DEVMODE has the size Windows expects");
        Journal j = NewJournal();
        System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew();
        Scan s = Scan.ThisPc(j);
        Console.WriteLine("  first scan: " + w.ElapsedMilliseconds + " ms");
        w.Restart(); Scan.ThisPc(j);
        Console.WriteLine("  second scan: " + w.ElapsedMilliseconds + " ms");
        string report = Report.Of(s, new List<History.Entry> { new History.Entry { Action = "apply", Note = "", Items = { new History.Item { Outcome = "Done", Id = @"gpu|c:\secretgame\x.exe", Proof = "p", Error = "" } } } });
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Check(new[] { home, Path.GetFileName(home), Environment.UserName, Environment.MachineName, "secretgame" }.All(x => report.IndexOf(x, StringComparison.OrdinalIgnoreCase) < 0), "report: no user name, PC name or games");
        Check(report.Contains("game-mode") && report.Contains("Windows 11") && s.Rows.Where(r => r.Tweak.Section == Section.Startup).All(r => !report.Contains(r.Tweak.Id)), "report: has the settings and parts, not the startup apps");
        List<Tweak> all = Catalogue.Build();
        Check(all.Select(t => t.Id).Distinct().Count() == all.Count, "every id is unique");
        Check(!s.Rows.Any(r => (r.Blocked ?? "").StartsWith("Could not")), "every tweak can be read on this PC");
        foreach (Tweak t in all) { try { t.Capture(); } catch (Exception e) { Check(false, "capture " + t.Id + ": " + e.Message); } }
        Check(!Directory.Exists(j.Dir), "scanning writes nothing");
        foreach (Tweak t in all) { bool same = t.Capture().OrderBy(p => p.Key).SequenceEqual(t.Capture().OrderBy(p => p.Key)); if (!same) Check(false, "unstable reading: " + t.Id); }
        Check(all.All(t => t.Section == Section.Startup || t.Section == Section.Games || t.Why.ToString() != ""), "every tweak is explained");
        Check(Profile.Titus.All(i => all.Any(t => t.Id == i)), "Chris Titus' preset names only settings that exist");
        Check(s.Checks.Any(c => c.Id == "check-secure-boot") && s.Checks.Any(c => c.Id == "check-crashes") && s.Checks.Any(c => c.Id == "check-drives") && s.Checks.All(c => report.Contains(c.Id + ": " + c.Fact)), "PC check: reads this PC and is in the report");
        foreach (Check c in s.Checks) Console.WriteLine("  [" + (c.Fine ? "ok" : "!!") + "] " + c.Id + ": " + c.Fact);
        w.Restart(); SetupCheck.Read();
        Console.WriteLine("  PC check alone: " + w.ElapsedMilliseconds + " ms");
        string[] checks = { "check-secure-boot", "check-monitor", "check-memory", "check-crashes", "check-drives", "check-restart" };
        List<string> ids = all.Select(t => t.Id).Concat(s.Guides.Select(g => g.Id)).Concat(checks).ToList();
        Check(ids.All(i => Details.Of(i) != null), "every tweak and guide has details: " + string.Join(", ", ids.Where(i => Details.Of(i) == null)));
        foreach (Details d in ids.Select(Details.Of).Where(d => d != null).Distinct())
        {
            foreach (Txt t in new[] { d.What, d.Gain, d.Downside, d.Reports }) foreach (bool it in new[] { false, true })
            {
                Txt.Italian = it;
                if (t.ToString() == "" || t.ToString().Length > 230) Check(false, "details too long or empty (" + t.ToString().Length + "): " + t);
            }
            if (d.Source != null && new Uri(d.Source).Scheme != "https") Check(false, "source is not https: " + d.Source);
        }
        Txt.Italian = false;
        Check(PowerSettingTweak.Plans().Contains(Native.GetPowerPlan()), "the power plan in use is among the plans found");
        if (Nvidia.Available())
        {
            bool own;
            uint? power = Nvidia.Read(0x1057EB71, out own); Console.WriteLine("  NVIDIA power mode: " + power + (own ? " (set by user)" : " (default)"));
            uint? queue = Nvidia.Read(0x007BA09E, out own); Console.WriteLine("  NVIDIA frame queue: " + queue + (own ? " (set by user)" : " (default)"));
            Check(power == null || power <= 5, "NVIDIA power mode has a documented value");
        }
        Console.WriteLine("\nPC: " + string.Join(" | ", s.Specs.Select(x => x[2])) + "\nScan only: " + (s.ScanOnly ?? "no"));
        foreach (Scan.Row r in s.Rows.Where(r => r.Tweak.Section != Section.Startup && r.Tweak.Section != Section.Games)) Console.WriteLine("  [" + (r.On ? "ok" : r.Blocked != null ? "--" : "  ") + "] " + r.Tweak.Section + "/" + r.Tweak.Level + " " + r.Tweak.Id + ": " + (r.Blocked ?? r.Current));
        Console.WriteLine("  startup entries: " + s.Rows.Count(r => r.Tweak.Section == Section.Startup) + ", games: " + s.Rows.Count(r => r.Tweak.Section == Section.Games) + "\n");
    }

    static void Shot(Window w, string file, double height)
    {
        w.Height = height; w.UpdateLayout();
        w.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
        FrameworkElement root = (FrameworkElement)w.Content;
        RenderTargetBitmap b = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        DrawingVisual v = new DrawingVisual();
        using (DrawingContext c = v.RenderOpen()) { Rect r = new Rect(0, 0, root.ActualWidth, root.ActualHeight); c.DrawRectangle(w.Background, null, r); c.DrawRectangle(new VisualBrush(root) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = r }, null, r); }
        b.Render(v);
        PngBitmapEncoder p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(b));
        using (FileStream f = File.Create(file)) p.Save(f);
    }

    /// Waiting in vain is a failure of its own: otherwise the test only becomes slow, or fails somewhere else.
    static async Task Until(Func<bool> done, [System.Runtime.CompilerServices.CallerFilePath] string file = "", [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (w.Elapsed.TotalSeconds > 20) { Check(false, "waited in vain: " + Path.GetFileName(file) + ", line " + line); return; }
            await Task.Delay(20);
        }
    }
    static void Click(ButtonBase b) { b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }

    static IEnumerable<string> Words(DependencyObject o)
    {
        TextBlock t = o as TextBlock;
        if (t != null) yield return t.Text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) foreach (string s in Words(VisualTreeHelper.GetChild(o, i))) yield return s;
    }

    static IEnumerable<T> All<T>(DependencyObject o) where T : DependencyObject
    {
        if (o is T) yield return (T)o;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) foreach (T s in All<T>(VisualTreeHelper.GetChild(o, i))) yield return s;
    }

    /// Opens a page from the menu and waits for it to be drawn.
    static void Open(MainWindow m, string key)
    {
        Click(((StackPanel)m.Window.FindName("Nav")).Children.OfType<RadioButton>().Single(b => (string)b.Tag == key));
        m.Window.UpdateLayout();
    }

    static async Task ButtonTests(string shots)
    {
        // Same window, scratch tweaks: press the real buttons.
        Engine e = NewEngine();
        List<Tweak> tweaks = new List<Tweak> { Reg("one", "W1", 1, false), Reg("two", "W2", 1, false), Reg("mid", "W4", 1, false), Reg("extra", "W5", 1, false), Reg("adv", "W3", 1, true) };
        tweaks[2].Level = Level.Advanced; tweaks[2].Section = Section.Input; tweaks[3].Level = Level.Extra;
        e.Elevate = j => Engine.Execute(new Job { Ids = j.Ids, Undo = j.Undo, JournalDir = j.JournalDir }, tweaks);
        Txt.Italian = false;
        string remembered = Path.Combine(dir, "window.json");
        Settings kept = new Settings(remembered);
        MainWindow m = new MainWindow(e, () => Scan.Of(tweaks, e.Journal), kept);
        string copied = null, profile = Path.Combine(dir, "w.pcoprofile"), asked = null;
        bool answer = false; int restarts = 0;
        m.Copy = t => copied = t; m.PickSave = m.PickOpen = () => profile; m.RestartPc = () => restarts++; m.OpenPage = p => { };
        // Windows moves a question back onto the visible screen unless told where it goes.
        m.Opening = d =>
        {
            d.WindowStartupLocation = WindowStartupLocation.Manual; d.Left = -5000; d.Top = 0;
            // A question no test answers must fail, not wait for whoever sits at the PC.
            DispatcherTimer late = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            late.Tick += (s1, e1) => { late.Stop(); Check(false, "window: a question nobody expected"); d.Close(); };
            d.Closed += (s1, e1) => late.Stop();
            late.Start();
        };
        m.Question = (t, y, n) => { asked = t; return answer; };
        m.Window.ShowActivated = false; m.Window.ShowInTaskbar = false; m.Window.WindowStartupLocation = WindowStartupLocation.Manual; m.Window.Left = -5000; m.Window.Top = 0;
        m.Window.Show();
        Check(Words((DependencyObject)m.Window.FindName("Page")).Contains("Scanning your PC"), "window: says it is scanning before the first result");
        Shot(m.Window, Path.Combine(shots, "scanning.png"), 700);
        await m.Refresh();
        m.Window.UpdateLayout();
        Button apply = (Button)m.Window.FindName("Apply"), undo = (Button)m.Window.FindName("UndoAll");
        StackPanel nav = (StackPanel)m.Window.FindName("Nav");
        ContentControl page = (ContentControl)m.Window.FindName("Page");
        Func<List<RadioButton>> cards = () => { m.Window.UpdateLayout(); return All<RadioButton>(page).ToList(); };
        Func<string> chosen = () => string.Join(",", m.Ticked().Select(x => x.Id));
        Func<int> level = () => cards().FindIndex(c => c.IsChecked == true);
        Check((string)apply.Content == "Apply (2)" && undo.Visibility != Visibility.Visible && level() == 0, "window: starts on Basic, with its settings ticked");
        Check(nav.Children.OfType<RadioButton>().Count() == 11, "window: Home, one page per section with content, and the tools");
        Click(cards()[1]);
        Check(chosen() == "one,two,mid" && level() == 1, "window: Advanced adds its settings to Basic");
        Click(cards()[2]);
        Check(chosen() == "one,two,mid,adv" && level() == 2, "window: Ultra adds the rest, never the extras");
        m.Window.UpdateLayout();
        Check(Words(page).Contains("What will change (4)"), "window: Home lists what will change");
        Check(Words(page).Any(w => w.StartsWith("Windows will ask") && w.Contains("1 of these starts working after a restart.")), "window: Home says beforehand what Apply will ask for");
        Open(m, "Fps");
        Click(All<Button>(page).Single(b => (string)b.Tag == "all"));
        Check(chosen() == "one,two,mid,extra,adv", "window: Select all ticks its own section");
        All<CheckBox>(page).First().IsChecked = false;
        Open(m, "home");
        Check(level() == 3 && chosen() == "two,mid,extra,adv", "window: a tick changed by hand turns the level into Custom");
        Click((Button)m.Window.FindName("Clear"));
        Check(chosen() == "" && level() == 3 && !apply.IsEnabled, "window: Clear unticks everything");
        Click(cards()[0]);
        // The real question, answered by its own buttons.
        int asks = 0;
        Action<int> answerWith = which =>
        {
            DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            t.Tick += (s1, e1) =>
            {
                Window d = m.Window.OwnedWindows.Cast<Window>().FirstOrDefault();
                if (d == null || !d.IsLoaded) return;
                t.Stop(); asks++;
                Check(d.Left < -4000 && !d.ShowInTaskbar, "window: questions stay out of sight during tests");
                if (asks == 1) Shot(d, Path.Combine(shots, "question.png"), d.ActualHeight);
                if (which < 0) d.Close(); else Click(All<Button>((DependencyObject)d.Content).ElementAt(which));
            };
            t.Start();
        };
        answerWith(2); Click(apply);
        answerWith(-1); Click(apply);
        Check(asks == 2 && Get("W1") == null && page.IsEnabled && chosen() == "one,two" && !File.Exists(e.LogFile), "window: Cancel, or closing the question, applies nothing");
        answerWith(1); Click(apply);
        await Until(() => undo.Visibility == Visibility.Visible && undo.IsEnabled);
        m.Window.UpdateLayout();
        TextBlock msg = (TextBlock)m.Window.FindName("Message");
        Check(msg.Text.StartsWith("Applied: 2.") && Get("W1") != null && Get("W2") != null && Get("W3") == null && Get("W4") == null, "window: Apply changes exactly what is ticked");
        Check(asks == 3 && msg.Text.Contains("No restore point was created: you chose to apply without it."), "window: applying without a restore point");
        Check(Words(page).Contains("2 of 2 active") && Words(page).Contains("Changed. Before, Windows used its default.") && All<TextBlock>(page).Any(b => (b.ToolTip as string) == "W1: not set → 1"), "window: the result page lists what changed");
        Shot(m.Window, Path.Combine(shots, "result.png"), 700);
        Check(!apply.IsEnabled, "window: nothing left ticked after applying");
        Check(!All<Button>(page).Any(b => (string)b.Tag == "restart"), "window: no restart button when none is needed");
        Check(!All<Button>(page).Any(b => (string)b.Tag == "to-benchmark"), "window: the result says nothing about measuring to those who never did");
        Open(m, "home");
        Check(level() == 0 && Words(page).Contains("Basic is already fully active on this PC."), "window: Home says the level is active");
        Open(m, "Fps");
        Check(Words(page).Count(w => w == "Active, set by this app") == 2, "window: changed rows are marked");
        Put("W2", 0, RegistryValueKind.DWord);
        Click((Button)m.Window.FindName("Rescan"));
        await Until(() => undo.IsEnabled);
        m.Window.UpdateLayout();
        Check(Words(page).Contains("No longer active"), "window: stays on the page and notices when something else changed it back");
        Open(m, "home");
        Shot(m.Window, Path.Combine(shots, "reapply.png"), 700);
        kept.Now.BenchBefore = new Benchmark.Result { When = DateTime.UtcNow.Ticks, Values = { { "cpu-one", new List<double> { 5, 5, 5, 5, 5 } } } };
        answerWith(1); Click(All<Button>(page).Single(b => (string)b.Tag == "reapply"));
        await Until(() => undo.IsEnabled && (int)Get("W2") == 1);
        await Until(() => undo.IsEnabled);
        Check((int)Get("W2") == 1 && Get("W4") == null, "window: Reapply sets only what was lost");
        m.Window.UpdateLayout();
        Shot(m.Window, Path.Combine(shots, "result-measure.png"), 700);
        Check(Words(page).Contains("You measured this PC before. Measure it again to see what changed."), "window: after a measurement the result offers to measure again");
        Click(All<Button>(page).Single(b => (string)b.Tag == "to-benchmark")); m.Window.UpdateLayout();
        Check(nav.Children.OfType<RadioButton>().Single(b => b.IsChecked == true).Tag.Equals("benchmark"), "window: and opens the benchmark");

        TextBox search = (TextBox)m.Window.FindName("Search");
        search.Text = "ONE"; m.Window.UpdateLayout();
        Func<int> shown = () => All<CheckBox>(page).Count(c => c.IsVisible);
        Check(shown() == 1 && !All<Button>(page).Any(b => (string)b.Tag == "all" && b.IsVisible), "window: search shows only what matches");
        search.Text = "zzz"; m.Window.UpdateLayout();
        Check(shown() == 0 && Words(page).Contains("Nothing found"), "window: search says when nothing matches");
        search.Text = "input"; m.Window.UpdateLayout();
        Check(shown() == 1, "window: search finds a whole section");
        search.Text = ""; m.Window.UpdateLayout();
        Check(level() >= 0 && Words(page).Contains("Choose your level"), "window: clearing the search goes Home");
        search.Text = "one"; Open(m, "Fps");
        Check(search.Text == "" && shown() == 3, "window: leaving a search brings every row back");

        // The scratch tweaks have no details of their own, so one borrows a real id.
        Check(!All<Button>(page).Any(b => (string)b.Tag == "more"), "window: no More button without details");
        tweaks.Add(Reg("fast-startup", "W6", 1, false)); tweaks[5].Level = Level.Extra;
        Click((Button)m.Window.FindName("Rescan"));
        await Until(() => undo.IsEnabled);
        m.Window.UpdateLayout();
        string ticks = chosen(), opened = null;
        m.OpenPage = p => opened = p;
        Button more = All<Button>(page).Single(b => (string)b.Tag == "more");
        Click(more); m.Window.UpdateLayout();
        Check(Words(page).Contains("Forums and tests") && Words(more).Contains("Less") && chosen() == ticks, "window: More opens the details and ticks nothing");
        Click(All<Button>(page).Single(b => (string)b.Tag == "source"));
        Check(opened == Details.Of("fast-startup").Source, "window: the source opens only when pressed");
        Click(more); m.Window.UpdateLayout();
        Check(!All<Button>(page).Any(b => (string)b.Tag == "source" && b.IsVisible) && Words(more).Contains("More"), "window: Less closes them");
        tweaks.RemoveAt(5);
        Click((Button)m.Window.FindName("Rescan"));
        await Until(() => undo.IsEnabled);

        Open(m, "profiles");
        All<CheckBox>(page).ToList();
        Click(All<Button>(page).Single(b => (string)b.Tag == "save"));
        Check(Profile.Load(profile).SequenceEqual(new[] { "one", "two" }), "window: a profile holds what is active or ticked");
        Profile.Save(profile, new List<string> { "one", "extra", "unknown" });
        Click(All<Button>(page).Single(b => (string)b.Tag == "load"));
        Check(chosen() == "extra" && Get("W5") == null && msg.Text == "Profile loaded. Ticked: 1, already active: 1, not for this PC: 1.", "window: loading a profile only ticks");
        Open(m, "profiles");
        Click(All<Button>(page).Single(b => (string)b.Tag == "titus"));
        Check(chosen() == "" && msg.Text.EndsWith("not for this PC: " + Profile.Titus.Length + "."), "window: the Chris Titus button ticks only his settings");

        Open(m, "history");
        Shot(m.Window, Path.Combine(shots, "history.png"), 700);
        Check(Words(page).Count(w => w == "Applied") == 2 && Words(page).Contains("Changed. The earlier value is saved for Undo.") && All<TextBlock>(page).Any(b => (b.ToolTip as string) == "W2: 0 → 1"), "window: history lists each run");
        Click(All<Button>(page).Single(b => (string)b.Tag == "copy"));
        Check(copied != null && copied.Contains("[x] one (app)") && copied.Contains("dns: not changed by this app") && copied.Contains("  cpu-one: 5 M/s"), "window: report copied");
        e.Journal.Write("dns", new Dictionary<string, string> { { "x", "192.168.1.1" } });
        m.LookAtDns = () => new Dns.Now { Provider = "quad9", Name = "Home Net", V4 = { "9.9.9.9" } };
        copied = null; Click(All<Button>(page).Single(b => (string)b.Tag == "copy"));
        await Until(() => copied != null);
        Check(copied.Contains("dns: changed by this app, now Quad9") && !copied.Contains("Home Net") && !copied.Contains("9.9.9.9"), "window: the report names the DNS provider");
        m.LookAtDns = () => { throw new InvalidOperationException("192.168.1.1"); };
        copied = null; Click(All<Button>(page).Single(b => (string)b.Tag == "copy"));
        await Until(() => copied != null);
        Check(copied.Contains("dns: changed by this app, now another one or unknown"), "window: and is copied even when the DNS cannot be read");
        e.Journal.Delete("dns");

        List<RestorePoint> given = null; string tool = null; m.OpenTool = t => tool = t; m.LoadPoints = () => given;
        Func<string, Button> tagged = t => { m.Window.UpdateLayout(); return All<Button>(page).Single(b => (string)b.Tag == t); };
        Open(m, "points");
        Click(tagged("points"));
        await Until(() => msg.Text.StartsWith("You declined"));
        given = new List<RestorePoint>(); Click(tagged("points"));
        await Until(() => Words(page).Contains("There are none"));
        Click(tagged("protection"));
        Check(tool == "SystemPropertiesProtection.exe", "window: without restore points it points to System Protection");
        given = Points(); Click(tagged("points"));
        await Until(() => Words(page).Contains("On this PC (3)"));
        Shot(m.Window, Path.Combine(shots, "points.png"), 760);
        Check(Words(page).Count(w => w == "Made by this app") == 1 && Words(page).Contains("Installed NoPing") && msg.Visibility != Visibility.Visible, "window: lists the restore points and marks its own");
        // Deleting: nothing without a yes, and only what was ticked.
        List<string> gone = null; List<RestorePoint> after = null;
        m.DeletePoints = ids => { gone = ids; return after; };
        Func<List<CheckBox>> rows = () => { m.Window.UpdateLayout(); return All<CheckBox>(page).ToList(); };
        Check(rows().Count == 3 && !tagged("delete").IsEnabled, "window: nothing is ticked for deleting at first");
        rows()[1].IsChecked = true; rows()[2].IsChecked = true;
        Shot(m.Window, Path.Combine(shots, "delete.png"), 760);
        answer = false; Click(tagged("delete"));
        Check((string)tagged("delete").Content == "Delete selected (2)" && asked.Contains("Installed NoPing") && !asked.Contains("PC Optimizer") && !asked.Contains("all of them") && gone == null, "window: deleting asks first, naming exactly what was ticked");
        answer = true; Click(tagged("delete"));
        await Until(() => msg.Text.StartsWith("You declined, so nothing was deleted"));
        Check(gone.SequenceEqual(Points().Skip(1).Select(x => x.Id)) && rows().Count == 3, "window: a declined prompt deletes nothing");
        rows()[1].IsChecked = true; rows()[2].IsChecked = true; after = Points().Take(2).ToList();
        Click(tagged("delete"));
        await Until(() => msg.Text.StartsWith("Restore points deleted"));
        Check(msg.Text == "Restore points deleted: 1. Windows did not delete: 1." && rows().Count == 2, "window: says which ones Windows kept");
        foreach (CheckBox c in rows()) c.IsChecked = true;
        after = new List<RestorePoint>(); Click(tagged("delete"));
        await Until(() => Words(page).Contains("There are none"));
        Check(asked.Contains("These are all of them") && msg.Text == "Restore points deleted: 2.", "window: warns when none would be left");
        answer = false;

        // RAM cleaner, with made-up apps.
        Ram.State mem = new Ram.State { Total = 16L << 30, Free = 2L << 30, Games = { "Dota 2" }, Apps =
        {
            new Ram.App { Id = "Brave", Name = "Brave", Exe = "b", Known = Ram.Apps.Single(k => k.Name == "Brave"), All = { P(1, 0, "b", 1400) } }, new Ram.App { Id = "Discord", Name = "Discord", Exe = "d", Known = Ram.Apps.Single(k => k.Name == "Discord"), All = { P(2, 0, "d", 1000) } },
            new Ram.App { Id = "Steam", Name = "Steam", Exe = "s", Known = Ram.Apps.Single(k => k.Name == "Steam"), Locked = "Stays open", All = { P(3, 0, "s", 900) } }, new Ram.App { Id = "notes.exe", Name = "Notes", Exe = "n", All = { P(4, 0, "n", 80) } }
        } };
        List<string> closedNow = null, reopenedNow = null;
        m.LookAtRam = () => mem;
        m.CloseApps = (apps, step) => { closedNow = apps.Select(a => a.Name).ToList(); step("x", 0, 1); return new Ram.Report { Before = 2L << 30, After = 4L << 30, Closed = apps.Take(1).Select(a => new Ram.Closed { Name = a.Name, Exe = a.Exe }).ToList(), Asking = apps.Skip(1).Select(a => a.Name).ToList() }; };
        m.ReopenApps = apps => { reopenedNow = apps.Select(a => a.Name).ToList(); return new List<string>(); };
        Open(m, "ram");
        await Until(() => Words(page).Contains("2.0 GB free of 16 GB"));
        Check(Words(page).Any(w => w.StartsWith("Nearly full")) && Words(page).Contains("Closes 1 app, about 1.4 GB: Brave.") && Words(page).Any(w => w.EndsWith("Running now: Dota 2.")) && rows().Select(c => c.IsChecked == true).SequenceEqual(new[] { true, false, false, false }) && !rows()[2].IsEnabled, "window: RAM cleaner shows what one press will close");
        Shot(m.Window, Path.Combine(shots, "ram.png"), 760);
        rows()[1].IsChecked = true; m.Window.UpdateLayout();
        Check(Words(page).Contains("Closes 2 apps, about 2.3 GB: Brave, Discord.") && new Settings(remembered).Now.RamClose.SequenceEqual(new[] { "Discord" }), "window: a tick is remembered at once");
        Check(closedNow == null, "window: ticking closes nothing");
        Click(tagged("clean"));
        await Until(() => closedNow != null && page.IsEnabled && msg.Text.StartsWith("Apps closed"));
        Check(closedNow.SequenceEqual(new[] { "Brave", "Discord" }) && Words(page).Contains("2.0 GB  \u2192  4.0 GB free") && Words(page).Any(w => w == "Still open, perhaps with a question for you: Discord.") && asked != null && msg.Text == "Apps closed: 1. Free memory: 4.0 GB.", "window: one press closes them without a question and shows the result");
        Shot(m.Window, Path.Combine(shots, "ram-done.png"), 860);
        Check(new Settings(remembered).Now.Closed.Single().Name == "Brave", "window: remembers what to reopen, even after closing the app");
        Click(tagged("reopen"));
        await Until(() => reopenedNow != null && page.IsEnabled && msg.Text.StartsWith("Opening"));
        await Task.Delay(100); m.Window.UpdateLayout();
        Check(reopenedNow.SequenceEqual(new[] { "Brave" }) && !All<Button>(page).Any(b => (string)b.Tag == "reopen") && new Settings(remembered).Now.Closed == null, "window: Reopen opens them once");
        // A game that started after the page was drawn locks its launcher at the last moment.
        closedNow = null; mem.Apps[2].Locked = null; Open(m, "ram");
        await Until(() => Words(page).Any(w => w.StartsWith("Closes 3 apps")));
        Button pressed = tagged("clean"); mem.Apps[2].Locked = "Stays open"; mem.Apps.Add(new Ram.App { Id = "Chrome", Name = "Chrome", Exe = "c", Known = Ram.Apps[0], All = { P(5, 0, "c", 10) } });
        Click(pressed);
        await Until(() => closedNow != null && page.IsEnabled);
        Check(closedNow.SequenceEqual(new[] { "Brave", "Discord" }), "window: never closes more than was shown, and looks again right before");
        await Until(() => msg.Text.StartsWith("Apps closed"));

        // Two cleanings in a row: what the first one closed can still be reopened, unless it is open again.
        Ram.App brave = mem.Apps[0];
        mem.Apps.RemoveAt(0); Open(m, "ram");
        await Until(() => Words(page).Any(w => w.EndsWith(": Discord, Chrome.")));
        closedNow = null; Click(tagged("clean"));
        await Until(() => closedNow != null && page.IsEnabled && msg.Text.StartsWith("Apps closed"));
        Check(new Settings(remembered).Now.Closed.Select(c => c.Name).SequenceEqual(new[] { "Discord", "Brave" }) && Words(page).Contains("Closed earlier: Brave."), "window: a second cleaning does not forget what the first one closed");
        brave.Window = true; brave.Windows = 2; mem.Apps.Insert(0, brave); Open(m, "ram");
        await Until(() => Words(page).Any(w => w.Contains("It has 2 windows: only one comes back")));
        rows()[0].IsChecked = false; m.Window.UpdateLayout();
        closedNow = null; Click(tagged("clean"));
        await Until(() => closedNow != null && page.IsEnabled && !Words(page).Any(w => w.StartsWith("Closed earlier")));
        Check(!new Settings(remembered).Now.Closed.Any(c => c.Name == "Brave"), "window: an app that is open again is not opened by Reopen");

        // The memory cache, with a made-up answer from the administrator's side.
        int emptied = 0, answerFlags = Engine.Cancelled;
        mem.Cache = 9L << 30; m.EmptyMemory = () => { emptied++; if (answerFlags == Engine.BitFinished) mem.Cache = 1L << 30; return answerFlags; };
        Open(m, "ram");
        await Until(() => Words(page).Contains("Windows' memory cache: 9.0 GB"));
        Click(tagged("memory-cache"));
        await Until(() => msg.Text.StartsWith("You declined, so the memory cache"));
        answerFlags = Engine.BitFinished | Engine.BitTweakFailed | 1300 << 8; Click(tagged("memory-cache"));
        await Until(() => msg.Text == "Could not empty the memory cache: Windows error 1300.");
        answerFlags = Engine.BitFinished; Click(tagged("memory-cache"));
        await Until(() => msg.Text.StartsWith("Memory cache: 9.0 GB  \u2192  1.0 GB."));
        Check(emptied == 3 && msg.Text.StartsWith("Memory cache: 9.0 GB") && Words(page).Contains("Windows' memory cache: 1.0 GB"), "window: emptying the memory cache says what happened, also when declined or refused");

        // Cache cleaner, with made-up sizes.
        List<DiskCache.Item> disk = DiskCache.Items(new DiskCache.Home { Local = dir, Roaming = dir, Low = dir }).Where(i => new[] { "Brave", "Steam", "Discord", "temp", "shaders" }.Contains(i.Id)).ToList();
        for (int i = 0; i < disk.Count; i++) disk[i].Bytes = (900L - i * 100) << 20;
        disk[1].Open = true;
        List<string> sweptNow = null;
        m.LookAtCache = () => disk; m.CleanCache = (items, step) => { sweptNow = items.Select(i => i.Id).ToList(); step("x", 0, 1); return new DiskCache.Report { Freed = 700L << 20, Kept = 5 << 20 }; };
        m.LookAtDrivers = () => new Drivers.State();
        Open(m, "cache");
        await Until(() => Words(page).Any(w => w.EndsWith(" can be freed")));
        Check(Words(page).Contains("1.5 GB can be freed") && Words(page).Any(w => w.StartsWith("Open now. Close it first")) && rows().Count(c => c.IsChecked == true) == 2, "window: cache cleaner shows what one press will delete");
        Check(!tagged("shaders").IsEnabled && Words(page).Any(w => w.StartsWith("Close the game first: Dota 2")), "window: shaders cannot be reset while a game runs");
        Shot(m.Window, Path.Combine(shots, "cache.png"), 900);
        rows().Single(c => (string)c.Tag == "cache:temp").IsChecked = false;
        Check(new Settings(remembered).Now.CacheKeep.SequenceEqual(new[] { "temp" }) && sweptNow == null, "window: the cache choice is remembered, and ticking deletes nothing");
        asked = null; Click(tagged("sweep"));
        await Until(() => sweptNow != null && page.IsEnabled && msg.Text.StartsWith("Cache deleted"));
        Check(sweptNow.SequenceEqual(new[] { "Brave" }) && asked == null && msg.Text == "Cache deleted: 700 MB." && Words(page).Contains("700 MB deleted") && Words(page).Contains("In use, so left alone: 5 MB."), "window: one press cleans the cache and shows the result");
        await Task.Delay(100);
        mem.Games.Clear(); sweptNow = null; Open(m, "cache");
        await Until(() => tagged("shaders").IsEnabled);
        answer = false; Click(tagged("shaders"));
        Check(asked.StartsWith("Reset the shader cache?") && sweptNow == null, "window: resetting shaders asks first");
        answer = true; mem.Games.Add("Late game"); Click(tagged("shaders"));
        await Until(() => msg.Text.StartsWith("A game is running"));
        Check(sweptNow == null, "window: a game that started meanwhile keeps its shaders");
        mem.Games.Clear(); Open(m, "cache"); await Until(() => tagged("shaders").IsEnabled); Click(tagged("shaders"));
        await Until(() => sweptNow != null && page.IsEnabled && msg.Text.StartsWith("Cache deleted"));
        Check(sweptNow.SequenceEqual(new[] { "shaders" }), "window: and resets only shaders after a yes");
        Check(!All<Button>(page).Any(x => (string)x.Tag == "drivers"), "window: no driver part when there is nothing left over");

        // Driver leftovers, also made up.
        Drivers.State left = new Drivers.State { Files = 4L << 30, Old = { new Drivers.Package { Provider = "NVIDIA", Version = new Version(32, 0, 16, 1062), Bytes = 2L << 30 } } };
        string did = ""; int say = Engine.Cancelled;
        m.LookAtDrivers = () => left; m.CleanDrivers = (f, o) => { did += (f ? "files " : "") + (o ? "old " : "") + ";"; if (say == Engine.BitFinished) left = new Drivers.State(); return say; };
        Open(m, "cache");
        await Until(() => rows().Any(x => (string)x.Tag == "cache:old-drivers"));
        Func<string, CheckBox> row = id => rows().Single(x => (string)x.Tag == "cache:" + id);
        Check(row("driver-files").IsChecked == true && row("old-drivers").IsChecked == false && Words(page).Contains("4.0 GB can be freed") && Words(page).Contains("Older drivers: NVIDIA 610.62"), "window: used installers are ticked, older drivers are not");
        asked = null; Click(tagged("drivers"));
        await Until(() => msg.Text.StartsWith("You declined, so no driver files"));
        Check(did == "files ;" && asked == null, "window: declining the permission deletes no driver files");
        row("old-drivers").IsChecked = true;
        m.Window.UpdateLayout();
        Check(Words(page).Contains("6.0 GB can be freed"), "window: ticking older drivers adds them");
        Shot(m.Window, Path.Combine(shots, "drivers.png"), 1200);
        did = ""; answer = false; Click(tagged("drivers"));
        Check(did == "" && asked.Contains("NVIDIA 610.62") && asked.Contains("Roll Back Driver"), "window: deleting older drivers asks first and names them");
        answer = true; say = Engine.BitFinished | Engine.BitTweakFailed | 5 << 8; Click(tagged("drivers"));
        await Until(() => msg.Text == "Not everything could be deleted: Windows error 5. Deleted: 0 MB.");
        Check(did == "files old ;" && row("old-drivers").IsChecked == false, "window: a refusal by Windows is reported, and the risky tick is gone");
        say = Engine.BitFinished | Engine.BitTweakFailed | 573 << 8; Click(tagged("drivers"));
        await Until(() => msg.Text.StartsWith("Not everything could be deleted: a device still uses an older driver"));
        did = did.Replace("files ;", "");
        say = Engine.BitFinished; Click(tagged("drivers"));
        await Until(() => msg.Text == "Driver leftovers deleted: 6.0 GB.");
        Check(did == "files old ;files ;" && !All<Button>(page).Any(x => (string)x.Tag == "drivers"), "window: says how much space came back");
        left = new Drivers.State { Restart = true };
        Open(m, "cache");
        await Until(() => Words(page).Any(w => w.StartsWith("A graphics driver is waiting for a restart")));
        Check(!All<Button>(page).Any(x => (string)x.Tag == "drivers"), "window: nothing to delete while a driver waits for a restart");
        answer = false;

        string page2 = null; m.OpenPage = x => page2 = x;
        Click((Button)m.Window.FindName("Licence"));
        Check(page2 == MainWindow.LicencePage && ((string)((Button)m.Window.FindName("Licence")).Content).Contains("marchez-z"), "window: shows the copyright and opens the licence");
        Open(m, "points");
        Click(tagged("rstrui.exe"));
        Check(tool == "rstrui.exe", "window: opens System Restore");

        Open(m, "Power");
        Click((Button)m.Window.FindName("Clear"));
        All<CheckBox>(page).First().IsChecked = true;
        answerWith(0); Click(apply);
        await Until(() => Get("W3") != null && undo.IsEnabled);
        m.Window.UpdateLayout();
        Check(asks == 5 && msg.Text.Contains("Windows created a restore point first."), "window: applying with a restore point");
        Shot(m.Window, Path.Combine(shots, "restart.png"), 700);
        Button restart = All<Button>(page).Single(b => (string)b.Tag == "restart");
        Check(Words(page).Contains("You measured this PC before. After the restart, measure it again to see what changed."), "window: with a restart in between, it says to measure after it");
        Click(restart);
        Check(asked.StartsWith("Restart the PC now?") && restarts == 0, "window: restarting asks first");
        answer = true; Click(restart);
        Check(restarts == 1, "window: and restarts only on yes");
        answer = false; Click(undo);
        Check(asked.StartsWith("Put back the original value") && Get("W1") != null, "window: undoing everything asks first");
        answer = true; Click(undo);
        await Until(() => msg.Text.StartsWith("Restored"));
        Check(msg.Text.StartsWith("Restored: 3.") && Get("W1") == null && Get("W2") == null && Get("W3") == null, "window: undo everything");
        Check(chosen() == "", "window: what was undone is not ticked again");
        // A tweak with a warning of its own is confirmed before the question about the restore point.
        tweaks.Add(new Careful { Id = "careful", Warns = true, Level = Level.Extra, Section = Section.Lighter, Title = new Txt("careful", ""), Why = new Txt("careful", ""), Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "W9", Target = 1 } } });
        await m.Refresh();
        Open(m, "Lighter");
        Check(!All<Button>(page).Any(b => (string)b.Tag == "all"), "window: Select all leaves out what needs a warning");
        All<CheckBox>(page).Last().IsChecked = true;
        int points = 0; m.AskPoint = () => { points++; return false; };
        asked = null; answer = false; Click(apply);
        await Until(() => asked != null && page.IsEnabled);
        Check(asked == "Careful?" && points == 0 && Get("W9") == null, "window: a warning is asked first, and Cancel applies nothing");
        answer = true; Click(apply);
        await Until(() => Get("W9") != null && undo.IsEnabled);
        Check(points == 1 && msg.Text.StartsWith("Applied: 1."), "window: Continue goes on to the restore point question");
        Click(undo);
        await Until(() => Get("W9") == null && page.IsEnabled);
        // No restore point possible: nothing may change until the user has decided.
        Func<Job, int> before = e.Elevate;
        string why = null; bool offered = false; bool? decision = null; int turned = 0;
        m.AskPoint = () => true;
        m.AskWithout = (text, can) => { why = text; offered = can; return decision; };
        e.Elevate = j => { if (!j.TurnOnProtection) return Engine.BitFinished | Engine.BitRestoreFailed | (int)PointProblem.Off << 4 | 1058 << 8; turned++; return Engine.BitFinished; };
        Open(m, "Lighter"); All<CheckBox>(page).Last().IsChecked = true; Click(apply);
        await Until(() => why != null && page.IsEnabled);
        Check(offered && why.Contains("System Protection is off") && Get("W9") == null && !e.Journal.Has("careful") && msg.Text.EndsWith("Nothing was changed."), "window: without a restore point nothing is changed, and the reason is given");
        why = null; decision = true; Click(apply);
        await Until(() => Get("W9") != null && undo.IsEnabled);
        Check(turned == 1 && msg.Text.Contains("Windows created a restore point first."), "window: turning protection on goes on with the same settings");
        Click(undo);
        await Until(() => Get("W9") == null && page.IsEnabled);
        e.Elevate = before;
        // A screen reader selects without clicking.
        RadioButton entry = All<RadioButton>((DependencyObject)m.Window.FindName("Nav")).Single(b => (string)b.Tag == "profiles");
        entry.IsChecked = true;
        m.Window.UpdateLayout();
        Check(All<Button>(page).Any(b => (string)b.Tag == "titus"), "window: choosing a page without a click opens it");
        Open(m, "Input");
        All<CheckBox>(page).First().IsChecked = true;
        m.Window.Close();
        Settings s = new Settings(remembered);
        Check(s.Level == Level.Extra && s.Now.Ticked.SequenceEqual(new[] { "mid" }), "window: remembers the level and ticks when closed");
        Updates.Address = "https://example.com/v.txt";
        MainWindow again = new MainWindow(e, () => Scan.Of(tweaks, e.Journal), s);
        await again.Refresh();
        Check(string.Join(",", again.Ticked().Select(x => x.Id)) == "mid", "window: and brings them back");
        Check(((Button)again.Window.FindName("Update")).Visibility == Visibility.Visible && ((Button)m.Window.FindName("Update")).Visibility != Visibility.Visible, "window: update button only with an address");
        again.Window.Close();
    }

    /// Small and strongly scaled screens, the bar at the bottom, the menu and finding the tools, on made-up data.
    static async Task LayoutTests(string shots)
    {
        Updates.Address = ""; // the button is hidden in the app that is shared
        Engine e = NewEngine();
        List<Tweak> tweaks = Enum.GetValues(typeof(Section)).Cast<Section>().Select(s => (Tweak)Reg("in" + s, "L" + s, 1, true)).ToList();
        for (int i = 0; i < tweaks.Count; i++) tweaks[i].Section = (Section)i;
        MainWindow m = new MainWindow(e, () => { Scan s = Scan.Of(tweaks, e.Journal); s.Guides = Catalogue.Guides(); s.Checks = Judged(f => { }); s.Specs.Add(new[] { "\uE770", "Windows", "Windows 11" }); return s; });
        m.LookAtDns = () => Dns.Look(HomeNet("192.168.1.1"));
        m.LookAtRam = () => new Ram.State { Total = 16L << 30, Free = 6L << 30, Cache = 3L << 30, Apps = Enumerable.Range(1, 12).Select(i => new Ram.App { Id = "app" + i, Name = "App " + i, Exe = "a", All = { P(i, 0, "a", 900 - i) } }).ToList() };
        List<DiskCache.Item> disk = DiskCache.Items(new DiskCache.Home { Local = dir, Roaming = dir, Low = dir });
        foreach (DiskCache.Item i in disk) i.Bytes = 700L << 20;
        m.LookAtCache = () => disk;
        m.LookAtDrivers = () => new Drivers.State { Files = 4L << 30, Old = { new Drivers.Package { Provider = "NVIDIA", Version = new Version(32, 0, 16, 1062), Bytes = 2L << 30 } } };
        m.LoadPoints = () => { throw new InvalidOperationException("no list"); };
        Window w = m.Window;
        w.ShowActivated = false; w.ShowInTaskbar = false; w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -5000; w.Top = 0;
        w.Show();
        await m.Refresh();
        Func<string, FrameworkElement> part = n => (FrameworkElement)w.FindName(n);
        ContentControl page = (ContentControl)part("Page");
        ScrollViewer scroll = (ScrollViewer)part("Scroll"), menu = (ScrollViewer)part("NavScroll");
        StackPanel nav = (StackPanel)part("Nav");
        Button apply = (Button)part("Apply");
        Func<FrameworkElement, FrameworkElement, Rect> where = (o, root) => o.TransformToAncestor(root).TransformBounds(new Rect(o.RenderSize));

        Open(m, "Fps");
        Check(apply.IsVisible, "layout: Apply shows where settings are ticked");
        foreach (string key in new[] { "ram", "cache", "points", "profiles", "guides", "history" }) { Open(m, key); Check(!apply.IsVisible && part("Footer").ActualHeight == 0, "layout: no Apply button on " + key); }
        Open(m, "points");
        Click(All<Button>(page).Single(b => (string)b.Tag == "points"));
        await Until(() => ((TextBlock)part("Message")).Text.Contains("no list") && page.IsEnabled);
        w.UpdateLayout();
        Check(part("Message").IsVisible && !apply.IsVisible, "layout: a message still appears there");
        Open(m, "home");
        Check(apply.IsVisible && !part("Message").IsVisible, "layout: Apply comes back on Home");

        // Visible is not enough: a bar that comes back must have its size back too.
        Func<bool> whole = () => { w.UpdateLayout(); FrameworkElement root = (FrameworkElement)w.Content; Rect r = where(apply, root); return apply.IsVisible && r.Height > 30 && r.Bottom <= root.ActualHeight && part("Choice").ActualHeight > 30; };
        Check(whole(), "layout: with its full height");
        foreach (string key in new[] { "profiles", "ram", "history", "guides" })
        {
            Open(m, key); Open(m, "home");
            Check(whole(), "layout: from " + key + " to Home the bar is whole");
        }
        Open(m, "profiles");
        Click(All<Button>(page).Single(b => (string)b.Tag == "titus"));
        Check(whole() && part("Message").ActualHeight > 10, "layout: loading a profile shows the message and the whole bar");
        Shot(w, Path.Combine(shots, "layout-profile.png"), 840);
        Check(whole() && part("Message").ActualHeight > 10, "layout: and still does after a resize");
        Open(m, "home");

        TextBox search = (TextBox)part("Search");
        foreach (string text in new[] { "ram", "pulizia cache", "driver", "undo" }) { search.Text = text; w.UpdateLayout(); Check(All<Button>(page).Any(b => b.IsVisible && ((string)b.Tag ?? "").StartsWith("open:")), "layout: searching " + text + " finds a tool"); }
        search.Text = "memory"; w.UpdateLayout();
        Shot(w, Path.Combine(shots, "search-tools.png"), 700);
        Click(All<Button>(page).Single(b => (string)b.Tag == "open:ram"));
        await Until(() => All<CheckBox>(page).Any());
        Check(search.Text == "" && Words(page).Contains("RAM cleaner"), "layout: and opens it");
        Func<string, string, bool> finds = (text, tool) => { search.Text = text; w.UpdateLayout(); return All<Button>(page).Any(b => b.IsVisible && (string)b.Tag == "open:" + tool); };
        string missed = string.Join(" ", new[] { "fps", "lag", "velocit\u00E0", "speed", "test", "prestazioni", "confronta", "misura" }.Where(x => !finds(x, "benchmark")).Concat(new[] { "ping", "lag", "internet", "rete", "velocit\u00E0", "speed", "test", "connessione", "siti", "sites", "cloudflare" }.Where(x => !finds(x, "dns"))));
        Check(missed == "" && !finds("ping", "benchmark"), "layout: both languages find the benchmark and the DNS: " + missed);
        search.Text = "ping"; w.UpdateLayout();
        Shot(w, Path.Combine(shots, "search-ping.png"), 840);
        Check(Words(page).Any(x => x.Contains("the ping in a match stays the same")) && !All<Button>(page).Any(b => b.IsVisible && (string)b.Tag == "to-dns"), "layout: searching ping never promises a lower one");
        Open(m, "Network");
        Shot(w, Path.Combine(shots, "network.png"), 840);
        Check(Words(page).Any(x => x.EndsWith("it does not lower the ping in a match.")), "layout: the network section says what a DNS does");
        Click(All<Button>(page).Single(b => (string)b.Tag == "to-dns"));
        Check((string)nav.Children.OfType<RadioButton>().Single(b => b.IsChecked == true).Tag == "dns", "layout: and opens that page");
        Open(m, "ram");
        await Until(() => All<CheckBox>(page).Any());

        // An older Windows font shows an empty box for what it does not know.
        foreach (string font in new[] { "segmdl2.ttf", "SegoeIcons.ttf" })
        {
            string at = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), font);
            if (File.Exists(at)) { IDictionary<int, ushort> known = new GlyphTypeface(new Uri(at)).CharacterToGlyphMap; Check(known.ContainsKey(0xE9D2) && known.ContainsKey(0xE774), "layout: " + font + " has the icons of the benchmark and the DNS"); }
        }

        // Reading again, or a tick, redraws the page: the place in the list must stay.
        w.Height = 600; w.UpdateLayout();
        scroll.ScrollToVerticalOffset(300); w.UpdateLayout();
        All<CheckBox>(page).ElementAt(6).IsChecked = true; w.UpdateLayout();
        Check(scroll.VerticalOffset == 300 && Words(page).Any(x => x.StartsWith("Closes 1 app")), "layout: a tick keeps the place in the list");

        // 1366x768 without the taskbar and title bar.
        Shot(w, Path.Combine(shots, "layout-768.png"), 728);
        Func<string, bool> inSight = key => { FrameworkElement b = nav.Children.OfType<RadioButton>().Single(x => (string)x.Tag == key); Rect r = where(b, menu); return r.Top >= 0 && r.Bottom <= menu.ActualHeight; };
        menu.ScrollToTop(); w.UpdateLayout();
        List<string> entries = nav.Children.OfType<RadioButton>().Select(b => (string)b.Tag).ToList();
        Check(entries.Count == 18 && entries.All(inSight), "layout: the whole menu is in sight on a 1366x768 screen, but: " + string.Join(", ", entries.Where(x => !inSight(x))));
        Check(nav.Children.OfType<RadioButton>().All(b => b.ActualHeight >= 24), "layout: and every entry is still high enough to hit");
        Check(nav.Children.OfType<RadioButton>().Sum(b => 26) + 26 + 26 <= menu.ActualHeight + 2, "layout: there is room for one more, the result page");
        double narrow = nav.ActualWidth;
        w.Height = 1000; w.UpdateLayout();
        Check(menu.ComputedVerticalScrollBarVisibility != Visibility.Visible && nav.ActualWidth == narrow, "layout: the menu keeps its width with and without a scroll bar");
        Open(m, "Fps");
        double full = page.ActualWidth;
        w.Height = 500; Open(m, "guides");
        Check(scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible && page.ActualWidth == full, "layout: pages keep their width too");

        // The same screen at 125% and 150%.
        foreach (bool it in new[] { false, true })
        {
            Txt.Italian = it;
            await m.Refresh();
            foreach (int[] size in new[] { new[] { 1092, 582 }, new[] { 910, 485 } })
            {
                w.MinWidth = w.MinHeight = 0; w.Width = size[0]; w.Height = size[1];
                foreach (string key in nav.Children.OfType<RadioButton>().Select(b => (string)b.Tag).ToList())
                {
                    Open(m, key);
                    if (key == "ram" || key == "cache") { await Until(() => All<CheckBox>(page).Any()); w.UpdateLayout(); }
                    List<string> outside = All<FrameworkElement>(page).Where(x => x.IsVisible && (x is TextBlock || x is Button || x is CheckBox) && (where(x, page).Right > page.ActualWidth + 1 || where(x, page).Left < -5)).Select(x => x + "").ToList();
                    if (outside.Count > 0) Check(false, "layout: " + key + " fits " + size[0] + ": " + string.Join(", ", outside));
                    if (key == "home" || key == "ram" || key == "cache") Shot(w, Path.Combine(shots, "layout-" + (it ? "it-" : "en-") + size[0] + "-" + key + ".png"), size[1]);
                }
                Open(m, "home");
                menu.ScrollToTop(); w.UpdateLayout();
                Check(size[1] < 582 || inSight("benchmark") && inSight("dns"), "layout: the first tools are in sight at " + size[0] + "x" + size[1] + (it ? ", Italian" : ""));
                Rect b1 = where(apply, (FrameworkElement)w.Content);
                Check(b1.Right <= ((FrameworkElement)w.Content).ActualWidth && b1.Bottom <= ((FrameworkElement)w.Content).ActualHeight, "layout: Apply is inside the window at " + size[0] + "x" + size[1] + (it ? ", Italian" : ""));
            }
        }
        Txt.Italian = false;
        w.Close();
    }

    class GrumpyTweak : RegTweak { public override void Restore(Dictionary<string, string> saved) { base.Restore(saved); throw new UnauthorizedAccessException(); } }

    /// Things that look different on other PCs.
    static void OtherPcTests()
    {
        string[] cards = { "NVIDIA GeForce RTX 4070", "AMD Radeon RX 7800 XT", "Radeon (TM) RX 480 Graphics", "AMD Radeon R7 200 Series", "AMD Radeon RX Vega", "Radeon RX 560X", "Radeon 530", "AMD Radeon Pro WX 3100", "Intel(R) Arc(TM) A770 Graphics" };
        string[] builtIn = { "AMD Radeon(TM) Graphics", "AMD Radeon(TM) Vega 8 Graphics", "AMD Radeon RX Vega 10 Graphics", "AMD Radeon 780M Graphics", "AMD Radeon 680M", "AMD Radeon R5 Graphics", "Intel(R) UHD Graphics 770", "Microsoft Basic Display Adapter" };
        Check(cards.All(Hardware.IsCard) && !builtIn.Any(Hardware.IsCard), "graphics cards: told from graphics built into the processor: " + string.Join(", ", cards.Where(c => !Hardware.IsCard(c)).Concat(builtIn.Where(Hardware.IsCard))));
        byte[] ups = new byte[76], laptop = new byte[76]; ups[30] = ups[31] = 1; laptop[30] = 1;
        Check(Native.ShortBatteries(ups) && !Native.ShortBatteries(laptop) && !Native.ShortBatteries(new byte[76]), "battery: an emergency power supply is not a laptop");
        Check(Native.InstalledGb() > 1 && Native.GpuScheduling().All(g => g < 256) && Native.DynamicDisplays() != null, "this PC: memory, domain, graphics cards and displays can be read");

        const string a = @"\\.\DISPLAY1", b = @"\\.\DISPLAY2", one = @"MONITOR\AAA\1", two = @"MONITOR\BBB\2";
        Dictionary<string, string> saved = new Dictionary<string, string> { { a + "|" + one, "60" }, { b + "|" + two, "144" } }, old = new Dictionary<string, string> { { a, "60" } };
        Check(RefreshTweak.SavedAs(saved, a + "|" + two) == b + "|" + two && RefreshTweak.SavedAs(saved, a + "|new") == null && RefreshTweak.SavedAs(old, a + "|" + one) == a, "monitors: found again under another number, and never mixed up");
        RefreshTweak t = new RefreshTweak { Id = "r", Title = new Txt("r", "r") };
        Dictionary<string, string> now = new Dictionary<string, string> { { a + "|" + two, "144" } };
        Check(t.Restored(saved, now) && !t.Restored(saved, new Dictionary<string, string> { { a + "|" + two, "60" } }) && t.Gone(saved, now).Contains("Monitor 1 (60 Hz)") && !t.Gone(saved, now).Contains("Monitor 2") && t.Gone(old, new Dictionary<string, string> { { a + "|" + one, "60" } }) == "", "monitors: undo checks each one by itself");

        Journal j = NewJournal(); j.Save(@"gpu|c:\games\bg3.exe", new Dictionary<string, string> { { "GpuPreference", RegValue.Missing } }); j.Save("other", new Dictionary<string, string> { { "x", "1" } });
        List<Tweak> lost = Catalogue.Forgotten(new List<Tweak>(), j.Ids());
        Check(lost.Count == 1 && lost[0].Title.ToString() == "bg3" && j.Has(lost[0].Id) && Catalogue.Forgotten(lost, j.Ids()).Count == 0, "games: one that can be undone never disappears");
        string modes = Path.Combine(dir, "modes"), main = Path.Combine(modes, @"bin\bg3.exe"), star = Path.Combine(modes, "star");
        foreach (string f in new[] { main, Path.Combine(modes, @"bin\bg3_dx11.exe"), Path.Combine(modes, @"bin\bg3tool.exe"), Path.Combine(modes, @"w\x64\witcher3.exe"), Path.Combine(modes, @"w\x64_dx12\witcher3.exe"), Path.Combine(star, "StarCraft II.exe"), Path.Combine(star, @"Versions\Base1\SC2_x64.exe") }) { Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, "x"); }
        Check(Games.OtherModes(main).Select(Path.GetFileName).SequenceEqual(new[] { "bg3_dx11.exe" }) && Games.OtherModes(Path.Combine(modes, @"w\x64\witcher3.exe")).Single().EndsWith(@"x64_dx12\witcher3.exe"), "games: the program of the other graphics mode is found too");
        Check(Games.MainExe(star, "StarCraft II").EndsWith("SC2_x64.exe") && Games.IsGameExe("CrashBandicoot4.exe") && !Games.IsGameExe("CrashReportClient.exe") && Games.IsGame("Call of Duty: Vanguard"), "games: StarCraft II, Crash Bandicoot and Call of Duty: Vanguard");
        FriendPcTests();
    }

    /// Damaged, slimmed-down or shared PCs, and other languages.
    static void FriendPcTests()
    {
        Func<int> off = () => { throw new System.ComponentModel.Win32Exception(2138); }; // the Workstation service is off
        Check(Native.InDomain(() => 3, () => false) && !Native.InDomain(() => 2, () => true), "company PC: the usual answer counts");
        bool home = false, work = false;
        try { home = !Native.InDomain(off, () => false); work = Native.InDomain(off, () => true) && Native.InDomain(() => 0, () => true); } catch (System.ComponentModel.Win32Exception) { }
        Check(home && work, "company PC: still told apart when the Workstation service is off");
        Check(Throws_(() => Native.InDomain(off, () => { throw new System.ComponentModel.Win32Exception(5); })), "company PC: no answer at all is not taken for a private PC");
        Check(Native.PolicyInDomain() == Native.InDomain(), "company PC: both ways agree on this PC");

        string cpu = "";
        List<string> cards = new List<string>();
        try { cpu = Hardware.CpuName(() => { throw new Exception("WMI"); }); } catch (Exception) { }
        try { cards = Hardware.GpuNames(() => { throw new Exception("WMI"); }); } catch (Exception) { }
        Check(cpu.Length > 3 && cpu == cpu.Trim(), "damaged WMI: the processor is still known: " + cpu);
        Check(cards.Count > 0 && cards.Distinct().Count() == cards.Count, "damaged WMI: the graphics cards are still known: " + string.Join(", ", cards));

        int speed = Hardware.RamSpeed, type = Hardware.RamType;
        Hardware.RamType = 34; Hardware.RamSpeed = 0;
        Guide ram = Catalogue.Guides().First(g => g.Id == "guide-ram");
        Hardware.RamType = type; Hardware.RamSpeed = speed;
        Check(!ram.Attention && ram.Status == "", "memory: an unknown speed is not called slow");

        string name = @"Local\PCOptimizerTest-" + Guid.NewGuid().ToString("N");
        using (System.Threading.Mutex a = Program.OnlyCopy(name)) Check(a != null && Program.OnlyCopy(name) == null, "second copy: noticed");
        // What a copy started as administrator looks like to a normal one.
        System.Security.AccessControl.MutexSecurity others = new System.Security.AccessControl.MutexSecurity();
        others.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null), System.Security.AccessControl.MutexRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        bool fresh, seen = false;
        using (new System.Threading.Mutex(false, name + "-admin", out fresh, others)) try { seen = Program.OnlyCopy(name + "-admin") == null; } catch (UnauthorizedAccessException) { }
        Check(seen, "second copy: noticed even when the first one was started as administrator");

        string file = Path.Combine(dir, "settings", "odd.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        File.WriteAllText(file, "{\"Language\":\"it\",\"Closed\":[null,{\"Name\":\"x\"}],\"ClosedAt\":-5}");
        Settings odd = new Settings(file);
        Check(odd.Now.Language == "it" && odd.Now.ClosedAt == 0 && odd.Now.Closed.Count == 1, "settings: impossible values are dropped, the rest is kept");

        System.Globalization.CultureInfo mine = System.Threading.Thread.CurrentThread.CurrentCulture;
        try
        {
            // In Turkish, "I" and "i" are different letters.
            System.Threading.Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            Drivers.Package p = Drivers.Parse("[VERSION]\r\nProvider=%NVIDIA%\r\nClassGUID={4D36E968-E325-11CE-BFC1-08002BE10318}\r\nDriverVer=08/01/2026, 32.0.16.1062\r\n[Strings]\r\nnvidia=\"NVIDIA\"\r\n");
            Check(p != null && p.Provider == "NVIDIA", "Turkish Windows: graphics drivers are recognised");
            Check(Report.Redact(@"c:\users\mia\x MIA-PC", "Mia", "MIA-PC") == @"c:\users\***\x ***-PC", "Turkish Windows: the report still leaves out names");
        }
        finally { System.Threading.Thread.CurrentThread.CurrentCulture = mine; }
    }

    static void GameTests()
    {
        string root = Path.Combine(dir, "games"), common = Path.Combine(root, @"steamapps\common");
        Action<string, int> file = (path, size) => { path = Path.Combine(common, path); Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllBytes(path, new byte[size]); };
        Action<string, string, string, int> app = (id, name, folder, state) => File.WriteAllText(Path.Combine(root, "steamapps", "appmanifest_" + id + ".acf"), "\"AppState\"\n{\n\t\"name\"\t\t\"" + name + "\"\n\t\"StateFlags\"\t\t\"" + state + "\"\n\t\"installdir\"\t\t\"" + folder + "\"\n}");
        // Unreal: a small starter on top, the real program in Binaries, and bigger things that are not the game.
        file(@"Unreal\Unreal.exe", 10); file(@"Unreal\Unreal\Binaries\Win64\Unreal-Win64-Shipping.exe", 50); file(@"Unreal\Engine\Extras\Redist\vc_redist.x64.exe", 90); file(@"Unreal\Engine\Binaries\Win64\CrashReportClient.exe", 90);
        // Unity: the game is the one with a data folder.
        file(@"Uni\UNI GAME.exe", 5); file(@"Uni\UNI GAME_Data\level0", 1); file(@"Uni\start_protected_game.exe", 40); file(@"Uni\UnityCrashHandler64.exe", 40); file(@"Uni\tool.exe", 60);
        file(@"Other\bin\x64\other.exe", 5); file(@"Other\bin\x64\bigger.exe", 70);
        file(@"Engine7\bin\seven.exe", 5); file(@"Engine7\launcher.exe", 50);
        file(@"Seen\a.exe", 5); file(@"Seen\b.exe", 50); file(@"Seen\SeenLauncher.exe", 50);
        Directory.CreateDirectory(Path.Combine(common, "Empty"));
        app("1", "Unreal\u2122 Thing", "Unreal", 4); app("2", "Uni \\\"Game\\\"", "Uni", 6); app("3", "Other", "Other", 4); app("4", "Seen", "Seen", 4); app("5", "Half", "Engine7", 1026);
        app("6", "Steamworks Common Redistributables", "Engine7", 4); app("7", "Gone", "Gone", 4); app("8", "Empty", "Empty", 4); app("9", "Crosshair X", "Engine7", 4);
        File.WriteAllText(Path.Combine(root, "steamapps", "appmanifest_10.acf"), "broken");
        string seen = Path.Combine(common, @"Seen\a.exe"), launcher = Path.Combine(common, @"Seen\SeenLauncher.exe"), alone = Path.Combine(common, @"Engine7\bin\seven.exe");
        List<Games.Game> found = Games.Join(Games.SteamLibrary(root), new[] { seen, seen.ToUpperInvariant(), launcher, alone }, x => false);
        Check(string.Join("|", found.Select(g => g.Name + "=" + Path.GetFileName(g.Exe))) == "Other=other.exe|Seen=a.exe|seven=seven.exe|Uni \"Game\"=UNI GAME.exe|Unreal Thing=Unreal-Win64-Shipping.exe", "games: the right program for each, without starters, launchers, tools and unfinished downloads");
        Check(Games.Join(Games.SteamLibrary(root), new[] { launcher }, x => x == launcher).Count(g => g.Exe == launcher) == 1, "games: one that already has the setting stays, so it can be undone");
        string items = Path.Combine(root, "epic"); Directory.CreateDirectory(items);
        Action<string, string, string, string> item = (n, name, main, half) => File.WriteAllText(Path.Combine(items, n + ".item"), "{\"DisplayName\":\"" + name + "\",\"AppName\":\"" + n + "\",\"MainGameAppName\":\"" + main + "\",\"bIsIncompleteInstall\":" + half + ",\"LaunchExecutable\":\"bin/seven.exe\",\"InstallLocation\":\"" + Path.Combine(common, "Engine7").Replace("\\", "/") + "\"}");
        item("a", "Seven", "a", "false"); item("b", "Seven Add-on", "a", "false"); item("c", "Half", "c", "true"); File.WriteAllText(Path.Combine(items, "d.item"), "{");
        List<Games.Game> epic = Games.Epic(items, "");
        Check(epic.Count == 1 && epic[0].Name == "Seven" && epic[0].Exe == alone, "games: Epic, without add-ons and unfinished downloads");
        Check(new[] { "Riot Client", "Riot Vanguard", "Battlestate Games Launcher 15.2", "Ubisoft Connect", "EA app", "Battle.net", "", null }.All(n => !Games.IsGame(n)) && new[] { "VALORANT", "Teamfight Tactics", "RV There Yet?", "Overwatch 2" }.All(Games.IsGame), "games: launchers are not games");
    }

    /// Made-up files and registry entries, written the way each launcher writes them.
    static void LauncherTests()
    {
        string root = Path.Combine(dir, "launchers"), key = Scratch + @"\Launchers";
        Func<string, string> at = p => Path.Combine(root, p);
        Action<string, string> write = (p, text) => { Directory.CreateDirectory(Path.GetDirectoryName(at(p))); File.WriteAllText(at(p), text); };
        Func<IEnumerable<Games.Game>, string> names = l => string.Join("|", l.Select(g => g.Name));
        Func<IEnumerable<Games.Game>, string> exes = l => string.Join("|", Games.Join(l, new string[0], x => false).Select(g => g.Name + "=" + Path.GetFileName(g.Exe)));
        Action<string, object[]> entry = (name, values) => { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key + "\\" + name)) for (int i = 0; i < values.Length; i += 2) k.SetValue((string)values[i], values[i + 1]); };
        Func<string, Func<RegistryKey, Games.Game>, List<Games.Game>> each = (list, read) => { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key + "\\" + list)) return Games.Each(k, read); };

        // Epic: the old launcher's files.
        write(@"new\Epic\bin\epic.exe", "game"); write(@"old\Stay\stay.exe", "game");
        Func<string, string> json = p => at(p).Replace("\\", "\\\\");
        Action<string, string, string, string> item = (app, name, folder, sort) => write(@"m\" + app + ".item", "{\"FormatVersion\":0,\"bIsIncompleteInstall\":false,\"LaunchExecutable\":\"bin/epic.exe\",\"DisplayName\":\"" + name + "\",\"InstallLocation\":\"" + json(folder) + "\",\"AppCategories\":[" + sort + "],\"AppName\":\"" + app + "\",\"MainGameAppName\":\"" + app + "\"}");
        item("Moved", "Moved Game", @"gone\Epic", "\"public\",\"games\",\"applications\""); item("Removed", "Removed Game", @"gone\Other", "\"games\""); item("UE_5.6", "Engine 5.6", @"new\Epic", "\"engines\""); item("Extra", "Extra", @"new\Epic", "\"addons\"");
        write(@"m\empty.item", ""); write(@"m\null.item", "null");
        write("list.dat", "{\"InstallationList\":[{\"InstallLocation\":\"" + json(@"new\Epic") + "\",\"NamespaceId\":\"n\",\"ItemId\":\"i\",\"ArtifactId\":\"Moved\",\"AppVersion\":\"1\",\"AppName\":\"Moved\"},3]}");
        Check(exes(Games.Epic(at("m"), at("list.dat"))) == "Moved Game=epic.exe", "launchers: Epic, also after a move, without the engine, add-ons, empty files and removed games: " + exes(Games.Epic(at("m"), at("list.dat"))));
        Check(exes(Games.Epic(at("m"), at("nothing.dat"))) == "" && Games.Epic(at("nowhere"), "").Count == 0, "launchers: Epic without its files");

        // GOG: strings only, one add-on, one damaged entry in front, one game on a drive that is gone.
        write(@"gog\Witch\bin\witch.exe", "game"); write(@"gog\Witch\Launcher.exe", "a bigger launcher");
        entry(@"gog\1", new object[] { "gameName", "Damaged", "path", "C:\\a|b\0c", "exe", "x.exe" });
        entry(@"gog\2", new object[] { "gameID", "2", "gameName", "Witch", "path", at(@"gog\Witch"), "exe", at(@"gog\Witch\Launcher.exe"), "dependsOn", "" });
        entry(@"gog\3", new object[] { "gameName", "Witch Add-on", "path", at(@"gog\Witch"), "exe", at(@"gog\Witch\bin\witch.exe"), "dependsOn", "2" });
        entry(@"gog\4", new object[] { "gameName", "Elsewhere", "path", at("unplugged"), "exe", at(@"unplugged\e.exe") });
        entry(@"gog\5", new object[] { "gameName", "Number", "path", 5, "exe", 7 });
        Check(exes(each("gog", Games.Gog)) == "Witch=witch.exe", "launchers: GOG, the game and not its launcher, and one bad entry hides nothing: " + exes(each("gog", Games.Gog)));

        // Windows' list of installed programs.
        write(@"cod\cod.exe", "game"); write(@"gta\GTA.exe", "game"); write(@"gta\PlayGTA_launcher.exe", "bigger than the game"); write(@"ea\Two\two.exe", "game"); write(@"ea\Two\__Installer\installerdata.xml", "<DiPManifest/>"); write(@"ea\Two\__Installer\Cleanup.exe", "bigger than the game");
        Action<string, string, string, string, string> program = (id, name, by, folder, remove) => entry(@"programs\" + id, new object[] { "DisplayName", name, "Publisher", by, "InstallLocation", folder, "UninstallString", remove });
        program("a", "Call", "Activision", at("cod"), "\"C:\\ProgramData\\Battle.net\\Agent\\Blizzard Uninstaller.exe\" --lang=enUS --uid=auks --displayname=\"Call\"");
        program("b", "Auto", "Somebody", "\"" + at("gta") + "\"", "\"C:\\Program Files\\Rockstar Games\\Launcher\\Launcher.exe\" -enableFullMode -uninstall=gta5");
        program("c", "Two", "Hazel", at(@"ea\Two") + "\\", "C:\\Program Files\\Common Files\\EAInstaller\\{0}\\Cleanup.exe uninstall_game -autologging");
        entry(@"programs\d", new object[] { "DisplayName", "Stay", "Publisher", "A studio", "InstallLocation", at(@"old\Stay").Replace('\\', '/'), "EpicAppId", "abc" });
        program("e", "Origin", "Electronic Arts, Inc.", at("cod"), ""); program("f", "Shared", "Ubisoft", @"C:\Program Files (x86)\", ""); program("g", "Editor", "Somebody", at("cod"), "x.exe");
        entry(@"programs\h", new object[] { "DisplayName", "Unreal Engine", "InstallLocation", at("cod"), "EpicAppId", "UE_5.6" });
        Check(exes(each("programs", Games.Program)) == "Auto=GTA.exe|Call=cod.exe|Stay=stay.exe|Two=two.exe", "launchers: Battle.net, Rockstar, EA and Epic's new launcher whoever the publisher is, without launchers and shared folders: " + exes(each("programs", Games.Program)));

        // Ubisoft writes slashes the other way round and one at the end.
        write(@"ubi\games\Some Game\SomeGame.exe", "game");
        entry(@"ubi\1", new object[] { "InstallDir", at(@"ubi\games\Some Game").Replace('\\', '/') + "/" }); entry(@"ubi\2", new object[] { "Language", "en-US" });
        List<Games.Game> twice = each("ubi", Games.Ubisoft);
        Check(exes(twice) == "Some Game=SomeGame.exe" && exes(new[] { new Games.Game { Name = "Better Name", Folder = at(@"ubi\games\Some Game") } }.Concat(twice)) == "Better Name=SomeGame.exe", "launchers: Ubisoft, and a game in two lists counts once");

        write(@"drive\EA Games\Two\two.exe", "game"); write(@"drive\EA Games\Two\__Installer\installerdata.xml", "<game/>"); write(@"drive\EA Games\Not one\x.exe", "x");
        Check(exes(Games.Ea(at("drive"))) == "Two=two.exe" && Games.Ea(at("nowhere")).Count == 0, "launchers: EA games in the usual folder of a drive");

        // Xbox: the same bytes as on a real PC, plus a second folder.
        Action<string, string[]> marker = (p, folders) => { Directory.CreateDirectory(at(p)); File.WriteAllBytes(Path.Combine(at(p), ".GamingRoot"), Encoding.ASCII.GetBytes("RGBX").Concat(BitConverter.GetBytes(folders.Length)).Concat(Encoding.Unicode.GetBytes(string.Join("\0", folders) + "\0")).ToArray()); };
        marker("xbox", new[] { "XboxGames", "More" });
        Func<string, string, string> config = (exe, name) => "<Game configVersion=\"1\"><Identity Name=\"N\" Publisher=\"CN=P\" Version=\"1.0.0.0\"/><ExecutableList><Executable Name=\"gamelaunchhelper.exe\"/><Executable Name=\"" + exe + "\" TargetDeviceFamily=\"PC\" Id=\"Game\"/></ExecutableList><ShellVisuals DefaultDisplayName=\"" + name + "\"/></Game>";
        write(@"xbox\XboxGames\Race 5\Content\MicrosoftGame.config", config(@"bin\race.exe", "ms-resource:Name")); write(@"xbox\More\Half\Content\MicrosoftGame.config", config("half.exe", "Half\u2122 Game"));
        write(@"xbox\XboxGames\Bad\Content\MicrosoftGame.config", "<Game"); write(@"xbox\XboxGames\Bad\Content\bad.exe", "game"); Directory.CreateDirectory(at(@"xbox\XboxGames\GameSave\wgs"));
        List<Games.Game> xbox = Games.Xbox(at("xbox"));
        Check(string.Join("|", xbox.OrderBy(g => g.Name).Select(g => g.Name + "=" + g.Exe.Substring(at("xbox").Length))) == @"Bad=\XboxGames\Bad\Content\bad.exe|Half Game=\More\Half\Content\half.exe|Race 5=\XboxGames\Race 5\Content\bin\race.exe", "launchers: Xbox games in every folder the drive names, not the saved games: " + names(xbox));
        File.WriteAllBytes(at(@"xbox\.GamingRoot"), new byte[] { 82, 71, 66 }); Check(Games.Xbox(at("xbox")).Count == 0 && Games.Xbox(at("nowhere")).Count == 0, "launchers: a broken Xbox file, or none");
        Check(Catalogue.XboxGuide(0).Count == 0 && Details.Of(Catalogue.XboxGuide(2).Single().Id) != null, "launchers: the page for Xbox games shows only when there are any, and is explained");
        Registry.CurrentUser.DeleteSubKeyTree(key, false);
    }

    /// Made-up tasks, never real ones: the reader gets only text.
    static void TaskTests()
    {
        string exe = Path.Combine(dir, "tasks", "Notes.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)); File.WriteAllText(exe, "x");
        HashSet<string> me = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "S-1-5-21-1", @"PC\me" };
        Func<string, string, string, string> xml = (triggers, command, settings) => "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><RegistrationInfo/><Triggers>" + triggers + "</Triggers><Settings>" + settings + "</Settings><Actions Context=\"Author\"><Exec><Command>" + command + "</Command><Arguments>-a</Arguments></Exec></Actions></Task>";
        const string on = "<LogonTrigger><Enabled>true</Enabled></LogonTrigger>";
        TaskStartup t = SignInTasks.Read(@"\Some Folder\Notes S-1-5-21-1-2-3-1001", xml(on, "\"" + exe + "\"", "<Hidden>true</Hidden>"), me);
        Check(t != null && t.Title.ToString() == "Notes" && t.Program == exe && !t.IsOn() && t.Id.StartsWith("startup|task|") && Report.Private(t.Id) && Details.Of(t.Id) != Details.Of("startup|x") && Details.Of(t.Id) != null, "tasks: a program that starts at sign-in is found, and stays out of the report");
        Check(SignInTasks.Read(@"\a", xml(on, exe, "<Enabled>false</Enabled>"), me).IsOn(), "tasks: one that is already off");
        Func<string, bool> listed = trigger => SignInTasks.Read(@"\a", xml(trigger, exe, ""), me) != null;
        Check(listed("<LogonTrigger><UserId>pc\\ME</UserId></LogonTrigger>") && listed("<LogonTrigger><UserId>S-1-5-21-1</UserId></LogonTrigger>") && !listed("<LogonTrigger><UserId>PC\\other</UserId></LogonTrigger>") && !listed("<LogonTrigger><Enabled>false</Enabled></LogonTrigger>") && !listed("<BootTrigger/><CalendarTrigger/>") && listed("<CalendarTrigger/>" + on) && !listed(""), "tasks: only this user's sign-in counts");
        Func<string, string, bool> shown = (path, command) => SignInTasks.Read(path, xml(on, command, ""), me) != null;
        string bad = Path.Combine(dir, "tasks", "Riot Vanguard", "vgtray.exe"); Directory.CreateDirectory(Path.GetDirectoryName(bad)); File.WriteAllText(bad, "x");
        Check(!shown(@"\a", @"%windir%\System32\cmd.exe") && !shown(@"\a", "notes.exe") && !shown(@"\a", exe + "x") && !shown(@"\a", bad) && !shown(@"\Realtek Audio", exe) && !shown(@"\Some Antivirus", exe) && !shown(@"\X Driver Update", exe) && !shown(@"\MicrosoftEdgeUpdateTaskMachineCore", exe), "tasks: never Windows' own programs, missing ones, security, drivers or anti-cheats");
        Engine e = NewEngine();
        RunReport r = e.Apply(new List<Tweak> { t }, false);
        Check(r.Results.Single().Outcome == Outcome.Failed && !e.Journal.Has(t.Id) && !t.Admin, "tasks: nothing can switch one off");
        Scan.Row row = Scan.Of(new Tweak[] { t }, NewJournal()).Rows.Single();
        Check(row.Blocked != null && row.Current == exe, "tasks: shown without a switch");
        System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew();
        List<Tweak> real = SignInTasks.All();
        Console.WriteLine("  sign-in tasks on this PC: " + real.Count + ", " + w.ElapsedMilliseconds + " ms");
        Check(real.All(x => x.Blocked() != null && !x.Admin), "tasks: this PC's own can be read");
    }

    /// A made-up PC: no real program, folder or setting is touched.
    static void OneDriveTests()
    {
        string reg = Scratch + @"\od\", clsid = @"Software\Classes\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}";
        List<string> ran = new List<string>();
        int round = 0;
        // kind: "user", "machine" or "missing"
        Func<string, OneDriveTweak.Pc> make = kind =>
        {
            string root = Path.Combine(dir, "od" + round++ + "-" + Guid.NewGuid().ToString("N").Substring(0, 6)), own = Path.Combine(root, @"home\AppData\OneDrive"), all = Path.Combine(root, "Program Files"), win = Path.Combine(root, "OneDriveSetup.exe");
            Action<string> file = f => { Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllText(f, "x"); };
            Action install = () => { string at = kind == "machine" ? all : own; file(Path.Combine(at, "OneDrive.exe")); file(Path.Combine(at, @"1.2\OneDriveSetup.exe")); };
            bool package = true;
            file(win); file(Path.Combine(own, @"logs\a.log")); file(Path.Combine(root, @"temp\S-1\t.tmp")); file(Path.Combine(root, "OneDrive.lnk"));
            File.SetAttributes(Path.Combine(own, @"logs\a.log"), FileAttributes.ReadOnly);
            if (kind != "missing") install();
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(reg + @"Software\Microsoft\OneDrive\Accounts\Personal")) k.SetValue("UserFolder", Path.Combine(root, @"home\OneDrive"));
            Registry.CurrentUser.CreateSubKey(reg + clsid + @"\Shell").Dispose();
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(reg + "Environment")) { k.SetValue("OneDrive", Path.Combine(root, @"home\OneDrive")); k.SetValue("Path", "keep"); }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(reg + @"Software\Microsoft\Windows\CurrentVersion\Run")) { k.SetValue("OneDrive", "x"); k.SetValue("Other", "keep"); }
            Directory.CreateDirectory(Path.Combine(root, @"home\OneDrive")); Directory.CreateDirectory(Path.Combine(root, "trash"));
            return new OneDriveTweak.Pc
            {
                Own = own, Shared = { all }, Extra = { Path.Combine(root, @"temp\S-1"), Path.Combine(root, "OneDrive.lnk") }, TempParent = Path.Combine(root, "temp"), Setups = { win }, Root = reg, Profile = Path.Combine(root, "home"), Trash = Path.Combine(root, "trash"),
                KnownFolders = { Path.Combine(root, @"home\Desktop"), "" }, HasPackage = () => package, RemovePackage = () => package = false, WaitMs = 600,
                Run = (exe, arguments, admin) =>
                {
                    ran.Add((exe == win ? "windows " : "own ") + arguments + (admin ? " admin" : ""));
                    if (arguments.StartsWith("/uninstall")) File.Delete(Path.Combine(kind == "machine" ? all : own, "OneDrive.exe")); else install();
                }
            };
        };
        Func<string, string> env = n => { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(reg + "Environment")) return k.GetValue(n) as string; };
        foreach (string kind in new[] { "user", "machine" })
        {
            OneDriveTweak.Pc pc = make(kind); ran.Clear();
            string mine = Path.Combine(pc.Profile, @"OneDrive\Photos\me.jpg"); Directory.CreateDirectory(Path.GetDirectoryName(mine)); File.WriteAllText(mine, "photo");
            OneDriveTweak t = new OneDriveTweak(pc) { Id = "onedrive", Title = new Txt("OneDrive", "") };
            Engine e = new Engine(NewJournal()) { Elevate = j => { throw new InvalidOperationException(); } };
            List<Tweak> list = new List<Tweak> { t };
            Check(!t.IsOn() && t.Present() && t.Blocked() == null && t.Warning().Contains("Undo installs"), "OneDrive: found, for " + kind);
            pc.Administrator = () => true;
            Check(e.Apply(list, false).Count(Outcome.Failed) == 1 && ran.Count == 0, "OneDrive: its uninstaller never runs from an app started as administrator, for " + kind);
            pc.Administrator = () => false;
            RunReport r = e.Apply(list, false);
            bool admin = kind == "machine";
            Check(r.Count(Outcome.Done) == 1 && ran.SequenceEqual(new[] { admin ? "own /uninstall /allusers admin" : "own /uninstall" }), "OneDrive: its own uninstaller, as administrator only when it is for everybody: " + string.Join("|", ran) + " " + r.Results[0].Error);
            Check(r.Results[0].Proof == "OneDrive: installed → not installed" && !Directory.Exists(pc.Own) && !Directory.Exists(pc.TempParent) && !File.Exists(pc.Extra[1]) && !pc.HasPackage(), "OneDrive: leftover files are gone");
            using (RegistryKey a = Registry.CurrentUser.OpenSubKey(reg + @"Software\Microsoft\OneDrive")) using (RegistryKey b = Registry.CurrentUser.OpenSubKey(reg + clsid)) using (RegistryKey c = Registry.CurrentUser.OpenSubKey(reg + @"Software\Microsoft\Windows\CurrentVersion\Run"))
                Check(a == null && b == null && env("OneDrive") == null && env("Path") == "keep" && c.GetValue("OneDrive") == null && (string)c.GetValue("Other") == "keep", "OneDrive: only its own settings are gone");
            Check(File.ReadAllText(mine) == "photo" && File.Exists(pc.Setups[0]), "OneDrive: personal files and Windows' installer stay");
            Check(t.IsOn() && !t.Present() && Scan.Of(list, e.Journal).Rows.Count == 1 && Scan.Of(list, NewJournal()).Rows.Count == 0, "OneDrive: once gone it is shown only while it can be undone");
            ran.Clear(); r = e.Undo(list);
            Check(r.Count(Outcome.Done) == 1 && ran.SequenceEqual(new[] { admin ? "windows /allusers /silent admin" : "windows /silent" }) && !t.IsOn() && !e.Journal.Has("onedrive"), "OneDrive: undo installs it again the same way: " + string.Join("|", ran));
        }
        {
            OneDriveTweak.Pc pc = make("missing"); ran.Clear();
            string held = Path.Combine(pc.Own, @"logs\a.log"), junk = Path.Combine(pc.Profile, @"OneDrive\desktop.ini"); File.WriteAllText(junk, "x"); File.SetAttributes(junk, FileAttributes.Hidden | FileAttributes.System);
            OneDriveTweak t = new OneDriveTweak(pc) { Id = "onedrive", Title = new Txt("OneDrive", "") };
            Engine e = NewEngine();
            RunReport r;
            Check(t.Present() && t.Warning().Contains("cannot be undone") && !t.Warning().Contains("onedrive.com"), "OneDrive: leftovers alone are offered too");
            // Like a library Explorer still uses: it can be moved, not deleted.
            File.SetAttributes(held, FileAttributes.Normal);
            using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read)) r = e.Apply(new List<Tweak> { t }, false);
            Check(r.Count(Outcome.Failed) == 1 && r.Results[0].Error.Contains(@"%USERPROFILE%\AppData\OneDrive") && !r.Results[0].Error.Contains(pc.Profile), "OneDrive: says what is left, without the user's name: " + r.Results[0].Error);
            // A library in use, like the one File Explorer keeps from OneDrive.
            string library = Path.Combine(pc.Own, "FileSync.dll"); File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), library);
            IntPtr loaded = LoadLibrary(library); bool stuck = false; try { File.Delete(library); } catch (UnauthorizedAccessException) { stuck = true; }
            r = e.Apply(new List<Tweak> { t }, false);
            Check(loaded != IntPtr.Zero && stuck && !Directory.Exists(pc.Own) && Directory.GetFiles(pc.Trash).Length == 1, "OneDrive: a library in use is moved out of the way");
            FreeLibrary(loaded);
            Check(r.Count(Outcome.Done) == 1 && ran.Count == 0 && !e.Journal.Has("onedrive") && !Directory.Exists(Path.Combine(pc.Profile, "OneDrive")), "OneDrive: clearing leftovers runs nothing, promises no undo, and removes the empty folder");
        }
        {
            OneDriveTweak.Pc pc = make("user"); ran.Clear(); pc.KnownFolders.Add(Path.Combine(pc.Profile, @"onedrive\Desktop"));
            OneDriveTweak t = new OneDriveTweak(pc) { Id = "onedrive", Title = new Txt("OneDrive", "") };
            Engine e = NewEngine();
            Check(t.Blocked() != null && e.Apply(new List<Tweak> { t }, false).Count(Outcome.Failed) == 1 && ran.Count == 0 && !e.Journal.Has("onedrive") && env("OneDrive") != null, "OneDrive: refuses while Desktop or Documents are inside it");
            pc.KnownFolders[2] = pc.Profile + @"\OneDriveOld\Desktop";
            Check(t.Blocked() == null, "OneDrive: a folder that only starts with the same name is another one");
            pc.Run = (a, b, c) => ran.Add("nothing happens");
            RunReport r = e.Apply(new List<Tweak> { t }, false);
            Check(r.Count(Outcome.Failed) == 1 && env("OneDrive") != null && File.Exists(Path.Combine(pc.Own, "OneDrive.exe")) && Directory.Exists(pc.TempParent), "OneDrive: nothing is cleared when the uninstaller did not work");
            string online = Path.Combine(pc.Profile, @"OneDrive\cloud.txt"); File.WriteAllText(online, "x"); File.WriteAllText(Path.Combine(pc.Profile, @"OneDrive\here.txt"), "x"); File.SetAttributes(online, FileAttributes.Offline);
            int files, only; OneDriveTweak.Count(new[] { Path.Combine(pc.Profile, "OneDrive") }, 100, out files, out only);
            Check(files == 2 && only == 1 && t.Warning().Contains("1 of the files"), "OneDrive: warns about files that are only online");
            File.SetAttributes(Path.Combine(pc.Own, @"logs\a.log"), FileAttributes.Normal);
            File.Delete(pc.Setups[0]);
            Check(t.Warning().Contains("Undo will not work"), "OneDrive: says so when undo is impossible");
        }
        {
            OneDriveTweak.Pc pc = make("machine"); ran.Clear();
            string vault = Path.Combine(pc.Extra[0], @"deep\vault.vhdx"), common = Path.Combine(pc.Profile, "common"); Directory.CreateDirectory(Path.GetDirectoryName(vault)); File.WriteAllText(vault, "secret");
            Directory.CreateDirectory(common); pc.Common.Add(common);
            int busy = 3; pc.Busy = () => busy-- > 0;
            OneDriveTweak t = new OneDriveTweak(pc) { Id = "onedrive", Title = new Txt("OneDrive", "") };
            Engine e = NewEngine();
            Check(t.Warning().Contains("Personal Vault") && t.Warning().Contains("every account"), "OneDrive: warns about the vault and the other accounts");
            using (new FileStream(Path.Combine(common, "x"), FileMode.Create, FileAccess.Write, FileShare.None))
            {
                RunReport r = e.Apply(new List<Tweak> { t }, false);
                Check(r.Count(Outcome.Done) == 1 && busy <= 0 && File.ReadAllText(vault) == "secret" && File.Exists(Path.Combine(common, "x")), "OneDrive: the vault stays, and neither it nor a shared folder counts as a failure " + r.Results[0].Error);
            }
            // It came back in the other form.
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(pc.Own).FullName, "OneDrive.exe"), "x");
            Check(e.Undo(new List<Tweak> { t }).Count(Outcome.Done) == 1 && !e.Journal.Has("onedrive"), "OneDrive: undo is done when it is back, for one account or for all");
        }
        string edge = Path.Combine(dir, "msedge.exe"); File.WriteAllText(edge, "x");
        Check(Catalogue.HasEdge(new[] { null, "", "\"" + edge + "\"" }) && !Catalogue.HasEdge(new[] { null, edge + "x" }), "Edge: found only when its program exists");
        RegTweak absent = Reg("absent", "Absent", 1, false); absent.Present = () => false; Journal kept = NewJournal();
        int hidden = Scan.Of(new Tweak[] { absent }, kept).Rows.Count; kept.Save("absent", absent.Capture());
        Check(hidden == 0 && Scan.Of(new Tweak[] { absent }, kept).Rows.Count == 1, "a tweak for something this PC lacks is hidden, unless it can be undone");
    }

    static List<RestorePoint> Points()
    {
        long t = new DateTime(2026, 12, 24, 0, 46, 42, DateTimeKind.Utc).Ticks;
        return new List<RestorePoint> { new RestorePoint { Number = 9, Type = 12, Name = RestorePoints.OurName, Ticks = t }, new RestorePoint { Number = 8, Type = 18, Name = "Windows Update – è", Ticks = t - 864000000000 }, new RestorePoint { Number = 7, Type = 0, Name = "Installed NoPing", Ticks = t - 9 * 864000000000 } };
    }

    static void PointTests()
    {
        // The real pipe, with a made-up list on the other end.
        Engine e = NewEngine();
        Job sent = null;
        e.Elevate = j => { sent = j; return RestorePoints.Send(j.Signal, Points); };
        List<RestorePoint> got = RestorePoints.Load(e);
        Check(sent.ListPoints && !sent.RestorePoint && sent.Ids.Count == 0, "restore points: asking for the list asks for nothing else");
        Check(got.Count == 3 && got[0].Ours && !got[1].Ours && got[1].Name == "Windows Update – è" && got[2].Ticks == Points()[2].Ticks && got[2].Type == 0, "restore points: the list arrives whole");
        e.Elevate = j => RestorePoints.Send(j.Signal, () => Enumerable.Range(0, 900).Select(i => new RestorePoint { Name = new string('\u20AC', 200) }).ToList());
        Check(RestorePoints.Load(e).Count == 500, "restore points: a very long list does not block");
        // Deleting: by number and time, only what was asked, and what Windows refuses stays in the list.
        List<RestorePoint> store = Points(); List<uint> calls = new List<uint>();
        Func<List<string>, List<RestorePoint>> del = ids => RestorePoints.Remove(ids, () => store.ToList(), n => { calls.Add(n); if (n == 7) return 13; store.RemoveAll(p => p.Number == n); return 0; }, 0);
        e.Elevate = j => { sent = j; return RestorePoints.Send(j.Signal, () => del(j.DeletePoints)); };
        got = RestorePoints.Load(e, new List<string> { Points()[1].Id, Points()[2].Id });
        Check(sent.DeletePoints.Count == 2 && !sent.RestorePoint && calls.SequenceEqual(new uint[] { 8, 7 }) && got.Select(p => p.Number).SequenceEqual(new uint[] { 9, 7 }), "restore points: deletes only the chosen ones and reports what is left");
        calls.Clear(); del(new List<string> { "9:1", "9", "", "7000:" + Points()[0].Ticks });
        Check(calls.Count == 0 && store.Count == 2, "restore points: a number with another time deletes nothing");
        int reads = 0; List<RestorePoint> late = RestorePoints.Remove(new List<string> { Points()[0].Id }, () => ++reads < 4 ? Points() : Points().Skip(1).ToList(), n => 0, 2000);
        Check(late.Count == 2 && reads == 4, "restore points: waits for Windows' list to catch up");
        e.Elevate = j => Engine.Cancelled;
        Check(RestorePoints.Load(e) == null, "restore points: declining gives no list");
        foreach (Func<Job, int> bad in new Func<Job, int>[] { j => RestorePoints.Send(j.Signal, () => { throw new InvalidOperationException(); }), j => Engine.BitTweakFailed, j => RestorePoints.Send(@"Local\Other", Points) })
        {
            bool threw = false; e.Elevate = bad;
            try { RestorePoints.Load(e); } catch (IOException) { threw = true; }
            Check(threw, "restore points: a failure is reported");
        }
        Check(RestorePoints.Created(DateTime.UtcNow.AddMinutes(5), 0) == null, "restore points: no record means not known");
        RegValue daily = new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "Limit" };
        foreach (object was in new object[] { null, 1440, 0 })
        {
            if (was != null) Put("Limit", was, RegistryValueKind.DWord);
            object during = null; RestorePoints.WithoutLimit(daily, () => during = Get("Limit"));
            bool threw = false; try { RestorePoints.WithoutLimit(daily, () => { throw new IOException(); }); } catch (IOException) { threw = true; }
            Check(during is int && (int)during == 0 && threw && Equals(Get("Limit"), was), "restore points: the daily limit is lifted only while creating one, then put back: " + (was ?? "not set"));
        }
        Put("Limit", "text", RegistryValueKind.String); bool ran = false; RestorePoints.WithoutLimit(daily, () => ran = true);
        Check(ran && (string)Get("Limit") == "text", "restore points: an unusual limit is left alone");
        Check(RestorePoints.Plain(0x80070422u) == 1058 && RestorePoints.Plain(1058u) == 1058 && RestorePoints.Plain(0u) == 0, "restore points: both kinds of error numbers are understood");
        Check(RestorePoints.Why(1058, false, false) == PointProblem.Off && RestorePoints.Why(1058, true, false) == PointProblem.Policy && RestorePoints.Why(1058, false, true) == PointProblem.Service && RestorePoints.Why(112, false, false) == PointProblem.Space && RestorePoints.Why(5, false, false) == PointProblem.Other, "restore points: each cause is told apart");
        foreach (bool it in new[] { false, true }) { Txt.Italian = it; Check(Enum.GetValues(typeof(PointProblem)).Cast<PointProblem>().Select(p => RestorePoints.Explain(p, 7)).Distinct().Count() == 9, "restore points: each cause has its own text"); }
        Txt.Italian = false;
        int looks = 0;
        Check(RestorePoints.Fresh(() => { looks++; return looks < 3 ? new List<RestorePoint>() : Points(); }, 9, 5000).Count == Points().Count && looks == 3, "restore points: the list waits for one made a moment ago");
        foreach (string proof in new[] { "HiberbootEnabled: 1 → 0", "HiberbootEnabled: 1 → 0, X: not set → 0" }) Check(History.Plain(proof, false) == "Changed. The earlier value is saved for Undo.", "history: registry names become words");
        Check(History.Plain("Dsh: 0 → not set, B: 1 → not set", true) == "Back to Windows' default." && History.Plain("Monitor 1: 60 Hz → 144 Hz", false) == "Monitor 1: 60 Hz → 144 Hz" && History.Plain("OneDrive: installed → not installed", false).StartsWith("OneDrive"), "history: readable details stay as they are");
        foreach (int flags in new[] { 0, Engine.BitRestoreRecent, Engine.BitRestoreFailed })
        {
            Engine k = new Engine(NewJournal()) { Elevate = j => Engine.BitFinished | flags };
            RunReport r = k.Apply(new List<Tweak> { Reg("rp", "RP", 1, false) }, true);
            Check(r.RestoreMade == (flags == 0) && r.RestoreRecent == (flags == 2) && r.RestoreFailed == (flags == 1) && r.RestoreStopped == (flags == 1) && (Get("RP") is int && (int)Get("RP") == 1) == (flags != 1) && k.Journal.Has("rp") == (flags != 1), "restore points: told apart: " + flags); Put("RP", 0, RegistryValueKind.DWord);
        }
        Engine without = new Engine(NewJournal()) { Elevate = j => { throw new InvalidOperationException(); } };
        RunReport skipped = without.Apply(new List<Tweak> { Reg("rp", "RP", 1, false) }, false);
        List<History.Entry> written = History.Read(without.LogFile);
        Check(skipped.RestoreSkipped && !skipped.RestoreMade && MainWindow.Describe(skipped, false).Contains("without it") && written[0].Note == "restore-skipped" && History.NoteText(written[0].Note).Contains("without it"), "restore points: applying without one says so, also in the history"); Put("RP", 0, RegistryValueKind.DWord);
        RunReport undone = without.Undo(new List<Tweak> { Reg("rp", "RP", 1, false) });
        Check(!undone.RestoreSkipped, "restore points: undo does not mention them");
    }

    static Ram.Proc P(int id, int parent, string path, long mb = 100, long started = 1) { return new Ram.Proc { Id = id, Parent = parent, Path = path, Bytes = mb << 20, Started = started }; }

    static void RamTests()
    {
        // The rules, with made-up programs.
        const string steam = @"C:\Program Files (x86)\Steam\", web = @"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe";
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (Ram.Known k in Ram.Apps) k.Busy = null;
        List<Ram.Proc> all = new List<Ram.Proc>
        {
            P(1, 0, steam + "steam.exe", 200), P(2, 1, steam + @"bin\cef\steamwebhelper.exe", 300, 2), P(3, 1, steam + @"steamapps\common\wallpaper_engine\wallpaper64.exe", 50, 2),
            P(10, 0, web, 400), P(11, 10, web, 500, 2), P(12, 10, @"C:\Users\x\Downloads\setup.exe", 70, 2), P(13, 10, @"C:\Program Files\BraveSoftware\Brave-Browser\Application\1\crash.exe", 5, 0),
            P(20, 0, @"C:\Users\x\AppData\Local\Discord\app-1\Discord.exe", 600), P(30, 0, @"C:\Tools\Notes.exe", 80), P(31, 0, @"C:\Tools\Quiet.exe", 80), P(32, 0, @"C:\Tools\AsAdmin.exe", 80),
            P(40, 0, @"C:\Program Files\NVIDIA Corporation\App\NVIDIA Overlay.exe"), P(41, 0, @"C:\Program Files\Riot Vanguard\vgtray.exe"), P(42, 0, windows + @"\notepad.exe"), P(99, 0, @"C:\me\PCOptimizer.exe")
        };
        Dictionary<string, string> games = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { @"D:\Fun\fun.exe", "Fun" }, { web, "Not a game" } };
        Func<Ram.State> sort = () => Ram.Sort(all, id => id != 31 && id != 12 && id != 13, x => x.Id != 32, Path.GetFileNameWithoutExtension, games, 99);
        Ram.State s = sort();
        Func<string, Ram.App> app = name => s.Apps.SingleOrDefault(a => a.Name == name);
        string[] none = new string[0];
        Check(string.Join(",", s.Apps.Select(a => a.Name)) == "Brave,Discord,Steam,Notes", "ram: lists apps by size, never Windows, drivers, anti-cheat, itself, administrator or windowless unknown programs: " + string.Join(",", s.Apps.Select(a => a.Name)));
        Check(app("Steam").All.Count == 2 && app("Steam").Bytes == 500L << 20 && app("Steam").Exe.EndsWith("steam.exe"), "ram: an app includes what it started from its own folder");
        Check(app("Brave").All.Select(x => x.Id).OrderBy(x => x).SequenceEqual(new[] { 10, 11 }), "ram: an installer started by the browser, or a reused number, is not part of it");
        Check(string.Join(",", s.Apps.Where(a => Ram.Wanted(a, none, none)).Select(a => a.Name)) == "Brave,Steam", "ram: only well-known apps are ticked at first; Discord and unknown ones stay open");
        Check(!Ram.Wanted(app("Brave"), none, new[] { "Brave" }) && Ram.Wanted(app("Discord"), new[] { "Discord" }, none) && Ram.Wanted(app("Notes"), new[] { app("Notes").Id }, none), "ram: the user's choice wins");
        Check(s.Games.Count == 0 && app("Steam").Locked == null, "ram: a wallpaper from Steam is not a game");
        all.Add(P(50, 1, steam + @"steamapps\common\Dota 2\dota2.exe", 4000, 3)); s = sort();
        Check(s.Games.SequenceEqual(new[] { "Dota 2" }) && app("Steam").Locked != null && !Ram.Wanted(app("Steam"), new[] { "Steam" }, none) && Ram.Wanted(app("Brave"), none, none) && s.Apps.All(a => a.All.All(x => x.Id != 50)), "ram: a running game is never offered, and keeps its launcher open");
        all.RemoveAt(all.Count - 1); all.Add(P(51, 0, @"D:\Fun\fun.exe")); s = sort();
        Check(s.Games.SequenceEqual(new[] { "Fun" }) && s.Apps.All(a => a.Name != "fun"), "ram: installed games are recognized anywhere");
        Check(Ram.GameOf(@"C:\Riot Games\VALORANT\live\x.exe") == "VALORANT" && Ram.GameOf(@"C:\Riot Games\Riot Client\RiotClientServices.exe") == null && Ram.GameOf(@"C:\Program Files\Epic Games\Launcher\a\EpicGamesLauncher.exe") == null && Ram.GameOf(@"C:\U\Roblox\Versions\v1\RobloxPlayerBeta.exe") == "Roblox" && Ram.GameOf(@"C:\U\Roblox\Versions\v1\StudioMCP.exe") == null, "ram: launchers are told apart from games");
        Check(Ram.Enough(new Ram.State { Free = 12L << 30 }) == 2 && Ram.Enough(new Ram.State { Free = 5L << 30 }) == 1 && Ram.Enough(new Ram.State { Free = 1L << 30 }) == 0, "ram: says when there is already enough");

        RamRuleTests();

        // The real thing, on small programs of our own. Nothing outside this folder is ever closed.
        string folder = Path.Combine(dir, "apps"), me = System.Reflection.Assembly.GetExecutingAssembly().Location;
        List<System.Diagnostics.Process> started = new List<System.Diagnostics.Process>();
        Ram.Apps = new List<Ram.Known>();
        Ram.Patience = 5000; Ram.Tidy = 700;
        try
        {
            foreach (string kind in new[] { "normal", "hides", "asks", "family", "stranger", "owned", "browser", "returns" })
            {
                Directory.CreateDirectory(Path.Combine(folder, kind));
                string exe = Path.Combine(folder, kind, "PcoTest_" + kind + ".exe");
                File.Copy(me, exe);
                if (kind != "stranger") Ram.Apps.Add(new Ram.Known { Name = kind, Exes = new[] { "PcoTest_" + kind }, Open = "helper " + kind, Browser = kind == "browser" });
                started.Add(System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "helper " + (kind == "stranger" || kind == "browser" ? "hides" : kind)) { UseShellExecute = false }));
            }
            Func<List<Ram.App>> mine = () => Ram.Look().Apps.Where(a => a.Exe.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)).ToList();
            List<Ram.App> found = new List<Ram.App>();
            for (int i = 0; i < 100; i++) { found = mine(); if (found.Count == 8 && found.All(a => a.Window) && found.Single(a => a.Name == "family").All.Count == 2) break; System.Threading.Thread.Sleep(100); }
            Check(found.Count == 8 && found.All(a => a.Window && a.Windows == 1 && a.Bytes > 1 << 20), "ram: finds real programs, their windows and their memory: " + string.Join(", ", found.Select(a => a.Name + " " + (a.Bytes >> 20) + " MB")));
            Check(found.Single(a => a.Name == "family").All.Count == 2 && found.Count(a => a.Known == null) == 1, "ram: and the helpers they started");
            Ram.State pc = Ram.Look();
            Check(pc.Cache > 0 && pc.Cache < pc.Free + (512L << 20), "ram: the memory cache is part of the free memory, never more: " + (pc.Cache >> 20) + " of " + (pc.Free >> 20) + " MB");
            int steps = 0;
            Ram.Report r = Ram.Close(found, (t, d, n) => steps++);
            Check(string.Join(",", r.Closed.Select(c => c.Name).OrderBy(x => x)) == "browser,family,hides,normal,owned", "ram: closes apps, also ones that only hide, with their helpers: " + string.Join(",", r.Closed.Select(c => c.Name)));
            Check(r.Asking.Where(x => x != "returns").SequenceEqual(new[] { "asks" }) && !started[2].HasExited, "ram: an app with a question is never forced");
            Check(r.Running.Count(x => x != "browser" && x != "returns") == 1 && !started[4].HasExited, "ram: an unknown app that hides is left running, and said so");
            Check(!started[6].HasExited && r.Running.Contains("browser"), "ram: a browser that stays in the background is never cut off, because its tabs would not come back");
            Check(started[7].HasExited && r.Closed.All(c => c.Name != "returns") && r.Asking.Concat(r.Running).Contains("returns"), "ram: an app that starts itself again is not called closed");
            Check(steps > 0 && r.Before > 0 && r.After > 0, "ram: measures before and after");
            Check(mine().All(a => a.Name != "normal" && a.Name != "hides" && a.Name != "family"), "ram: the closed ones are gone from the list");
            r.Closed.Add(new Ram.Closed { Name = "gone", Exe = Path.Combine(folder, "gone.exe") });
            List<string> failed = Ram.Reopen(r.Closed);
            for (int i = 0; i < 100; i++) { found = mine(); if (found.Count(a => a.Window) == 7) break; System.Threading.Thread.Sleep(100); }
            Check(failed.SequenceEqual(new[] { "gone" }) && found.Count(a => a.Window && a.Known != null) == 7, "ram: opens them again, and names what is no longer there");
            Func<int> running = () => System.Diagnostics.Process.GetProcesses().Count(x => x.ProcessName == "PcoTest_normal");
            Ram.Reopen(r.Closed.Where(c => c.Name == "normal"));
            System.Threading.Thread.Sleep(500);
            Check(running() == 1, "ram: an app that is already open is not opened twice");
        }
        finally
        {
            foreach (System.Diagnostics.Process x in System.Diagnostics.Process.GetProcesses().Where(x => x.ProcessName.StartsWith("PcoTest_"))) try { x.Kill(); x.WaitForExit(3000); } catch (Exception) { }
        }
    }

    /// More rules, one for each way real programs surprised us.
    static void RamRuleTests()
    {
        const string riot = @"C:\Riot Games\", roblox = @"C:\U\Roblox\Versions\version-1\RobloxPlayerBeta.exe", programs = @"C:\Program Files\";
        Dictionary<string, string> games = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { roblox, "Roblox" } };
        HashSet<int> hidden = new HashSet<int>();
        Func<Ram.Proc[], Ram.State> sort = all => Ram.Sort(all.ToList(), id => !hidden.Contains(id), x => true, Path.GetFileNameWithoutExtension, games, 99);
        string[] none = new string[0];

        // Two different apps with the same file name; the same app after an update.
        Ram.State s = sort(new[] { P(1, 0, programs + @"One\launcher.exe"), P(2, 0, programs + @"Two\launcher.exe") });
        Check(s.Apps.Count == 2 && s.Apps.Count(a => Ram.Wanted(a, new[] { s.Apps[0].Id }, none)) == 1, "ram: ticking an app never ticks another one with the same file name");
        Func<string, string> key = path => sort(new[] { P(1, 0, path) }).Apps.Single().Id;
        Check(key(@"C:\x\app-1.0.9\Chat.exe") == key(@"C:\x\app-1.0.10\Chat.exe") && key(@"C:\x\Chat2\Chat.exe") != key(@"C:\x\Chat3\Chat.exe"), "ram: a choice survives an update of the app");

        // Games that are about to start, and one that only waits in the tray.
        Ram.Proc client = P(5, 0, riot + @"Riot Client\RiotClientServices.exe");
        foreach (string starter in new[] { riot + @"League of Legends\LeagueClient.exe", @"D:\SteamLibrary\steamapps\common\ELDEN RING\Game\start_protected_game.exe", programs + @"Epic Games\Fortnite\FortniteClient-Win64-Shipping_BE.exe" })
        {
            s = sort(new[] { client, P(6, 0, starter) });
            Check(s.Games.Count == 1 && s.Apps.Single().Locked != null, "ram: launchers stay open while a game is starting or in its lobby: " + Path.GetFileName(starter));
        }
        s = sort(new[] { client, P(6, 0, @"D:\SteamLibrary\steamapps\common\Fun\UnityCrashHandler64.exe") });
        Check(s.Games.Count == 0 && s.Apps.Single().Locked == null, "ram: a forgotten crash reporter is not a game");
        hidden.Add(7);
        s = sort(new[] { client, P(7, 0, roblox) });
        Check(s.Games.Count == 0 && s.Apps.Single().Locked == null, "ram: Roblox waiting in the tray is not a running game, and is not offered");
        hidden.Clear();
        Check(sort(new[] { client, P(7, 0, roblox) }).Games.SequenceEqual(new[] { "Roblox" }), "ram: Roblox with a window is");

        // Other people's work inside a shared program.
        Check(sort(new[] { P(1, 0, @"C:\jdk\bin\javaw.exe"), P(2, 0, @"C:\Python\pythonw.exe"), P(3, 0, programs + @"AutoHotkey\v2\AutoHotkey64.exe") }).Apps.Count == 0 && sort(new[] { P(1, 0, @"C:\x\nodes.exe") }).Apps.Count == 1, "ram: Java, Python and scripts are never offered: it could be Minecraft, and it could not be opened again");

        // Browsers.
        s = sort(new[] { P(1, 0, programs + @"Google\Chrome Beta\Application\chrome.exe", 900), P(2, 1, programs + @"Google\Chrome Beta\Application\chrome.exe", 100, 2), P(3, 0, programs + @"Google\Chrome\Application\chrome.exe", 50) });
        Check(string.Join("|", s.Apps.Select(a => a.Name + a.All.Count)) == "Google Chrome (Chrome Beta)2|Google Chrome1" && s.Apps[1].Id == "Google Chrome" && s.Apps[0].Exe.Contains("Beta") && s.Apps[0].Known.Open != "", "ram: the same browser installed twice is two apps, so each can be opened again");
        s = sort(new[] { P(1, 0, programs + @"Opera\opera.exe"), P(2, 1, programs + @"Opera\120.0\opera.exe", 100, 2) });
        Check(s.Apps.Single().All.Count == 2, "ram: but its own parts are not");
        s = sort(new[] { P(1, 0, @"C:\U\Desktop\Tor Browser\Browser\firefox.exe"), P(2, 0, programs + @"Mozilla Firefox\firefox.exe") });
        Check(s.Apps.Count == 2 && s.Apps.Single(a => Ram.Wanted(a, none, none)).Exe.Contains("Mozilla"), "ram: Tor Browser is not Firefox and is never ticked: it forgets everything");
        hidden.Add(1);
        s = sort(new[] { P(1, 0, programs + @"Microsoft\Edge\Application\msedge.exe") });
        Check(s.Apps.Single().Locked != null, "ram: a browser that only runs in the background is not touched");

        // Discord moves to a new folder when it updates.
        string home = Path.Combine(dir, "updated");
        Func<string, string> app = name => Path.Combine(home, name, "Chat.exe");
        foreach (string f in new[] { "app-1.0.9", "app-1.0.10", "app-new" }) { Directory.CreateDirectory(Path.Combine(home, f)); File.WriteAllText(app(f), ""); }
        Directory.SetCreationTimeUtc(Path.Combine(home, "app-1.0.9"), DateTime.UtcNow.AddDays(-9));
        Directory.CreateDirectory(Path.Combine(home, "app-1.0.11")); // still downloading: no program in it
        Check(Ram.Current(app("app-1.0.9")) == app("app-1.0.9") && Ram.Current(app("app-1.0.8")) == app("app-1.0.10"), "ram: an app that updated meanwhile is found in its new folder");
        Check(Ram.Current(Path.Combine(home, "gone", "Chat.exe")) == null && Ram.Current(@"C:\Chat.exe") == null && Ram.Current(Path.Combine(home, "app-1.0.8", "Other.exe")) == null, "ram: and nothing else is opened in its place");
    }

    /// Everything happens in a made-up home folder.
    static void CacheTests()
    {
        string root = Path.Combine(dir, "home"), away = Path.Combine(dir, "away");
        DiskCache.Home h = new DiskCache.Home { Local = Path.Combine(root, "Local"), Roaming = Path.Combine(root, "Roaming"), Low = Path.Combine(root, "LocalLow") };
        DateTime now = DateTime.UtcNow, limit = now.AddDays(-7), old = now.AddDays(-20);
        Action<string, int> file = (p, kb) => { Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, new byte[kb * 1024]); };
        Action<string> age = p => { if (Directory.Exists(p)) { foreach (string e in Directory.GetFileSystemEntries(p, "*", SearchOption.AllDirectories)) if (Directory.Exists(e)) Directory.SetCreationTimeUtc(e, old); else { File.SetCreationTimeUtc(e, old); File.SetLastWriteTimeUtc(e, old); } Directory.SetCreationTimeUtc(p, old); } else { File.SetCreationTimeUtc(p, old); File.SetLastWriteTimeUtc(p, old); } };
        string brave = Path.Combine(h.Local, @"BraveSoftware\Brave-Browser\User Data"), steam = Path.Combine(h.Local, @"Steam\htmlcache"), discord = Path.Combine(h.Roaming, "discord"), temp = Path.Combine(h.Local, "Temp"), dx = Path.Combine(h.Local, @"NVIDIA\DXCache");
        string[] keep = { brave + @"\Default\Login Data", brave + @"\Default\Network\Cookies", brave + @"\Default\History", brave + @"\Default\Local Storage\x", brave + @"\Local State", brave + @"\Profile 1\Bookmarks", steam + @"\Default\Network\Cookies", steam + @"\Default\Local Storage\y", discord + @"\Local Storage\token", discord + @"\Network\Cookies",
            h.Local + @"\SomeGame\Saved\save.sav", h.Roaming + @"\Cache\other.txt", h.Local + @"\Google\notes.txt", away + @"\precious.txt" };
        foreach (string k in keep) file(k, 1);
        foreach (string c in new[] { brave + @"\Default\Cache\Cache_Data\a", brave + @"\Default\Code Cache\js\b", brave + @"\Profile 1\GPUCache\c", brave + @"\ShaderCache\d", steam + @"\Default\Cache\e", discord + @"\Cache\f", dx + @"\g.nvph" }) file(c, 1024);
        File.SetAttributes(brave + @"\Default\Cache\Cache_Data\a", FileAttributes.ReadOnly);
        // Temp: old things go, new ones stay, and an old folder with one new file stays whole.
        foreach (string t in new[] { @"\old.tmp", @"\oldfolder\x\y.bin", @"\mixed\old.dll", @"\Low\z.tmp", @"\empty\inner\q" }) { file(temp + t, 512); }
        File.Delete(temp + @"\empty\inner\q");
        foreach (string t in new[] { @"\old.tmp", @"\oldfolder", @"\mixed", @"\Low", @"\empty" }) age(temp + t);
        file(temp + @"\mixed\new.log", 1); file(temp + @"\new.tmp", 512); file(temp + @"\copied.tmp", 512); File.SetLastWriteTimeUtc(temp + @"\copied.tmp", old);
        // Links to somewhere else, inside a cache and in place of one.
        Action<string, string> link = (at, to) => { Directory.CreateDirectory(Path.GetDirectoryName(at)); using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c mklink /J \"" + at + "\" \"" + to + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })) p.WaitForExit(); };
        link(brave + @"\Default\Cache\way out", away); link(Path.Combine(h.Local, "D3DSCache"), away); link(temp + @"\linked", away);
        Check(File.Exists(brave + @"\Default\Cache\way out\precious.txt"), "cache: the test links work");

        string open = "Discord";
        Func<string, bool> running = p => p == open;
        List<DiskCache.Item> all = DiskCache.Look(h, running, limit);
        Func<string, DiskCache.Item> item = id => all.Single(i => i.Id == id);
        Check(item("Brave").Bytes == 4 << 20 && item("Steam").Bytes == 1 << 20 && item("shaders").Bytes == 1 << 20 && item("Google Chrome").Bytes == 0, "cache: measures every profile, never through a link");
        Check(item("temp").Bytes == 1536 << 10, "cache: counts only old temporary files, and only whole folders: " + item("temp").Bytes / 1024 + " KB");
        string[] none = new string[0];
        Check(string.Join(",", all.Where(i => DiskCache.Wanted(i, none, none)).Select(i => i.Id)) == "Brave,Steam,temp", "cache: open apps, Discord and shaders are not ticked by themselves");
        Check(!DiskCache.Wanted(item("Brave"), none, new[] { "Brave" }) && !DiskCache.Wanted(item("shaders"), new[] { "shaders" }, none) && !DiskCache.Wanted(item("Discord"), new[] { "Discord" }, none), "cache: the user's choice wins, except for open apps");
        Check(!DiskCache.Wanted(new DiskCache.Item { Id = "x", Bytes = 1000 }, new[] { "x" }, none), "cache: what is too small to be listed is not deleted either");
        DiskCache.Report r;
        // One file is in use; Steam was opened at the last moment.
        List<DiskCache.Item> chosen = all.Where(i => DiskCache.Wanted(i, none, none)).ToList();
        open = "steam";
        using (new FileStream(brave + @"\ShaderCache\d", FileMode.Open, FileAccess.Read, FileShare.None)) r = DiskCache.Clean(h, chosen, running, limit, (t, d, n) => { });
        Check(r.Freed == (3 << 20) + (1536 << 10) && r.Kept == 1 << 20 && r.Open.SequenceEqual(new[] { "Steam" }), "cache: reports what was deleted, in use and skipped: " + r.Freed + " " + r.Kept);
        Check(keep.All(File.Exists), "cache: logins, history, saves and everything behind a link are still there: " + string.Join(", ", keep.Where(k => !File.Exists(k))));
        Check(File.Exists(steam + @"\Default\Cache\e") && File.Exists(discord + @"\Cache\f") && File.Exists(dx + @"\g.nvph"), "cache: what was not chosen, or was opened meanwhile, stays");
        Check(!File.Exists(temp + @"\old.tmp") && !Directory.Exists(temp + @"\oldfolder") && !Directory.Exists(temp + @"\empty") && Directory.Exists(temp + @"\Low") && !File.Exists(temp + @"\Low\z.tmp"), "cache: old temporary files go, with their empty folders");
        Check(File.Exists(temp + @"\mixed\old.dll") && File.Exists(temp + @"\mixed\new.log") && File.Exists(temp + @"\new.tmp") && File.Exists(temp + @"\copied.tmp"), "cache: a folder still in use, and files made this week, stay");
        r = DiskCache.Clean(h, all.Where(i => i.Shaders).ToList(), running, limit, (t, d, n) => { });
        Check(r.Freed == 1 << 20 && !File.Exists(dx + @"\g.nvph") && Directory.Exists(dx) && keep.All(File.Exists), "cache: resetting shaders deletes only shaders");
        foreach (string f in DiskCache.Items(h).SelectMany(i => i.Folders)) if (!f.StartsWith(root + "\\") || f.Length < root.Length + 10) Check(false, "cache: strange folder " + f);
        foreach (string l in new[] { brave + @"\Default\Cache\way out", Path.Combine(h.Local, "D3DSCache"), temp + @"\linked" }) Directory.Delete(l);

        // The memory cache: the hand-over asks for this and nothing else, and without permission Windows refuses.
        Job sent = null;
        Engine asks = new Engine(NewJournal()) { Elevate = j => { sent = j; return Engine.Execute(j, null); } };
        int flags = asks.EmptyCache();
        Check(sent.EmptyCache && !sent.RestorePoint && !sent.ListPoints && sent.Ids.Count == 0, "memory cache: asks for nothing else");
        if (!Engine.IsElevated()) Check((flags & Engine.BitTweakFailed) != 0 && (flags & Engine.BitFinished) != 0 && (flags >> 8 & 0xFFFF) == 1300, "memory cache: without an administrator Windows refuses, and the reason comes back: " + (flags >> 8));
    }

    /// The ways a clean-up could break something: files in use, a program that starts meanwhile, an unfinished setup, other folders.
    static void CacheSafetyTests()
    {
        string root = Path.Combine(dir, "safe");
        DiskCache.Home h = new DiskCache.Home { Local = Path.Combine(root, "Local"), Roaming = Path.Combine(root, "Roaming"), Low = Path.Combine(root, "LocalLow") };
        DateTime limit = DateTime.UtcNow.AddDays(-7), old = limit.AddDays(-9);
        Func<string, string> file = p => { Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, new byte[1024]); return p; };
        Action<string> age = p => { foreach (string e in Directory.GetFileSystemEntries(p, "*", SearchOption.AllDirectories)) if (Directory.Exists(e)) Directory.SetCreationTimeUtc(e, old); else { File.SetCreationTimeUtc(e, old); File.SetLastWriteTimeUtc(e, old); } };
        Action<string, int, int> step = (t, d, n) => { };
        Func<string, bool> nobody = p => false;
        Func<string, DiskCache.Item> item = id => DiskCache.Items(h).Single(i => i.Id == id);
        Func<string, Func<string, bool>, DiskCache.Report> clean = (id, running) => DiskCache.Clean(h, new List<DiskCache.Item> { item(id) }, running, limit, step);

        // Temp: a program unpacked itself here long ago and runs now. Windows locks only the library it has loaded.
        string temp = Path.Combine(h.Local, "Temp"), app = Path.Combine(temp, "app"), open = Path.Combine(temp, "open"), setup = Path.Combine(temp, "{setup}"), far = Path.Combine(temp, "far");
        string library = file(app + @"\z.dll"), beside = file(app + @"\a.json"), opened = file(open + @"\sub\z.log"), quiet = file(open + @"\a.txt"), next = file(setup + @"\next.msi"), last = file(temp + @"\last.tmp"), gone = file(temp + @"\done\x.tmp");
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), library, true);
        Directory.CreateDirectory(far);
        string deep = far + @"\" + new string('d', 120) + @"\" + new string('e', 120);
        using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c mkdir \"\\\\?\\" + deep + "\" & echo x> \"\\\\?\\" + deep + "\\x\"") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit();
        file(far + @"\a.txt");
        foreach (string f in new[] { app, open, setup, Path.Combine(temp, "done") }) { age(f); Directory.SetCreationTimeUtc(f, old); }
        foreach (string f in new[] { last, far + @"\a.txt" }) { File.SetCreationTimeUtc(f, old); File.SetLastWriteTimeUtc(f, old); }
        Directory.SetCreationTimeUtc(far, old); Directory.SetCreationTimeUtc(far + @"\" + new string('d', 120), old);
        File.SetAttributes(quiet, FileAttributes.ReadOnly);
        h.Waiting = new[] { @"\??\C:\Users\SOMEBO~1\AppData\Local\Temp\{SETUP}\next.msi", @"!\??\C:\Program Files\x\next.msi", @"*1\??\" + last, "" };
        IntPtr loaded = LoadLibrary(library);
        DiskCache.Report r;
        using (new FileStream(opened, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) r = clean("temp", nobody);
        Check(loaded != IntPtr.Zero && File.Exists(library) && File.Exists(beside), "cache: an old folder whose program is running stays whole");
        Check(File.Exists(opened) && File.Exists(quiet) && File.GetAttributes(quiet) == FileAttributes.ReadOnly && r.Kept > 2048, "cache: so does one with an open file, and the rest of it is not even marked differently");
        Check(File.Exists(next) && File.Exists(last), "cache: what a setup program left for the next restart stays");
        Check(File.Exists(far + @"\a.txt"), "cache: a folder with names too long to check stays whole");
        Check(!Directory.Exists(temp + @"\done") && r.Freed == 1024, "cache: and other old folders still go: " + r.Freed);
        FreeLibrary(loaded); h.Waiting = new string[0]; File.SetAttributes(quiet, FileAttributes.Normal);
        clean("temp", nobody);
        Check(!Directory.Exists(app) && !Directory.Exists(open) && !Directory.Exists(setup) && !File.Exists(last), "cache: they go once nobody uses them");
        // Only the long form of the path can remove it again.
        using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c rmdir /s /q \"\\\\?\\" + far + "\"") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit();

        // A browser that starts while its cache is being deleted, and a read-only file it holds.
        string cache = Path.Combine(h.Local, @"BraveSoftware\Brave-Browser\User Data\Default\Cache\Cache_Data");
        for (int i = 0; i < 450; i++) file(cache + @"\f_" + i.ToString("000"));
        int asked = 0;
        r = clean("Brave", p => ++asked > 1);
        Check(r.Open.SequenceEqual(new[] { "Brave" }) && r.Freed == 199 << 10 && Directory.GetFiles(cache).Length == 251, "cache: stops when the browser is opened meanwhile: " + r.Freed / 1024);
        string held = Path.Combine(cache, "f_449");
        File.SetAttributes(held, FileAttributes.ReadOnly | FileAttributes.Hidden);
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read)) r = clean("Brave", nobody);
        Check(r.Kept == 1024 && Directory.GetFiles(cache).Length == 1 && File.GetAttributes(held) == (FileAttributes.ReadOnly | FileAttributes.Hidden), "cache: a file in use keeps its marks");
        File.SetAttributes(held, FileAttributes.Normal);

        // Places added later: the cache goes, everything next to it stays.
        string store = Path.Combine(h.Local, @"Packages\SpotifyAB.SpotifyMusic_zpdnekdrzrea0"), teams = Path.Combine(h.Local, @"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams"), gx = Path.Combine(h.Roaming, @"Opera Software\Opera GX Stable");
        string[] goes = { h.Local + @"\Spotify\Data\00\a.file", h.Local + @"\Spotify\Browser\Cache\Cache_Data\b", store + @"\LocalCache\Spotify\Data\01\c.file", store + @"\LocalCache\Spotify\Browser\Code Cache\d", store + @"\LocalCache\Spotify\Default\GPUCache\e",
            teams + @"\EBWebView\GrShaderCache\f", teams + @"\EBWebView\WV2Profile_tfw\Cache\g", teams + @"\EBWebView\Default\Cache\h", h.Roaming + @"\discordptb\Cache\i", h.Roaming + @"\discordcanary\Code Cache\j",
            gx + @"\GPUCache\k", gx + @"\_side_profiles\One\Code Cache\l", h.Roaming + @"\Opera Software\Opera Stable\Default\GPUCache\m", h.Low + @"\NVIDIA\DXCache\n.nvph", h.Low + @"\AMD\DxCache\o.parc" };
        string[] stays = { h.Local + @"\Spotify\Storage\00\song.file", h.Local + @"\Spotify\Browser\Network\Cookies", store + @"\LocalState\Spotify\Storage\00\song.file", store + @"\LocalState\Spotify\prefs", store + @"\LocalCache\Spotify\Browser\Local Storage\x", store + @"\LocalCache\Spotify\Local State",
            teams + @"\Logs\x.log", teams + @"\EBWebView\WV2Profile_tfw\Network\Cookies", teams + @"\EBWebView\WV2Profile_tfw\IndexedDB\x", teams + @"\EBWebView\Local State", h.Roaming + @"\discordptb\Local Storage\token", gx + @"\Login Data", gx + @"\_side_profiles\One\Login Data", gx + @"\_side_profiles\One\Network\Cookies", h.Low + @"\NVIDIA\other\x" };
        foreach (string f in goes.Concat(stays)) file(f);
        string[] added = { "Spotify", "Microsoft Teams", "Discord", "Opera", "shaders" };
        Check(!item("Spotify").Clean && !item("Discord").Clean, "cache: Spotify and Discord are only cleaned when ticked by hand");
        foreach (string id in added) clean(id, p => p == "DiscordPTB" || p == "Spotify" || p == "ms-teams");
        Check(File.Exists(goes[0]) && File.Exists(goes[5]) && File.Exists(goes[8]) && !File.Exists(goes[10]), "cache: Spotify, Teams and the test versions of Discord are left alone while open");
        foreach (string id in added) clean(id, nobody);
        Check(!goes.Any(File.Exists), "cache: the new places are emptied: " + string.Join(", ", goes.Where(File.Exists)));
        Check(stays.All(File.Exists), "cache: downloaded songs, logins and settings are still there: " + string.Join(", ", stays.Where(f => !File.Exists(f))));
    }

    /// Made-up drivers and installers; nothing of this PC is touched.
    static void DriverTests()
    {
        string root = Path.Combine(dir, "drivers"), away = Path.Combine(dir, "driversaway"), infs = Path.Combine(root, "INF"), store = Path.Combine(root, "Store");
        DateTime limit = DateTime.UtcNow.AddDays(-7), old = DateTime.UtcNow.AddDays(-20);
        Directory.CreateDirectory(infs);
        Action<int, string, string, string, string> inf = (n, cls, maker, date, ver) =>
        {
            File.WriteAllText(Path.Combine(infs, "oem" + n + ".inf"), "; made up\r\n[Version]\r\nSignature = \"$Windows NT$\"\r\nProvider    = %MAKER%\r\nClassGUID   = " + cls + "\r\nClass = Display\r\nDriverVer   = " + date + ", " + ver + " ; note\r\n[Manufacturer]\r\nDriverVer = 01/01/2099, 9.9.9.9\r\n[Strings]\r\nMAKER = \"" + maker + "\"\r\n", n % 2 == 0 ? System.Text.Encoding.Unicode : System.Text.Encoding.Default);
            Directory.CreateDirectory(Path.Combine(store, "oem" + n)); File.WriteAllBytes(Path.Combine(store, "oem" + n, "x.dll"), new byte[1 << 20]);
        };
        string display = "{4D36E968-E325-11CE-BFC1-08002BE10318}", sound = "{4d36e96c-e325-11ce-bfc1-08002be10318}", amd = "Advanced Micro Devices, Inc.";
        inf(1, display, "NVIDIA", "11/28/2026", "32.0.16.2147"); // in use
        inf(2, display, "NVIDIA", "08/01/2026", "32.0.16.1062"); // old
        inf(3, display, "NVIDIA", "12/20/2026", "32.0.16.3000"); // newer: maybe waiting, or the user went back on purpose
        inf(4, display, amd, "06/25/2024", "32.0.11024.2");      // in use
        inf(5, display, amd, "01/10/2024", "31.0.24002.92");     // old
        inf(6, display, "Intel Corporation", "01/10/2020", "27.20.100.1"); // no Intel graphics in use to compare with
        inf(7, sound, "NVIDIA", "01/10/2020", "1.0.0.1");        // not graphics
        inf(8, display, "NVIDIA", "broken", "x");
        File.WriteAllText(Path.Combine(infs, "nv_other.inf"), File.ReadAllText(Path.Combine(infs, "oem2.inf")));
        List<string> removed = new List<string>();
        Drivers.Place at = new Drivers.Place { Drive = root + "\\", Data = Path.Combine(root, "ProgramData"), Infs = infs, Used = () => new[] { "OEM1.inf", "oem4.inf" }, Store = p => Path.Combine(store, Path.GetFileNameWithoutExtension(p)), Remove = p => { if (p == "oem5.inf") throw new System.ComponentModel.Win32Exception(5); removed.Add(p); } };

        string ota = Path.Combine(at.Data, @"NVIDIA Corporation\NVIDIA App\UpdateFramework\ota-artifacts"), a = new string('a', 32), b = new string('b', 32), c = new string('c', 32), d = new string('d', 32);
        Action<string, bool> file = (p, aged) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, new byte[1 << 20]);
            if (!aged) return;
            File.SetCreationTimeUtc(p, old); File.SetLastWriteTimeUtc(p, old);
            for (string up = Path.GetDirectoryName(p); up.Length > root.Length; up = Path.GetDirectoryName(up)) Directory.SetCreationTimeUtc(up, old);
        };
        string[] go = { ota + @"\grd\" + a + @"\621.47-desktop.exe", ota + @"\grd\post-processing\" + a + @"\Display.Driver\x.dll", ota + @"\crd\" + a + @"\610.62-studio.exe", at.Data + @"\NVIDIA Corporation\Downloader\" + new string('e', 32) + @"\610.62-desktop.exe", root + @"\NVIDIA\DisplayDriver\610.62\Win11\setup.exe", root + @"\AMD\WHQL-AMD-Software-Adrenalin-Edition-1\Packages\Drivers\Display\WT6A_INF\u1.inf" };
        string[] stay = { ota + @"\grd\" + b + @"\630.10-desktop.exe", ota + @"\grd\post-processing\" + b + @"\Display.Driver\x.dll", ota + @"\nvapp\" + a + @"\NvidiaAppSetup.exe", root + @"\AMD\Chipset_Software\c.exe", root + @"\NVIDIA\DisplayDriver\630.10\setup.exe", root + @"\NVIDIA\mine.txt", at.Data + @"\NVIDIA Corporation\Downloader\latest\z.exe" };
        foreach (string f in go.Concat(stay)) file(f, true);
        File.Copy(Path.Combine(infs, "oem4.inf"), go[5], true); File.SetCreationTimeUtc(go[5], old); File.SetLastWriteTimeUtc(go[5], old);
        File.SetAttributes(go[4], FileAttributes.ReadOnly);
        string fresh = ota + @"\grd\" + c + @"\600.00-desktop.exe", linked = ota + @"\grd\" + d, precious = away + @"\precious.txt";
        file(fresh, false);
        Directory.CreateDirectory(away); File.WriteAllText(precious, "x");
        Action<string> link = l => { using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c mklink /J \"" + l + "\" \"" + away + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })) p.WaitForExit(); };
        link(linked);

        Drivers.State s = Drivers.Look(at, limit);
        Check(string.Join(", ", s.Old.Select(o => o.Name).OrderBy(o => o)) == "AMD 31.0.24002.92, NVIDIA 610.62", "drivers: old means unused and older than the one in use: " + string.Join(", ", s.Old.Select(o => o.Name)));
        Check(s.Old.Sum(o => o.Bytes) == 2 << 20 && s.Files == ((long)go.Length - 1 << 20) + new FileInfo(go[5]).Length, "drivers: measures old drivers and used installers: " + (s.Files >> 20) + " MB");
        Drivers.Clean(at, limit, true, false);
        Check(go.All(f => !File.Exists(f)) && !Directory.Exists(Path.GetDirectoryName(go[0])) && removed.Count == 0, "drivers: used installers go, installed drivers are not touched");
        Check(stay.All(File.Exists) && File.Exists(fresh) && File.Exists(precious), "drivers: waiting downloads, this week's files, chipset files and NVIDIA App's own update stay: " + string.Join(", ", stay.Where(f => !File.Exists(f))));
        int code = 0;
        try { Drivers.Clean(at, limit, false, true); } catch (System.ComponentModel.Win32Exception e) { code = e.NativeErrorCode; }
        Check(removed.SequenceEqual(new[] { "oem2.inf" }) && code == 5, "drivers: one that Windows refuses is reported, and the others still go");
        at.Used = () => new string[0]; removed.Clear();
        Drivers.Clean(at, limit, true, true);
        Check(removed.Count == 0 && stay.All(File.Exists), "drivers: without a driver in use nothing counts as old");

        // A link that appears after the check, while the administrator's side is already deleting.
        string trap = Path.Combine(root, "trap");
        file(trap + @"\own.bin", true); link(trap + @"\out");
        Check(File.Exists(trap + @"\out\precious.txt"), "drivers: the test link works");
        Drivers.Empty(trap, trap);
        Check(File.Exists(precious) && !Directory.Exists(trap), "drivers: a link is removed, and what it leads to stays");
        Directory.Delete(linked);

        Job sent = null;
        new Engine(NewJournal()) { Elevate = j => { sent = j; return Engine.BitFinished; } }.CleanDrivers(true, false);
        Check(sent.DriverFiles && !sent.OldDrivers && !sent.EmptyCache && !sent.RestorePoint && sent.Ids.Count == 0, "drivers: asks for nothing else");

        DriverCases();

        // This PC, looked at only.
        Drivers.Place mine = Drivers.Place.Mine();
        Console.WriteLine("      this PC: a graphics driver waits for a restart: " + mine.Waiting());
        List<Drivers.Package> real = Drivers.Packages(mine);
        Check(real.Any(p => p.Used), "drivers: finds the graphics driver in use on this PC: " + string.Join(", ", real.Select(p => p.Name + (p.Used ? " (in use)" : ""))));
        Check(real.All(p => mine.Store(Path.Combine(mine.Infs, p.Inf)) != null), "drivers: finds where Windows keeps them");
        s = Drivers.Look();
        Console.WriteLine("      this PC: installers " + (s.Files >> 20) + " MB, old drivers " + s.Old.Count);
    }

    /// PCs with several graphics cards or a driver that is not finished, and installers that were never used. All made up.
    static void DriverCases()
    {
        string root = Path.Combine(dir, "drivercases"), infs = Path.Combine(root, "INF"), nv = "NVIDIA", amd = "Advanced Micro Devices, Inc.", intel = "Intel Corporation";
        Directory.CreateDirectory(infs);
        DateTime old = DateTime.UtcNow.AddDays(-20), limit = DateTime.UtcNow.AddDays(-7);
        Func<string, string, string, string> text = (maker, date, ver) => "[Version]\r\nProvider=%P%\r\nClassGuid={4d36e968-e325-11ce-bfc1-08002be10318}\r\nDriverVer=" + date + "," + ver + "\r\n[Strings]\r\nP=\"" + maker + "\"\r\n";
        string[] used = new string[0];
        List<string> removed = new List<string>();
        bool waiting = false;
        Drivers.Place at = new Drivers.Place { Drive = root + "\\", Data = Path.Combine(root, "ProgramData"), Infs = infs, Used = () => used, Store = p => null, Remove = p => removed.Add(p), Waiting = () => waiting };
        // Each driver is "maker|date|version", with a * when a card uses it. Returns the versions that count as old.
        Func<string[], string> oldOnes = list =>
        {
            foreach (string f in Directory.GetFiles(infs)) File.Delete(f);
            for (int i = 0; i < list.Length; i++) { string[] d = list[i].TrimEnd('*').Split('|'); File.WriteAllText(Path.Combine(infs, "oem" + i + ".inf"), text(d[0], d[1], d[2])); }
            used = Enumerable.Range(0, list.Length).Where(i => list[i].EndsWith("*")).Select(i => "oem" + i + ".inf").ToArray();
            return string.Join(" ", Drivers.Look(at, limit).Old.Select(o => o.Version.ToString()).OrderBy(o => o));
        };
        Check(oldOnes(new[] { nv + "|11/28/2026|32.0.16.2147*", intel + "|01/10/2024|31.0.101.5085*", nv + "|08/01/2026|32.0.16.1062", intel + "|01/10/2023|31.0.101.4091" }) == "31.0.101.4091 32.0.16.1062", "drivers: a laptop with two graphics chips compares each maker with itself");
        Check(oldOnes(new[] { amd + "|06/25/2026|32.0.21043.1000*", amd + "|06/25/2024|31.0.21024.2*", amd + "|03/01/2025|32.0.12000.5", amd + "|01/10/2023|31.0.12000.5" }) == "31.0.12000.5", "drivers: with two AMD chips, a driver between the two in use stays");
        Check(oldOnes(new[] { nv + "|08/01/2026|32.0.16.1062*", nv + "|11/28/2026|32.0.16.2147" }) == "", "drivers: after going back on purpose, the newer driver stays");
        Check(oldOnes(new[] { nv + "|01/01/2024|32.0.16.1062*", nv + "|08/01/2026|31.0.15.5222" }) == "", "drivers: a lower number with a newer date is not old");
        Check(oldOnes(new[] { "Virtual Screens Ltd|11/28/2026|2.0.0.0*", "Virtual Screens Ltd|01/10/2020|1.0.0.0" }) == "", "drivers: virtual screens and other makers' drivers are left alone");

        // NVIDIA's own number, over the years.
        foreach (string pair in new[] { "9.18.13.4788=347.88", "27.21.14.5671=456.71", "30.0.14.7212=472.12", "31.0.15.5222=552.22", "32.0.15.6094=560.94", "32.0.16.8=600.08", "32.0.16.2147=621.47", "32.0.17.0=700.00" })
            Check(new Drivers.Package { Provider = nv, Version = new Version(pair.Split('=')[0]) }.Name == "NVIDIA " + pair.Split('=')[1], "drivers: NVIDIA's number for " + pair);

        // Installers that were unpacked but never used, or that do not tell what they are.
        oldOnes(new[] { amd + "|06/25/2024|32.0.11024.2*", nv + "|11/28/2026|32.0.16.2147*", nv + "|08/01/2026|32.0.16.1062" });
        Action<string, string> file = (p, content) =>
        {
            p = Path.Combine(root, p);
            Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, content);
            File.SetCreationTimeUtc(p, old); File.SetLastWriteTimeUtc(p, old);
            for (string up = Path.GetDirectoryName(p); up.Length > root.Length; up = Path.GetDirectoryName(up)) Directory.SetCreationTimeUtc(up, old);
        };
        string display = @"\Packages\Drivers\Display\WT6A_INF\", grd = @"ProgramData\NVIDIA Corporation\NVIDIA App\UpdateFramework\ota-artifacts\grd\post-processing\", e = new string('e', 32), f0 = new string('f', 32), n0 = new string('0', 32);
        string[] go = { @"AMD\AMD-Software-Installer" + display + "u1.inf", grd + e + @"\Display.Driver\nv_dispi.inf" };
        string[] stay = { @"AMD\WHQL-AMD-Software-Adrenalin-Edition-26.1.1" + display + "u2.inf", @"AMD\AMD-Software-Unknown\setup.exe", grd + f0 + @"\Display.Driver\nv_dispi.inf", @"ProgramData\NVIDIA Corporation\Downloader\" + n0 + @"\setup.exe" };
        file(go[0], text(amd, "06/25/2024", "32.0.11024.2")); file(go[1], text(nv, "08/01/2026", "32.0.16.1062"));
        file(stay[0], text(amd, "06/25/2026", "32.0.21043.1000")); file(stay[1], "x"); file(stay[2], text(nv, "12/20/2026", "32.0.16.3010")); file(stay[3], "x");

        waiting = true;
        Drivers.State s = Drivers.Look(at, limit);
        int code = 0;
        try { Drivers.Clean(at, limit, true, true); } catch (System.ComponentModel.Win32Exception x) { code = x.NativeErrorCode; }
        Check(s.Restart && s.Files == 0 && s.Old.Count == 0 && code == 3010 && removed.Count == 0 && go.All(f => File.Exists(Path.Combine(root, f))), "drivers: nothing goes while a driver waits for a restart");
        waiting = false;
        Drivers.Clean(at, limit, true, true);
        Check(go.All(f => !File.Exists(Path.Combine(root, f))) && removed.SequenceEqual(new[] { "oem2.inf" }), "drivers: installers of an installed or older version go, judged by the driver inside");
        Check(stay.All(f => File.Exists(Path.Combine(root, f))), "drivers: installers that were never used, or do not tell their version, stay: " + string.Join(", ", stay.Where(f => !File.Exists(Path.Combine(root, f)))));

        Check(Engine.WindowsError(new System.ComponentModel.Win32Exception(unchecked((int)0xE000023D))) == 573 && Drivers.Why(573).Contains("still uses") && Drivers.Why(3010).Contains("restart") && Drivers.Why(5) == "Windows error 5", "drivers: Windows' refusals are explained in words");
    }

    /// The real scan, looked at only.
    static List<Check> Judged(Action<SetupCheck.Facts> change)
    {
        SetupCheck.Facts f = new SetupCheck.Facts { SecureBoot = true, Tpm2 = true, Troubles = new List<SetupCheck.Trouble>(), BadDrives = new List<string>(), FreeGb = 200, UpDays = 1.5 };
        f.Cards.AddRange(new[] { "NVIDIA GeForce RTX 4070", "AMD Radeon(TM) Graphics" });
        f.Screens.Add("NVIDIA GeForce RTX 4070");
        f.Sticks.AddRange(new[] { 16, 16 });
        change(f);
        return SetupCheck.Judge(f);
    }

    static void SetupCheckTests()
    {
        List<Check> good = Judged(f => { });
        Check(good.Count == 6 && good.All(c => c.Fine && !c.Attention), "PC check: a good PC has nothing to look at: " + string.Join(", ", good.Where(c => !c.Fine).Select(c => c.Id)));
        // Only this one, listed first.
        Func<string, Action<SetupCheck.Facts>, Check> only = (id, change) => { List<Check> l = Judged(change); return l.Count(c => !c.Fine) == 1 && l[0].Id == id ? l[0] : null; };
        Check c1 = only("check-secure-boot", f => f.SecureBoot = false), c2 = only("check-secure-boot", f => f.Tpm2 = false);
        Check(c1 != null && c1.Fact == "Secure Boot off, TPM 2.0 on" && c2 != null && c2.Fact == "Secure Boot on, TPM 2.0 off", "PC check: Secure Boot and TPM");
        Check m = only("check-monitor", f => { f.Screens.Clear(); f.Screens.AddRange(new[] { "NVIDIA GeForce RTX 4070", "AMD Radeon(TM) Graphics", "Parsec Virtual Display Adapter" }); });
        Check(m != null && m.Fact.EndsWith("1 of 2"), "PC check: a monitor on the motherboard is seen, virtual ones are not counted");
        Func<Action<SetupCheck.Facts>, string, bool> gone = (change, id) => Judged(change).All(c => c.Id != id);
        Check(gone(f => { f.Laptop = true; f.Screens[0] = "AMD Radeon(TM) Graphics"; }, "check-monitor") && gone(f => f.Cards.RemoveAt(1), "check-monitor") && gone(f => f.Screens.Clear(), "check-monitor"), "PC check: nothing about cables on laptops, with one kind of graphics, or without a screen");
        Check(only("check-memory", f => f.Sticks.RemoveAt(0)) != null && gone(f => f.Sticks.Clear(), "check-memory"), "PC check: a single memory stick");

        DateTime t = new DateTime(2026, 5, 1, 20, 0, 0);
        SetupCheck.Trouble blue = SetupCheck.Of(41, t, new object[] { 0xCEu, 1UL }), off = SetupCheck.Of(41, t, new object[] { 0u, 0UL }), gpu = SetupCheck.Of(153, t, new object[] { @"\Device\Video3", "Reset TDR occurred on GPUID:100" });
        Check(blue.Kind == SetupCheck.Kind.BlueScreen && blue.Code == 0xCE && off.Kind == SetupCheck.Kind.PowerLoss && gpu.Kind == SetupCheck.Kind.Graphics && SetupCheck.Of(4101, t, new object[0]).Kind == SetupCheck.Kind.Graphics && SetupCheck.Of(153, t, new object[] { "Error occurred on GPUID: 100" }) == null, "PC check: Windows' crash records are told apart");
        Func<int, SetupCheck.Trouble> hang = s => new SetupCheck.Trouble { Kind = SetupCheck.Kind.Graphics, When = t.AddSeconds(s) };
        Check(SetupCheck.Together(new[] { hang(600), hang(0), hang(20), off }).Count == 3, "PC check: several records of one graphics hang count once");
        Check crash = only("check-crashes", f => f.Troubles.AddRange(new[] { blue, off }));
        Check(crash != null && crash.Fact == "last 30 days: blue screens: 1 (0xCE), sudden shutdowns: 1", "PC check: blue screens with their code");
        Check(Judged(f => f.Troubles.Add(off)).All(c => c.Fine) && only("check-crashes", f => f.Troubles.AddRange(new[] { off, off })) != null && only("check-crashes", f => f.Troubles.Add(gpu)) != null && gone(f => f.Troubles = null, "check-crashes"), "PC check: one power cut is no alarm, two are");

        Check bad = only("check-drives", f => f.BadDrives.Add("Old Disk"));
        Check(bad != null && bad.Text.ToString().Contains("Old Disk") && only("check-drives", f => f.FreeGb = 19.9) != null && SetupCheck.Broken(1) && SetupCheck.Broken(2) && !SetupCheck.Broken(0) && !SetupCheck.Broken(5), "PC check: worn drives and little space");
        Check(gone(f => { f.FreeGb = null; f.BadDrives = null; }, "check-drives") && !Judged(f => f.BadDrives = null).Single(c => c.Id == "check-drives").Text.ToString().Contains("no problem"), "PC check: never calls a drive healthy without knowing");
        Check(only("check-restart", f => f.UpDays = 14.2) != null, "PC check: two weeks without a restart");
        Check(SetupCheck.Judge(new SetupCheck.Facts()).Count == 0, "PC check: what cannot be read is left out");

        Scan s1 = new Scan { Checks = Judged(f => f.SecureBoot = false) };
        string report = Report.Of(s1, new List<History.Entry>());
        Check(report.Contains("[!] check-secure-boot: Secure Boot off, TPM 2.0 on") && report.Contains("[ok] check-memory: 16 + 16 GB"), "report: has the PC check");
    }

    static async Task SetupPageTests(string shots)
    {
        List<Check> checks = Judged(f => { f.SecureBoot = false; f.Sticks.RemoveAt(0); });
        Engine e = NewEngine();
        Txt.Italian = false;
        MainWindow m = new MainWindow(e, () => new Scan { Checks = checks });
        m.Window.ShowActivated = false; m.Window.ShowInTaskbar = false; m.Window.WindowStartupLocation = WindowStartupLocation.Manual; m.Window.Left = -5000; m.Window.Top = 0;
        string went = null; m.OpenPage = p => went = p;
        m.Window.Show();
        await m.Refresh();
        Open(m, "check");
        ContentControl page = (ContentControl)m.Window.FindName("Page");
        Check(Words(page).Any(w => w.StartsWith("Worth a look: 2.")) && Words(page).Contains("Secure Boot is off") && Words((DependencyObject)m.Window.FindName("Nav")).Contains("2"), "window: PC check counts what needs a look");
        Click(All<Button>(page).First(b => (string)b.Tag == "more"));
        m.Window.UpdateLayout();
        Click(All<Button>(page).Single(b => (string)b.Tag == "source"));
        Check(went != null && went.StartsWith("https://support.activision.com/"), "window: PC check opens its source");
        Shot(m.Window, Path.Combine(shots, "check-attention.png"), 1100);
        Check(!((Button)m.Window.FindName("Apply")).IsVisible, "layout: no Apply button on PC check");
        ((TextBox)m.Window.FindName("Search")).Text = "tpm";
        m.Window.UpdateLayout();
        Check(Words(page).Contains("Secure Boot and TPM 2.0"), "window: the search finds the PC check");
        checks = Judged(f => { });
        await m.Refresh();
        Open(m, "check");
        Check(Words(page).Any(w => w.StartsWith("Nothing needs your attention.")), "window: PC check says when all is well");
        m.Window.Close();
    }

    static async Task Shots(string shots, bool it)
    {
        Journal real = NewJournal();
        Txt.Italian = it;
        MainWindow r = new MainWindow(new Engine(real) { Elevate = j => Engine.Cancelled }, () => Scan.ThisPc(real));
        r.Window.ShowActivated = false; r.Window.ShowInTaskbar = false; r.Window.WindowStartupLocation = WindowStartupLocation.Manual; r.Window.Left = -5000; r.Window.Top = 0;
        r.Window.Show();
        await r.Refresh();
        string name = Path.Combine(shots, it ? "window-it" : "window-en");
        ContentControl page = (ContentControl)r.Window.FindName("Page");
        Shot(r.Window, name + ".png", 840);
        Check(Words(page).Any(w => w.StartsWith("Windows 11")), "window: hardware shown");
        Click(All<RadioButton>(page).ElementAt(2));
        Shot(r.Window, name + "-ultra.png", 840);
        Open(r, it ? "Lighter" : "Fps");
        Shot(r.Window, name + "-section.png", 840);
        Check(!Words(page).Any(w => w.StartsWith("Windows 11")), "window: the menu switches page");
        foreach (Button b in All<Button>(page).Where(b => (string)b.Tag == "more").Take(2).ToList()) Click(b);
        Shot(r.Window, name + "-more.png", 840);
        Open(r, it ? "Startup" : "guides");
        if (!it) Click(All<Button>(page).First(b => (string)b.Tag == "more"));
        r.Window.Width = r.Window.MinWidth;
        Shot(r.Window, name + "-small.png", 600);
        Open(r, "home");
        Shot(r.Window, name + "-small-home.png", 600);
        r.Window.Width = 1220;
        ((TextBox)r.Window.FindName("Search")).Text = "mouse";
        Shot(r.Window, name + "-search.png", 840);
        if (it) { Open(r, "Privacy"); foreach (Button b in All<Button>(page).Where(b => (string)b.Tag == "more").Skip(3).Take(2).ToList()) Click(b); Shot(r.Window, name + "-privacy.png", 1500); }
        // The real memory and apps of this PC, looked at only.
        r.CloseApps = (a, b) => { throw new InvalidOperationException("tests close nothing"); };
        r.CleanCache = (a, b) => { throw new InvalidOperationException("tests delete nothing"); };
        r.EmptyMemory = () => Engine.Cancelled;
        r.CleanDrivers = (a, b) => Engine.Cancelled;
        Open(r, "cache");
        await Until(() => All<Button>(page).Any(b => (string)b.Tag == "sweep"));
        await Until(() => !Words(page).Contains(Txt.T("Measuring...", "Misurazione...")));
        Shot(r.Window, name + "-cache.png", 1250);
        Check(Words(page).Any(w => w.EndsWith(" MB") || w.EndsWith(" GB")), "window: cache cleaner measures this PC");
        Open(r, "ram");
        await Until(() => All<Button>(page).Any(b => (string)b.Tag == "clean"));
        Shot(r.Window, name + "-ram.png", 1100);
        Check(Words(page).Any(w => w.Contains(" GB")), "window: RAM cleaner reads this PC");
        Open(r, "check");
        Shot(r.Window, name + "-check.png", 1000);
        Open(r, "profiles");
        Click(All<Button>(page).Single(b => (string)b.Tag == "titus"));
        Shot(r.Window, name + "-titus.png", 840);
        Check(((FrameworkElement)r.Window.FindName("Footer")).ActualHeight > 100, "window: the bar is whole again after coming from a tool");
        Open(r, "profiles");
        Shot(r.Window, name + "-profiles.png", 840);
        r.Window.Close();
    }

    public static int Start(string[] args)
    {
        // Each part has its own scratch key and folder, so parts can run at the same time.
        string part = args[1];
        Scratch = @"Software\PCOptimizerTest-" + part;
        dir = Path.Combine(args[0], "journals-" + part);
        Registry.CurrentUser.DeleteSubKeyTree(Scratch, false);
        try
        {
            Txt.Italian = false;
            Motion.Windows = () => false; // whatever this PC is set to
            NothingReal(args[0]);
            if (part == "engine") { EngineTests(); FailureTests(); UnpluggedTests(); PlanTests(); PowerModeTests(); NewTweakTests(); ToolTests(); TokenTests(); StartupTests(); PointTests(); GameTests(); TaskTests(); LauncherTests(); OtherPcTests(); SetupCheckTests(); OneDriveTests(); MisuseTests(); }
            else if (part == "scan") RealScan();
            else if (part == "ram") RamTests();
            else if (part == "bench") { BenchmarkTests(); BenchmarkHardwareTests(); }
            else if (part == "dns") { DnsTests(); DnsSetTests(); LanguageTests(); }
            else if (part == "cache") { CacheTests(); CacheSafetyTests(); DriverTests(); }
            else
            {
                Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Startup += async (s, e) => { try { if (part == "window") { await ButtonTests(args[0]); await SetupPageTests(args[0]); await LayoutTests(args[0]); } else if (part == "bench-page") { await BenchmarkPageTests(args[0]); await BenchmarkJoinTests(); } else if (part == "motion") await MotionTests(args[0]); else if (part == "dns-page") { await DnsPageTests(args[0]); await DnsJoinTests(args[0]); } else await Shots(args[0], part == "shots-it"); } catch (Exception x) { Check(false, x.ToString()); } app.Shutdown(); };
                app.Run();
            }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(Scratch, false); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        Check(reached == null, "nothing real was reached: no server, no measurement, no administrator prompt" + (reached == null ? "" : ", but: " + reached));
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }
}

/// A stand-in for somebody's app: closes normally, only hides, or asks something first.
static class Helper
{
    public static int Run(string kind)
    {
        // A measurement in the middle of its work: it holds its file until it is ended.
        if (kind == "drive")
        {
            using (new Benchmark.DriveFile(Environment.CurrentDirectory, 1, 8000)) { Console.WriteLine("ready"); System.Threading.Thread.Sleep(40000); }
            return 3;
        }
        if (kind == "links") return (File.Exists(@"link\x.txt") ? 1 : 0) + (Program.TrustedLinksOnly() && !File.Exists(@"link\x.txt") ? 2 : 0) + (File.Exists(@"own\x.txt") ? 4 : 0);
        // Never left behind, whatever happens to the test.
        System.Threading.Timer end = new System.Threading.Timer(x => Environment.Exit(3), null, 40000, 0);
        Application app = new Application { ShutdownMode = kind == "hides" ? ShutdownMode.OnExplicitShutdown : ShutdownMode.OnLastWindowClose };
        Window w = new Window { Title = "PCO test " + kind, Width = 200, Height = 100, WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Top = 0, ShowActivated = false };
        w.Closing += (s, e) => { if (kind == "asks") e.Cancel = true; };
        // Windows then gives it a hidden owner, as many old programs have.
        if (kind == "owned") w.ShowInTaskbar = false;
        if (kind == "returns") app.Exit += (s, e) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, "helper normal") { UseShellExecute = false });
        if (kind == "family") System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, "helper hidden") { UseShellExecute = false });
        if (kind == "hidden") app.ShutdownMode = ShutdownMode.OnExplicitShutdown; else w.Show();
        app.Run();
        GC.KeepAlive(end);
        return 0;
    }
}

/// Mentions nothing else before the protection is on, like the start of the app itself.
class TestStart
{
    [STAThread]
    static int Main(string[] args)
    {
        // The build puts unusable copies of Windows libraries next to this program: loading one would break the tests.
        if (args.Length < 3) Program.SystemLibrariesOnly();
        if (args.Length == 2 && args[0] == "helper") return Helper.Run(args[1]);
        // A test must never do administrator work, not even when a prompt was approved by mistake.
        if (args.Length > 0 && args[0] == "--elevated") return 1;
        return Go(args);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static int Go(string[] args) { return Tests.Start(args); }
}
