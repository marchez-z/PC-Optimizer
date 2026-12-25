// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace PCOptimizer
{
    /// Measures the PC itself, before and after a change. Changes no setting and needs no administrator.
    public static partial class Benchmark
    {
        public class Measure
        {
            public string Id, Unit, Icon;
            public Txt Name, Note;
            public bool LessIsBetter;
            /// Two measurements of an unchanged PC can differ by this much, in percent: at least 1.5 times what seven of them showed. A restart in between can add more.
            public double Noise;
            public int Digits;
            /// Gives one value, or throws when this PC cannot do it.
            public Func<Tools, double> Run;
        }

        /// One measurement of the PC: every value of every round, so it stays visible how much they differ.
        public class Result
        {
            public long When;
            /// The test version, and the processor, graphics cards, RAM and Windows build it was measured with.
            public int Version;
            public string Pc;
            public bool Battery;
            /// How much of the processor other programs used meanwhile, in percent.
            public int Busy;
            /// The second one of two: Windows had not been restarted since the first.
            public bool NoRestart;
            public Dictionary<string, List<double>> Values = new Dictionary<string, List<double>>();
        }

        public enum Change { Same, Better, Worse, Unsteady }

        /// Goes up when a measure changes, so its values cannot be compared with older ones.
        public const int Version = 1;
        public const int Rounds = 5;
        /// Other programs used this much more of the processor in one of two measurements, in percent.
        const int Busier = 10;
        /// A run that takes longer was held up, for example because the PC slept.
        internal static TimeSpan Longest = TimeSpan.FromMinutes(3);
        internal static Func<bool> Unplugged = Native.OnBattery;
        internal static Func<long> Others = OtherTime;

        public static readonly List<Measure> All = new List<Measure>
        {
            new Measure { Id = "cpu-one", Icon = "\uE950", Name = new Txt("Processor, one core", "Processore, un core"), Note = new Txt("Work that only one core can do, as in some games.", "Lavoro che può fare un solo core, come in alcuni giochi."), Unit = "M/s", Noise = 5, Run = t => Cpu(1, 700) },
            new Measure { Id = "cpu-all", Icon = "\uE950", Name = new Txt("Processor, all cores", "Processore, tutti i core"), Note = new Txt("Work shared by all cores, such as playing and streaming at once.", "Lavoro diviso tra tutti i core, come giocare e trasmettere insieme."), Unit = "M/s", Noise = 6, Run = t => Cpu(Environment.ProcessorCount, 900) },
            new Measure { Id = "memory", Icon = "\uEEA0", Name = new Txt("Memory delay", "Ritardo della memoria"), Note = new Txt("How long the processor waits for something in RAM.", "Quanto aspetta il processore per leggere dalla RAM."), Unit = "ns", LessIsBetter = true, Noise = 5, Digits = 1, Run = t => t.Memory(500) },
            new Measure { Id = "graphics", Icon = "\uE7F4", Name = new Txt("Graphics card", "Scheda video"), Note = new Txt("Raw computing speed, not the FPS of a game.", "Pura velocità di calcolo, non gli FPS di un gioco."), Unit = "TFLOPS", Noise = 4, Digits = 2, Run = t => t.Graphics(700) },
            new Measure { Id = "drive-small", Icon = "\uEDA2", Name = new Txt("Drive, small files", "Disco, file piccoli"), Note = new Txt("Matters most when Windows, apps and games start.", "Conta soprattutto quando si avviano Windows, app e giochi."), Unit = "MB/s", Noise = 18, Digits = 1, Run = t => t.Drive(4096, 500) },
            new Measure { Id = "drive-large", Icon = "\uEDA2", Name = new Txt("Drive, large files", "Disco, file grandi"), Note = new Txt("Copying videos and loading large maps.", "Copiare video e caricare mappe grandi."), Unit = "MB/s", Noise = 9, Run = t => t.Drive(1 << 20, 500) },
            new Measure { Id = "wake", Icon = "\uE916", Name = new Txt("Reaction time", "Tempo di reazione"), Note = new Txt("How long Windows needs to wake a waiting program. Millionths of a second: too short to feel.", "Quanto impiega Windows a svegliare un programma in attesa. Milionesimi di secondo: troppo pochi per sentirli."), Unit = "µs", LessIsBetter = true, Noise = 15, Digits = 1, Run = t => Wake(800) },
            new Measure { Id = "start", Icon = "\uE768", Name = new Txt("Opening a program", "Apertura di un programma"), Note = new Txt("A tiny Windows program, opened again and again.", "Un piccolo programma di Windows, aperto più volte."), Unit = "ms", LessIsBetter = true, Noise = 10, Digits = 1, Run = t => Start(700) }
        };

        // ----- comparing -----

        /// The middle value: one round that was disturbed does not count.
        public static double Middle(List<double> values)
        {
            List<double> v = values.OrderBy(x => x).ToList();
            return v.Count == 0 ? 0 : v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
        }

        /// In percent of before. Above zero is always better, also where less is better.
        public static double Gain(Measure m, List<double> before, List<double> after)
        {
            double b = Middle(before), a = Middle(after);
            if (b <= 0 || a <= 0) return 0;
            return (m.LessIsBetter ? (b - a) / b : (a - b) / b) * 100;
        }

        /// Only a change larger than what an unchanged PC shows, and with every round of one side beyond every round of the other.
        /// By chance alone that happens to 1 in 126 comparisons of five rounds, without the limit.
        public static Change Compare(Measure m, List<double> before, List<double> after)
        {
            if (before == null || after == null || before.Count < 3 || after.Count < 3) return Change.Same;
            if (Spread(before) > 2 * m.Noise || Spread(after) > 2 * m.Noise) return Change.Unsteady;
            double gain = Gain(m, before, after);
            if (Math.Abs(gain) < m.Noise) return Change.Same;
            bool apart = after.Min() > before.Max() || after.Max() < before.Min();
            return !apart ? Change.Same : gain > 0 ? Change.Better : Change.Worse;
        }

        /// How far the rounds lie apart, in percent of the middle one. With four or more, one that was disturbed does not count at each end.
        internal static double Spread(List<double> values)
        {
            List<double> v = values.OrderBy(x => x).ToList();
            if (v.Count >= 4) v = v.GetRange(1, v.Count - 2);
            double middle = Middle(v);
            return middle <= 0 ? 0 : (v[v.Count - 1] - v[0]) / middle * 100;
        }

        /// Why two results say nothing about a change of settings. Null when they can be compared.
        public static string Differs(Result before, Result after)
        {
            if (before == null || after == null) return null;
            if (before.Version != after.Version) return Txt.T("Measured with another version of this benchmark.", "Misurato con un'altra versione di questo benchmark.");
            if (before.Pc != after.Pc) return Txt.T("Your hardware or Windows changed since the first measurement.", "L'hardware o Windows è cambiato dalla prima misura.");
            if (before.Battery != after.Battery) return Txt.T("One was measured on battery and the other one plugged in.", "Una misura è stata fatta a batteria e l'altra con l'alimentatore.");
            if (Math.Abs((long)before.Busy - after.Busy) >= Busier) return Txt.T("Other programs were much busier during one of the two measurements.", "Durante una delle due misure altri programmi lavoravano molto di più.");
            return null;
        }

        /// Whether a saved result can be used at all: the file it comes from can be damaged or written by hand.
        public static bool Usable(Result r)
        {
            return r != null && r.Values != null && r.When > 0 && r.When < DateTime.MaxValue.Ticks && All.Any(m => Of(r, m) != null);
        }

        public static List<double> Of(Result r, Measure m)
        {
            List<double> v;
            return r != null && r.Values != null && r.Values.TryGetValue(m.Id, out v) && v != null && v.Count > 0 && v.Count <= 100 && v.All(x => x > 0 && x < 1e12) ? v : null;
        }

        // ----- measuring -----

        /// Runs every measure in turn, Rounds times, so a short disturbance does not hit all rounds of one of them.
        /// Stops early when progress throws.
        public static Result Run(Action<string, int, int> progress) { return Run(All, Rounds, progress); }

        public static Result Run(List<Measure> measures, int rounds, Action<string, int, int> progress)
        {
            Result r = new Result { Version = Version, Pc = ThisPc(), Battery = Unplugged() };
            HashSet<string> failed = new HashSet<string>();
            int start = Environment.TickCount; // goes on while the PC sleeps
            long busy = Others();
            Throttling(1);
            try
            {
                using (Tools tools = new Tools())
                {
                    // The first round only wakes everything up: clocks rise and files are prepared.
                    for (int round = 0; round <= rounds; round++)
                        for (int n = 0; n < measures.Count; n++)
                        {
                            Measure m = measures[n];
                            progress(m.Name.ToString(), round * measures.Count + n, (rounds + 1) * measures.Count);
                            if (failed.Contains(m.Id)) continue;
                            double value = 0;
                            try { value = m.Run(tools); }
                            catch (Exception e) { if (!(e is COMException || e is Win32Exception || e is IOException || e is OutOfMemoryException || e is NotSupportedException || e is DllNotFoundException || e is EntryPointNotFoundException || e is UnauthorizedAccessException || e is TimeoutException)) throw; }
                            if (unchecked(Environment.TickCount - start) > Longest.TotalMilliseconds) throw new TimeoutException(Txt.T("It took more than 3 minutes, so the values say nothing. Perhaps the PC went to sleep.", "È durata più di 3 minuti, quindi i valori non dicono nulla. Forse il PC è andato in sospensione."));
                            if (Unplugged() != r.Battery) throw new InvalidOperationException(Txt.T("The power cable was plugged in or pulled out meanwhile, and that changes the speed.", "Nel frattempo l'alimentatore è stato collegato o scollegato, e questo cambia la velocità."));
                            if (value <= 0 || double.IsNaN(value) || double.IsInfinity(value)) { failed.Add(m.Id); r.Values.Remove(m.Id); continue; }
                            if (round == 0) continue;
                            List<double> all;
                            if (!r.Values.TryGetValue(m.Id, out all)) r.Values[m.Id] = all = new List<double>();
                            all.Add(value);
                        }
                }
            }
            finally
            {
                Throttling(0);
                GC.Collect(); // gives the 256 MB back
            }
            double ran = unchecked(Environment.TickCount - start) * 10000.0 * Environment.ProcessorCount;
            r.Busy = ran <= 0 ? 0 : (int)Math.Max(0, Math.Min(100, 100 * (Others() - busy) / ran));
            r.When = DateTime.UtcNow.Ticks;
            progress(Txt.T("Comparing", "Confronto"), 1, 1);
            return r;
        }

        /// What the values depend on besides the settings. Never a name of the PC or of a person.
        static string ThisPc()
        {
            // Remote Desktop, docking stations and streaming apps add cards that are none, and only as long as they are in use.
            IEnumerable<string> cards = Hardware.Gpus.Where(g => !Regex.IsMatch(g, "Virtual|Remote|DisplayLink|Indirect|Mirror", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
            return string.Join(" | ", Hardware.Cpu, string.Join(", ", cards.OrderBy(g => g, StringComparer.Ordinal)), Math.Round(Hardware.RamGb) + " GB", Hardware.Build.ToString());
        }

        /// Processor time that everything except this app has used since Windows started, in ten millionths of a second.
        static long OtherTime()
        {
            long idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return 0;
            using (Process me = Process.GetCurrentProcess()) return kernel + user - idle - me.TotalProcessorTime.Ticks;
        }

        /// 1: never at reduced speed because the window is covered or minimised. 0: Windows decides again. Only for this app.
        static void Throttling(int control)
        {
            try { SetProcessInformation(new IntPtr(-1), 4, new[] { 1, control, 0 }, 12); }
            catch (EntryPointNotFoundException) { }
        }

        /// How much of the processor is in use right now, in percent. Takes a second.
        public static int Load()
        {
            long idle, kernel, user, idle2, kernel2, user2;
            if (!GetSystemTimes(out idle, out kernel, out user)) return 0;
            Thread.Sleep(1000);
            if (!GetSystemTimes(out idle2, out kernel2, out user2)) return 0;
            long all = kernel2 - kernel + user2 - user; // idle time is part of kernel time
            return all <= 0 ? 0 : (int)Math.Max(0, Math.Min(100, 100 - 100 * (idle2 - idle) / all));
        }

        /// The value that this part of all lies below, from 0 to 1.
        static double Part(IEnumerable<double> values, double part)
        {
            List<double> v = values.OrderBy(x => x).ToList();
            return v.Count == 0 ? 0 : v[Math.Min(v.Count - 1, (int)(v.Count * part))];
        }

        static double Seconds(long ticks) { return ticks / (double)Stopwatch.Frequency; }

        /// Whole numbers, fractions and decisions, with data that fits in the processor's own cache.
        /// Gives the speed of every piece of 20 ms, in million steps a second.
        static void Work(int seed, long start, double[] speed)
        {
            int[] data = new int[4096];
            uint x = (uint)seed * 2654435761 + 1;
            double f = 1.1;
            int sum = 0;
            long before = start;
            for (int piece = 0; piece < speed.Length; piece++)
            {
                long steps = 0, until = start + Stopwatch.Frequency * 20 * (piece + 1) / 1000, now;
                do
                {
                    for (int i = 0; i < 20000; i++)
                    {
                        x ^= x << 13; x ^= x >> 17; x ^= x << 5;
                        int at = (int)(x & 4095);
                        sum += data[at];
                        if ((sum & 7) < 3) data[at] = (int)x; else f = f * 0.999 + Math.Sqrt(at + f);
                    }
                    steps += 20000;
                    now = Stopwatch.GetTimestamp();
                } while (now < until);
                speed[piece] = steps / Seconds(now - before) / 1e6;
                before = now;
            }
            data[0] = sum + (int)Math.Min(f, 1e9); // so the compiler cannot leave the work out
            GC.KeepAlive(data);
        }

        /// Million steps a second, of all threads together. Other programs only ever make a piece slower, so the slower ones do not count.
        internal static double Cpu(int threads, int ms)
        {
            double[][] speed = Enumerable.Range(0, threads).Select(n => new double[Math.Max(1, ms / 20)]).ToArray();
            Together(threads, (n, start) => Work(n + 1, start, speed[n]));
            return Part(Enumerable.Range(0, speed[0].Length).Select(piece => speed.Sum(s => s[piece])), 0.75);
        }

        /// Runs the same on several threads that start at the same moment. Their errors come out here: on a thread of its own an error would end the app.
        internal static void Together(int threads, Action<int, long> work)
        {
            Exception bad = null;
            long start = 0;
            bool all = false;
            List<Thread> running = new List<Thread>();
            using (ManualResetEvent go = new ManualResetEvent(false))
            using (CountdownEvent ready = new CountdownEvent(threads))
            {
                try
                {
                    for (int i = 0; i < threads; i++)
                    {
                        int n = i;
                        Thread t = new Thread(() =>
                        {
                            try
                            {
                                ready.Signal();
                                go.WaitOne();
                                if (all) work(n, start);
                            }
                            catch (Exception e) { Interlocked.CompareExchange(ref bad, e, null); }
                        }) { IsBackground = true };
                        t.Start();
                        running.Add(t);
                    }
                    ready.Wait();
                    all = true;
                }
                finally
                {
                    start = Stopwatch.GetTimestamp();
                    go.Set();
                    foreach (Thread t in running) t.Join();
                }
            }
            if (bad != null) ExceptionDispatchInfo.Capture(bad).Throw();
        }

        /// One thread wakes another that sleeps. The middle of many tries, in millionths of a second.
        internal static double Wake(int ms)
        {
            List<double> late = new List<double>(8192);
            Random random = new Random(1);
            long rung = 0;
            bool over = false;
            using (AutoResetEvent bell = new AutoResetEvent(false))
            using (AutoResetEvent answered = new AutoResetEvent(false))
                Together(2, (n, start) =>
                {
                    if (n == 0)
                    {
                        while (true)
                        {
                            if (!bell.WaitOne(5000)) throw new TimeoutException();
                            long now = Stopwatch.GetTimestamp();
                            if (Volatile.Read(ref over)) return;
                            late.Add(Seconds(now - Volatile.Read(ref rung)) * 1e6);
                            answered.Set();
                        }
                    }
                    long until = start + Stopwatch.Frequency * ms / 1000;
                    while (Stopwatch.GetTimestamp() < until)
                    {
                        // Long enough for the other one, and its core, to fall asleep.
                        long pause = Stopwatch.GetTimestamp() + Stopwatch.Frequency * random.Next(1000, 4000) / 1000000;
                        while (Stopwatch.GetTimestamp() < pause) Thread.SpinWait(20);
                        Volatile.Write(ref rung, Stopwatch.GetTimestamp());
                        bell.Set();
                        if (!answered.WaitOne(5000)) throw new TimeoutException();
                    }
                    Volatile.Write(ref over, true);
                    bell.Set();
                });
            return Middle(late);
        }

        /// Windows' own command prompt, told to close at once. No window appears.
        internal static double Start(int ms, string command = "/d /c exit", int limit = 5000)
        {
            ProcessStartInfo si = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), command) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
            List<double> each = new List<double>();
            Stopwatch all = Stopwatch.StartNew();
            while (all.ElapsedMilliseconds < ms || each.Count < 3)
            {
                Stopwatch one = Stopwatch.StartNew();
                using (Process p = Process.Start(si))
                    if (!p.WaitForExit(limit))
                    {
                        // Where a company forbids the command prompt, it waits for a key that nobody can press.
                        try { p.Kill(); } catch (InvalidOperationException) { } catch (Win32Exception) { }
                        throw new TimeoutException();
                    }
                each.Add(one.Elapsed.TotalMilliseconds);
            }
            return Middle(each);
        }

        /// What has to be prepared once and cleaned up at the end.
        public class Tools : IDisposable
        {
            int[] chain;
            readonly Random random = new Random(1);
            GraphicsCard card;
            DriveFile drive;
            Exception noDrive;
            internal string Folder = DriveFile.Folder;

            /// Follows a chain through 256 MB in an order nobody can guess, so no cache helps.
            public double Memory(int ms)
            {
                const int lines = 1 << 22, wide = 16; // 64 bytes, what the processor reads at once
                if (chain == null)
                {
                    // With less, Windows would start moving memory to the drive, and that is what would be measured.
                    long[] ram = { 64, 0, 0, 0, 0, 0, 0, 0 };
                    if (GlobalMemoryStatusEx(ram) && ram[2] < 1L << 30) throw new NotSupportedException("Too little free memory.");
                    int[] order = Enumerable.Range(0, lines).ToArray();
                    for (int i = lines - 1; i > 0; i--) { int j = random.Next(i), o = order[i]; order[i] = order[j]; order[j] = o; }
                    int[] made = new int[lines * wide];
                    for (int i = 0; i < lines; i++) made[i * wide] = order[i] * wide;
                    chain = made;
                }
                int[] c = chain;
                int at = random.Next(lines) * wide;
                // Other programs only ever make a piece of 10 ms slower, so the slower ones do not count.
                double[] pieces = new double[Math.Max(1, ms / 10)];
                for (int piece = 0; piece < pieces.Length; piece++)
                {
                    long steps = 0, start = Stopwatch.GetTimestamp(), until = start + Stopwatch.Frequency / 100, now;
                    do
                    {
                        for (int i = 0; i < 10000; i++) at = c[at];
                        steps += 10000;
                        now = Stopwatch.GetTimestamp();
                    } while (now < until);
                    pieces[piece] = Seconds(now - start) * 1e9 / steps;
                }
                GC.KeepAlive(at);
                return Part(pieces, 0.25);
            }

            /// Two measures share the file: when it cannot be made, the second one does not try again.
            public double Drive(int piece, int ms)
            {
                if (noDrive != null) throw new IOException(noDrive.Message, noDrive);
                try { if (drive == null) drive = new DriveFile(Folder, DriveFile.Megabytes, 8000); }
                catch (Exception e) { noDrive = e; throw; }
                return drive.Speed(piece, ms);
            }

            public double Graphics(int ms)
            {
                if (card == null) card = new GraphicsCard();
                return card.Speed(ms);
            }

            public void Dispose()
            {
                if (card != null) card.Dispose();
                if (drive != null) drive.Dispose();
                card = null;
                drive = null;
                chain = null;
            }
        }

        [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr process, int kind, int[] state, int size);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] long[] status);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    }
}
