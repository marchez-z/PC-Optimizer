// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PCOptimizer
{
    public partial class MainWindow
    {
        /// Measures the PC, and tells how busy it is right now in percent.
        public Func<Action<string, int, int>, Benchmark.Result> RunBenchmark = Benchmark.Run;
        public Func<int> PcLoad = Benchmark.Load;
        public Func<bool> OnBattery = Native.OnBattery;
        public Func<DateTime> PcStarted = Ram.Started;
        /// One test may still take this long after Cancel, or when a run has lasted Benchmark.Longest. One that takes longer hangs.
        public TimeSpan BenchPatience = TimeSpan.FromSeconds(15);
        Task benchRun;
        const int BusyFrom = 25, JustStarted = 2;

        static CultureInfo Culture { get { return CultureInfo.GetCultureInfo(Txt.Italian ? "it-IT" : "en-US"); } }
        static DateTime Moment(Benchmark.Result r) { return new DateTime(r.When, DateTimeKind.Utc).ToLocalTime(); }
        static string Date(Benchmark.Result r) { return Moment(r).ToString("d MMMM yyyy, HH:mm", Culture); }
        /// Large numbers need no decimals, and would not fit next to the verdict.
        static string Number(double v, int digits) { return v.ToString("N" + (v >= 1000 ? 0 : v >= 100 ? Math.Min(1, digits) : digits), Culture); }
        static string Names(IEnumerable<Benchmark.Measure> all) { return string.Join("; ", all.Select(m => m.Name.ToString())); }

        static string UnitText(string unit)
        {
            return unit == "M/s" ? Txt.T("million calculation steps per second", "milioni di passi di calcolo al secondo")
                : unit == "ns" ? Txt.T("nanoseconds, billionths of a second", "nanosecondi, miliardesimi di secondo")
                : unit == "\u00B5s" ? Txt.T("microseconds, millionths of a second", "microsecondi, milionesimi di secondo")
                : unit == "ms" ? Txt.T("milliseconds, thousandths of a second", "millisecondi, millesimi di secondo")
                : unit == "TFLOPS" ? Txt.T("trillion calculations per second", "migliaia di miliardi di calcoli al secondo")
                : unit == "MB/s" ? Txt.T("megabytes per second", "megabyte al secondo") : unit;
        }

        // ----- the page -----

        UIElement BenchmarkPage()
        {
            // An "after" alone says nothing.
            Benchmark.Result before = Benchmark.Usable(choices.BenchBefore) ? choices.BenchBefore : null, after = before != null && Benchmark.Usable(choices.BenchAfter) ? choices.BenchAfter : null;
            StackPanel p = new StackPanel();
            p.Children.Add(Header(Txt.T("Benchmark", "Benchmark"), Txt.T("Shows whether a change really made your PC faster.", "Mostra se una modifica ha reso davvero più veloce il PC."), null));
            Border top = Box(after == null ? BenchStart(before) : BenchVerdict(before, after));
            top.Padding = new Thickness(22, 18, 22, 18);
            p.Children.Add(top);
            if (before != null)
            {
                List<Benchmark.Measure> missing = Benchmark.All.Where(m => Benchmark.Of(before, m) == null && Benchmark.Of(after, m) == null).ToList();
                bool compared = after != null && Benchmark.Differs(before, after) == null;
                p.Children.Add(Subtitle(after == null ? Txt.T("Before", "Prima") : Txt.T("Test by test", "Prova per prova")));
                if (compared) p.Children.Add(BenchLegend());
                else if (after == null) p.Children.Add(BenchAside(Txt.T("Not a score. The numbers only count when compared with the second measurement.", "Non è un punteggio. I numeri contano solo nel confronto con la seconda misura.")));
                foreach (Benchmark.Measure m in Benchmark.All.Except(missing)) p.Children.Add(BenchRow(m, Benchmark.Of(before, m), Benchmark.Of(after, m), after != null, compared));
                if (missing.Count > 0) p.Children.Add(Note(Txt.T("Not measured, because the test could not run on this PC: ", "Non misurate, perché la prova non è riuscita su questo PC: ") + Names(missing) + "."));
            }
            p.Children.Add(Note(Txt.T("Measures the PC itself, not the FPS inside a game. It never runs by itself, and the results stay on this PC.", "Misura il PC, non gli FPS dentro un gioco. Non si avvia mai da solo e i risultati restano su questo PC.")));
            return p;
        }

        /// Under a subtitle, close to it.
        static TextBlock BenchAside(string text)
        {
            TextBlock t = Text(text, Soft, 13);
            t.Margin = new Thickness(2, -6, 0, 12);
            return t;
        }

        static TextBlock BenchLine(string text, Brush colour)
        {
            TextBlock t = Text(text, colour, 13.5);
            t.Margin = new Thickness(0, 4, 0, 0);
            return t;
        }

        /// The three steps, as long as there is nothing to compare.
        StackPanel BenchStart(Benchmark.Result before)
        {
            StackPanel top = new StackPanel();
            bool old = before != null && before.Version != Benchmark.Version, next = before != null && !old;
            UniformGrid steps = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 20) };
            steps.Children.Add(BenchStep("1", next, Txt.T("Measure before", "Misura il prima"), Txt.T("How fast the PC is now.", "Quanto è veloce il PC adesso.")));
            steps.Children.Add(BenchStep("2", false, Txt.T("Apply and restart", "Applica e riavvia"), Txt.T("Apply your level on Home, then restart the PC.", "Applica il tuo livello nella Home, poi riavvia il PC.")));
            steps.Children.Add(BenchStep("3", false, Txt.T("Measure after", "Misura il dopo"), Txt.T("At least 2 minutes after the restart.", "Almeno 2 minuti dopo il riavvio.")));
            top.Children.Add(steps);
            string warn = old ? Txt.T("Measured with another version of this benchmark. Measure before again.", "Misurato con un'altra versione di questo benchmark. Misura di nuovo il prima.")
                : last != null && last.NeedsRestart ? Txt.T("Restart the PC first: some of the changes only work after that.", "Prima riavvia il PC: alcune modifiche funzionano solo dopo.") : null;
            // Whoever applies first and measures later would compare the new settings with themselves.
            if (!next && scan.Rows.Any(r => r.HasUndo && r.Tweak.Id != "dns")) warn = (warn == null ? "" : warn + "\n")
                + Txt.T("The app has already changed settings here. To see what they do, press Undo everything at the bottom of Home and restart, then measure before. To test only new changes, measure now.", "L'app ha già modificato impostazioni su questo PC. Per vedere il loro effetto, premi Ripristina tutto in fondo alla Home e riavvia, poi misura il prima. Per provare solo nuove modifiche, misura adesso.");
            if (warn != null)
            {
                TextBlock t = Text(warn, Warn, 13.5);
                t.Margin = new Thickness(0, 0, 0, 14);
                top.Children.Add(t);
            }
            WrapPanel buttons = new WrapPanel();
            Button go = new Button { Content = next ? Txt.T("Measure after", "Misura il dopo") : Txt.T("Measure before", "Misura il prima"), Style = (Style)Window.FindResource("Primary"), Tag = next ? "bench-after" : "bench-before", Margin = new Thickness(0, 0, 14, 0) };
            go.Click += async (s, e) => await MeasurePc(next);
            buttons.Children.Add(go);
            if (next)
            {
                Button over = StartOver(false);
                over.Margin = new Thickness(0, 0, 10, 0);
                buttons.Children.Add(over);
                Button copy = new Button { Content = Txt.T("Copy result", "Copia risultato"), VerticalAlignment = VerticalAlignment.Center, Tag = "bench-copy" };
                copy.Click += (s, e) => CopyBench(before, null);
                buttons.Children.Add(copy);
            }
            top.Children.Add(buttons);
            TextBlock what = Text(Txt.T("Takes about 45 seconds. Close other programs and do not use the PC meanwhile. Writes a 256 MB temporary file that deletes itself.", "Dura circa 45 secondi. Chiudi gli altri programmi e non usare il PC nel frattempo. Scrive un file temporaneo di 256 MB che si elimina da solo."), Soft, 13);
            what.Margin = new Thickness(0, 12, 0, 0);
            top.Children.Add(what);
            if (next)
            {
                bool today = Moment(before).Date == DateTime.Today;
                top.Children.Add(BenchLine(Txt.T("First measurement: ", "Prima misura: ") + Date(before) + "." + (today ? "" : Txt.T(" That was another day: updates and other programs may have changed something too.", " Era un altro giorno: anche aggiornamenti e altri programmi possono aver cambiato qualcosa.")), today ? Soft : Warn));
            }
            return top;
        }

        UIElement BenchStep(string number, bool done, string title, string text)
        {
            TextBlock sign = done ? Icon("\uE73E", Good, 13) : Text(number, Accent, 13.5, true);
            sign.HorizontalAlignment = HorizontalAlignment.Center;
            sign.VerticalAlignment = VerticalAlignment.Center;
            if (done) AutomationProperties.SetName(sign, Txt.T("Done", "Fatto"));
            DockPanel p = new DockPanel { Margin = new Thickness(0, 0, 16, 0) };
            p.Children.Add(new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = Tint, Margin = new Thickness(0, 1, 11, 0), VerticalAlignment = VerticalAlignment.Top, Child = sign });
            p.Children.Add(Words(title, text));
            return p;
        }

        Button StartOver(bool ask)
        {
            Button b = new Button { Content = Txt.T("Start over", "Ricomincia"), VerticalAlignment = VerticalAlignment.Center, Tag = "bench-reset" };
            b.Click += (s, e) =>
            {
                if (!ask || Question(Txt.T("Delete both measurements and start over?", "Eliminare entrambe le misure e ricominciare?"), Txt.T("Start over", "Ricomincia"), Txt.T("Keep them", "Mantieni"))) KeepBench(null, null);
            };
            return b;
        }

        void KeepBench(Benchmark.Result before, Benchmark.Result after)
        {
            choices.BenchBefore = before;
            choices.BenchAfter = after;
            if (memory != null) memory.Save();
            Say(null, null);
            Count(); // Home says when there is no first measurement
            Redraw("benchmark", BenchmarkPage);
            menu["benchmark"].Focus(); // the pressed button is gone
        }

        /// The answer in plain words: a headline, then its lines.
        static List<string> BenchWords(Benchmark.Result before, Benchmark.Result after, out Benchmark.Change change)
        {
            change = Benchmark.Change.Same;
            string differs = Benchmark.Differs(before, after);
            if (differs != null) return new List<string> { Txt.T("These two cannot be compared", "Le due misure non sono confrontabili"), differs };
            List<Benchmark.Measure> both = Benchmark.All.Where(m => Benchmark.Of(before, m) != null && Benchmark.Of(after, m) != null).ToList();
            if (both.Count == 0) return new List<string> { Txt.T("Nothing to compare", "Niente da confrontare"), Txt.T("No test has a result both before and after.", "Nessuna prova ha un risultato sia prima sia dopo.") };
            Func<Benchmark.Change, List<Benchmark.Measure>> those = c => both.Where(m => Benchmark.Compare(m, Benchmark.Of(before, m), Benchmark.Of(after, m)) == c).ToList();
            List<Benchmark.Measure> better = those(Benchmark.Change.Better), worse = those(Benchmark.Change.Worse), uneven = those(Benchmark.Change.Unsteady);
            Func<int, string> of = n => n + (Txt.Italian ? (n == 1 ? " prova su " : " prove su ") + both.Count : " of " + both.Count + (both.Count == 1 ? " test" : " tests"));
            List<string> w = new List<string>();
            if (uneven.Count == both.Count) return new List<string> { Txt.T("Too uneven to tell", "Troppo variabile"), Txt.T("The rounds differ too much from each other. Close other programs and measure again.", "I giri sono troppo diversi tra loro. Chiudi gli altri programmi e misura di nuovo.") };
            if (better.Count + worse.Count == 0)
            {
                w.Add(Txt.T("No clear difference", "Nessuna differenza netta"));
                w.Add(Txt.T("That is a normal result: many settings do not change raw speed, and small changes cannot be told from the usual ups and downs.", "È un risultato normale: molte impostazioni non cambiano la velocità pura, e le piccole variazioni non si distinguono dalle solite oscillazioni."));
            }
            else if (worse.Count == 0) w.Add(Txt.T("Clearly better in ", "Nettamente meglio in ") + of(better.Count));
            else if (better.Count == 0) w.Add(Txt.T("Clearly worse in ", "Nettamente peggio in ") + of(worse.Count));
            else w.Add(Txt.Italian ? "Meglio in " + of(better.Count) + ", peggio in " + worse.Count : "Better in " + better.Count + ", worse in " + of(worse.Count));
            if (better.Count == 0 || worse.Count == 0) change = better.Count > 0 ? Benchmark.Change.Better : worse.Count > 0 ? Benchmark.Change.Worse : Benchmark.Change.Same;
            // All of them: the headline has said it.
            if (better.Count > 0 && better.Count < both.Count) w.Add(Txt.T("Better: ", "Meglio: ") + Names(better) + ".");
            if (worse.Count > 0 && worse.Count < both.Count) w.Add(Txt.T("Worse: ", "Peggio: ") + Names(worse) + ".");
            if (uneven.Count > 0) w.Add(Txt.T("Too uneven to tell: ", "Troppo variabile: ") + Names(uneven) + ".");
            if (better.Count + worse.Count > 0 && better.Count + worse.Count + uneven.Count < both.Count) w.Add(Txt.T("The others show no clear difference.", "Nelle altre nessuna differenza netta."));
            return w;
        }

        /// The first measurement is there, something was applied and the PC restarted. Only the second one is missing.
        bool BenchWaits()
        {
            Benchmark.Result before = choices.BenchBefore;
            if (choices.BenchAfter != null || !Benchmark.Usable(before) || before.Version != Benchmark.Version || PcStarted().Ticks < before.When || !scan.Rows.Any(r => r.HasUndo)) return false;
            ILookup<string, string> net = Net(before, null);
            return net != null && net["apply"].Any();
        }

        /// When the two cannot be compared: another second measurement does not help if the first one is the odd one.
        static bool AfterHelps(Benchmark.Result before, Benchmark.Result after)
        {
            return before.Version == after.Version && before.Pc == after.Pc && (before.Battery != after.Battery || after.Busy > before.Busy);
        }

        /// What to press when the two cannot be compared.
        static string BenchNext(Benchmark.Result before, Benchmark.Result after)
        {
            if (after.Version != Benchmark.Version) return Txt.T("Press Start over to measure again.", "Premi Ricomincia per misurare di nuovo.");
            if (AfterHelps(before, after))
            {
                if (before.Battery != after.Battery) return after.Battery ? Txt.T("Plug the PC in, then press Measure after again.", "Collega l'alimentatore, poi premi Misura di nuovo il dopo.")
                    : Txt.T("Unplug the power cable, then press Measure after again.", "Scollega l'alimentatore, poi premi Misura di nuovo il dopo.");
                return Txt.T("Close other programs, then press Measure after again.", "Chiudi gli altri programmi, poi premi Misura di nuovo il dopo.");
            }
            return Txt.T("The first measurement no longer helps. Press Use this as the new before to compare your next change with this one.", "La prima misura non serve più. Premi Usa come nuovo \"prima\" per confrontare la prossima modifica con questa.");
        }

        /// Undoing only helps against what was applied in between.
        string BenchWorse(Benchmark.Result before, Benchmark.Result after)
        {
            ILookup<string, string> net = Net(before, after);
            if (net != null && !net["apply"].Any()) return net["undo"].Any() ? Txt.T("If it stays worse, the cause may be what you undid: you can apply it again.", "Se resta peggio, la causa può essere ciò che hai ripristinato: puoi applicarlo di nuovo.")
                : Txt.T("This app applied nothing in between, so the cause may be an update or another program.", "Nel frattempo l'app non ha applicato nulla: la causa può essere un aggiornamento o un altro programma.");
            return scan.Rows.Any(r => r.HasUndo) ? Txt.T("If it stays worse, you can go back: Undo everything at the bottom of Home, or Undo next to a single setting.", "Se resta peggio puoi tornare indietro: Ripristina tutto in fondo alla Home, o Ripristina accanto a una singola impostazione.")
                : Txt.T("This app has nothing to undo right now, so the cause may be an update or another program.", "Al momento l'app non ha nulla da ripristinare: la causa può essere un aggiornamento o un altro programma.");
        }

        StackPanel BenchVerdict(Benchmark.Result before, Benchmark.Result after)
        {
            Benchmark.Change change;
            List<string> words = BenchWords(before, after, out change);
            bool compared = Benchmark.Differs(before, after) == null, old = before.Version != Benchmark.Version;
            StackPanel top = new StackPanel();
            TextBlock head = Text(words[0], change == Benchmark.Change.Better ? Good : change == Benchmark.Change.Worse || !compared ? Warn : Brushes.White, 24, true);
            TextOptions.SetTextFormattingMode(head, TextFormattingMode.Ideal);
            AutomationProperties.SetHeadingLevel(head, AutomationHeadingLevel.Level2);
            top.Children.Add(head);
            foreach (string line in words.Skip(1)) top.Children.Add(BenchLine(line, White));
            if (!compared) top.Children.Add(BenchLine(BenchNext(before, after), White));
            if (compared && Benchmark.All.Any(m => Benchmark.Compare(m, Benchmark.Of(before, m), Benchmark.Of(after, m)) == Benchmark.Change.Worse))
                top.Children.Add(BenchLine(Txt.T("Measure after again to be sure. ", "Per sicurezza misura di nuovo il dopo. ") + BenchWorse(before, after), Warn));
            if (compared) foreach (string line in Between(before, after, false)) top.Children.Add(BenchLine(line, Soft));
            if (compared && after.NoRestart) top.Children.Add(BenchLine(Txt.T("The PC was not restarted in between. Settings that need a restart do not count yet.", "Il PC non è stato riavviato tra le due. Le impostazioni che richiedono un riavvio non contano ancora."), Warn));
            if (compared && Moment(before).Date != Moment(after).Date) top.Children.Add(BenchLine(Txt.T("Measured on different days: updates and other programs may have changed something too.", "Misurato in giorni diversi: anche aggiornamenti e altri programmi possono aver cambiato qualcosa."), Warn));
            if (compared && old) top.Children.Add(BenchLine(Txt.T("The benchmark has changed since then. To measure again, start over.", "Da allora il benchmark è cambiato. Per misurare di nuovo, ricomincia."), Warn));
            top.Children.Add(BenchLine(Txt.T("Before: ", "Prima: ") + Date(before) + ".  " + Txt.T("After: ", "Dopo: ") + Date(after) + ".", Soft));

            WrapPanel buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, -8) };
            Action<string, string, Action> add = (tag, text, press) =>
            {
                Button b = new Button { Content = text, Tag = tag, Margin = new Thickness(0, 0, 10, 8) };
                b.Click += (s, e) => press();
                buttons.Children.Add(b);
            };
            // The one that helps comes first.
            bool again = compared || AfterHelps(before, after);
            Action measure = () => { if (!old) add("bench-after", Txt.T("Measure after again", "Misura di nuovo il dopo"), async () => await MeasurePc(true)); };
            if (again) measure();
            if (after.Version == Benchmark.Version) add("bench-swap", Txt.T("Use this as the new before", "Usa come nuovo \"prima\""), () => KeepBench(after, null));
            if (!again) measure();
            add("bench-copy", Txt.T("Copy result", "Copia risultato"), () => CopyBench(before, after));
            Button over = StartOver(true);
            over.Margin = new Thickness(0, 0, 0, 8);
            buttons.Children.Add(over);
            top.Children.Add(buttons);
            return top;
        }

        /// Ids of what this app applied and undid between the two, from its history. What was done and taken back again does not count. Null when the history cannot be read.
        ILookup<string, string> Net(Benchmark.Result before, Benchmark.Result after)
        {
            List<History.Entry> log;
            try { log = History.Read(engine.LogFile); } catch (Exception) { return null; }
            log.Reverse(); // oldest first
            return log.Where(e => e.When > Moment(before) && (after == null || e.When < Moment(after))).SelectMany(e => e.Items.Where(i => i.Outcome == "Done").Select(i => new { i.Id, e.Action }))
                .GroupBy(x => x.Id).Where(g => g.First().Action == g.Last().Action).Select(g => g.First()).ToLookup(x => x.Action, x => x.Id);
        }

        List<string> Between(Benchmark.Result before, Benchmark.Result after, bool toShare)
        {
            ILookup<string, string> net = Net(before, after);
            List<string> lines = new List<string>();
            if (net == null) return lines;
            foreach (string action in new[] { "apply", "undo" })
            {
                List<string> ids = net[action].ToList();
                if (ids.Count == 0) continue;
                // Games and startup apps give away what is installed, so a text to share only counts them.
                List<string> names = ids.Select(id => scan.Rows.FirstOrDefault(r => r.Tweak.Id == id)).Where(r => r != null && !(toShare && r.Tweak.Id.Contains("|"))).Select(r => r.Tweak.Title.ToString()).Take(8).ToList();
                int more = ids.Count - names.Count;
                lines.Add((action == "apply" ? Txt.T("Applied in between: ", "Applicato nel frattempo: ") : Txt.T("Undone in between: ", "Ripristinato nel frattempo: ")) + string.Join("; ", names)
                    + (more == 0 ? "" : names.Count == 0 ? more + (more == 1 ? Txt.T(" setting", " impostazione") : Txt.T(" settings", " impostazioni")) : Txt.T(" and ", " e ") + more + Txt.T(" more", more == 1 ? " altra" : " altre")) + (more == 0 || toShare ? "." : Txt.T(". History has them all.", ". Le trovi tutte nella Cronologia.")));
            }
            if (lines.Count == 0) lines.Add(Txt.T("This app changed no settings in between.", "Nel frattempo l'app non ha modificato impostazioni."));
            return lines;
        }

        // ----- one test -----

        static string One(Benchmark.Measure m, List<double> v) { return v == null ? "\u2013" : Number(Benchmark.Middle(v), m.Digits); }
        static string Values(Benchmark.Measure m, List<double> before, List<double> after) { return One(m, before) + " \u2192 " + One(m, after) + " " + m.Unit; }

        static string Verdict(Benchmark.Measure m, List<double> before, List<double> after)
        {
            if (before == null || after == null) return Txt.T("Not measured", "Non misurato");
            Benchmark.Change c = Benchmark.Compare(m, before, after);
            string much = Math.Round(Math.Abs(Benchmark.Gain(m, before, after))).ToString(Culture) + " %";
            return c == Benchmark.Change.Better ? Txt.T("Better +", "Meglio +") + much : c == Benchmark.Change.Worse ? Txt.T("Worse -", "Peggio -") + much : c == Benchmark.Change.Unsteady ? Txt.T("Too uneven to tell", "Troppo variabile") : Txt.T("No clear difference", "Nessuna differenza netta");
        }

        Border BenchRow(Benchmark.Measure m, List<double> before, List<double> after, bool both, bool compared)
        {
            DockPanel left = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            TextBlock icon = Icon(m.Icon, Soft, 18);
            icon.Margin = new Thickness(0, 0, 14, 0);
            left.Children.Add(icon);
            left.Children.Add(Words(m.Name.ToString(), m.Note.ToString()));

            StackPanel side = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
            TextBlock value = Text(both ? Values(m, before, after) : One(m, before) + " " + m.Unit, White, 14.5, true);
            value.TextWrapping = TextWrapping.NoWrap;
            value.VerticalAlignment = VerticalAlignment.Center;
            string unit = m.Unit + ": " + UnitText(m.Unit) + ". " + (m.LessIsBetter ? Txt.T("Less is better.", "Meno è meglio.") : Txt.T("More is better.", "Più è meglio."));
            value.ToolTip = unit;
            AutomationProperties.SetHelpText(value, unit);
            if (!compared) { side.Children.Add(value); return Card(left, side); }

            side.Width = 324;
            bool measured = before != null && after != null;
            Benchmark.Change c = Benchmark.Compare(m, before, after);
            Border pill = Pill(Verdict(m, before, after), c == Benchmark.Change.Better ? Good : c == Benchmark.Change.Worse ? Warn : Soft);
            pill.ToolTip = !measured ? Txt.T("The test could not run one of the two times.", "Una delle due volte la prova non è riuscita.")
                : c == Benchmark.Change.Unsteady ? Txt.T("The rounds differ too much from each other. Close other programs and measure again.", "I giri sono troppo diversi tra loro. Chiudi gli altri programmi e misura di nuovo.")
                : Txt.T("Counts only above ", "Conta solo sopra il ") + m.Noise.ToString(Culture) + Txt.T(" %, and when the rounds before and after do not overlap.", " % e se i giri di prima e dopo non si sovrappongono.");
            AutomationProperties.SetHelpText(pill.Child, (string)pill.ToolTip);
            DockPanel line = new DockPanel();
            DockPanel.SetDock(pill, Dock.Right);
            line.Children.Add(pill);
            line.Children.Add(value);
            side.Children.Add(line);
            if (measured) side.Children.Add(new Dots(m, before, after, 324));
            return Card(left, side);
        }

        static Ellipse Dot(bool after) { return new Ellipse { Width = 8, Height = 8, Stroke = after ? Accent : Soft, StrokeThickness = 1.5, Fill = after ? Accent : Panel }; }

        static WrapPanel BenchLegend()
        {
            WrapPanel p = new WrapPanel { Margin = new Thickness(2, -6, 0, 12) };
            foreach (bool after in new[] { false, true })
            {
                Ellipse dot = Dot(after);
                dot.Margin = new Thickness(0, 1, 7, 0);
                p.Children.Add(dot);
                TextBlock t = Text(after ? Txt.T("after", "dopo") : Txt.T("before", "prima"), Soft, 13);
                t.Margin = new Thickness(0, 0, 16, 0);
                p.Children.Add(t);
            }
            p.Children.Add(Text(Txt.T("One dot per round. Further right is better.", "Un punto per giro. Più a destra è meglio."), Soft, 13));
            return p;
        }

        /// Every round as a dot, before above after on the same scale, so it can be seen whether they overlap.
        public class Dots : Canvas
        {
            public Dots(Benchmark.Measure m, List<double> before, List<double> after, double width)
            {
                Width = width; Height = 26; Margin = new Thickness(0, 7, 0, 0); Background = Brushes.Transparent;
                for (int i = 0; i < 2; i++)
                {
                    Rectangle rail = new Rectangle { Width = width, Height = 1, Fill = Line };
                    SetTop(rail, 5 + i * 14);
                    Children.Add(rail);
                    foreach (double v in i == 0 ? before : after)
                    {
                        Ellipse dot = Dot(i == 1);
                        SetLeft(dot, Place(m, before, after, v) * (width - dot.Width));
                        SetTop(dot, 1.5 + i * 14);
                        Children.Add(dot);
                    }
                }
                Func<List<double>, string> range = v => Number(v.Min(), m.Digits) + Txt.T(" to ", " - ") + Number(v.Max(), m.Digits);
                string text = Txt.T("Rounds before: ", "Giri prima: ") + range(before) + Txt.T(", after: ", ", dopo: ") + range(after) + " " + m.Unit + ".";
                ToolTip = text;
                AutomationProperties.SetName(this, text);
            }

            /// From 0, worst, to 1, best. Never narrower than the noise of the test, or a tiny change would look big.
            public static double Place(Benchmark.Measure m, List<double> before, List<double> after, double v)
            {
                double low = Math.Min(before.Min(), after.Min()), high = Math.Max(before.Max(), after.Max()), middle = low + (high - low) / 2, half = Math.Max((high - low) / 2, middle * m.Noise / 100);
                double at = half > 0 ? (v - middle + half) / (2 * half) : 0.5;
                return m.LessIsBetter ? 1 - at : at;
            }

            protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }

            class Peer : FrameworkElementAutomationPeer
            {
                public Peer(FrameworkElement owner) : base(owner) { }
                protected override AutomationControlType GetAutomationControlTypeCore() { return AutomationControlType.Image; }
                protected override string GetClassNameCore() { return "Dots"; }
            }
        }

        void CopyBench(Benchmark.Result before, Benchmark.Result after)
        {
            try { Copy(BenchText(before, after)); Say(Txt.T("Result copied. It leaves out your name and the name of the PC.", "Risultato copiato. Non contiene il tuo nome né quello del PC."), Good); }
            catch (Exception x) { Say(Txt.T("Could not copy: ", "Copia non riuscita: ") + x.Message, Bad); }
        }

        /// What Copy result puts on the clipboard. After is null when there is only one measurement.
        string BenchText(Benchmark.Result before, Benchmark.Result after)
        {
            Benchmark.Change change;
            List<string> t = new List<string> { "PC Optimizer - Benchmark" };
            // Without the parts nobody else can tell what the numbers mean.
            foreach (string pc in new[] { before, after }.Where(r => r != null && r.Pc != null).Select(r => r.Pc).Distinct()) t.Add("PC: " + Regex.Replace(Report.Redact(pc), @"\| (\d+)$", "| Windows build $1"));
            bool compared = after != null && Benchmark.Differs(before, after) == null;
            if (after == null) t.Add(Txt.T("Measured: ", "Misurato: ") + Date(before));
            else
            {
                t.AddRange(new[] { Txt.T("Before: ", "Prima: ") + Date(before), Txt.T("After: ", "Dopo: ") + Date(after), "" });
                t.AddRange(BenchWords(before, after, out change));
                if (compared) t.AddRange(Between(before, after, true));
            }
            t.Add("");
            foreach (Benchmark.Measure m in Benchmark.All)
            {
                List<double> b = Benchmark.Of(before, m), a = Benchmark.Of(after, m);
                if (b != null || a != null) t.Add(m.Name + ": " + (after == null ? One(m, b) + " " + m.Unit : Values(m, b, a)) + (compared ? " (" + Verdict(m, b, a) + ")" : ""));
            }
            t.Add("");
            t.Add(Txt.T("Measures the PC itself, not the FPS inside a game.", "Misura il PC, non gli FPS dentro un gioco."));
            return string.Join("\r\n", t);
        }

        // ----- measuring -----

        /// Why a measurement right now would say little, or nothing.
        string BenchDoubt(int load, bool battery)
        {
            string s = "";
            if (load > BusyFrom) s += Txt.T("Other programs are using ", "Processore già occupato da altri programmi: ") + load + Txt.T(" % of the processor.", " %.") + "\n";
            if (battery) s += Txt.T("The PC runs on battery and may limit its speed.", "Il PC funziona a batteria e può limitare la sua velocità.") + "\n";
            if (DateTime.UtcNow - PcStarted() < TimeSpan.FromMinutes(JustStarted)) s += Txt.T("The PC has just started and may still be loading. Better wait 2 minutes.", "Il PC si è appena avviato e può essere ancora al lavoro. Meglio aspettare 2 minuti.") + "\n";
            return s;
        }

        /// Adds a line and a Cancel button to the progress page. Esc presses it too.
        void CanCancel(string note, string tag, Action press)
        {
            ContentControl host = Find<ContentControl>("Page");
            StackPanel all = (StackPanel)host.Content;
            TextBlock wait = Text(note, Soft, 13);
            wait.TextAlignment = TextAlignment.Center;
            wait.Margin = new Thickness(0, 6, 0, 18);
            all.Children.Add(wait);
            Button cancel = new Button { Content = Txt.T("Cancel", "Annulla"), HorizontalAlignment = HorizontalAlignment.Center, Tag = tag, IsCancel = true };
            cancel.Click += (s, e) => { cancel.IsEnabled = false; wait.Text = Txt.T("Stopping. This can take a few seconds.", "Interruzione in corso. Può servire qualche secondo."); Announce(wait); press(); };
            all.Children.Add(cancel);
            host.IsEnabled = true; // for Cancel, the only thing on it
        }

        async Task MeasurePc(bool after)
        {
            if (busy) return;
            if (benchRun != null && !benchRun.IsCompleted) { Say(Txt.T("The last measurement is still stuck in one test. Restart the PC, then measure again.", "L'ultima misura è ancora bloccata in una prova. Riavvia il PC, poi misura di nuovo."), Warn); return; }
            Say(null, null);
            SetBusy(true);
            Working(Txt.T("Measuring your PC", "Misura del PC"), Txt.T("Looking at what else is running...", "Controllo cos'altro è in esecuzione..."));
            bool stop = false;
            TaskCompletionSource<bool> gaveUp = new TaskCompletionSource<bool>();
            CanCancel(Txt.T("About 45 seconds. Please do not use the PC meanwhile.", "Circa 45 secondi. Nel frattempo non usare il PC."), "bench-cancel", async () => { stop = true; await Task.Delay(BenchPatience); gaveUp.TrySetResult(true); });

            string error = null, game = null;
            bool done = false, kept = true;
            Action<string, int, int> step = (text, now, total) =>
            {
                if (stop) throw new OperationCanceledException();
                Window.Dispatcher.BeginInvoke(new Action(() => ShowStep(text, now, total)));
            };
            // Nothing is changed, so the window may be closed meanwhile. A half measurement is never saved.
            EventHandler closed = (s, e) => stop = true;
            Window.Closed += closed;
            scanning = true;
            try
            {
                game = (await Task.Run(LookAtRam)).Games.FirstOrDefault();
                string doubt = game != null || stop ? "" : BenchDoubt(await Task.Run(PcLoad), OnBattery());
                if (doubt != "" && !stop) stop = !Question(doubt + "\n" + Txt.T("The result would be less reliable. Measure anyway?", "Il risultato sarebbe meno affidabile. Misurare comunque?"), Txt.T("Measure anyway", "Misura comunque"), Txt.T("Cancel", "Annulla"));
                if (game == null && !stop)
                {
                    Task<Benchmark.Result> run = Task.Run(() => RunBenchmark(step));
                    benchRun = run;
                    // A drive or a graphics driver that hangs never answers. Then its thread is left behind: it stops and cleans up if it ever goes on, or ends with the app.
                    await Task.WhenAny(run, Task.Delay(Benchmark.Longest + BenchPatience), gaveUp.Task);
                    bool hangs = !run.IsCompleted;
                    if (hangs && !stop) throw new InvalidOperationException(Txt.T("it took too long. Perhaps the PC went to sleep, or the drive or graphics card did not answer", "è durata troppo. Forse il PC è andato in sospensione, oppure il disco o la scheda video non ha risposto"));
                    Benchmark.Result r = hangs ? null : await run;
                    // One that started meanwhile took its share, so these values are worth nothing.
                    game = (await Task.Run(LookAtRam)).Games.FirstOrDefault();
                    if (game == null && !stop)
                    {
                        if (!Benchmark.Usable(r)) throw new InvalidOperationException(Txt.T("no test could run on this PC", "nessuna prova è riuscita su questo PC"));
                        if (after) { r.NoRestart = PcStarted().Ticks < choices.BenchBefore.When; choices.BenchAfter = r; }
                        else { choices.BenchBefore = r; choices.BenchAfter = null; }
                        // At once: the PC may restart next.
                        if (memory != null) kept = memory.Save();
                        done = true;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { error = e.Message; }
            finally { Window.Closed -= closed; scanning = false; SetBusy(false); }
            pages["benchmark"] = BenchmarkPage();
            Show("benchmark");
            Window.UpdateLayout();
            menu["benchmark"].Focus();
            Benchmark.Change change;
            if (error != null) Say(Txt.T("Could not measure: ", "Misura non riuscita: ") + error.TrimEnd('.') + ".", Bad);
            else if (game != null) Say(Txt.T("A game is running, so nothing was measured. Close it first: ", "Un gioco è in esecuzione, quindi non è stato misurato nulla. Prima chiudilo: ") + game + ".", Warn);
            else if (!done) Say(Txt.T("Cancelled. Nothing was saved.", "Annullato. Non è stato salvato nulla."), Warn);
            else if (!kept) Say(Txt.T("Measured, but the result could not be saved. It is gone when you close the app or restart the PC.", "Misura riuscita, ma il risultato non è stato salvato. Si perde quando chiudi l'app o riavvii il PC."), Bad);
            else if (after) Say(Txt.T("Done. ", "Fatto. ") + BenchWords(choices.BenchBefore, choices.BenchAfter, out change)[0] + ".", Soft);
            else Say(Txt.T("Done and saved. Now apply your level on Home and restart the PC, then open this page again and press Measure after.", "Fatto e salvato. Ora applica il tuo livello nella Home e riavvia il PC, poi riapri questa pagina e premi Misura il dopo."), Good);
        }
    }
}
