// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace PCOptimizer
{
    /// A text in both languages. ToString() returns the one in use.
    public class Txt
    {
        public static bool Italian;
        readonly string en, it;
        public Txt(string en, string it) { this.en = en; this.it = it; }
        public override string ToString() { return Italian ? it : en; }
        public static string T(string en, string it) { return Italian ? it : en; }
        /// Both languages, for searching.
        public string Both { get { return en + " " + it; } }
    }

    /// What a tweak is for: the section it is shown in.
    public enum Section { Fps, Input, Power, Network, Games, Lighter, Privacy, Startup }
    /// The level that includes it. Each level contains the ones before it; Extra is only ever ticked by hand.
    public enum Level { Basic, Advanced, Ultra, Extra }

    /// The user said no (for example, did not keep a new refresh rate).
    public class DeclinedException : Exception { }

    /// One setting. A tweak that cannot be captured and restored does not belong here.
    public abstract class Tweak
    {
        public string Id;
        public Section Section;
        public Level Level = Level.Extra;
        public Txt Title, Why;
        public bool Admin, Restart;
        /// Why this PC should not use the tweak, or null when it can.
        public virtual string Blocked() { return null; }
        /// Whether this PC has the thing it is about; null = every PC has it. If not, it is shown only while it can be undone.
        public Func<bool> Present;
        /// What to confirm before it is applied, or null.
        public virtual string Warning() { return null; }
        public bool Warns;
        /// Whether these readings mean that undo has nothing left to do.
        public virtual bool Restored(Dictionary<string, string> saved, Dictionary<string, string> now) { return Engine.Same(saved, now); }
        /// False when there would be nothing to put back.
        public virtual bool CanUndo(Dictionary<string, string> saved) { return true; }
        /// What an error number of the administrator part means for this setting, as a whole sentence, or null.
        public virtual string Explain(int code) { return null; }
        public abstract bool IsOn();
        public abstract string Current();
        public abstract Dictionary<string, string> Capture();
        public abstract void Apply();
        /// What differs between two readings, in words: "EnableTransparency: 1 → 0".
        public virtual string Proof(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            return string.Join(", ", before.Where(p => after.ContainsKey(p.Key) && after[p.Key] != p.Value).Select(p => Label(p.Key) + ": " + Show(p.Value) + " → " + Show(after[p.Key])));
        }
        /// Saved originals of things that are gone, like an unplugged monitor, so that nobody has to guess them.
        public virtual string Gone(Dictionary<string, string> saved, Dictionary<string, string> now)
        {
            string gone = string.Join(", ", saved.Where(p => !now.ContainsKey(p.Key)).Select(p => Label(p.Key) + " (" + Show(p.Value) + ")"));
            return gone == "" ? "" : Txt.T("Not connected, so not restored: ", "Non collegato, quindi non ripristinato: ") + gone + ".";
        }
        protected virtual string Label(string key) { string name = key.Substring(key.LastIndexOf('|') + 1); return name == "" ? Txt.T("Entry", "Voce") : name; }
        protected virtual string Show(string value)
        {
            if (value == RegValue.Missing) return Txt.T("not set", "non impostato");
            foreach (string kind in new[] { "DWord:", "QWord:", "String:", "ExpandString:" }) if (value.StartsWith(kind)) return value == kind ? Txt.T("empty", "vuota") : value.Substring(kind.Length);
            return value;
        }
        /// Must write only to this tweak's own targets, whatever the saved data says.
        public abstract void Restore(Dictionary<string, string> saved);
    }

    public class RegValue
    {
        public const string Missing = "missing";
        /// Set only in the elevated copy: whose settings "CurrentUser" means, in case another account gave permission.
        public static string UserSid;
        public RegistryHive Hive;
        public string Path, Name;
        public RegistryValueKind Kind = RegistryValueKind.DWord;
        public object Target;
        /// What Windows uses when the value does not exist; null = unknown.
        public object Default;
        /// How many keys above the value to delete on undo when they end up empty, for keys that mean something just by existing.
        public int Prune;
        public string Key { get { return Hive + "\\" + Path + "|" + Name; } }

        RegistryKey Open(bool write, bool create) { return Open(Path, write, create); }

        RegistryKey Open(string at, bool write, bool create)
        {
            bool other = Hive == RegistryHive.CurrentUser && UserSid != null;
            string path = other ? UserSid + "\\" + at : at;
            using (RegistryKey b = RegistryKey.OpenBaseKey(other ? RegistryHive.Users : Hive, RegistryView.Registry64))
                return create ? b.CreateSubKey(path) : b.OpenSubKey(path, write);
        }

        public object Read()
        {
            using (RegistryKey k = Open(false, false))
                return k == null ? null : k.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }

        public string Encode()
        {
            using (RegistryKey k = Open(false, false))
            {
                object v = k == null ? null : k.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (v == null) return Missing;
                RegistryValueKind kind = k.GetValueKind(Name);
                // Decode only accepts the usual type, so anything else must be refused before it is changed.
                if (kind != Kind) throw new NotSupportedException(Txt.T("Unexpected registry type: ", "Tipo di registro imprevisto: ") + kind);
                string text;
                switch (kind)
                {
                    case RegistryValueKind.Binary: text = Convert.ToBase64String((byte[])v); break;
                    case RegistryValueKind.DWord:
                    case RegistryValueKind.QWord:
                    case RegistryValueKind.String:
                    case RegistryValueKind.ExpandString: text = v.ToString(); break;
                    default: throw new NotSupportedException("Registry type " + kind);
                }
                // Decode refuses longer values, so they must not be replaced in the first place.
                if (text.Length > 256) throw new NotSupportedException(Txt.T("The current value is too long to be put back later.", "Il valore attuale è troppo lungo per poterlo ripristinare."));
                return kind + ":" + text;
            }
        }

        public void Write(object value, RegistryValueKind kind)
        {
            using (RegistryKey k = Open(true, true)) k.SetValue(Name, value, kind);
        }

        void RemoveEmpty()
        {
            string path = Path;
            for (int i = 0; i < Prune; i++)
            {
                int cut = path.LastIndexOf('\\');
                using (RegistryKey k = Open(path, false, false)) if (k != null && k.ValueCount + k.SubKeyCount > 0) return;
                using (RegistryKey parent = Open(path.Substring(0, cut), true, false)) if (parent != null) parent.DeleteSubKey(path.Substring(cut + 1), false);
                path = path.Substring(0, cut);
            }
        }

        public void Decode(string saved)
        {
            if (saved == Missing)
            {
                using (RegistryKey k = Open(true, false)) if (k != null) k.DeleteValue(Name, false);
                RemoveEmpty();
                return;
            }
            int i = saved.IndexOf(':');
            RegistryValueKind kind = (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), saved.Substring(0, i));
            string text = saved.Substring(i + 1);
            // Undo files can be edited by any program, and this may be running as administrator.
            if (kind != Kind || text.Length > 256) throw new InvalidDataException(Txt.T("The saved original value cannot be used: ", "Il valore originale salvato non è utilizzabile: ") + Name);
            object v = text;
            if (kind == RegistryValueKind.DWord) v = int.Parse(text);
            else if (kind == RegistryValueKind.QWord) v = long.Parse(text);
            else if (kind == RegistryValueKind.Binary) v = Convert.FromBase64String(text);
            Write(v, kind);
        }
    }

    public class RegTweak : Tweak
    {
        public List<RegValue> Values = new List<RegValue>();
        public Func<string> BlockedBy;
        /// Another setting that already does the same or more; then this one is left alone.
        public Func<bool> Covered;
        /// Runs after a change, for settings that open programs must be told about.
        public Action After;
        public override string Blocked() { return BlockedBy == null ? null : BlockedBy(); }

        public override bool IsOn()
        {
            if (Covered != null && Covered()) return true;
            return Values.Count > 0 && Values.All(v => { object now = v.Read() ?? v.Default; return now != null && (v.Kind != RegistryValueKind.DWord || now is int) && now.ToString() == v.Target.ToString(); });
        }

        public override string Current()
        {
            if (IsOn()) return Txt.T("Already set", "Già impostato");
            return Values.All(v => v.Read() == null) ? Txt.T("Windows default", "Predefinito di Windows") : Txt.T("Not set", "Non impostato");
        }

        public override Dictionary<string, string> Capture() { return Values.ToDictionary(v => v.Key, v => v.Encode()); }
        public override void Apply() { foreach (RegValue v in Values) v.Write(v.Target, v.Kind); if (After != null) After(); }

        public override void Restore(Dictionary<string, string> saved)
        {
            foreach (RegValue v in Values) { string s; if (saved.TryGetValue(v.Key, out s)) v.Decode(s); }
            if (After != null) After();
        }
    }

    /// Saves original values, one file per tweak, before anything is changed.
    public class Journal
    {
        public class Entry { public string Id; public string Saved; public Dictionary<string, string> Values; }
        public readonly string Dir;
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        public Journal(string dir) { Dir = dir; }

        /// Names of everything that can still be undone.
        public List<string> Ids()
        {
            List<string> ids = new List<string>();
            if (Directory.Exists(Dir)) foreach (string file in Directory.GetFiles(Dir, "*.json"))
                try { Entry e = json.Deserialize<Entry>(File.ReadAllText(file, Encoding.UTF8)); if (e != null && e.Id != null) ids.Add(e.Id); } catch (Exception) { }
            return ids;
        }

        string FileFor(string id)
        {
            using (SHA256 h = SHA256.Create())
                return Path.Combine(Dir, BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(id)), 0, 10).Replace("-", "") + ".json");
        }

        public bool Has(string id)
        {
            string file = FileFor(id);
            // Left behind when the PC went off in the middle of Write.
            if (!File.Exists(file) && File.Exists(file + ".old")) try { File.Move(file + ".old", file); } catch (IOException) { return true; }
            return File.Exists(file);
        }

        /// Keeps the first original: applying twice must not overwrite it with our own value.
        public bool Save(string id, Dictionary<string, string> values)
        {
            if (values.Count == 0) throw new InvalidDataException(Txt.T("There is nothing to change on this PC.", "Non c'è nulla da modificare su questo PC."));
            if (!Has(id)) { Write(id, values); return true; }
            // Add only what the first originals do not know yet, such as a new monitor.
            Dictionary<string, string> first = Load(id);
            if (values.Keys.All(first.ContainsKey)) return false;
            foreach (KeyValuePair<string, string> p in values) if (!first.ContainsKey(p.Key)) first[p.Key] = p.Value;
            Write(id, first);
            return false;
        }

        /// The old file stays in place until the new one is safely on the disk.
        public void Write(string id, Dictionary<string, string> values)
        {
            Directory.CreateDirectory(Dir);
            Entry e = new Entry { Id = id, Saved = DateTime.UtcNow.ToString("o"), Values = values };
            string file = FileFor(id), tmp = file + ".tmp", spare = file + ".old";
            byte[] b = Encoding.UTF8.GetBytes(json.Serialize(e));
            using (FileStream f = new FileStream(tmp, FileMode.Create, FileAccess.Write)) { f.Write(b, 0, b.Length); f.Flush(true); }
            if (!File.Exists(file)) { File.Move(tmp, file); return; }
            try { File.Replace(tmp, file, spare); }
            catch (Exception) { if (!File.Exists(file) && File.Exists(spare)) File.Move(spare, file); throw; }
            File.Delete(spare);
        }

        public Dictionary<string, string> Load(string id)
        {
            string text = File.ReadAllText(FileFor(id), Encoding.UTF8);
            Entry e = null;
            try { e = json.Deserialize<Entry>(text); } catch (Exception) { }
            if (e == null || e.Id != id || e.Values == null || e.Values.Count == 0 || e.Values.ContainsValue(null)) throw new InvalidDataException(Txt.T("The undo data of this setting is damaged, so its original value is not known. The setting stays as it is.", "I dati di ripristino di questa impostazione sono danneggiati, quindi il valore originale non è noto. L'impostazione resta com'è."));
            return e.Values;
        }

        /// Moves undo data that can never be used out of the way, so it cannot block the setting for ever.
        public void SetAside(string id)
        {
            string file = FileFor(id);
            File.Delete(file + ".bad");
            File.Move(file, file + ".bad");
        }

        public void Delete(string id) { File.Delete(FileFor(id) + ".old"); File.Delete(FileFor(id)); }
    }

    public enum Outcome { Done, Failed, Declined }
    public class Result { public Tweak Tweak; public Outcome Outcome; public string Error, Proof; }

    public class RunReport
    {
        public List<Result> Results = new List<Result>();
        public bool Cancelled, RestoreFailed, RestoreRecent, RestoreMade, RestoreSkipped;
        /// No restore point could be made, so nothing was changed at all.
        public bool RestoreStopped;
        public PointProblem Problem;
        public int ProblemCode;
        public bool NeedsRestart { get { return Results.Any(r => r.Outcome == Outcome.Done && r.Tweak.Restart); } }
        public int Count(Outcome o) { return Results.Count(r => r.Outcome == o); }
    }

    /// Work handed to the elevated copy of the program. It names tweaks; it never carries registry paths.
    public class Job
    {
        public bool Undo, RestorePoint, TurnOnProtection, ListPoints, EmptyCache, DriverFiles, OldDrivers;
        public string JournalDir, Sid, Signal;
        public List<string> Ids, DeletePoints;
        /// Id of one of Dns.Providers, never an address.
        public string Dns;
        /// Told when permission was given, and after each finished step. Not part of what is handed over.
        [ScriptIgnore] public Action Started = () => { }, Step = () => { };
    }

    public partial class Engine
    {
        public const int BitRestoreFailed = 1, BitRestoreRecent = 2, BitTweakFailed = 4, BitFinished = 8, Cancelled = -1;
        public readonly Journal Journal;
        /// Runs a job as administrator and returns its flags, or Cancelled.
        public Func<Job, int> Elevate = RunElevated;
        /// What is being done now, how many steps are finished, and how many there are.
        public Action<string, int, int> Progress = (text, done, total) => { };
        public Engine(Journal j) { Journal = j; }

        /// Empties Windows' memory cache, after asking for permission. Returns the flags, or Cancelled.
        public int EmptyCache() { return Elevate(new Job { EmptyCache = true, Ids = new List<string>(), JournalDir = Journal.Dir }); }

        /// Deletes used driver installers and older graphics drivers, after asking for permission. Returns the flags, or Cancelled.
        public int CleanDrivers(bool files, bool old) { return Elevate(new Job { DriverFiles = files, OldDrivers = old, Ids = new List<string>(), JournalDir = Journal.Dir }); }

        /// Counts the steps of one run. The administrator part comes first, then the rest.
        class Steps
        {
            readonly Action<string, int, int> tell;
            readonly List<string> names;
            int done;
            public Steps(Action<string, int, int> tell, IEnumerable<string> names) { this.tell = tell; this.names = names.ToList(); }
            void Tell() { tell(done < names.Count ? names[done] : Txt.T("Checking the result", "Controllo il risultato"), done, names.Count); }
            public void Ask() { tell(Txt.T("Waiting for your permission", "In attesa del tuo permesso"), 0, names.Count); }
            public void Reach(int n) { done = Math.Min(n, names.Count); Tell(); }
            public void Next() { Reach(done + 1); }
        }

        int Ask(Job job, Steps steps)
        {
            steps.Ask();
            job.Started = () => steps.Reach(0);
            job.Step = steps.Next;
            int flags = Elevate(job);
            if (flags != Cancelled) steps.Reach(job.Ids.Count + (job.RestorePoint ? 1 : 0));
            return flags;
        }

        public static bool Same(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            // Compare what exists on both sides: a monitor or adapter may have been unplugged.
            return a.All(p => { string v; return !b.TryGetValue(p.Key, out v) || v == p.Value; });
        }

        /// A plain history of every apply and undo, so "did it work?" always has an answer.
        public string LogFile { get { return Path.Combine(Path.GetDirectoryName(Journal.Dir), "history.txt"); } }

        void Log(string action, RunReport rep, Exception error)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
                if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 500000)
                {
                    string[] lines = File.ReadAllLines(LogFile, Encoding.UTF8);
                    File.WriteAllLines(LogFile, lines.Skip(lines.Length / 2), Encoding.UTF8);
                }
                File.AppendAllText(LogFile, History.Write(action, rep, error), Encoding.UTF8);
            }
            catch (Exception) { } // the history must never get in the way of the work
        }

        RunReport Logged(string action, Func<RunReport> work)
        {
            try { RunReport r = work(); Log(action, r, null); return r; }
            catch (Exception e) { Log(action, null, e); throw; }
        }

        public RunReport Apply(List<Tweak> tweaks, bool restorePoint, bool turnOnProtection = false) { return Logged("apply", () => DoApply(tweaks, restorePoint, turnOnProtection)); }
        public RunReport Undo(List<Tweak> tweaks) { return Logged("undo", () => DoUndo(tweaks)); }

        static string AdminError(Tweak t, int flags)
        {
            // The elevated copy reports only the first one, so it may belong to another setting of the same run.
            return t.Admin && (flags & BitTweakFailed) != 0 && flags >> 8 != 0 ? Txt.T("First Windows error: ", "Primo errore di Windows: ") + (flags >> 8) + (flags >> 8 == 5 ? Txt.T(" (access denied)", " (accesso negato)") : "") + ". " : "";
        }

        /// Puts the undo data back as it was before this run, but only for a setting that really did not change.
        void Forget(Tweak t, Dictionary<string, string> before, Dictionary<string, string> earlier)
        {
            try
            {
                Dictionary<string, string> now = t.Capture();
                // A DNS list that was missing comes back empty, and both mean automatic.
                if (!before.Keys.All(now.ContainsKey) || !(t is DnsTweak ? t.Restored(before, now) : Same(before, now))) return;
                if (earlier == null) Journal.Delete(t.Id); else Journal.Write(t.Id, earlier);
            }
            catch (Exception) { } // too much undo data is harmless, too little is not
        }

        RunReport DoApply(List<Tweak> tweaks, bool restorePoint, bool turnOnProtection)
        {
            RunReport rep = new RunReport();
            List<Tweak> ready = new List<Tweak>();
            // Undo data from an earlier run, or null.
            Dictionary<string, Dictionary<string, string>> earlier = new Dictionary<string, Dictionary<string, string>>();
            Dictionary<string, Dictionary<string, string>> before = new Dictionary<string, Dictionary<string, string>>();
            Dictionary<string, Exception> errors = new Dictionary<string, Exception>();
            foreach (Tweak t in tweaks)
            {
                try
                {
                    string blocked = t.Blocked();
                    if (blocked != null) throw new InvalidOperationException(blocked);
                    before[t.Id] = t.Capture();
                    earlier[t.Id] = Journal.Has(t.Id) ? Journal.Load(t.Id) : null;
                    Journal.Save(t.Id, before[t.Id]);
                    ready.Add(t);
                }
                catch (Exception e) { rep.Results.Add(new Result { Tweak = t, Outcome = Outcome.Failed, Error = e.Message }); }
            }

            rep.RestoreSkipped = !restorePoint;
            int flags = 0;
            List<string> admin = ready.Where(t => t.Admin).Select(t => t.Id).ToList();
            List<string> names = ready.OrderBy(t => t.Admin ? 0 : 1).Select(t => t.Title.ToString()).ToList();
            if (restorePoint) names.Insert(0, Txt.T("Creating a restore point", "Creo il punto di ripristino"));
            Steps steps = new Steps(Progress, names);
            if (ready.Count > 0 && (admin.Count > 0 || restorePoint))
            {
                try { flags = Ask(new Job { Ids = admin, Dns = ready.OfType<DnsTweak>().Select(t => t.Asked).FirstOrDefault(), RestorePoint = restorePoint, TurnOnProtection = turnOnProtection, JournalDir = Journal.Dir }, steps); }
                catch { foreach (Tweak t in ready) Forget(t, before[t.Id], earlier[t.Id]); throw; }
                if (flags == Cancelled)
                {
                    foreach (Tweak t in ready) Forget(t, before[t.Id], earlier[t.Id]);
                    rep.Cancelled = true;
                    return rep;
                }
                // A copy that was killed never said whether the restore point exists.
                rep.RestoreFailed = restorePoint && (flags & (BitRestoreFailed | BitFinished)) != BitFinished;
                if (rep.RestoreFailed)
                {
                    bool finished = (flags & BitFinished) != 0;
                    rep.Problem = finished ? (PointProblem)(flags >> 4 & 15) : PointProblem.Stopped;
                    rep.ProblemCode = finished ? flags >> 8 & 0xFFFF : 0;
                    if (finished)
                    {
                        foreach (Tweak t in ready) Forget(t, before[t.Id], earlier[t.Id]);
                        rep.Results.Clear();
                        rep.RestoreStopped = true;
                        return rep;
                    }
                }
                rep.RestoreRecent = (flags & BitRestoreRecent) != 0;
                rep.RestoreMade = restorePoint && !rep.RestoreFailed && !rep.RestoreRecent;
            }
            else steps.Reach(0);

            foreach (Tweak t in ready.Where(t => !t.Admin))
            {
                try { t.Apply(); } catch (Exception e) { errors[t.Id] = e; }
                steps.Next();
            }

            foreach (Tweak t in ready)
            {
                Exception e; errors.TryGetValue(t.Id, out e);
                Result r = new Result { Tweak = t };
                try
                {
                    r.Proof = t.Proof(before[t.Id], t.Capture());
                    string told = t.Admin && (flags & BitTweakFailed) != 0 ? t.Explain(flags >> 8) : null;
                    if (told != null) { r.Outcome = Outcome.Failed; r.Error = told; }
                    else if (e == null && t.IsOn()) r.Outcome = Outcome.Done;
                    else if (e is DeclinedException) r.Outcome = Outcome.Declined;
                    else { r.Outcome = Outcome.Failed; r.Error = e != null ? e.Message : AdminError(t, flags) + Txt.T("Windows did not keep the change.", "Windows non ha mantenuto la modifica."); }
                    // Nothing changed after all: there is nothing to undo.
                    if (r.Outcome != Outcome.Done || !t.CanUndo(before[t.Id])) Forget(t, before[t.Id], earlier[t.Id]);
                }
                catch (Exception x) { r.Outcome = Outcome.Failed; r.Error = x.Message; }
                rep.Results.Add(r);
            }
            return rep;
        }

        RunReport DoUndo(List<Tweak> tweaks)
        {
            RunReport rep = new RunReport();
            Dictionary<string, Exception> errors = new Dictionary<string, Exception>();
            List<Tweak> todo = tweaks.Where(t => Journal.Has(t.Id)).ToList();
            Dictionary<string, Dictionary<string, string>> before = new Dictionary<string, Dictionary<string, string>>();
            foreach (Tweak t in todo) try { before[t.Id] = t.Capture(); } catch (Exception) { }
            List<string> admin = todo.Where(t => t.Admin).Select(t => t.Id).ToList();
            Steps steps = new Steps(Progress, todo.OrderBy(t => t.Admin ? 0 : 1).Select(t => t.Title.ToString()));
            if (admin.Count == 0) steps.Reach(0);
            int flags = admin.Count == 0 ? 0 : Ask(new Job { Undo = true, Ids = admin, JournalDir = Journal.Dir }, steps);
            if (flags == Cancelled)
            {
                rep.Cancelled = true;
                return rep;
            }
            foreach (Tweak t in todo.Where(t => !t.Admin))
            {
                try { t.Restore(Journal.Load(t.Id)); } catch (Exception e) { errors[t.Id] = e; }
                steps.Next();
            }
            foreach (Tweak t in todo)
            {
                Exception e; errors.TryGetValue(t.Id, out e);
                Result r = new Result { Tweak = t, Outcome = Outcome.Failed };
                bool useless = e is InvalidDataException;
                try
                {
                    Dictionary<string, string> now = t.Capture();
                    if (before.ContainsKey(t.Id)) r.Proof = t.Proof(before[t.Id], now);
                    // What Windows holds now decides, even if a step on the way failed.
                    if (t.Restored(Journal.Load(t.Id), now))
                    {
                        r.Outcome = Outcome.Done;
                        r.Proof = (r.Proof + " " + t.Gone(Journal.Load(t.Id), now)).Trim();
                        Journal.Delete(t.Id);
                    }
                    else r.Error = e != null ? e.Message : (AdminError(t, flags) + Txt.T("The original value could not be restored.", "Impossibile ripristinare il valore originale.") + " " + t.Gone(Journal.Load(t.Id), now)).Trim();
                }
                catch (Exception x) { r.Error = x.Message; useless = x is InvalidDataException; }
                // Only this kind of error means that trying again can never help.
                if (r.Outcome == Outcome.Failed && useless) try { Journal.SetAside(t.Id); } catch (Exception) { }
                rep.Results.Add(r);
            }
            return rep;
        }

        // ----- elevated side -----

        public static bool IsElevated()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        /// A killed or crashed copy ends with any number, even -1. Only Execute sets BitFinished.
        public static int ExitFlags(int code) { return code > 0 && (code & BitFinished) != 0 ? code : BitTweakFailed; }

        const string SignalPrefix = @"Local\PCOptimizer-";

        static int RunElevated(Job job)
        {
            if (IsElevated()) { job.Started(); return Execute(job, Catalogue.Build()); }
            using (WindowsIdentity me = WindowsIdentity.GetCurrent()) job.Sid = me.User.Value;
            if (job.Signal == null) job.Signal = SignalPrefix + Guid.NewGuid().ToString("N");
            // .NET reads this file before the program starts, so it could make the elevated copy run something else.
            if (File.Exists(Process.GetCurrentProcess().MainModule.FileName + ".config"))
                throw new InvalidOperationException(Path.GetFileName(Process.GetCurrentProcess().MainModule.FileName) + ".config" + Txt.T(": this unknown file is next to the app. It does not belong there. Delete it, or extract the app again into an empty folder.", ": questo file sconosciuto è accanto all'app. Non dovrebbe esserci. Eliminalo, oppure estrai di nuovo l'app in una cartella vuota."));
            string arg = Convert.ToBase64String(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(job)));
            ProcessStartInfo si = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, "--elevated " + arg) { Verb = "runas", UseShellExecute = true };
            try
            {
                // The elevated copy releases the semaphore once per finished step.
                // Another administrator's account may be the one that gives permission, and it must be able to report too.
                SemaphoreSecurity who = new SemaphoreSecurity();
                foreach (IdentityReference id in new IdentityReference[] { new SecurityIdentifier(job.Sid), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) }) who.AddAccessRule(new SemaphoreAccessRule(id, SemaphoreRights.FullControl, AccessControlType.Allow));
                bool fresh;
                using (Semaphore finished = new Semaphore(0, 10000, job.Signal, out fresh, who))
                using (Process p = Process.Start(si))
                {
                    job.Started();
                    bool over;
                    do { over = p.WaitForExit(100); while (finished.WaitOne(0)) job.Step(); } while (!over);
                    return ExitFlags(p.ExitCode);
                }
            }
            catch (System.ComponentModel.Win32Exception e) { if (e.NativeErrorCode == 1223) return Cancelled; throw; }
        }

        public static int ExecuteArgument(string base64)
        {
            Job job = new JavaScriptSerializer().Deserialize<Job>(Encoding.UTF8.GetString(Convert.FromBase64String(base64)));
            if (!System.Text.RegularExpressions.Regex.IsMatch(job.Sid ?? "", @"^S-1-(5-21|12-1)(-\d+)+$")) return BitTweakFailed;
            // Only this PC's own disks: a network address would send this account's sign-in to somebody else.
            if (!LocalFolder(job.JournalDir)) return BitTweakFailed;
            RegValue.UserSid = job.Sid;
            if (job.EmptyCache || job.DriverFiles || job.OldDrivers) return Execute(job, null);
            if (job.ListPoints) return RestorePoints.Send(job.Signal, job.DeletePoints);
            Semaphore finished = null;
            // Only for showing progress: without it the work goes on all the same.
            if (System.Text.RegularExpressions.Regex.IsMatch(job.Signal ?? "", @"^Local\\PCOptimizer-[0-9a-f]{32}$")) try { finished = Semaphore.OpenExisting(job.Signal); } catch (Exception) { }
            if (finished != null) job.Step = () => { try { finished.Release(); } catch (Exception) { } };
            return Execute(job, Catalogue.Build(true));
        }

        static bool LocalFolder(string path)
        {
            try { return System.Text.RegularExpressions.Regex.IsMatch(path ?? "", @"^[A-Za-z]:\\") && new DriveInfo(path.Substring(0, 3)).DriveType == DriveType.Fixed; }
            catch (Exception) { return false; }
        }

        /// Started with "Run as administrator" although Windows would have asked by itself.
        public static bool StartedAsAdministrator()
        {
            object uac = new RegValue { Hive = RegistryHive.LocalMachine, Path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", Name = "EnableLUA" }.Read();
            // The built-in Administrator account runs everything this way, so "open it normally" would make no sense.
            using (WindowsIdentity me = WindowsIdentity.GetCurrent()) if (me.User.Value.EndsWith("-500")) return false;
            return IsElevated() && !(uac is int && (int)uac == 0);
        }

        public static int Execute(Job job, List<Tweak> known)
        {
            int flags = BitFinished;
            if (job.EmptyCache || job.DriverFiles || job.OldDrivers)
            {
                try { if (job.EmptyCache) Ram.EmptyCache(); else Drivers.Clean(job.DriverFiles, job.OldDrivers); } catch (Exception e) { flags |= BitTweakFailed | WindowsError(e) << 8; }
                return flags;
            }
            if (job.RestorePoint)
            {
                flags |= CreateRestorePoint(job.TurnOnProtection);
                job.Step();
                // It was asked for as a safety net: without it nothing may be changed.
                if ((flags & BitRestoreFailed) != 0) return flags;
            }
            Journal journal = new Journal(job.JournalDir);
            foreach (string id in job.Ids)
            {
                Tweak t = known.FirstOrDefault(k => k.Id == id && k.Admin);
                try
                {
                    if (t == null) throw new InvalidOperationException(id);
                    DnsTweak dns = t as DnsTweak;
                    if (dns != null && !job.Undo) dns.Choose(job.Dns, journal.Load(id));
                    if (job.Undo) t.Restore(journal.Load(id)); else t.Apply();
                }
                catch (Exception e)
                {
                    // The exit code is the only way back: bits 8 to 23 carry the first Windows error.
                    if ((flags & BitTweakFailed) == 0) flags |= BitTweakFailed | WindowsError(e) << 8;
                }
                job.Step();
            }
            return flags;
        }

        /// Windows' own number for what went wrong, or 0 when it was not a Windows error.
        public static int WindowsError(Exception e)
        {
            Win32Exception w = e as Win32Exception;
            if (w != null) return w.NativeErrorCode & 0xFFFF;
            if (e is System.Security.SecurityException) return 5;
            return ((uint)e.HResult & 0xFFFF0000) == 0x80070000 ? e.HResult & 0xFFFF : 0;
        }

        /// 0, BitRestoreRecent, or BitRestoreFailed with the reason (see RestorePoints.Failure).
        static int CreateRestorePoint(bool turnOn)
        {
            try
            {
                ManagementScope scope = new ManagementScope(@"\\.\root\default");
                scope.Connect();
                DateTime start = DateTime.UtcNow.AddSeconds(-1);
                // Without a limit, a Windows service that hangs would keep the app waiting for ever.
                InvokeMethodOptions limit = new InvokeMethodOptions { Timeout = TimeSpan.FromMinutes(5) };
                using (ManagementClass c = new ManagementClass(scope, new ManagementPath("SystemRestore"), null))
                {
                    if (turnOn)
                    {
                        ManagementBaseObject on = c.GetMethodParameters("Enable");
                        on["Drive"] = Path.GetPathRoot(Environment.SystemDirectory);
                        try { on["WaitTillEnabled"] = true; } catch (ManagementException) { } // not on every Windows
                        int code = RestorePoints.Plain(c.InvokeMethod("Enable", on, limit)["ReturnValue"]);
                        if (code != 0 && code != 1056) return RestorePoints.Failure(code); // 1056: it was already on
                    }
                    ManagementBaseObject p = c.GetMethodParameters("CreateRestorePoint");
                    p["Description"] = RestorePoints.OurName;
                    p["RestorePointType"] = 12u;
                    p["EventType"] = 100u;
                    for (int waited = 0; ; waited += 1000)
                    {
                        ManagementBaseObject r = null;
                        RestorePoints.WithoutLimit(RestorePoints.DailyLimit(), () => r = c.InvokeMethod("CreateRestorePoint", p, limit));
                        int code = RestorePoints.Plain(r["ReturnValue"]);
                        if (code == 0) break;
                        // Just turned on: Windows needs a moment before it takes the first one.
                        if (!turnOn || code != RestorePoints.Disabled || waited >= 15000) return RestorePoints.Failure(code);
                        Thread.Sleep(1000);
                    }
                }
                // Windows reports success even when it skipped the new one. Its event log says which;
                // its list of restore points can miss the new one for a moment.
                bool? made = null;
                try { made = RestorePoints.Created(start, 2000); } catch (Exception) { }
                if (made != null) return made.Value ? 0 : BitRestoreRecent;
                for (int waited = 0; ; waited += 500)
                {
                    if (RestorePoints.Read(scope).Any(p => p.Ours && p.Ticks >= start.AddSeconds(-2).Ticks)) return 0;
                    // No sign of it anywhere: never call that a success.
                    if (waited >= 8000) return BitRestoreFailed | (int)PointProblem.Unconfirmed << 4;
                    Thread.Sleep(500);
                }
            }
            catch (ManagementException e) { return RestorePoints.Failure((int)e.ErrorCode); }
            catch (Exception e) { return RestorePoints.Failure(e.HResult); }
        }
    }
}
