// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
// Runs the engine and the real window against scratch data. It never applies a real tweak.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using PCOptimizer;

static class Tests
{
    static string Scratch;
    static int failed, passed;
    static string dir;

    static void Check(bool ok, string what) { if (ok) passed++; else failed++; Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); }
    static Journal NewJournal() { return new Journal(Path.Combine(dir, Guid.NewGuid().ToString("N"))); }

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
        Engine e = new Engine(NewJournal());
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
        e = new Engine(NewJournal()) { Elevate = j => Engine.Cancelled };
        r = e.Apply(new List<Tweak> { a, adm }, true);
        Check(r.Cancelled && Get("A") == null && Get("ADM") == null && !e.Journal.Has("a") && !e.Journal.Has("adm"), "declined administrator prompt changes nothing");

        // The elevated side, run in-process against the same scratch tweak.
        List<Tweak> known = new List<Tweak> { a, adm };
        e = new Engine(NewJournal());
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
        Engine e2 = new Engine(NewJournal());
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
        Engine e3 = new Engine(NewJournal());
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
        File.WriteAllText(file, "{broken");
        Check(new Settings(file).Level == Level.Basic, "settings: a damaged file starts fresh");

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
        e = new Engine(NewJournal());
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

    static void FailureTests()
    {
        RegTweak adm = Reg("adm", "ADM", 1, true), a = Reg("a", "A", 1, false);
        foreach (int code in new[] { -1, 1, unchecked((int)0xE0434352) })
        {
            Put("ADM", 7, RegistryValueKind.DWord);
            Engine k = new Engine(NewJournal());
            k.Elevate = j => { adm.Apply(); return Engine.ExitFlags(code); };
            RunReport x = k.Apply(new List<Tweak> { adm }, false);
            Check(k.Journal.Has("adm") && !x.Cancelled && !x.RestoreRecent && !x.RestoreFailed, "a killed or crashed administrator part keeps the undo data: " + code);
        }
        Put("ADM", 7, RegistryValueKind.DWord);
        Engine e = new Engine(NewJournal());
        e.Elevate = j => Engine.ExitFlags(-1);
        Check(e.Apply(new List<Tweak> { adm }, true).RestoreFailed, "a killed administrator part is not trusted to have made a restore point");
        e.Elevate = j => { adm.Apply(); throw new Exception("lost"); };
        bool thrown = false;
        try { e.Apply(new List<Tweak> { adm }, false); } catch (Exception) { thrown = true; }
        Check(thrown && e.Journal.Has("adm"), "an error after a change keeps the undo data");

        RegTweak older = Reg("grow", "G1", 1, false), newer = Reg("grow", "G1", 1, false);
        newer.Values.Add(new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "G2", Target = 1 });
        Put("G1", 7, RegistryValueKind.DWord); Put("G2", 8, RegistryValueKind.DWord);
        e = new Engine(NewJournal());
        e.Apply(new List<Tweak> { older }, false); e.Apply(new List<Tweak> { newer }, false);
        e.Undo(new List<Tweak> { newer });
        Check((int)Get("G1") == 7 && (int)Get("G2") == 8, "a value added by a newer version is restored too");

        foreach (string bad in new[] { "", "{broken", "{\"Id\":\"a\",\"Values\":{}}" })
        {
            Put("A", 7, RegistryValueKind.DWord);
            e = new Engine(NewJournal());
            e.Apply(new List<Tweak> { a }, false);
            File.WriteAllText(Directory.GetFiles(e.Journal.Dir, "*.json").Single(), bad);
            Check(e.Undo(new List<Tweak> { a }).Count(Outcome.Failed) == 1 && !e.Journal.Has("a"), "a damaged undo file is reported once: " + bad);
        }

        RegValue s = new RegValue { Hive = RegistryHive.CurrentUser, Path = Scratch, Name = "DX", Kind = RegistryValueKind.String };
        TokenTweak v = new TokenTweak { Id = "v", Store = s, Token = "V", Target = "1", Title = new Txt("v", "v") };
        Put("DX", "V=abc;", RegistryValueKind.String);
        e = new Engine(NewJournal());
        e.Apply(new List<Tweak> { v }, false);
        Check((string)Get("DX") == "V=abc;", "a value that undo could not restore is left alone");
        Put("S", "1", RegistryValueKind.String);
        Check(!Reg("s", "S", 1, false).IsOn(), "text is not a number");
        Check(!new RegTweak { Id = "none", Title = new Txt("n", "n") }.IsOn(), "a setting with nothing to change is not active");

        e = new Engine(NewJournal());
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
        RunReport odd = new Engine(NewJournal()).Apply(new List<Tweak> { kind }, false);
        Check(odd.Count(Outcome.Failed) == 1 && (string)Get("KIND") == "text", "a value of another type is refused, not overwritten");
        bool refused = false;
        try { kind.Restore(new Dictionary<string, string> { { kind.Values[0].Key, "String:x" } }); } catch (InvalidDataException) { refused = true; }
        Check(refused && (string)Get("KIND") == "text", "an edited undo file cannot store another type");

        int calls = 0;
        RegTweak t = Reg("after", "AFTER", 1, false); t.After = () => calls++;
        Engine e = new Engine(NewJournal());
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
        Engine e = new Engine(NewJournal());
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
        Engine e = new Engine(NewJournal());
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
        List<string> ids = all.Select(t => t.Id).Concat(s.Guides.Select(g => g.Id)).ToList();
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
        using (DrawingContext c = v.RenderOpen()) { Rect r = new Rect(0, 0, root.ActualWidth, root.ActualHeight); c.DrawRectangle(w.Background, null, r); c.DrawRectangle(new VisualBrush(root), null, r); }
        b.Render(v);
        PngBitmapEncoder p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(b));
        using (FileStream f = File.Create(file)) p.Save(f);
    }

    static async Task Until(Func<bool> done) { for (int i = 0; i < 200 && !done(); i++) await Task.Delay(50); }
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
        Engine e = new Engine(NewJournal());
        List<Tweak> tweaks = new List<Tweak> { Reg("one", "W1", 1, false), Reg("two", "W2", 1, false), Reg("mid", "W4", 1, false), Reg("extra", "W5", 1, false), Reg("adv", "W3", 1, true) };
        tweaks[2].Level = Level.Advanced; tweaks[2].Section = Section.Input; tweaks[3].Level = Level.Extra;
        e.Elevate = j => Engine.Execute(new Job { Ids = j.Ids, Undo = j.Undo, JournalDir = j.JournalDir }, tweaks);
        Txt.Italian = false;
        string remembered = Path.Combine(dir, "window.json");
        MainWindow m = new MainWindow(e, () => Scan.Of(tweaks, e.Journal), new Settings(remembered));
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
        Check(nav.Children.OfType<RadioButton>().Count() == 7, "window: Home, one page per section with content, and the tools");
        Click(cards()[1]);
        Check(chosen() == "one,two,mid" && level() == 1, "window: Advanced adds its settings to Basic");
        Click(cards()[2]);
        Check(chosen() == "one,two,mid,adv" && level() == 2, "window: Ultra adds the rest, never the extras");
        m.Window.UpdateLayout();
        Check(Words(page).Contains("What will change (4)"), "window: Home lists what will change");
        Check(Words(page).Any(w => w.StartsWith("Windows will ask") && w.EndsWith("1 of these starts working after a restart.")), "window: Home says beforehand what Apply will ask for");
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
        answerWith(1); Click(All<Button>(page).Single(b => (string)b.Tag == "reapply"));
        await Until(() => undo.IsEnabled && (int)Get("W2") == 1);
        await Until(() => undo.IsEnabled);
        Check((int)Get("W2") == 1 && Get("W4") == null, "window: Reapply sets only what was lost");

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
        Check(copied != null && copied.Contains("[x] one (app)"), "window: report copied");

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

        string page2 = null; m.OpenPage = x => page2 = x;
        Click((Button)m.Window.FindName("Licence"));
        Check(page2 == MainWindow.LicencePage && ((string)((Button)m.Window.FindName("Licence")).Content).Contains("marchez-z"), "window: shows the copyright and opens the licence");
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
        List<Games.Game> epic = Games.Epic(items);
        Check(epic.Count == 1 && epic[0].Name == "Seven" && epic[0].Exe == alone, "games: Epic, without add-ons and unfinished downloads");
        Check(new[] { "Riot Client", "Riot Vanguard", "Battlestate Games Launcher 15.2", "Ubisoft Connect", "EA app", "Battle.net", "", null }.All(n => !Games.IsGame(n)) && new[] { "VALORANT", "Teamfight Tactics", "RV There Yet?", "Overwatch 2" }.All(Games.IsGame), "games: launchers are not games");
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
            Engine e = new Engine(NewJournal());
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
            Engine e = new Engine(NewJournal());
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
            Engine e = new Engine(NewJournal());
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
        Engine e = new Engine(NewJournal());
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

    /// The real scan, looked at only.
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
        Open(r, "profiles");
        Click(All<Button>(page).Single(b => (string)b.Tag == "titus"));
        Shot(r.Window, name + "-titus.png", 840);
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
            if (part == "engine") { EngineTests(); FailureTests(); UnpluggedTests(); PlanTests(); NewTweakTests(); ToolTests(); TokenTests(); StartupTests(); PointTests(); GameTests(); OtherPcTests(); OneDriveTests(); }
            else if (part == "scan") RealScan();
            else
            {
                Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Startup += async (s, e) => { try { if (part == "window") await ButtonTests(args[0]); else await Shots(args[0], part == "shots-it"); } catch (Exception x) { Check(false, x.ToString()); } app.Shutdown(); };
                app.Run();
            }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(Scratch, false); if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }
}

/// Mentions nothing else before the protection is on, like the start of the app itself.
class TestStart
{
    [STAThread]
    static int Main(string[] args)
    {
        // A test must never do administrator work, not even when a prompt was approved by mistake.
        if (args.Length > 0 && args[0] == "--elevated") return 1;
        // The build puts unusable copies of Windows libraries next to this program: loading one would break the tests.
        if (args.Length < 3) Program.SystemLibrariesOnly();
        return Go(args);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static int Go(string[] args) { return Tests.Start(args); }
}
