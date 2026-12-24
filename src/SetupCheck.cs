// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Management;
using Microsoft.Win32;

namespace PCOptimizer
{
    /// One line of the PC check. Fact is what the copied report says.
    public class Check : Guide { public bool Fine; public string Fact; }

    /// Things no setting can fix: cables, memory sticks, BIOS switches, crashes, drives. Only reads, and needs no administrator.
    public static class SetupCheck
    {
        public const int Days = 30, RestartDays = 14, LowSpaceGb = 20;

        /// What was read. Null, empty or 0 means unknown, and then there is no line about it.
        public class Facts
        {
            public bool? SecureBoot, Tpm2;
            /// The graphics card behind each monitor in use.
            public List<string> Screens = new List<string>();
            public List<string> Cards = new List<string>();
            public bool Laptop;
            /// Size in GB of each memory stick that can be taken out.
            public List<int> Sticks = new List<int>();
            /// Null when the event log could not be read. LogDays: how far back it goes, at most Days.
            public List<Trouble> Troubles;
            public int LogDays = Days;
            /// Names of drives Windows itself calls worn or broken.
            public List<string> BadDrives;
            public double? FreeGb;
            public double UpDays;
        }

        public enum Kind { BlueScreen, PowerLoss, Graphics }
        public class Trouble { public Kind Kind; public DateTime When; public long Code; }

        static void Try(Action a) { try { a(); } catch (Exception) { } }

        static List<ManagementObject> Query(string space, string q)
        {
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(space, q))
            {
                s.Options.ReturnImmediately = false;
                s.Options.Timeout = TimeSpan.FromSeconds(5);
                return s.Get().Cast<ManagementObject>().ToList();
            }
        }

        public static Facts Read()
        {
            Facts f = new Facts();
            Try(() =>
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                    f.SecureBoot = k != null && Convert.ToInt32(k.GetValue("UEFISecureBootEnabled", 0)) == 1;
            });
            Try(() => { int v = Native.TpmVersion(); if (v >= 0) f.Tpm2 = v == 2; });
            Try(() => f.Screens = Native.DisplayCards());
            Try(() => f.Laptop = Native.HasBattery());
            Try(() =>
            {
                List<ManagementObject> all = Query(@"root\cimv2", "SELECT Capacity, FormFactor FROM Win32_PhysicalMemory");
                // 8 and 12: sticks for desktops and laptops. Soldered memory says nothing about its channels.
                if (all.All(o => { int form = Convert.ToInt32(o["FormFactor"]); return form == 8 || form == 12; })) f.Sticks = all.Select(o => (int)(Convert.ToInt64(o["Capacity"]) >> 30)).ToList();
            });
            Try(() => ReadTroubles(f));
            Try(() => f.BadDrives = Query(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName, HealthStatus FROM MSFT_PhysicalDisk").Where(o => Broken(Convert.ToInt32(o["HealthStatus"]))).Select(o => Convert.ToString(o["FriendlyName"]).Trim()).ToList());
            Try(() => f.FreeGb = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace / (double)(1L << 30));
            Try(() => f.UpDays = (DateTime.UtcNow - Ram.Started()).TotalDays);
            return f;
        }

        /// 1 is a warning and 2 is broken. 5 only means that Windows does not know, as with card readers.
        public static bool Broken(int health) { return health == 1 || health == 2; }

        static void ReadTroubles(Facts f)
        {
            string query = "*[System[((Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or (Provider[@Name='Display'] and EventID=4101) or (Provider[@Name='nvlddmkm'] and EventID=153)) and TimeCreated[timediff(@SystemTime) <= " + Days * 86400000L + "]]]";
            List<Trouble> all = new List<Trouble>();
            using (EventLogReader r = new EventLogReader(new EventLogQuery("System", PathType.LogName, query)))
                for (EventRecord e; (e = r.ReadEvent()) != null; )
                    using (e)
                    {
                        Trouble t = Of(e.Id, e.TimeCreated ?? DateTime.Now, e.Properties.Select(p => p.Value).ToList());
                        if (t != null) all.Add(t);
                    }
            using (EventLogReader r = new EventLogReader(new EventLogQuery("System", PathType.LogName)))
            using (EventRecord first = r.ReadEvent())
                if (first != null && first.TimeCreated != null) f.LogDays = Math.Max(1, Math.Min(Days, (int)(DateTime.Now - first.TimeCreated.Value).TotalDays));
            f.Troubles = Together(all);
        }

        /// Event 41 starts with the stop code, 0 when Windows had no time to write one. NVIDIA uses 153 for other errors too.
        public static Trouble Of(int id, DateTime when, IList<object> values)
        {
            if (id == 41)
            {
                long code = values.Count > 0 ? Convert.ToInt64(values[0]) : 0;
                return new Trouble { Kind = code == 0 ? Kind.PowerLoss : Kind.BlueScreen, Code = code, When = when };
            }
            if (id == 153 && !values.Any(v => Convert.ToString(v).Contains("TDR"))) return null;
            return new Trouble { Kind = Kind.Graphics, When = when };
        }

        /// One graphics hang can write several events within a minute.
        public static List<Trouble> Together(IEnumerable<Trouble> all)
        {
            List<Trouble> list = new List<Trouble>();
            foreach (Trouble t in all.OrderBy(t => t.When))
            {
                Trouble before = list.LastOrDefault(x => x.Kind == Kind.Graphics);
                if (t.Kind != Kind.Graphics || before == null || t.When - before.When > TimeSpan.FromMinutes(1)) list.Add(t);
            }
            return list;
        }

        // ----- what it means -----

        public static List<Check> Judge(Facts f)
        {
            List<Check> list = new List<Check> { Boot(f), Screens(f), Memory(f), Crashes(f), Drives(f), Uptime(f) };
            list.RemoveAll(c => c == null);
            // What needs a look comes first.
            return list.OrderBy(c => c.Fine).ToList();
        }

        static Check Make(string id, Txt title, bool fine, string status, string fact, Txt text)
        {
            return new Check { Id = id, Title = title, Fine = fine, Attention = !fine, Status = status, Fact = fact, Text = text };
        }

        static Check Boot(Facts f)
        {
            if (f.SecureBoot == null || f.Tpm2 == null) return null;
            bool boot = f.SecureBoot.Value, tpm = f.Tpm2.Value;
            Check c = Make("check-secure-boot", new Txt("Secure Boot and TPM 2.0", "Secure Boot e TPM 2.0"), boot && tpm,
                boot && tpm ? Txt.T("Both on", "Entrambi attivi") : !boot && !tpm ? Txt.T("Both off", "Entrambi disattivati") : boot ? Txt.T("TPM 2.0 is off", "TPM 2.0 disattivato") : Txt.T("Secure Boot is off", "Secure Boot disattivato"),
                "Secure Boot " + (boot ? "on" : "off") + ", TPM 2.0 " + (tpm ? "on" : "off"),
                boot && tpm ? new Txt("Ready for the games whose anti-cheat asks for them.", "Pronto per i giochi il cui anti-cheat li richiede.")
                    : new Txt("Battlefield 6 needs both, and Call of Duty limits or blocks online play without them. They are turned on in the BIOS. Read More first.", "Battlefield 6 li richiede entrambi, e senza di essi Call of Duty limita o blocca il gioco online. Si attivano nel BIOS. Prima leggi Altro."));
            c.Link = Path.Combine(Environment.SystemDirectory, "msinfo32.exe");
            c.LinkText = new Txt("Open System Information", "Apri System Information");
            return c;
        }

        static bool BuiltIn(string card) { return !Hardware.IsCard(card) && (card.Contains("Radeon") || card.Contains("Intel")); }

        /// On a laptop the built-in graphics normally drive the screen, so only a desktop is judged.
        static Check Screens(Facts f)
        {
            List<string> known = f.Screens.Where(s => BuiltIn(s) || Hardware.IsCard(s)).ToList();
            if (f.Laptop || known.Count == 0 || !f.Cards.Any(Hardware.IsCard) || !f.Cards.Any(BuiltIn)) return null;
            int wrong = known.Count(BuiltIn);
            return Make("check-monitor", new Txt("Monitor cable", "Cavo del monitor"), wrong == 0,
                wrong == 0 ? Txt.T("On the graphics card", "Sulla scheda video") : wrong + Txt.T(" of ", " su ") + known.Count + Txt.T(" on the motherboard", " sulla scheda madre"),
                "monitors on the motherboard: " + wrong + " of " + known.Count,
                wrong == 0 ? new Txt("Every monitor is plugged into the graphics card.", "Tutti i monitor sono collegati alla scheda video.")
                    : new Txt("Turn the PC off and move the cable of the monitor you play on to the graphics card. Its ports are lower down, usually side by side.", "Spegni il PC e sposta sulla scheda video il cavo del monitor su cui giochi. Le sue porte sono più in basso, di solito una accanto all'altra."));
        }

        static Check Memory(Facts f)
        {
            if (f.Sticks.Count == 0) return null;
            bool one = f.Sticks.Count == 1;
            string sizes = string.Join(" + ", f.Sticks) + " GB";
            return Make("check-memory", new Txt("Memory sticks", "Moduli di memoria"), !one, sizes, sizes,
                one ? new Txt("Only one stick, so the memory runs at half its possible width. A second, equal one can raise the lowest FPS. How much depends on the game and processor.", "C'è un solo modulo, quindi la memoria lavora a metà della larghezza possibile. Un secondo modulo uguale può alzare gli FPS minimi. Quanto dipende da gioco e processore.")
                    : new Txt("More than one stick, as it should be. The motherboard manual says which slots to use for two.", "Più di un modulo, come dovrebbe essere. Il manuale della scheda madre dice quali slot usare per due moduli."));
        }

        static Check Crashes(Facts f)
        {
            if (f.Troubles == null) return null;
            List<Trouble> blue = f.Troubles.Where(t => t.Kind == Kind.BlueScreen).ToList();
            int power = f.Troubles.Count(t => t.Kind == Kind.PowerLoss), graphics = f.Troubles.Count(t => t.Kind == Kind.Graphics);
            string codes = string.Join(", ", blue.Select(t => "0x" + t.Code.ToString("X")).Distinct().Take(4));
            // One sudden shutdown is often just a power cut or a held button.
            bool fine = blue.Count == 0 && graphics == 0 && power < 2;
            List<string> en = new List<string>(), it = new List<string>();
            if (blue.Count > 0) { en.Add("blue screens: " + blue.Count + " (" + codes + ")"); it.Add("schermate blu: " + blue.Count + " (" + codes + ")"); }
            if (graphics > 0) { en.Add("graphics driver restarts: " + graphics); it.Add("riavvii del driver video: " + graphics); }
            if (power > 0) { en.Add("sudden shutdowns: " + power); it.Add("spegnimenti improvvisi: " + power); }
            string since = "In the last " + f.LogDays + " days", da = "Negli ultimi " + f.LogDays + " giorni";
            return Make("check-crashes", new Txt("Crashes", "Arresti anomali"), fine,
                f.Troubles.Count == 0 ? Txt.T("None", "Nessuno") : fine ? "1" : f.Troubles.Count.ToString(),
                "last " + f.LogDays + " days: " + (en.Count == 0 ? "none" : string.Join(", ", en)),
                en.Count == 0 ? new Txt(since + " Windows recorded no crash.", da + " Windows non ha registrato arresti anomali.")
                    : new Txt(since + ": " + string.Join(", ", en) + ". " + (fine ? "One is often just a power cut or a held power button." : "No setting in this app fixes this. Read More for what to try."),
                        da + ": " + string.Join(", ", it) + ". " + (fine ? "Uno solo è spesso un calo di corrente o il tasto di accensione tenuto premuto." : "Nessuna impostazione di questa app lo risolve. Leggi Altro per cosa provare.")));
        }

        static Check Drives(Facts f)
        {
            bool bad = f.BadDrives != null && f.BadDrives.Count > 0, low = f.FreeGb < LowSpaceGb;
            if (!bad && f.FreeGb == null) return null;
            string free = f.FreeGb == null ? "" : Math.Floor(f.FreeGb.Value) + " GB";
            string fact = (f.BadDrives == null ? "health unknown" : bad ? "worn or broken: " + string.Join(", ", f.BadDrives) : "healthy") + (free == "" ? "" : ", " + free + " free");
            return Make("check-drives", new Txt("Drives", "Dischi"), !bad && !low,
                bad ? Txt.T("Copy your files now", "Copia subito i tuoi file") : free + Txt.T(" free", " liberi"), fact,
                bad ? new Txt("Windows reports a problem with: " + string.Join(", ", f.BadDrives) + ". Copy what matters to another drive, then replace it.", "Windows segnala un problema con: " + string.Join(", ", f.BadDrives) + ". Copia ciò che conta su un altro disco, poi sostituiscilo.")
                    : low ? new Txt("The Windows drive is almost full. Windows updates and games need room: Cache cleaner and Windows' own clean-up can help.", "Il disco di Windows è quasi pieno. Gli aggiornamenti e i giochi hanno bisogno di spazio: Pulizia cache e la pulizia di Windows possono aiutare.")
                    : f.BadDrives == null ? new Txt("Enough room on the Windows drive. Windows did not say how healthy the drives are.", "C'è abbastanza spazio sul disco di Windows. Windows non ha indicato lo stato dei dischi.")
                    : new Txt("Windows reports no problem with any drive, and the Windows drive has enough room.", "Windows non segnala problemi ai dischi, e quello di Windows ha abbastanza spazio."));
        }

        static Check Uptime(Facts f)
        {
            if (f.UpDays <= 0) return null;
            int days = (int)f.UpDays;
            return Make("check-restart", new Txt("Last restart", "Ultimo riavvio"), days < RestartDays,
                days == 0 ? Txt.T("Less than a day ago", "Meno di un giorno fa") : days == 1 ? Txt.T("1 day ago", "1 giorno fa") : days + Txt.T(" days ago", " giorni fa"), days + " days ago",
                days < RestartDays ? new Txt("Shut down does not count while Fast Startup is on: only Restart starts Windows afresh.", "Con Avvio rapido attivo, Arresta non conta: solo Riavvia fa ripartire Windows da zero.")
                    : new Txt("Choose Restart in the Start menu, not Shut down: with Fast Startup on, only Restart starts Windows afresh.", "Scegli Riavvia nel menu Start, non Arresta: con Avvio rapido attivo, solo Riavvia fa ripartire Windows da zero."));
        }
    }
}
