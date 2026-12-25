// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace PCOptimizer
{
    /// What the app remembers between runs. Written only when something differs from the last time.
    public class Settings
    {
        public class Data
        {
            public string Language, Level;
            public List<string> Ticked;
            /// RAM cleaner: what the user chose by hand, and what the last cleaning closed, with the moment it did.
            public List<string> RamClose, RamKeep;
            /// The same for the cache cleaner.
            public List<string> CacheClean, CacheKeep;
            public List<Ram.Closed> Closed;
            public long ClosedAt;
            /// The two measurements the benchmark compares.
            public Benchmark.Result BenchBefore, BenchAfter;
            /// Animations in this app. Null: as Windows is set.
            public bool? Motion;
        }
        readonly string file;
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16 << 20 };
        string saved;
        public Data Now = new Data();

        public Settings(string file)
        {
            this.file = file;
            // A damaged or missing file only means starting fresh.
            try { if (File.Exists(file)) Now = Read(File.ReadAllText(file, Encoding.UTF8)); } catch (Exception) { }
            Now.BenchBefore = Fit(Now.BenchBefore);
            Now.BenchAfter = Fit(Now.BenchAfter);
            if (Now.Closed != null) Now.Closed.RemoveAll(c => c == null);
            if (Now.ClosedAt < 0 || Now.ClosedAt > DateTime.MaxValue.Ticks) Now.ClosedAt = 0;
            saved = json.Serialize(Now);
        }

        /// One by one: a value that makes no sense, or that only a newer version knows, must not cost the other choices.
        Data Read(string text)
        {
            Data d = new Data();
            Dictionary<string, object> all = json.DeserializeObject(text) as Dictionary<string, object>;
            object v;
            if (all != null) foreach (FieldInfo f in typeof(Data).GetFields())
                if (all.TryGetValue(f.Name, out v) && v != null) try { f.SetValue(d, json.ConvertToType(v, f.FieldType)); } catch (Exception) { }
            return d;
        }

        /// Only what the benchmark can show, and never more than it would write itself.
        static Benchmark.Result Fit(Benchmark.Result r)
        {
            if (!Benchmark.Usable(r)) return null;
            if (r.Pc != null && r.Pc.Length > 500) r.Pc = null;
            r.Values = Benchmark.All.Where(m => Benchmark.Of(r, m) != null).ToDictionary(m => m.Id, m => Benchmark.Of(r, m));
            return r;
        }

        public Level Level
        {
            get { Level l; return Enum.TryParse(Now.Level, out l) && Enum.IsDefined(typeof(Level), l) ? l : Level.Basic; }
            set { Now.Level = value.ToString(); }
        }

        /// False when it could not be written. Forgetting a preference is not worth an error; a measurement is worth a word.
        public bool Save()
        {
            string s = json.Serialize(Now);
            if (s == saved) return true;
            try { Directory.CreateDirectory(Path.GetDirectoryName(file)); Write(s); saved = s; return true; }
            catch (Exception) { return false; }
        }

        /// Next to the old file first: a power cut in the middle must not cost the choices and measurements already there.
        void Write(string s)
        {
            string next = file + ".new";
            byte[] b = Encoding.UTF8.GetBytes(s);
            using (FileStream f = new FileStream(next, FileMode.Create, FileAccess.Write)) { f.Write(b, 0, b.Length); f.Flush(true); }
            try { if (File.Exists(file)) File.Replace(next, file, null); else File.Move(next, file); }
            catch (Exception) { File.WriteAllText(file, s, Encoding.UTF8); File.Delete(next); }
        }
    }

    /// The history file: one line per apply or undo, then one indented line per setting. Fields are separated by tabs.
    public static class History
    {
        public class Item { public string Outcome, Id, Proof, Error; }
        public class Entry { public DateTime When; public string Action, Note; public List<Item> Items = new List<Item>(); }

        const string Time = "yyyy-MM-dd HH:mm:ss", Stopped = "restore-stopped-";
        static readonly Dictionary<string, Txt> Notes = new Dictionary<string, Txt>
        {
            { "declined", new Txt("You declined the administrator request, so nothing was changed.", "Hai rifiutato la richiesta di amministratore: non è stato modificato nulla.") },
            { "restore-failed", new Txt("Windows could not create a restore point.", "Windows non ha creato il punto di ripristino.") },
            { "restore-skipped", new Txt("No restore point: you chose to apply without it.", "Nessun punto di ripristino: hai scelto di applicare senza.") },
            { "restore-made", new Txt("Windows created a restore point first.", "Prima Windows ha creato un punto di ripristino.") },
            { "restore-recent", new Txt("No new restore point was created: Windows already had one from the last 24 hours.", "Nessun nuovo punto di ripristino creato: Windows ne aveva già uno delle ultime 24 ore.") }
        };

        static string Clean(string s) { return Regex.Replace(s ?? "", @"\s+", " ").Trim(); }

        public static string Write(string action, RunReport rep, Exception error)
        {
            string note = error != null ? "error: " + Clean(error.Message) : rep.Cancelled ? "declined" : rep.RestoreStopped ? Stopped + rep.Problem + "-" + rep.ProblemCode : rep.RestoreFailed ? "restore-failed" : rep.RestoreRecent ? "restore-recent" : rep.RestoreMade ? "restore-made" : rep.RestoreSkipped ? "restore-skipped" : "";
            StringBuilder b = new StringBuilder();
            b.AppendLine(DateTime.Now.ToString(Time, CultureInfo.InvariantCulture) + "\t" + action + "\t" + note);
            if (rep != null) foreach (Result r in rep.Results) b.AppendLine("\t" + r.Outcome + "\t" + Clean(r.Tweak.Id) + "\t" + Clean(r.Proof) + "\t" + Clean(r.Error));
            return b.ToString();
        }

        public static string NoteText(string note)
        {
            Txt t;
            if (note.StartsWith("error: ")) return Txt.T("Error: ", "Errore: ") + note.Substring(7);
            Match stopped = Regex.Match(note, "^" + Stopped + @"([A-Za-z]+)-(\d{1,9})$");
            PointProblem why;
            if (stopped.Success && Enum.TryParse(stopped.Groups[1].Value, out why)) return Txt.T("Nothing was changed. ", "Non è stato modificato nulla. ") + RestorePoints.Explain(why, int.Parse(stopped.Groups[2].Value));
            return Notes.TryGetValue(note, out t) ? t.ToString() : note;
        }

        const string RawValue = @"(not set|non impostato|empty|vuota|-?\d+|Allow|Deny|NotSpecified)";

        /// Registry names and numbers mean nothing to most people: "HiberbootEnabled: 1 → 0" becomes a sentence. Everything else stays as it is.
        public static string Plain(string proof, bool undo)
        {
            if (string.IsNullOrEmpty(proof)) return proof;
            List<Match> parts = proof.Split(new[] { ", " }, StringSplitOptions.None).Select(p => Regex.Match(p, "^[^:]+: " + RawValue + " → " + RawValue + "$")).ToList();
            if (parts.Any(m => !m.Success)) return proof;
            bool own = parts.All(m => Regex.IsMatch(m.Groups[undo ? 2 : 1].Value, "^(not set|non impostato)$"));
            if (undo) return own ? Txt.T("Back to Windows' default.", "Di nuovo il valore predefinito di Windows.") : Txt.T("The earlier value is back.", "Di nuovo il valore precedente.");
            return own ? Txt.T("Changed. Before, Windows used its default.", "Modificata. Prima Windows usava il valore predefinito.") : Txt.T("Changed. The earlier value is saved for Undo.", "Modificata. Il valore precedente è salvato per Ripristina.");
        }

        /// Newest first. Lines that make no sense are skipped.
        public static List<Entry> Read(string file)
        {
            List<Entry> all = new List<Entry>();
            if (!File.Exists(file)) return all;
            foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
            {
                string[] f = line.Split('\t');
                DateTime when;
                if (f.Length >= 5 && f[0] == "" && all.Count > 0) all[all.Count - 1].Items.Add(new Item { Outcome = f[1], Id = f[2], Proof = f[3], Error = f[4] });
                else if (f.Length >= 3 && DateTime.TryParseExact(f[0], Time, CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) all.Add(new Entry { When = when, Action = f[1], Note = f[2] });
            }
            all.Reverse();
            return all;
        }
    }

    /// Settings to share with somebody else. It names tweaks and nothing more, and loading one only ticks boxes.
    public static class Profile
    {
        class Data { public string App; public int Format; public List<string> Settings; }
        const string App = "PC Optimizer";

        /// Chris Titus' "Standard" preset in WinUtil, as far as this app covers it (preset.json, December 2026).
        public static readonly string[] Titus = { "activity-history", "suggested-content", "folder-discovery", "wpbt", "location", "telemetry-service", "advertising-id", "typing-data", "feedback-requests", "app-tracking", "diagnostic-data", "update-sharing", "end-task" };

        /// Games and startup apps belong to one PC and would give away what is installed. The DNS belongs to one network.
        static bool Personal(Tweak t) { return t.Section == Section.Games || t.Section == Section.Startup || t.Id == "dns"; }

        public static List<string> From(Scan scan, List<Tweak> ticked)
        {
            return scan.Rows.Where(r => !Personal(r.Tweak) && (r.On || ticked.Contains(r.Tweak))).Select(r => r.Tweak.Id).ToList();
        }

        public static void Save(string file, List<string> ids)
        {
            File.WriteAllText(file, new JavaScriptSerializer().Serialize(new Data { App = App, Format = 1, Settings = ids }), Encoding.UTF8);
        }

        public static List<string> Load(string file)
        {
            Data d = null;
            if (new FileInfo(file).Length < 65536) try { d = new JavaScriptSerializer().Deserialize<Data>(File.ReadAllText(file, Encoding.UTF8)); } catch (Exception) { }
            if (d == null || d.App != App || d.Settings == null) throw new InvalidDataException(Txt.T("This is not a PC Optimizer profile.", "Questo non è un profilo di PC Optimizer."));
            if (d.Format != 1) throw new InvalidDataException(Txt.T("This profile was made with a newer version of the app.", "Questo profilo è stato creato con una versione più recente dell'app."));
            return d.Settings.Where(s => s != null).Distinct().ToList();
        }
    }

    /// A text a friend can paste into a chat when something does not work. No names, games or startup apps.
    public static class Report
    {
        public static bool Private(string id) { return id.StartsWith("gpu|") || id.StartsWith("startup|") || id == "dns"; }

        public static string Redact(string s)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            s = Redact(s, home, Path.GetFileName(home), Environment.UserName, Environment.MachineName);
            // Windows may write a name in another way (MARIOR~1), and other accounts have a name and a number too.
            s = Regex.Replace(s, @"(?<=[a-z]:\\Users\\)(?!Public\b)[^\\/:*?""<>|\r\n]+", "***", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return Regex.Replace(s, @"S-1-(5-21|12-1)(-\d+)+", "***", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public static string Redact(string s, params string[] names)
        {
            foreach (string name in names)
                if (!string.IsNullOrEmpty(name) && name.Length > 1) s = Regex.Replace(s, Regex.Escape(name), "***", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return s;
        }

        /// What only this network has: an address, or the id of an adapter.
        static string NoAddresses(string s)
        {
            return Regex.Replace(s, @"\{[0-9a-f-]{36}\}|(?<![\w.])\d{1,3}(\.\d{1,3}){3}(?![\w.]*\d)|(?<![\w:])(?=[0-9a-f:]*:[0-9a-f:]*:)[0-9a-f:]{3,}(%\w+)?", "***", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        /// The provider's name and never an address: those can be somebody's own network. Null when this app did not change the DNS, empty when another one is in use.
        static string DnsLine(string provider)
        {
            if (provider == null) return "dns: not changed by this app";
            Dns.Provider p = Dns.Providers.FirstOrDefault(x => x.Id == provider);
            return "dns: changed by this app, now " + (p == null ? "another one or unknown" : p.Name.ToString());
        }

        /// Both measurements in short. Nothing when there is none.
        static void Bench(StringBuilder b, Benchmark.Result before, Benchmark.Result after)
        {
            if (!Benchmark.Usable(before)) return;
            bool both = Benchmark.Usable(after) && after.When >= before.When;
            Func<Benchmark.Result, string> when = r => new DateTime(r.When, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            bool alike = both && Benchmark.Differs(before, after) == null;
            b.AppendLine().AppendLine("benchmark: before " + when(before) + (both ? ", after " + when(after) + (alike ? "" : ", cannot be compared") : ", not measured again yet"));
            foreach (Benchmark.Measure m in Benchmark.All)
            {
                List<double> x = Benchmark.Of(before, m), y = both ? Benchmark.Of(after, m) : null;
                if (x == null) continue;
                Func<List<double>, string> middle = v => Benchmark.Middle(v).ToString("F" + m.Digits, CultureInfo.InvariantCulture);
                Benchmark.Change c = Benchmark.Compare(m, x, y);
                b.AppendLine("  " + m.Id + ": " + middle(x) + (y == null ? "" : " -> " + middle(y)) + " " + m.Unit + (y == null || !alike ? "" : c == Benchmark.Change.Better ? ", better" : c == Benchmark.Change.Worse ? ", worse" : c == Benchmark.Change.Unsteady ? ", too uneven to tell" : ", no clear difference"));
            }
        }

        /// dns: the id of the provider in use when this app changed it, see DnsLine.
        public static string Of(Scan scan, List<History.Entry> history, Settings.Data choices = null, string dns = null)
        {
            StringBuilder b = new StringBuilder();
            b.AppendLine("PC Optimizer " + Assembly.GetExecutingAssembly().GetName().Version.ToString(2));
            foreach (string[] s in scan.Specs) b.AppendLine(s[1] + ": " + s[2].Replace("\n", " + "));
            if (scan.ScanOnly != null) b.AppendLine(scan.ScanOnly);
            foreach (Check c in scan.Checks) b.AppendLine((c.Fine ? "[ok] " : "[!] ") + c.Id + ": " + c.Fact);
            b.AppendLine();
            foreach (Scan.Row r in scan.Rows.Where(r => !Private(r.Tweak.Id)))
                b.AppendLine((r.On ? "[x] " : r.Blocked != null ? "[-] " : "[ ] ") + r.Tweak.Id + (r.HasUndo ? " (app)" : "") + ": " + (r.Blocked ?? r.Current));
            b.AppendLine(DnsLine(dns));
            if (choices != null) Bench(b, choices.BenchBefore, choices.BenchAfter);
            b.AppendLine();
            foreach (History.Entry e in history.Take(15))
            {
                b.AppendLine(e.When.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " " + e.Action + " " + NoAddresses(e.Note));
                foreach (History.Item i in e.Items) b.AppendLine("  " + i.Outcome + " " + (Private(i.Id) ? i.Id.Split('|')[0] : i.Id + " " + i.Proof + " " + i.Error));
            }
            return Redact(b.ToString());
        }
    }

    /// Looks for a newer version, only when the button is pressed. Without an address there is no button and the app never goes online.
    public static class Updates
    {
        /// Address of a small text file: {"Version":"1.0","Page":"https://.../where-to-get-it"}
        public static string Address = "";
        public static Func<string, string> Download = Get;
        public class Data { public string Version, Page; }

        static string Get(string address)
        {
            HttpWebRequest q = (HttpWebRequest)WebRequest.Create(address);
            q.Timeout = q.ReadWriteTimeout = 8000;
            q.UserAgent = "PC-Optimizer";
            using (WebResponse r = q.GetResponse())
            using (Stream s = r.GetResponseStream())
            {
                byte[] b = new byte[16384];
                int n = 0, got;
                while (n < b.Length && (got = s.Read(b, n, b.Length - n)) > 0) n += got;
                return Encoding.UTF8.GetString(b, 0, n);
            }
        }

        /// The page of a newer version, or null when this one is the latest. It opens a page; it never downloads a program.
        public static string Newer(Version mine, out string version)
        {
            Uri home = new Uri(Address), page;
            if (home.Scheme != "https") throw new InvalidOperationException("https only");
            Data d = new JavaScriptSerializer().Deserialize<Data>(Download(Address));
            Version v;
            version = d == null ? null : d.Version;
            if (!Version.TryParse(version, out v) || !Uri.TryCreate(d.Page, UriKind.Absolute, out page) || page.Scheme != "https" || page.Host != home.Host)
                throw new InvalidDataException(Txt.T("The answer made no sense.", "La risposta non è valida."));
            return v > new Version(mine.Major, mine.Minor) ? page.AbsoluteUri : null;
        }
    }
}
