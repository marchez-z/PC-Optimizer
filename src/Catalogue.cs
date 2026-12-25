// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace PCOptimizer
{
    /// One "name=value" part of a shared registry string, so two tweaks can use the same value safely.
    public class TokenTweak : Tweak
    {
        public RegValue Store;
        public string Token, Target, Detail;

        static List<KeyValuePair<string, string>> Parse(string s)
        {
            return (s ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(p =>
            {
                int i = p.IndexOf('=');
                return i < 0 ? new KeyValuePair<string, string>(p, null) : new KeyValuePair<string, string>(p.Substring(0, i), p.Substring(i + 1));
            }).ToList();
        }

        string Get() { return Parse(Store.Read() as string).Where(p => p.Key == Token).Select(p => p.Value).FirstOrDefault(); }

        void Set(string value)
        {
            List<KeyValuePair<string, string>> all = Parse(Store.Read() as string);
            int at = all.FindIndex(p => p.Key == Token);
            if (at >= 0) all.RemoveAt(at); else at = all.Count;
            if (value != null) all.Insert(at, new KeyValuePair<string, string>(Token, value));
            if (all.Count == 0) Store.Decode(RegValue.Missing);
            else Store.Write(string.Concat(all.Select(p => p.Value == null ? p.Key + ";" : p.Key + "=" + p.Value + ";")), RegistryValueKind.String);
        }

        public override bool IsOn() { return Get() == Target; }
        public override string Current()
        {
            if (Detail != null) return Detail;
            return IsOn() ? Txt.T("Already on", "Già attivo") : Get() == null ? Txt.T("Windows default", "Predefinito di Windows") : Txt.T("Off", "Disattivato");
        }
        public override Dictionary<string, string> Capture()
        {
            // Never touch what Restore could not put back.
            object all = Store.Read();
            string v = Get();
            if (all != null && !(all is string) || v != null && !Regex.IsMatch(v, "^[0-9]+$")) throw new NotSupportedException(Txt.T("Unexpected value in Windows, left alone: ", "Valore imprevisto in Windows, non modificato: ") + Token);
            return new Dictionary<string, string> { { Token, v ?? RegValue.Missing } };
        }
        public override void Apply() { Set(Target); }
        public override void Restore(Dictionary<string, string> saved)
        {
            string v = saved[Token];
            if (v != RegValue.Missing && !Regex.IsMatch(v, "^[0-9]+$")) throw new InvalidDataException(Token);
            Set(v == RegValue.Missing ? null : v);
        }
    }

    public class MouseTweak : Tweak
    {
        public override bool IsOn() { return Native.GetMouse()[2] == 0; }
        public override string Current() { return IsOn() ? Txt.T("Acceleration is off", "Accelerazione disattivata") : Txt.T("Acceleration is on", "Accelerazione attiva"); }
        public override Dictionary<string, string> Capture() { return new Dictionary<string, string> { { "mouse", string.Join(",", Native.GetMouse()) } }; }
        protected override string Label(string key) { return Txt.T("Acceleration", "Accelerazione"); }
        protected override string Show(string value) { return value.EndsWith(",0") ? Txt.T("off", "disattivata") : Txt.T("on", "attiva"); }
        public override void Apply() { Native.SetMouse(new[] { 0, 0, 0 }); }
        public override void Restore(Dictionary<string, string> saved)
        {
            int[] m = saved["mouse"].Split(',').Select(int.Parse).ToArray();
            if (m.Length != 3) throw new InvalidDataException("mouse");
            Native.SetMouse(m);
        }
    }

    public class RefreshTweak : Tweak
    {
        /// Asks whether to keep the new rate. No answer means no.
        public static Func<bool> Confirm;

        static int Now(string d) { return Native.CurrentMode(d).dmDisplayFrequency; }
        static int Best(string d) { return Native.SameResolutionModes(d).Select(m => m.dmDisplayFrequency).DefaultIfEmpty(0).Max(); }
        // 143 and 144 or 59 and 60 are the same mode rounded differently.
        // A rate Windows changes by itself cannot be put back by undo, so it is left alone.
        static bool Low(string d) { return Best(d) - Now(d) > 2 && !Dynamic().Contains(d); }
        static List<string> Dynamic() { try { return Native.DynamicDisplays(); } catch (Exception) { return new List<string>(); } }

        public class Seen { public string At; public int Now, Best; public bool Low { get { return Best - Now > 2; } } }
        /// Listing the modes is slow, so a scan starts it early. Used once: every later look is fresh.
        public static Task<List<Seen>> Ahead;
        List<Seen> seen;
        public static List<Seen> Look()
        {
            List<string> own = Dynamic();
            return Native.Displays().Select(d => new Seen { At = d, Now = Now(d), Best = own.Contains(d) ? Now(d) : Best(d) }).ToList();
        }

        public override bool IsOn()
        {
            Task<List<Seen>> early = Ahead;
            Ahead = null;
            seen = early == null ? Look() : early.GetAwaiter().GetResult();
            return !seen.Any(m => m.Low);
        }
        public override string Current()
        {
            return string.Join("   ", (seen ?? Look()).Select(m => Label(m.At) + ": " + m.Now + " Hz" + (m.Low ? Txt.T(", can do ", ", può arrivare a ") + m.Best + " Hz" : "")));
        }
        protected override string Label(string key) { return key.Split('|')[0].Replace(@"\\.\DISPLAY", "Monitor "); }
        protected override string Show(string value) { return value + " Hz"; }
        /// Windows may give the same monitor another number later, so the monitor itself is part of the name.
        static string Key(string d) { return d + "|" + Native.MonitorAt(d); }
        static string Monitor(string key) { int i = key.IndexOf('|'); return i < 0 ? "" : key.Substring(i + 1); }
        /// The name a monitor was saved under, or null. Older versions saved only the number.
        public static string SavedAs(Dictionary<string, string> saved, string key)
        {
            string number = key.Split('|')[0], monitor = Monitor(key);
            if (saved.ContainsKey(number)) return number;
            if (monitor == "") return saved.ContainsKey(key) ? key : null;
            return saved.Keys.FirstOrDefault(k => Monitor(k) == monitor);
        }
        public override Dictionary<string, string> Capture() { return Native.Displays().ToDictionary(d => Key(d), d => Now(d).ToString()); }
        public override bool Restored(Dictionary<string, string> saved, Dictionary<string, string> now) { return now.All(p => { string was = SavedAs(saved, p.Key); return was == null || saved[was] == p.Value; }); }
        public override string Gone(Dictionary<string, string> saved, Dictionary<string, string> now)
        {
            HashSet<string> here = new HashSet<string>(now.Keys.Select(k => SavedAs(saved, k)));
            return base.Gone(saved.Where(p => !here.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value), now);
        }
        public override void Apply()
        {
            Dictionary<string, int> target = Native.Displays().Where(Low).ToDictionary(d => d, Best);
            try
            {
                foreach (KeyValuePair<string, int> t in target) Native.SetRefresh(t.Key, t.Value, false);
                if (Confirm == null || !Confirm()) throw new DeclinedException();
                foreach (KeyValuePair<string, int> t in target) Native.SetRefresh(t.Key, t.Value, true);
            }
            catch { foreach (string d in target.Keys) Native.ResetDisplay(d); throw; }
        }
        public override void Restore(Dictionary<string, string> saved)
        {
            List<string> other = new List<string>();
            foreach (string d in Native.Displays())
            {
                string was = SavedAs(saved, Key(d)), hz = was == null ? null : saved[was];
                if (hz == null || Now(d) == int.Parse(hz)) continue;
                // Another monitor may be plugged in there now; the others still get theirs back.
                if (Native.SameResolutionModes(d).Any(m => m.dmDisplayFrequency == int.Parse(hz))) Native.SetRefresh(d, int.Parse(hz), true);
                else other.Add(Label(d) + " (" + hz + " Hz)");
            }
            if (other.Count > 0) throw new InvalidDataException(Txt.T("This monitor does not offer its saved refresh rate: ", "Questo monitor non offre la frequenza salvata: ") + string.Join(", ", other) + Txt.T(". Choose one in Windows Settings.", ". Sceglila nelle Impostazioni di Windows."));
        }
    }

    /// Turns off one startup entry the way Task Manager does; the program itself is untouched.
    public class StartupTweak : RegTweak
    {
        public string Command;
        public static byte[] DisabledMark()
        {
            byte[] b = new byte[12];
            b[0] = 3;
            BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(b, 4);
            return b;
        }
        public override bool IsOn() { byte[] b = Values[0].Read() as byte[]; return b != null && b.Length > 0 && (b[0] & 1) == 1; }
        public override string Current() { return Command; }
        protected override string Label(string key) { return Txt.T("Starts with Windows", "Si avvia con Windows"); }
        protected override string Show(string value)
        {
            bool off = value.StartsWith("Binary:") && (Convert.FromBase64String(value.Substring(7)).FirstOrDefault() & 1) == 1;
            return off ? Txt.T("no", "no") : Txt.T("yes", "sì");
        }
    }

    /// The same for an app from the Microsoft Store, which Windows keeps in another place: 2 and 4 mean it starts, 0, 1 and 3 that it does not.
    public class StoreStartupTweak : StartupTweak
    {
        static bool Starts(int state) { return state == 2 || state == 4; }
        public override bool IsOn() { object now = Values[0].Read(); return now is int && !Starts((int)now); }
        public override string Blocked() { object now = Values[0].Read(); return now is int && ((int)now == 3 || (int)now == 4) ? Txt.T("Set by your organization.", "Impostata dalla tua organizzazione.") : null; }
        protected override string Show(string value) { return value == "DWord:2" || value == "DWord:4" ? Txt.T("yes", "sì") : Txt.T("no", "no"); }
    }

    public class Guide { public string Id; public Txt Title, Text; public string Status, Link; public Txt LinkText; public bool Attention; }

    public static class Hardware
    {
        public static string Cpu = "", Windows = "";
        public static List<string> Gpus = new List<string>();
        public static double RamGb;
        public static int RamSpeed, RamType, Build;
        /// Null: this could not be read.
        public static bool? Managed;
        public static bool Home;

        static IEnumerable<ManagementObject> Query(string q)
        {
            // Without a limit, a damaged Windows would leave the scan running for ever.
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(q))
            {
                s.Options.ReturnImmediately = false;
                s.Options.Timeout = TimeSpan.FromSeconds(10);
                return s.Get().Cast<ManagementObject>().ToList();
            }
        }

        static void Try(Action a) { try { a(); } catch (Exception) { } }

        /// From the registry, because WMI is broken on some PCs, and an X3D processor must never be missed.
        public static string CpuName(Func<string> ask)
        {
            string name = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string;
            return (string.IsNullOrWhiteSpace(name) ? ask() : name).Trim();
        }

        /// WMI knows every card; without it, at least the ones with a monitor connection.
        public static List<string> GpuNames(Func<List<string>> ask)
        {
            List<string> all = null;
            Try(() => all = ask());
            return all != null && all.Count > 0 ? all : Native.CardNames();
        }

        public static void Read()
        {
            Try(() => Cpu = CpuName(() => Convert.ToString(Query("SELECT Name FROM Win32_Processor").First()["Name"])));
            Try(() => Gpus = GpuNames(() => Query("SELECT Name FROM Win32_VideoController").Select(o => Convert.ToString(o["Name"])).ToList()));
            Try(() =>
            {
                List<ManagementObject> m = Query("SELECT Capacity, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory").ToList();
                RamGb = m.Sum(o => Convert.ToDouble(o["Capacity"])) / (1L << 30);
                RamSpeed = m.Min(o => Convert.ToInt32(o["ConfiguredClockSpeed"]));
                RamType = Convert.ToInt32(m[0]["SMBIOSMemoryType"]);
            });
            if (RamGb < 0.5) Try(() => RamGb = Native.InstalledGb());
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                Home = Convert.ToString(k.GetValue("EditionID", "")).StartsWith("Core", StringComparison.Ordinal);
                Build = int.Parse(Convert.ToString(k.GetValue("CurrentBuildNumber", "0")));
                Windows = (Build >= 22000 ? "Windows 11 " : "Windows 10 ") + k.GetValue("DisplayVersion", "");
            }
            Managed = null;
            Try(() =>
            {
                bool domain = Native.InDomain();
                Try(() => domain |= Native.RemotelyManaged());
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CloudDomainJoin\JoinInfo"))
                    Managed = domain || (k != null && k.SubKeyCount > 0);
            });
        }

        public static bool Has(string gpu) { return Gpus.Any(g => g.IndexOf(gpu, StringComparison.OrdinalIgnoreCase) >= 0); }

        /// By name: a card of its own, not graphics built into the processor.
        public static bool IsCard(string gpu)
        {
            return Regex.IsMatch(gpu, @"NVIDIA|Arc\(TM\)|Radeon\s*(\(TM\)\s*)?(RX\s*(M?\d{3,4}|Vega(?!\s+\d+\s+Graphics))|Pro\s+(WX\s*|W|V)?\d{3,4}|R[579]\s+(M|Fury|\d{3})|[56]\d\dX?\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        /// A separate graphics card next to the one built into the processor.
        public static bool TwoGpus()
        {
            return Gpus.Any(IsCard) && Gpus.Count(g => Regex.IsMatch(g, "NVIDIA|Radeon|Intel", RegexOptions.IgnoreCase)) > 1;
        }

        /// Why settings must not be changed here, or null.
        public static string ScanOnly()
        {
            if (Managed == null) return Txt.T("The app could not check whether an organization manages this PC, so it only scans it.", "L'app non ha potuto verificare se il PC è gestito da un'organizzazione: esegue solo la scansione.");
            if (Managed.Value) return Txt.T("This PC is managed by an organization, so the app only scans it.", "Questo PC è gestito da un'organizzazione: l'app esegue solo la scansione.");
            if (Build < 22000 || Build >= 27000) return Txt.T("This Windows version has not been tested, so the app only scans it.", "Questa versione di Windows non è stata provata: l'app esegue solo la scansione.");
            return null;
        }

        public static string AntiCheat()
        {
            foreach (string[] s in new[] { new[] { "vgk", "Riot Vanguard" }, new[] { "vgc", "Riot Vanguard" }, new[] { "FACEIT", "FACEIT" }, new[] { "FACEITService", "FACEIT" } })
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + s[0])) if (k != null) return s[1];
            return null;
        }
    }

    public static class Catalogue
    {
        static RegValue User(string path, string name, int target, object missing)
        {
            return new RegValue { Hive = RegistryHive.CurrentUser, Path = path, Name = name, Target = target, Default = missing };
        }

        static RegValue Widgets() { return Machine(@"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0); }

        /// Where Edge's program can be: for everybody, for this account only, or where Windows says it is.
        static IEnumerable<string> EdgePlaces()
        {
            const string exe = @"Microsoft\Edge\Application\msedge.exe", path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe";
            foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData }) yield return Path.Combine(Environment.GetFolderPath(f), exe);
            foreach (RegistryHive h in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser }) yield return new RegValue { Hive = h, Path = path, Name = "" }.Read() as string;
        }

        public static bool HasEdge(IEnumerable<string> places) { return places.Any(p => !string.IsNullOrEmpty(p) && File.Exists(p.Trim('"'))); }

        static bool HasWidgets() { return Native.HasPackage("MicrosoftWindows.Client.WebExperience_cw5n1h2txyewy"); }

        /// Windows' User Choice Protection Driver refuses this value to every app, administrator or not. We never switch the driver off.
        static bool WidgetsGuarded()
        {
            object start = Machine(@"SYSTEM\CurrentControlSet\Services\UCPD", "Start", 0).Read();
            return start is int && (int)start != 4;
        }

        public static string WidgetsBlocked(bool installed, bool guarded, object now)
        {
            if (!installed) return Txt.T("Widgets are not installed on this PC, so there is nothing to turn off.", "I widget non sono installati su questo PC: non c'è nulla da disattivare.");
            if (guarded && !(now is int && (int)now == 0)) return Txt.T("Windows does not let apps change this. To turn widgets off, open \"Do it yourself\" in the menu.", "Windows non permette alle app di cambiarlo. Per disattivare i widget apri \"Da fare a mano\" nel menu.");
            return null;
        }

        static RegValue Machine(string path, string name, int target)
        {
            return new RegValue { Hive = RegistryHive.LocalMachine, Path = path, Name = name, Target = target };
        }

        static RegValue DirectX()
        {
            return new RegValue { Hive = RegistryHive.CurrentUser, Path = @"Software\Microsoft\DirectX\UserGpuPreferences", Name = "DirectXUserGlobalSettings", Kind = RegistryValueKind.String };
        }

        /// The elevated copy needs only what an administrator changes, so it does not open files that any program can put in the user's Startup folder.
        public static List<Tweak> Build(bool elevated = false)
        {
            const string adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", edge = @"SOFTWARE\Policies\Microsoft\Edge";
            Func<string> laptop = () => Native.HasBattery() ? Txt.T("Laptop: this would add heat and use more battery.", "Portatile: scalderebbe di più e consumerebbe la batteria.") : null;
            const string cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
            List<uint> scheduling = new List<uint>();
            try { scheduling = Native.GpuScheduling(); } catch (Exception) { }
            List<Tweak> list = new List<Tweak>
            {
                new RefreshTweak { Id = "refresh-rate", Section = Section.Fps, Level = Level.Basic,
                    Title = new Txt("Use the monitor's full refresh rate", "Usa la frequenza massima del monitor"),
                    Why = new Txt("The biggest win when it is wrong: smoother motion and less input lag. You get 15 seconds to confirm it.", "Il guadagno maggiore quando è sbagliata: più fluidità e meno input lag. Hai 15 secondi per confermarla.") },
                new RegTweak { Id = "game-mode", Section = Section.Fps, Level = Level.Basic,
                    Title = new Txt("Game Mode on", "Modalità gioco attiva"),
                    Why = new Txt("Windows holds back updates and background work while you play.", "Windows limita aggiornamenti e attività in background mentre giochi."),
                    Values = { User(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1, 1) } },
                new RegTweak { Id = "background-recording", Section = Section.Fps, Level = Level.Basic,
                    Title = new Txt("Stop background game recording", "Disattiva la registrazione in background"),
                    Why = new Txt("Constant recording uses the GPU and disk. Manual capture still works.", "La registrazione continua usa GPU e disco. La cattura manuale resta attiva."),
                    Values = { User(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", 0, 0) } },
                new TokenTweak { Id = "windowed-games", Section = Section.Fps, Level = Level.Basic, Store = DirectX(), Token = "SwapEffectUpgradeEnable", Target = "1",
                    Title = new Txt("Optimizations for windowed games", "Ottimizzazioni per i giochi in finestra"),
                    Why = new Txt("Lower latency for DirectX 10 and 11 games in windowed or borderless mode. Restart the game to use it.", "Meno latenza nei giochi DirectX 10 e 11 in finestra o senza bordi. Riavvia il gioco per usarlo.") },
                new RegTweak { Id = "suggested-content", Section = Section.Privacy, Level = Level.Basic,
                    Title = new Txt("No suggested apps and ads", "Niente app consigliate e pubblicità"),
                    Why = new Txt("Windows no longer installs promoted apps and shows fewer suggestions. Tidier, but it does not raise FPS.", "Windows non installa più app sponsorizzate e mostra meno suggerimenti. Più ordine, ma non aumenta gli FPS."),
                    Values = { User(cdm, "SilentInstalledAppsEnabled", 0, null), User(cdm, "SystemPaneSuggestionsEnabled", 0, null), User(cdm, "SubscribedContent-338388Enabled", 0, null) } },

                new PowerTweak { Id = "power-plan", Section = Section.Power, Level = Level.Advanced,
                    Title = new Txt("PC Optimizer power plan", "Piano energetico PC Optimizer"),
                    Why = new Txt("High performance, and the drives never go to sleep. Uses more power when idle.", "Prestazioni elevate, e i dischi non vanno mai in sospensione. Consuma di più a riposo.") },
                new MouseTweak { Id = "mouse-acceleration", Section = Section.Input, Level = Level.Advanced,
                    Title = new Txt("Mouse acceleration off", "Accelerazione del mouse disattivata"),
                    Why = new Txt("The same hand movement always moves the same distance. Your aim will feel different at first.", "Lo stesso gesto produce sempre lo stesso spostamento. All'inizio la mira sembrerà diversa.") },
                new TokenTweak { Id = "variable-refresh", Section = Section.Fps, Level = Level.Advanced, Store = DirectX(), Token = "VRROptimizeEnable", Target = "1",
                    Title = new Txt("Variable refresh rate in more games", "Frequenza variabile in più giochi"),
                    Why = new Txt("Less tearing and stutter. Only has an effect on G-SYNC, FreeSync or VRR monitors.", "Meno tearing e scatti. Ha effetto solo con monitor G-SYNC, FreeSync o VRR.") },

                new RegTweak { Id = "gpu-scheduling", Section = Section.Fps, Level = Level.Ultra, Admin = true, Restart = true,
                    Title = new Txt("Hardware-accelerated GPU scheduling", "Pianificazione GPU con accelerazione hardware"),
                    Why = new Txt("Needed for DLSS Frame Generation. Otherwise results vary, so compare before and after.", "Serve per DLSS Frame Generation. Negli altri casi varia: confronta prima e dopo."),
                    Values = { new RegValue { Hive = RegistryHive.LocalMachine, Path = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", Name = "HwSchMode", Target = 2, Default = scheduling.Any(g => (g & 5) == 5) ? (object)2 : null } },
                    BlockedBy = () => scheduling.Count > 0 && !scheduling.Any(g => (g & 1) != 0) ? Txt.T("The graphics card or its driver does not support this.", "La scheda video o il suo driver non lo supportano.") : null }
            };

            // ----- input lag and controls
            list.Add(new ShortcutPopupTweak { Id = "shortcut-popups", Section = Section.Input, Level = Level.Basic,
                Title = new Txt("No Sticky Keys popup", "Niente popup dei Tasti permanenti"),
                Why = new Txt("Pressing Shift five times no longer interrupts your game. Do not use this if you need the Sticky Keys shortcut.", "Premere Maiusc cinque volte non interrompe più il gioco. Non usarla se ti serve la scorciatoia dei Tasti permanenti.") });
            list.Add(new RegTweak { Id = "controller-game-bar", Section = Section.Input,
                Title = new Txt("Controller button does not open Game Bar", "Il pulsante del controller non apre Game Bar"),
                Why = new Txt("Stops the Xbox button from covering your game. Win+G still opens it.", "Il pulsante Xbox non copre più il gioco. Win+G continua ad aprirla."),
                Values = { User(@"Software\Microsoft\GameBar", "UseNexusForGameBarEnabled", 0, null) } });
            if (Nvidia.Available())
            {
                list.Add(new NvidiaTweak { Id = "nvidia-one-frame", Section = Section.Input, Level = Level.Advanced, Admin = true, Setting = 0x007BA09E, Target = 1,
                    Title = new Txt("NVIDIA: queue only one frame", "NVIDIA: un solo fotogramma in coda"),
                    Why = new Txt("Less input lag in DirectX 11 and older games without Reflex, when the graphics card is the limit. Restart the game to use it.", "Meno input lag nei giochi DirectX 11 o precedenti senza Reflex, quando il limite è la scheda video. Riavvia il gioco per usarlo.") });
                list.Add(new NvidiaTweak { Id = "nvidia-max-power", Section = Section.Fps, Level = Level.Ultra, Admin = true, Setting = 0x1057EB71, Target = 1, BlockedBy = laptop,
                    Title = new Txt("NVIDIA: prefer maximum performance", "NVIDIA: preferisci le prestazioni massime"),
                    Why = new Txt("Keeps the graphics card at high clocks. Can smooth out light games, but uses more power and heat.", "Mantiene alte le frequenze della scheda video. Può rendere più fluidi i giochi leggeri, ma consuma e scalda di più.") });
            }

            // ----- power
            // Only for laptops: a desktop PC gets the power plan above instead.
            list.Add(new PowerModeTweak { Id = "power-mode", Section = Section.Power, Admin = true, Present = () => Hardware.Build >= 22000 && Native.HasBattery(),
                Title = new Txt("Laptop: best performance while plugged in", "Portatile: prestazioni ottimali con alimentazione collegata"),
                Why = new Txt("Windows' own power mode. It may help when the processor is the limit, but adds heat and fan noise. Nothing changes on battery.", "È la modalità di Windows. Può aiutare quando il limite è il processore, ma aumenta calore e rumore. A batteria non cambia nulla.") });
            list.Add(new PowerSettingTweak { Id = "usb-power-saving", Section = Section.Power, Level = Level.Advanced, Admin = true, Sub = new Guid("2a737441-1930-4402-8d77-b2bebba308a3"), Setting = new Guid("48e6b7a6-50f5-4782-a5d4-53bb8f07e226"),
                Title = new Txt("USB power saving off", "Risparmio energetico USB disattivato"),
                Why = new Txt("USB devices no longer go to sleep. Sleeping can cause brief dropouts. Only while plugged in.", "I dispositivi USB non vanno più in sospensione, che può causare brevi disconnessioni. Solo con alimentazione collegata.") });
            list.Add(new PowerSettingTweak { Id = "pcie-power-saving", Section = Section.Power, Level = Level.Advanced, Admin = true, Sub = new Guid("501a4d13-42af-4429-9fd1-a8218c268e20"), Setting = new Guid("ee12f906-d277-404b-b6da-e5fa1a576df5"),
                Title = new Txt("PCI Express power saving off", "Risparmio energetico PCI Express disattivato"),
                Why = new Txt("The link to the graphics card and SSD stays awake. Only while plugged in.", "Il collegamento con scheda video e SSD resta attivo. Solo con alimentazione collegata.") });
            list.Add(new RegTweak { Id = "power-throttling", Section = Section.Power, Level = Level.Ultra, Admin = true, Restart = true, BlockedBy = laptop,
                Title = new Txt("Power throttling off", "Limitazione energetica disattivata"),
                Why = new Txt("Windows no longer slows down background programs to save energy. On a desktop PC expect little. Uses more power.", "Windows non rallenta più i programmi in background per risparmiare energia. Su un PC fisso cambia poco. Consuma di più."),
                Values = { Machine(@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 1) } });

            // ----- network
            list.Add(new RegTweak { Id = "update-sharing", Section = Section.Network, Level = Level.Advanced, Admin = true,
                Title = new Txt("Do not share Windows updates with other PCs", "Non condividere gli aggiornamenti con altri PC"),
                Why = new Txt("Windows gets updates only from Microsoft and sends none to other PCs. Settings will say the option is managed by your organization.", "Windows scarica gli aggiornamenti solo da Microsoft e non li invia ad altri PC. Impostazioni indicherà che l'opzione è gestita dall'organizzazione."),
                Values = { Machine(@"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0) } });
            list.Add(new PowerSettingTweak { Id = "wifi-power-saving", Section = Section.Network, Level = Level.Advanced, Admin = true, Sub = new Guid("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1"), Setting = new Guid("12bbebe6-58d6-4636-95bb-3217ef867c1a"),
                BlockedBy = () => Adapters(71).Count == 0 ? Txt.T("No Wi-Fi adapter was found.", "Nessuna scheda Wi-Fi trovata.") : null,
                Title = new Txt("Wi-Fi power saving off", "Risparmio energetico Wi-Fi disattivato"),
                Why = new Txt("Can reduce ping spikes on Wi-Fi. Only while plugged in.", "Può ridurre i picchi di ping con il Wi-Fi. Solo con alimentazione collegata.") });

            // ----- lighter Windows
            list.Add(new RegTweak { Id = "end-task", Section = Section.Lighter, Level = Level.Basic,
                Title = new Txt("\"End task\" on the taskbar", "\"Termina attività\" sulla barra"),
                Why = new Txt("Close a frozen game with a right-click on its taskbar icon.", "Chiudi un gioco bloccato con il tasto destro sulla sua icona nella barra."),
                Values = { User(adv + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1, null) } });
            list.Add(new RegTweak { Id = "widgets", Section = Section.Lighter, Level = Level.Ultra, Admin = true, Restart = true,
                BlockedBy = () => WidgetsBlocked(HasWidgets(), WidgetsGuarded(), Widgets().Read()),
                Title = new Txt("Widgets off", "Widget disattivati"),
                Why = new Txt("Frees some memory. The news and weather panel disappears.", "Libera un po' di memoria. Il pannello con notizie e meteo scompare."),
                Values = { Widgets() } });
            list.Add(new RegTweak { Id = "edge-background", Section = Section.Lighter, Level = Level.Ultra, Admin = true, Present = () => HasEdge(EdgePlaces()),
                Title = new Txt("Edge does not run in the background", "Edge non resta attivo in background"),
                Why = new Txt("Frees some memory while Edge is closed. Edge opens a little slower and says it is managed by your organization.", "Libera un po' di memoria quando Edge è chiuso. Edge si apre un po' più lentamente e indica che è gestito dall'organizzazione."),
                Values = { Machine(edge, "StartupBoostEnabled", 0), Machine(edge, "BackgroundModeEnabled", 0) } });
            list.Add(new RegTweak { Id = "transparency", Section = Section.Lighter, Level = Level.Ultra, After = Native.ThemeChanged,
                Title = new Txt("Transparency effects off", "Effetti di trasparenza disattivati"),
                Why = new Txt("Slightly less graphics work on the desktop. No effect in full-screen games.", "Un po' meno lavoro grafico sul desktop. Nessun effetto nei giochi a schermo intero."),
                Values = { User(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0, null) } });
            list.Add(new AnimationTweak { Id = "animations", Section = Section.Lighter, Level = Level.Ultra,
                Title = new Txt("Window animations off", "Animazioni delle finestre disattivate"),
                Why = new Txt("Windows opens and closes things at once. Feels faster, but does not raise FPS.", "Le finestre si aprono e chiudono subito. Sembra più veloce, ma non aumenta gli FPS.") });
            list.Add(new RegTweak { Id = "fast-startup", Section = Section.Lighter, Admin = true,
                Title = new Txt("Fast Startup off", "Avvio rapido disattivato"),
                Why = new Txt("Every shutdown is a full one, which can fix odd driver problems. The PC starts more slowly.", "Ogni spegnimento è completo e può risolvere strani problemi di driver. Il PC si avvia più lentamente."),
                Values = { Machine(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0) },
                // Fast Startup is a kind of hibernation, so without that it cannot run, whatever its own switch says.
                Covered = () => { object on = Machine(@"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled", 0).Read(); return on is int && (int)on == 0; } });

            // ----- privacy and ads
            list.Add(new RegTweak { Id = "tips", Section = Section.Privacy, Level = Level.Basic,
                Title = new Txt("No tips and offers in Start, Settings and File Explorer", "Niente consigli e offerte in Start, Impostazioni ed Esplora file"),
                Why = new Txt("Fewer interruptions. Newer Windows versions may add others.", "Meno interruzioni. Le versioni più recenti di Windows potrebbero aggiungerne altre."),
                Values = { User(adv, "Start_IrisRecommendations", 0, null), User(adv, "ShowSyncProviderNotifications", 0, null), User(cdm, "SubscribedContent-338389Enabled", 0, null),
                           User(cdm, "SubscribedContent-338393Enabled", 0, null), User(cdm, "SubscribedContent-353694Enabled", 0, null), User(cdm, "SubscribedContent-353696Enabled", 0, null) } });
            list.Add(new RegTweak { Id = "advertising-id", Section = Section.Privacy, Level = Level.Basic,
                Title = new Txt("Advertising ID and personalized offers off", "ID annunci e offerte personalizzate disattivati"),
                Why = new Txt("Apps cannot use it to follow what you do.", "Le app non possono usarlo per seguire le tue attività."),
                Values = { User(@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, null), User(@"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, null),
                           User(@"Software\Microsoft\Windows\CurrentVersion\Privacy", "PersonalizedOffersEnabled", 0, null) } }); // the name since Windows 11 25H2
            list.Add(new RegTweak { Id = "web-search", Section = Section.Privacy, Admin = true, Restart = true,
                Title = new Txt("No web results in Start search", "Niente risultati web nella ricerca di Start"),
                Why = new Txt("Search no longer shows Bing results. Microsoft Store suggestions may stay, and not every Windows version respects it.", "La ricerca non mostra più risultati di Bing. I suggerimenti del Microsoft Store possono restare, e non tutte le versioni di Windows lo rispettano."),
                Values = { User(@"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null) } });
            list.Add(new RegTweak { Id = "diagnostic-data", Section = Section.Privacy, Admin = true,
                Title = new Txt("Send only required diagnostic data", "Invia solo i dati di diagnostica obbligatori"),
                Why = new Txt("Microsoft gets less data about this PC. Settings will say the option is managed by your organization.", "Microsoft riceve meno dati su questo PC. Impostazioni indicherà che l'opzione è gestita dall'organizzazione."),
                Values = { Machine(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 1) },
                // 0 sends the same or even less, so it must never be raised to 1.
                Covered = () => { object now = Machine(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0).Read(); return now is int && (int)now == 0; } });

            // ----- from Chris Titus' WinUtil (MIT licence): the parts of his presets that can be undone and lower no protection
            const string policies = @"SOFTWARE\Policies\Microsoft\Windows\";
            list.Add(new OneDriveTweak(OneDriveTweak.ThisPc()) { Id = "onedrive", Section = Section.Lighter,
                Title = new Txt("Uninstall OneDrive completely", "Disinstalla completamente OneDrive"),
                Why = new Txt("Removes the program, its settings and its leftovers. Your files are never deleted. Undo installs it again.", "Rimuove il programma, le impostazioni e i residui. I tuoi file non vengono mai eliminati. Ripristina lo reinstalla.") });
            list.Add(new RegTweak { Id = "folder-discovery", Section = Section.Lighter, Restart = true,
                Title = new Txt("Open large folders faster", "Apri più in fretta le cartelle grandi"),
                Why = new Txt("File Explorer stops guessing whether a folder holds music, photos or videos.", "Esplora file non cerca più di capire se una cartella contiene musica, foto o video."),
                Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\Bags\AllFolders\Shell", Name = "FolderType", Kind = RegistryValueKind.String, Target = "NotSpecified" } } });
            list.Add(new RegTweak { Id = "classic-menu", Section = Section.Lighter, Restart = true,
                Title = new Txt("Classic right-click menu", "Menu classico del tasto destro"),
                Why = new Txt("Shows every option at once, without \"Show more options\".", "Mostra subito tutte le opzioni, senza \"Mostra altre opzioni\"."),
                Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", Name = "", Kind = RegistryValueKind.String, Target = "", Prune = 2 },
                           // Needed too since the update of November 2026.
                           new RegValue { Hive = RegistryHive.CurrentUser, Path = @"Software\Classes\CLSID\{51668040-5e31-4023-bbe3-149163bd80f1}\InprocServer32", Name = "", Kind = RegistryValueKind.String, Target = "", Prune = 2 } } });
            list.Add(new RegTweak { Id = "wpbt", Section = Section.Lighter, Admin = true, Restart = true,
                Title = new Txt("Block programs built into the motherboard", "Blocca i programmi integrati nella scheda madre"),
                Why = new Txt("Stops the PC maker from adding its software to Windows at every start. Some laptops use this for theft protection.", "Il produttore non può più aggiungere il suo software a Windows a ogni avvio. Alcuni portatili lo usano per l'antifurto."),
                Values = { Machine(@"SYSTEM\CurrentControlSet\Control\Session Manager", "DisableWpbtExecution", 1) } });
            list.Add(new RegTweak { Id = "telemetry-service", Section = Section.Privacy, Admin = true, Restart = true,
                Title = new Txt("Telemetry service off", "Servizio di telemetria disattivato"),
                Why = new Txt("The service that sends usage data to Microsoft no longer starts. It may stop Xbox achievements.", "Il servizio che invia dati d'uso a Microsoft non si avvia più. Potrebbe bloccare gli obiettivi Xbox."),
                // Some cleaned-up PCs no longer have it; writing would leave half a service behind.
                BlockedBy = () => Machine(@"SYSTEM\CurrentControlSet\Services\DiagTrack", "ImagePath", 0).Read() == null ? Txt.T("This PC does not have this service.", "Questo PC non ha questo servizio.") : null,
                Values = { Machine(@"SYSTEM\CurrentControlSet\Services\DiagTrack", "Start", 4) } });
            list.Add(new RegTweak { Id = "activity-history", Section = Section.Privacy, Admin = true,
                Title = new Txt("Activity history off", "Cronologia attività disattivata"),
                Why = new Txt("Turns off Windows' own activity history. Recent files in Start and File Explorer stay. Settings will say the option is managed by your organization.", "Disattiva la cronologia attività di Windows. I file recenti in Start ed Esplora file restano. Impostazioni indicherà che l'opzione è gestita dall'organizzazione."),
                Values = { Machine(policies + "System", "PublishUserActivities", 0), Machine(policies + "System", "UploadUserActivities", 0) },
                Covered = () => { object feed = Machine(policies + "System", "EnableActivityFeed", 0).Read(); return feed is int && (int)feed == 0; } });
            list.Add(new RegTweak { Id = "app-tracking", Section = Section.Privacy,
                Title = new Txt("Do not track which apps you open", "Non tenere traccia delle app che apri"),
                Why = new Txt("Start no longer learns your most used apps, and the Run box forgets past commands.", "Start non impara più le app che usi di più e la finestra Esegui dimentica i comandi precedenti."),
                Values = { User(adv, "Start_TrackProgs", 0, 1) } });
            list.Add(new RegTweak { Id = "typing-data", Section = Section.Privacy,
                Title = new Txt("Do not collect typing, writing and voice data", "Non raccogliere dati di digitazione, scrittura e voce"),
                Why = new Txt("Windows stops learning from what you type, and voice typing (Win+H) stops working.", "Windows non impara più da ciò che scrivi e la digitazione vocale (Win+H) smette di funzionare."),
                Values = { User(@"Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", 0, null), User(@"Software\Microsoft\Input\TIPC", "Enabled", 0, null),
                           User(@"Software\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 1, null), User(@"Software\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 1, null),
                           User(@"Software\Microsoft\InputPersonalization\TrainedDataStore", "HarvestContacts", 0, null), User(@"Software\Microsoft\Personalization\Settings", "AcceptedPrivacyPolicy", 0, null) } });
            list.Add(new RegTweak { Id = "feedback-requests", Section = Section.Privacy,
                Title = new Txt("Windows does not ask for feedback", "Windows non chiede opinioni"),
                Why = new Txt("No more \"How likely are you to recommend Windows?\" messages.", "Niente più messaggi del tipo \"Consiglieresti Windows?\"."),
                Values = { User(@"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0, null) } });
            list.Add(new RegTweak { Id = "location", Section = Section.Privacy, Admin = true,
                Title = new Txt("Location off", "Posizione disattivata"),
                Why = new Txt("Windows and apps cannot see where this PC is. Local weather and Find my device stop working.", "Windows e le app non vedono dove si trova il PC. Meteo locale e Trova il mio dispositivo smettono di funzionare."),
                Values = { new RegValue { Hive = RegistryHive.LocalMachine, Path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", Name = "Value", Kind = RegistryValueKind.String, Target = "Deny" } } });
            list.Add(new RegTweak { Id = "ai-features", Section = Section.Privacy, Admin = true, Restart = true,
                Title = new Txt("AI in Notepad and Recall off", "IA nel Blocco note e Richiamo (Recall) disattivati"),
                Why = new Txt("Hides the AI tools in Notepad and stops Recall from saving pictures of your screen. Pictures already saved are deleted.", "Nasconde gli strumenti IA del Blocco note e impedisce a Richiamo di salvare immagini dello schermo. Quelle già salvate vengono eliminate."),
                Values = { Machine(@"SOFTWARE\Policies\WindowsNotepad", "DisableAIFeatures", 1), Machine(policies + "WindowsAI", "DisableAIDataAnalysis", 1) } });

            List<RegValue> eee = WiredAdapters();
            list.Add(new RegTweak { Id = "ethernet-power-saving", Section = Section.Network, Level = Level.Ultra, Admin = true, Restart = true, Values = eee,
                Title = new Txt("Wired network power saving off", "Risparmio energetico Ethernet disattivato"),
                Why = new Txt("Can stop short lag spikes on some adapters. Does nothing for Wi-Fi.", "Può evitare brevi picchi di lag su alcune schede. Non riguarda il Wi-Fi."),
                BlockedBy = () => eee.Count == 0 ? Txt.T("No wired adapter with this setting was found.", "Nessuna scheda Ethernet con questa impostazione.") : null });

            list.Add(new DnsTweak(new DnsTweak.Pc()));

            // One unreadable folder or key must not cost the whole scan.
            if (Hardware.TwoGpus()) try { list.AddRange(InstalledGames()); } catch (Exception) { }
            try { list.AddRange(StartupApps(elevated)); } catch (Exception) { }
            return list;
        }

        const string NetClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

        /// Registry names of the physical adapters of one type: 6 = wired, 71 = Wi-Fi.
        static List<string> Adapters(int type)
        {
            List<string> found = new List<string>();
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(NetClass))
            {
                if (k == null) return found;
                foreach (string n in k.GetSubKeyNames().Where(x => Regex.IsMatch(x, @"^\d{4}$")))
                    try
                    {
                        using (RegistryKey a = k.OpenSubKey(n))
                            if ((Convert.ToInt32(a.GetValue("Characteristics", 0)) & 4) != 0 && Convert.ToInt32(a.GetValue("*IfType", 0)) == type) found.Add(n);
                    }
                    catch (Exception) { } // some subkeys are not readable
            }
            return found;
        }

        static List<RegValue> WiredAdapters()
        {
            // Many onboard Intel adapters use a name of their own.
            return Adapters(6).SelectMany(n => new[] { "*EEE", "EEELinkAdvertisement" }.Select(name => new RegValue { Hive = RegistryHive.LocalMachine, Path = NetClass + "\\" + n, Name = name, Kind = RegistryValueKind.String, Target = "0" }))
                .Where(v => v.Read() is string).ToList();
        }

        static TokenTweak GpuChoice(string name, string exe)
        {
            RegValue store = DirectX();
            store.Name = exe;
            return new TokenTweak { Id = "gpu|" + exe.ToLowerInvariant(), Section = Section.Games, Store = store, Token = "GpuPreference", Target = "2",
                Title = new Txt(name, name), Why = new Txt("", ""), Detail = exe };
        }

        /// What already has the setting stays in the list, so that it can always be undone.
        static List<Tweak> InstalledGames() { return Games.Find(exe => GpuChoice("", exe).IsOn()).Select(g => (Tweak)GpuChoice(g.Name, g.Exe)).ToList(); }

        /// Games that were changed earlier but no longer show up: another program of the game ran since, or a graphics card is switched off. Undo must stay possible.
        public static List<Tweak> Forgotten(ICollection<Tweak> shown, IEnumerable<string> undoable)
        {
            return undoable.Where(id => id.StartsWith("gpu|", StringComparison.Ordinal) && id.Contains(@":\") && !shown.Any(t => t.Id == id)).Distinct()
                .Select(id => id.Substring(4)).Select(exe => (Tweak)GpuChoice(Path.GetFileNameWithoutExtension(exe), exe)).ToList();
        }

        static List<Tweak> StartupApps(bool elevated)
        {
            List<Tweak> list = new List<Tweak>();
            // One unreadable folder or key must not hide the other programs.
            Action<Action> part = a => { try { a(); } catch (Exception) { } };
            const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
            if (!elevated) part(() => AddRun(list, RegistryHive.CurrentUser, run, "Run"));
            part(() => AddRun(list, RegistryHive.LocalMachine, run, "Run"));
            part(() => AddRun(list, RegistryHive.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32"));
            if (!elevated) part(() => AddFolder(list, RegistryHive.CurrentUser, Environment.SpecialFolder.Startup));
            part(() => AddFolder(list, RegistryHive.LocalMachine, Environment.SpecialFolder.CommonStartup));
            if (!elevated) part(() => AddStore(list));
            // They are never changed, so the elevated copy does not need them.
            if (!elevated) part(() => list.AddRange(SignInTasks.All()));
            // First the ones that still start.
            return list.OrderBy(t => t.IsOn()).ThenBy(t => t.Title.ToString(), StringComparer.OrdinalIgnoreCase).ToList();
        }

        static readonly KeyValuePair<string, Txt>[] Cautions =
        {
            new KeyValuePair<string, Txt>("vanguard|vgtray|anti-?cheat|anti-?virus|avast|avgui|avira|bitdefender|malwarebytes|mbamtray|kaspersky|norton|mcafee|\\beset\\b|egui\\.exe|sophos|f-secure|webroot|trend micro",
                new Txt("Better left on: it belongs to an antivirus or an anti-cheat, and some games refuse to start without it.", "Meglio lasciarla attiva: fa parte di un antivirus o di un anti-cheat, e alcuni giochi non partono senza.")),
            new KeyValuePair<string, Txt>("realtek|rtkaud|rthdv|nahimic|sonic studio|dolby|steelseries|logitech|lghub|logi options|razer|corsair|icue|hyperx|roccat|glorious|wooting|synaptics|\\belan|wacom|nvidia|radeon|msi center|armoury",
                new Txt("Runs extras of your audio, mouse, keyboard or graphics card. Turn it off only if you do not use them.", "Gestisce le funzioni extra di audio, mouse, tastiera o scheda video. Disattivala solo se non le usi.")),
            new KeyValuePair<string, Txt>("onedrive|dropbox|google ?drive|icloud|megasync|nextcloud",
                new Txt("Your cloud files stop syncing until you open it.", "I file nel cloud non si sincronizzano finché non la apri."))
        };

        /// A word of warning for startup programs that do more than open a window. Empty for all others.
        public static Txt Caution(string program)
        {
            foreach (KeyValuePair<string, Txt> c in Cautions) if (Regex.IsMatch(program, c.Key, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return c.Value;
            return new Txt("", "");
        }

        /// Protects the PC or drives its hardware.
        public static bool Essential(string program) { return Cautions.Take(2).Any(c => Regex.IsMatch(program, c.Key, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)); }

        static void AddRun(List<Tweak> list, RegistryHive hive, string path, string approved)
        {
            using (RegistryKey b = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
            using (RegistryKey k = b.OpenSubKey(path))
                if (k != null) foreach (string n in k.GetValueNames().Where(n => n != "" && n != "SecurityHealth")) Add(list, hive, approved, n, n, Convert.ToString(k.GetValue(n)));
        }

        static void AddFolder(List<Tweak> list, RegistryHive hive, Environment.SpecialFolder folder)
        {
            string dir = Environment.GetFolderPath(folder);
            if (Directory.Exists(dir)) foreach (string f in Directory.GetFiles(dir).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                Add(list, hive, "StartupFolder", Path.GetFileName(f), Path.GetFileNameWithoutExtension(f), Target(f));
        }

        /// The program a shortcut opens, or the file itself.
        static string Target(string file)
        {
            if (!file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return file;
            object shell = null, link = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                link = shell.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { file });
                string target = link.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, link, null) as string;
                return string.IsNullOrEmpty(target) ? file : target;
            }
            catch (Exception) { return file; }
            finally { foreach (object o in new[] { link, shell }) if (o != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(o); }
        }

        static void AddStore(List<Tweak> list)
        {
            const string data = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
            using (RegistryKey root = Registry.CurrentUser.OpenSubKey(data))
                if (root != null) foreach (string family in root.GetSubKeyNames())
                    using (RegistryKey app = root.OpenSubKey(family))
                        if (app != null) foreach (string task in app.GetSubKeyNames())
                            using (RegistryKey k = app.OpenSubKey(task))
                            {
                                if (k == null || !(k.GetValue("State") is int)) continue;
                                string name = StoreName(family, task);
                                if (name == null) continue;
                                list.Add(new StoreStartupTweak { Id = "startup|store|" + family + "|" + task, Section = Section.Startup, Title = new Txt(name, name), Why = Caution(name + " " + family),
                                    Command = Txt.T("Microsoft Store app", "App del Microsoft Store"),
                                    Values = { new RegValue { Hive = RegistryHive.CurrentUser, Path = data + "\\" + family + "\\" + task, Name = "State", Target = 1 } } });
                            }
        }

        /// What to call a Store app that can start with Windows, or null when the app is gone or no longer has this startup entry.
        static string StoreName(string family, string task)
        {
            string package = Native.PackageName(family);
            if (package == null) return null;
            string plain = family.Split('_')[0], own = null;
            plain = plain.Substring(plain.LastIndexOf('.') + 1);
            try
            {
                System.Xml.Linq.XDocument manifest = System.Xml.Linq.XDocument.Load(Path.Combine(Native.PackageFolder(package), "AppxManifest.xml"));
                System.Xml.Linq.XElement entry = manifest.Descendants().FirstOrDefault(e => e.Name.LocalName == "StartupTask" && (string)e.Attribute("TaskId") == task);
                if (entry == null) return null;
                own = (string)entry.Attribute("DisplayName");
                if (own != null && own.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) own = Native.PackageText(package, own);
            }
            catch (Exception) { } // unreadable: show it under its plain name
            return string.IsNullOrWhiteSpace(own) ? plain : own;
        }

        static void Add(List<Tweak> list, RegistryHive hive, string approved, string name, string label, string command)
        {
            list.Add(new StartupTweak { Id = "startup|" + hive + "|" + approved + "|" + name, Section = Section.Startup, Admin = hive == RegistryHive.LocalMachine,
                Title = new Txt(label, label), Why = Caution(label + " " + command), Command = command,
                Values = { new RegValue { Hive = hive, Path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\" + approved, Name = name, Kind = RegistryValueKind.Binary, Target = StartupTweak.DisabledMark() } } });
        }

        /// Shown only when there are such games.
        public static List<Guide> XboxGuide(int games)
        {
            List<Guide> g = new List<Guide>();
            if (games > 0) g.Add(new Guide { Id = "guide-xbox", Title = new Txt("Xbox and Game Pass games", "Giochi Xbox e Game Pass"), Status = games + (games == 1 ? Txt.T(" game", " gioco") : Txt.T(" games", " giochi")),
                Link = "ms-settings:display-advancedgraphics", LinkText = new Txt("Open Graphics settings", "Apri impostazioni grafica"),
                Text = new Txt("This PC has two graphics cards. For these games, choose the faster one in Windows: pick the game in the list, or add it as a Microsoft Store app, then choose High performance.", "Questo PC ha due schede video. Per questi giochi scegli la più potente in Windows: seleziona il gioco nell'elenco, o aggiungilo come app del Microsoft Store, poi scegli Prestazioni elevate.") });
            return g;
        }

        public static List<Guide> Guides()
        {
            List<Guide> g = new List<Guide>();
            bool slow = !Native.HasBattery() && Hardware.RamSpeed > 0 && ((Hardware.RamType == 26 && Hardware.RamSpeed <= 2666) || (Hardware.RamType == 34 && Hardware.RamSpeed <= 4800));
            g.Add(new Guide { Id = "guide-ram", Attention = slow, Title = new Txt("RAM speed (XMP / EXPO)", "Velocità della RAM (XMP / EXPO)"),
                Status = Hardware.RamSpeed > 0 ? Hardware.RamSpeed + " MT/s" : "",
                Text = slow ? new Txt("This looks like the basic speed. Compare it with the number on the RAM box. If yours is lower, enable XMP or EXPO in the BIOS.", "Sembra la velocità di base. Confrontala con quella sulla confezione della RAM. Se la tua è più bassa, attiva XMP o EXPO nel BIOS.")
                            : new Txt("Compare it with the speed your RAM was sold with. If they match, there is nothing to do.", "Confrontala con la velocità dichiarata della tua RAM. Se coincide, non serve fare nulla.") });

            string cap = "";
            try { int hz = Native.Displays().Max(d => Native.CurrentMode(d).dmDisplayFrequency); if (hz > 30) cap = (hz - 3) + " FPS"; } catch (Exception) { }
            string tech = Hardware.Has("NVIDIA") ? "NVIDIA Reflex" : Hardware.Has("Radeon") ? "AMD Anti-Lag" : Hardware.Has("Intel") ? "Intel XeLL" : "Reflex / Anti-Lag";
            g.Add(new Guide { Id = "guide-latency", Title = new Txt("Low latency inside your games", "Bassa latenza nei giochi"), Status = tech,
                Text = new Txt("Turn on " + tech + " in each game that offers it." + (cap == "" ? "" : " With G-SYNC or FreeSync, also cap the game at about " + cap + "."), "Attiva " + tech + " nei giochi che lo offrono." + (cap == "" ? "" : " Con G-SYNC o FreeSync, limita anche il gioco a circa " + cap + ".")) });
            g.Add(new Guide { Id = "guide-polling", Title = new Txt("Mouse polling rate", "Frequenza di polling del mouse"), Status = Txt.T("Aim for 1000 Hz", "Ideale: 1000 Hz"),
                Text = new Txt("Set 1000 Hz in your mouse software. That is a report every 1 ms, against 8 ms at 125 Hz.", "Imposta 1000 Hz nel software del mouse: un segnale ogni 1 ms, contro 8 ms a 125 Hz.") });
            g.Add(new Guide { Id = "guide-rebar", Title = new Txt("Resizable BAR", "Resizable BAR"), Status = "BIOS",
                Text = new Txt("Enable \"Resizable BAR\" and \"Above 4G Decoding\" in the BIOS if your graphics card supports them.", "Attiva \"Resizable BAR\" e \"Above 4G Decoding\" nel BIOS se la scheda video li supporta.") });

            if (Hardware.TwoGpus()) try { g.AddRange(XboxGuide(Games.Xbox().Count)); } catch (Exception) { }

            if (HasWidgets() && WidgetsGuarded())
                g.Add(new Guide { Id = "guide-widgets", Title = new Txt("Widgets", "Widget"),
                    Link = "ms-settings:taskbar", LinkText = new Txt("Open Taskbar settings", "Apri impostazioni barra"),
                    Text = new Txt("Turn off \"Widgets\" on the page that opens. Windows does not let apps do this for you.", "Disattiva \"Widget\" nella pagina che si apre. Windows non permette alle app di farlo al posto tuo.") });

            g.Add(new Guide { Id = "guide-cleanup", Title = new Txt("Free up disk space", "Libera spazio su disco"),
                Link = "ms-settings:storagerecommendations", LinkText = new Txt("Open Storage", "Apri Archiviazione"),
                Text = new Txt("Lets you delete temporary files and old updates. This cannot be undone, so the app leaves it to you.", "Permette di eliminare file temporanei e vecchi aggiornamenti. Non si può annullare, quindi l'app lascia la scelta a te.") });

            object hvci = new RegValue { Hive = RegistryHive.LocalMachine, Path = @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", Name = "Enabled" }.Read();
            string ac = Hardware.AntiCheat();
            g.Add(new Guide { Id = "guide-memory-integrity", Title = new Txt("Memory Integrity", "Integrità della memoria"), Status = hvci is int && (int)hvci == 1 ? Txt.T("On", "Attiva") : Txt.T("Off", "Disattivata"),
                Link = "windowsdefender://coreisolation", LinkText = new Txt("Open Windows Security", "Apri Sicurezza di Windows"),
                Text = ac != null && !(hvci is int && (int)hvci == 1) ? new Txt(ac + " is installed, and it or some games may need this on. The app never changes this one.", ac + " è installato e, come alcuni giochi, può richiederla attiva. L'app non la modifica mai.")
                     : ac != null ? new Txt("Leave it on: " + ac + " is installed and may require it. The app never changes this one.", "Lasciala attiva: " + ac + " è installato e può richiederla. L'app non la modifica mai.")
                                  : new Txt("Protects against malicious drivers and usually costs a few percent of FPS, more in some games. Some anti-cheats need it. The app never changes it.", "Protegge da driver dannosi e costa di solito qualche punto percentuale di FPS, di più in alcuni giochi. Alcuni anti-cheat la richiedono. L'app non la modifica mai.") });
            return g;
        }
    }
}
