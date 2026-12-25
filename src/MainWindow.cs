// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PCOptimizer
{
    /// What one scan found. Read in the background, then shown.
    public class Scan
    {
        public class Row { public Tweak Tweak; public bool On, HasUndo; public string Blocked, Current, Proof; }
        public List<Row> Rows = new List<Row>();
        public List<Guide> Guides = new List<Guide>();
        public List<Check> Checks = new List<Check>();
        /// Icon, label and value of each part of this PC.
        public List<string[]> Specs = new List<string[]>();
        public string ScanOnly;

        public static Scan Of(IEnumerable<Tweak> tweaks, Journal journal)
        {
            Scan s = new Scan();
            foreach (Tweak t in tweaks)
            {
                try { if (t.Present != null && !journal.Has(t.Id) && !t.Present()) continue; } catch (Exception) { } // shown with the error below
                Row r = new Row { Tweak = t, HasUndo = journal.Has(t.Id) };
                try { r.Blocked = t.Blocked(); r.On = t.IsOn(); r.Current = t.Current(); if (r.HasUndo) r.Proof = t.Proof(journal.Load(t.Id), t.Capture()); }
                catch (Exception e) { r.Blocked = Txt.T("Could not be read: ", "Lettura non riuscita: ") + e.Message; }
                s.Rows.Add(r);
            }
            return s;
        }

        public static Scan ThisPc(Journal journal)
        {
            // The three slow parts run side by side. All NVIDIA reads stay on this thread.
            Task hardware = Task.Run(new Action(Hardware.Read));
            Task<SetupCheck.Facts> facts = Task.Run(new Func<SetupCheck.Facts>(SetupCheck.Read));
            RefreshTweak.Ahead = Task.Run(new Func<List<RefreshTweak.Seen>>(RefreshTweak.Look));
            Scan s;
            try { s = Nvidia.ReadTogether(() => { hardware.GetAwaiter().GetResult(); List<Tweak> all = Catalogue.Build(); all.AddRange(Catalogue.Forgotten(all, journal.Ids())); return Of(all, journal); }); }
            finally { RefreshTweak.Ahead = null; }
            s.Guides = Catalogue.Guides();
            facts.Result.Cards = Hardware.Gpus;
            s.Checks = SetupCheck.Judge(facts.Result);
            s.ScanOnly = Hardware.ScanOnly();
            s.Specs.Add(new[] { "\uEEA1", Txt.T("Processor", "Processore"), Short(Hardware.Cpu) });
            s.Specs.Add(new[] { "\uE7F4", Txt.T("Graphics", "Grafica"), string.Join("\n", Hardware.Gpus.Select(Short)) });
            s.Specs.Add(new[] { "\uEEA0", Txt.T("Memory", "Memoria"), Math.Round(Hardware.RamGb) + " GB RAM" });
            s.Specs.Add(new[] { "\uE770", "Windows", Hardware.Windows });
            s.Specs.RemoveAll(x => x[2] == "");
            return s;
        }

        static string Short(string name) { return Regex.Replace(name, @"\((TM|R)\)|\s+\d+-Core Processor|\s+CPU @.*$", "").Trim(); }
    }

    public partial class MainWindow
    {
        class Info { public Section Section; public string Icon; public Txt Title, Note; }

        static readonly Info[] Sections =
        {
            new Info { Section = Section.Fps, Icon = "\uEC4A", Title = new Txt("FPS and smoothness", "FPS e fluidità"), Note = new Txt("Monitor, graphics card and how Windows treats your games.", "Monitor, scheda video e come Windows gestisce i giochi.") },
            new Info { Section = Section.Input, Icon = "\uE962", Title = new Txt("Input lag", "Input lag"), Note = new Txt("Mouse, keyboard, controller and frame queue.", "Mouse, tastiera, controller e coda dei fotogrammi.") },
            new Info { Section = Section.Power, Icon = "\uE945", Title = new Txt("Power", "Energia"), Note = new Txt("Keeps the hardware awake. Uses more electricity.", "Tiene attivo l'hardware. Consuma più corrente.") },
            new Info { Section = Section.Network, Icon = "\uE968", Title = new Txt("Network and ping", "Rete e ping"), Note = new Txt("Fewer lag spikes. Your normal ping depends on your connection.", "Meno picchi di lag. Il ping normale dipende dalla tua connessione.") },
            new Info { Section = Section.Lighter, Icon = "\uEA99", Title = new Txt("Lighter Windows", "Windows più leggero"), Note = new Txt("Less running in the background. Little or no FPS gain.", "Meno attività in background. Guadagno di FPS minimo o nullo.") },
            new Info { Section = Section.Privacy, Icon = "\uEA18", Title = new Txt("Privacy and ads", "Privacy e pubblicità"), Note = new Txt("Fewer ads and less data sent. No FPS gain.", "Meno pubblicità e meno dati inviati. Nessun guadagno di FPS.") },
            new Info { Section = Section.Games, Icon = "\uE7FC", Title = new Txt("Games", "Giochi"), Note = new Txt("This PC has two graphics cards. Tick games that must always use the faster one.", "Questo PC ha due schede video. Seleziona i giochi che devono usare sempre la più potente.") },
            new Info { Section = Section.Startup, Icon = "\uE768", Title = new Txt("Startup apps", "App di avvio"), Note = new Txt("Tick the ones that should stop starting with Windows. They stay installed. The ones already off are at the end.", "Seleziona quelle che non devono avviarsi con Windows. Restano installate. Quelle già disattivate sono in fondo.") }
        };

        public readonly Window Window;
        readonly Engine engine;
        readonly Func<Scan> scanner;
        readonly Dictionary<string, CheckBox> boxes = new Dictionary<string, CheckBox>();
        // Pages, menu entries and level cards, rebuilt after every scan.
        readonly Dictionary<string, UIElement> pages = new Dictionary<string, UIElement>();
        readonly Dictionary<string, RadioButton> menu = new Dictionary<string, RadioButton>();
        readonly Dictionary<Section, Border> marks = new Dictionary<Section, Border>();
        readonly Dictionary<Level, RadioButton> cards = new Dictionary<Level, RadioButton>();
        StackPanel plan;
        Scan scan;
        RunReport last;
        Level level = Level.Basic; // Extra stands for Custom: ticked by hand
        string page = "home";
        bool lastWasUndo, busy, picking, scanning;

        class Group { public UIElement Page, All, Link; public List<KeyValuePair<UIElement, string>> Rows = new List<KeyValuePair<UIElement, string>>();
            public void Add(StackPanel list, UIElement row, params Txt[] words) { list.Children.Add(row); Rows.Add(new KeyValuePair<UIElement, string>(row, string.Join(" ", words.Select(w => w.Both)))); } }
        readonly List<Group> groups = new List<Group>(); // what the search looks through
        StackPanel found;
        string standing; // a warning that stays while moving through the pages
        TextBlock workText;
        ProgressBar workBar;
        readonly Settings memory;
        HashSet<string> remembered;

        // Everything that reaches outside the window, so tests can stand in for it.
        public Action<string> Copy = CopyText;
        public Func<string> PickOpen = () => { OpenFileDialog d = new OpenFileDialog { Filter = ProfileFilter }; return d.ShowDialog() == true ? d.FileName : null; };
        public Func<string> PickSave = () => { SaveFileDialog d = new SaveFileDialog { Filter = ProfileFilter, FileName = Txt.T("My profile", "Il mio profilo") }; return d.ShowDialog() == true ? d.FileName : null; };
        public Func<string, string, string, bool> Question;
        /// Asked at every Apply: a restore point first? True, false, or null for "do not apply".
        public Func<bool?> AskPoint;
        /// Asked when no restore point can be made: true = turn protection on and make one, false = apply without it, null = do not apply.
        public Func<string, bool, bool?> AskWithout;
        public Func<bool> ProtectionOff = RestorePoints.LooksOff;
        /// Asks for permission and returns Windows' restore points, or null when declined.
        public Func<List<RestorePoint>> LoadPoints;
        /// The same, after deleting the ones with these ids.
        public Func<List<string>, List<RestorePoint>> DeletePoints;
        /// Called for every question before it appears.
        public Action<Window> Opening = d => { };
        public Action<string> OpenTool = exe => Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe)) { UseShellExecute = true });
        List<RestorePoint> points;
        /// Reads the memory and the running apps, closes apps, and opens them again.
        public Func<Ram.State> LookAtRam = Ram.Look;
        public Func<List<Ram.App>, Action<string, int, int>, Ram.Report> CloseApps = Ram.Close;
        public Func<List<Ram.Closed>, List<string>> ReopenApps = Ram.Reopen;
        /// Measures the disk caches, deletes them, and empties the memory cache as administrator.
        public Func<List<DiskCache.Item>> LookAtCache = DiskCache.Look;
        public Func<List<DiskCache.Item>, Action<string, int, int>, DiskCache.Report> CleanCache = DiskCache.Clean;
        public Func<int> EmptyMemory;
        /// Finds driver leftovers, and deletes them as administrator: installers, older drivers.
        public Func<Drivers.State> LookAtDrivers = Drivers.Look;
        public Func<bool, bool, int> CleanDrivers;
        Drivers.State drivers;
        bool oldDrivers;
        List<DiskCache.Item> caches;
        DiskCache.Report swept;
        List<string> playing = new List<string>();
        string cacheError;
        bool measuring;
        Ram.State ram;
        Ram.Report cleaned;
        string ramError;
        bool looking;
        DateTime looked;
        /// The marks on the result page, and whether that page is about to be seen for the first time.
        readonly List<FrameworkElement> stamps = new List<FrameworkElement>();
        bool fresh;
        readonly Settings.Data choices;
        // Without /f: Windows still lets programs ask about unsaved work.
        public Action RestartPc = () => Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0") { UseShellExecute = false, CreateNoWindow = true });
        public Action<string> OpenPage = page => Process.Start(Program.Link(page, Engine.StartedAsAdministrator()));
        public const string LicencePage = "https://github.com/marchez-z/PC-Optimizer/blob/main/LICENSE.txt";
        static string ProfileFilter { get { return Txt.T("PC Optimizer profile", "Profilo di PC Optimizer") + "|*.pcoprofile"; } }

        static readonly Brush Panel = Palette.Lit(Palette.PanelHigh, Palette.PanelLow), Line = Paint("#2B2140"), White = Paint("#F2EDFB"), Soft = Paint("#A9A0BC"), Good = Paint("#6EE7B0"), Warn = Paint("#FFC861"), Accent = Paint("#C99BFF"), Bad = Paint("#FF8FA3"), Tint = Paint("#241638");
        static readonly Brush Picked = Paint("#7A45C4"), PickedPanel = Palette.Lit(Palette.PickedHigh, Palette.PickedLow), Flow = Palette.Across(Palette.Hex("#6D5BFF"), Palette.Hex("#B44CFF"), Palette.Hex("#F06BE0"));
        /// The light behind the page: strong at the top left, gone further down.
        readonly GradientStop near = new GradientStop(Palette.Clear(Palette.Deep(Palette.Purple), Glow), 0), far = new GradientStop(Palette.Clear(Palette.Deep(Palette.Purple), 0), 1);
        internal const byte Glow = 0x30;
        static Brush Paint(string hex) { Brush b = (Brush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        T Find<T>(string name) where T : class { return (T)Window.FindName(name); }
        Button Apply { get { return Find<Button>("Apply"); } }

        public MainWindow(Engine engine, Func<Scan> scanner, Settings memory = null)
        {
            this.engine = engine;
            LoadPoints = () => RestorePoints.Load(engine);
            DeletePoints = ids => RestorePoints.Load(engine, ids);
            EmptyMemory = engine.EmptyCache;
            CleanDrivers = engine.CleanDrivers;
            SetDns = engine.SetDns;
            UndoDns = engine.UndoDns;
            OldDns = engine.OldDns;
            this.memory = memory;
            AskPoint = AskRestorePoint;
            AskWithout = AskWithoutPoint;
            Question = (text, yes, no) => Ask(left => text, 0, yes, no);
            choices = memory == null ? new Settings.Data() : memory.Now;
            if (memory != null) { level = memory.Level; remembered = new HashSet<string>(memory.Now.Ticked ?? new List<string>()); }
            this.scanner = scanner;
            Window = (Window)XamlReader.Load(Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"));
            // Small or strongly scaled screens: never open larger than the desktop.
            Window.MinWidth = Math.Min(Window.MinWidth, SystemParameters.WorkArea.Width);
            Window.MinHeight = Math.Min(Window.MinHeight, SystemParameters.WorkArea.Height);
            Window.Width = Math.Min(Window.Width, SystemParameters.WorkArea.Width);
            Window.Height = Math.Min(Window.Height, SystemParameters.WorkArea.Height);
            Window.SourceInitialized += (s, e) => DarkTitleBar(Window);
            Find<ScrollViewer>("Scroll").Background = new RadialGradientBrush(new GradientStopCollection { near, far }) { MappingMode = BrushMappingMode.Absolute, Center = new Point(230, -40), GradientOrigin = new Point(230, -40), RadiusX = 820, RadiusY = 460 };
            Find<ScrollViewer>("NavScroll").SizeChanged += (s, e) => FitMenu();
            Find<Button>("Rescan").Click += async (s, e) => { Say(null, null); last = null; await Refresh(); };
            Find<Button>("Language").Click += async (s, e) => { Txt.Italian = !Txt.Italian; Say(null, null); await Refresh(); };
            Find<Button>("Update").Click += async (s, e) => await LookForUpdate();
            Find<TextBox>("Search").TextChanged += (s, e) => Search();
            Find<Button>("SearchClear").Click += (s, e) => { Find<TextBox>("Search").Text = ""; Find<TextBox>("Search").Focus(); };
            Motion.On = choices.Motion ?? Motion.Windows();
            // Not Click: a screen reader switches it without one.
            RoutedEventHandler moves = (s, e) =>
            {
                bool on = Find<ToggleButton>("Motion").IsChecked == true;
                if (on == Motion.On) return;
                choices.Motion = Motion.On = on;
                if (!on) Motion.Rest(Find<ToggleButton>("Motion"));
                if (memory != null) memory.Save();
                Labels();
            };
            Find<ToggleButton>("Motion").Checked += moves;
            Find<ToggleButton>("Motion").Unchecked += moves;
            Window.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((s, e) =>
            {
                ToggleButton b = e.OriginalSource as ToggleButton;
                // Some pages are drawn anew after each tick.
                if (b != null && !b.IsVisible && b.Tag is string && b.Name != "Motion") b = Tagged(Find<ContentControl>("Page"), (string)b.Tag) as ToggleButton;
                Motion.Chosen(b);
            }));
            Window.PreviewKeyDown += (s, e) =>
            {
                TextBox box = Find<TextBox>("Search");
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { box.Focus(); box.SelectAll(); e.Handled = true; }
                else if (e.Key == Key.Escape && box.Text != "") { box.Text = ""; e.Handled = true; }
                // The result and history pages have nothing to focus, so these work from anywhere.
                else if (e.Key == Key.PageDown) { Find<ScrollViewer>("Scroll").PageDown(); e.Handled = true; }
                else if (e.Key == Key.PageUp) { Find<ScrollViewer>("Scroll").PageUp(); e.Handled = true; }
            };
            engine.Progress = (text, done, total) => Window.Dispatcher.BeginInvoke(new Action(() => ShowStep(text, done, total)));
            Find<Button>("Clear").Click += (s, e) => Clear();
            Find<Button>("UndoAll").Click += async (s, e) =>
            {
                List<Tweak> all = scan.Rows.Where(r => r.HasUndo).Select(r => r.Tweak).ToList();
                if (Question(Txt.T("Put back the original value of every setting this app changed? Settings: ", "Ripristinare il valore originale di tutte le impostazioni modificate dall'app? Impostazioni: ") + all.Count + "." + (all.Any(t => t.Id == "dns") ? DnsComesBack(Txt.T("This DNS comes back: ", "Torna questo DNS: ")) : ""), Txt.T("Undo everything", "Ripristina tutto"), Txt.T("Keep them", "Mantieni"))) await Undo(all);
            };
            Find<Button>("Licence").Click += (s, e) => { try { OpenPage(LicencePage); } catch (Exception x) { Say(Txt.T("Could not open it: ", "Apertura non riuscita: ") + x.Message, Bad); } };
            Apply.Click += async (s, e) => await ApplySelected();
            // Apps were opened or closed while another window was in front.
            Window.Activated += async (s, e) => { if (page == "dns" && !busy) DnsShown(); if (page == "cache" && !busy && DateTime.UtcNow - looked > TimeSpan.FromSeconds(3)) await ReadCache(); else if (page == "ram" && !busy && DateTime.UtcNow - looked > TimeSpan.FromSeconds(3)) await ReadRam(); };
            Window.Closing += (s, e) =>
            {
                if (busy && !scanning) { e.Cancel = true; Say(Txt.T("Still working. You can close the window as soon as it is done.", "Operazione in corso. Potrai chiudere la finestra appena finisce."), Warn); }
                else { Remember(); Dns.Stop(); }
            };
            RefreshTweak.Confirm = () => (bool)Window.Dispatcher.Invoke(new Func<bool>(AskKeepRefresh));
            Labels();
            Working(Txt.T("Scanning your PC", "Scansione del PC"), Txt.T("This only reads your settings. Nothing is changed.", "Legge solo le impostazioni. Non modifica nulla."));
        }

        /// Windows 11 draws the title bar; these only set its colours.
        static void DarkTitleBar(Window w)
        {
            IntPtr h = new WindowInteropHelper(w).Handle;
            int dark = 1, back = 0x170A0E, edge = 0x572D3A;
            DwmSetWindowAttribute(h, 20, ref dark, 4);
            DwmSetWindowAttribute(h, 35, ref back, 4);
            DwmSetWindowAttribute(h, 34, ref edge, 4);
        }

        void Labels()
        {
            AutomationProperties.SetName(Find<Button>("Rescan"), Txt.T("Scan again", "Nuova scansione"));
            AutomationProperties.SetName(Find<Button>("Update"), Txt.T("Check for updates", "Cerca aggiornamenti"));
            Find<Button>("Rescan").Content = Labelled("\uE72C", Txt.T("Scan again", "Nuova scansione"));
            Button other = Find<Button>("Language");
            other.Content = Txt.T("IT", "EN");
            other.ToolTip = Txt.T("Passa all'italiano", "Switch to English");
            AutomationProperties.SetName(other, (string)other.ToolTip);
            Find<TextBlock>("SearchText").Text = Txt.T("Search", "Cerca");
            AutomationProperties.SetName(Find<TextBox>("Search"), Txt.T("Search settings and tools", "Cerca impostazioni e strumenti"));
            Button update = Find<Button>("Update");
            update.Content = Labelled("\uE896", Txt.T("Check for updates", "Cerca aggiornamenti"));
            update.Visibility = Updates.Address == "" ? Visibility.Collapsed : Visibility.Visible;
            Find<Button>("Clear").Content = Txt.T("Clear", "Deseleziona");
            ToggleButton motion = Find<ToggleButton>("Motion");
            motion.IsChecked = Motion.On;
            motion.Content = Txt.T("Animations", "Animazioni");
            motion.Tag = Motion.On ? Txt.T("On", "Attive") : Txt.T("Off", "Spente");
            AutomationProperties.SetName(motion, Txt.T("Animations in this app", "Animazioni in questa app"));
            motion.ToolTip = Txt.T("Short movements in this app only. Windows and your games stay as they are.", "Brevi movimenti solo in questa app. Windows e i giochi restano come sono.");
            Button clear = Find<Button>("SearchClear");
            clear.ToolTip = Txt.T("Clear the search (Esc)", "Cancella la ricerca (Esc)");
            AutomationProperties.SetName(clear, Txt.T("Clear the search", "Cancella la ricerca"));
            Find<Button>("UndoAll").Content = Txt.T("Undo everything", "Ripristina tutto");
            Version v = Assembly.GetExecutingAssembly().GetName().Version;
            Button licence = Find<Button>("Licence");
            licence.Content = "\u00A9 2026 marchez-z, GPL";
            licence.ToolTip = Txt.T("Free software under the GNU GPL, version 3 or later, without any warranty. Opens the licence in your browser.", "Software libero con licenza GNU GPL, versione 3 o successiva, senza alcuna garanzia. Apre la licenza nel browser.");
            AutomationProperties.SetName(licence, Txt.T("Copyright 2026 marchez-z, GNU GPL licence", "Copyright 2026 marchez-z, licenza GNU GPL"));
            Find<TextBlock>("Version").Text = Txt.T("Test ", "Prova ") + v.Major + "." + v.Minor;
            Find<TextBlock>("Version").ToolTip = Txt.T("Test version ", "Versione di prova ") + v.Major + "." + v.Minor;
            Count();
        }

        public async Task Refresh()
        {
            HashSet<string> ticked = scan == null && remembered != null ? remembered : new HashSet<string>(Ticked().Select(t => t.Id));
            SetBusy(true);
            try
            {
                // Scanning only reads, so the window may be closed meanwhile.
                scanning = true;
                try { scan = await Task.Run(scanner); } finally { scanning = false; }
                Labels();
                Build();
                if (level != Level.Extra) PickLevel(level);
                else Pick(r => ticked.Contains(r.Tweak.Id));
                if (page == "search") Search(); else Show(pages.ContainsKey(page) ? page : "home");
                standing = scan.ScanOnly;
                if (standing == null && Engine.StartedAsAdministrator()) standing = Txt.T("Started as administrator. Close it and open it normally, or the settings may go to another account.", "Avviato come amministratore. Chiudilo e aprilo normalmente, o le impostazioni potrebbero finire su un altro account.");
                if (standing != null) Say(standing, Warn);
            }
            catch (Exception e)
            {
                Working(Txt.T("The scan failed", "Scansione non riuscita"), e.Message);
                workBar.Visibility = Visibility.Collapsed;
                Say(Txt.T("Press Scan again to retry.", "Premi Nuova scansione per riprovare."), Bad);
            }
            finally { SetBusy(false); }
            if (page == "dns" && Find<ContentControl>("Page").Content == pages["dns"]) DnsShown(); // Show does not read while busy
            // The control that had the keyboard was rebuilt or switched off meanwhile.
            RadioButton here;
            if (menu.TryGetValue(page, out here)) here.Focus(); else if (page == "search") Find<TextBox>("Search").Focus();
        }

        void SetBusy(bool on)
        {
            busy = on;
            if (!on && workBar != null) workBar.IsIndeterminate = false; // or it would go on out of sight
            Find<ContentControl>("Page").IsEnabled = !on;
            foreach (string n in new[] { "Rescan", "Language", "Clear", "Update" }) Find<Button>(n).IsEnabled = !on;
            Find<TextBox>("Search").IsEnabled = !on;
            Find<StackPanel>("Nav").IsEnabled = !on;
            Count();
        }

        void Say(string text, Brush colour)
        {
            TextBlock m = Find<TextBlock>("Message");
            m.Text = text ?? "";
            m.Foreground = colour ?? Soft;
            m.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            ShowBar();
            if (text != null) Announce(m);
        }

        /// Apply is only for ticked settings. Next to a tool's own button it raises the question which one to press.
        void ShowBar()
        {
            bool past = page == "history", tool = past || new[] { "check", "benchmark", "dns", "ram", "cache", "points", "profiles", "guides" }.Contains(page);
            bool bar = !tool || past && Find<Button>("UndoAll").Visibility == Visibility.Visible;
            Apply.Visibility = Find<StackPanel>("Choice").Visibility = tool ? Visibility.Collapsed : Visibility.Visible;
            Find<DockPanel>("ApplyBar").Visibility = bar ? Visibility.Visible : Visibility.Collapsed;
            TextBlock m = Find<TextBlock>("Message");
            m.Margin = new Thickness(0, 0, 0, bar ? 12 : 0);
            // Emptied, not collapsed: WPF does not always measure what is inside again when a collapsed part comes back.
            bool any = bar || m.Visibility == Visibility.Visible;
            Border footer = Find<Border>("Footer");
            footer.Padding = any ? new Thickness(32, 16, 32, 18) : new Thickness();
            footer.BorderThickness = new Thickness(0, any ? 1 : 0, 0, 0);
        }

        /// WPF tells screen readers about a changed message only when asked to.
        static void Announce(TextBlock t)
        {
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(t);
            if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        // ----- choosing -----

        public List<Tweak> Ticked()
        {
            return scan == null ? new List<Tweak>() : scan.Rows.Where(r => boxes.ContainsKey(r.Tweak.Id) && boxes[r.Tweak.Id].IsChecked == true).Select(r => r.Tweak).ToList();
        }

        // Not CheckBox.IsEnabled: that is false for every box while the page is busy.
        bool CanPick(Scan.Row r) { return !r.On && r.Blocked == null && scan.ScanOnly == null; }

        static bool Includes(Level l, Scan.Row r) { return l != Level.Extra && r.Tweak.Level <= l; }

        void Pick(Func<Scan.Row, bool> wanted)
        {
            if (scan == null) return;
            picking = true;
            foreach (Scan.Row r in scan.Rows) boxes[r.Tweak.Id].IsChecked = CanPick(r) && wanted(r);
            picking = false;
            Count();
        }

        void PickLevel(Level l)
        {
            level = l;
            Pick(r => Includes(l, r));
        }

        void Clear() { level = Level.Extra; Pick(r => false); }

        /// Any tick changed by hand turns the level into Custom.
        void OnTick()
        {
            if (picking) return;
            level = Level.Extra;
            Count();
        }

        void Count()
        {
            List<Tweak> chosen = Ticked();
            int n = chosen.Count;
            Apply.Content = busy ? Txt.T("Working...", "Attendi...") : n == 0 ? Txt.T("Apply", "Applica") : Txt.T("Apply (", "Applica (") + n + ")";
            Apply.IsEnabled = !busy && n > 0;
            Find<TextBlock>("Selected").Text = n == 0 ? Txt.T("Nothing selected", "Nessuna selezione") : n == 1 ? Txt.T("1 setting selected", "1 impostazione selezionata") : n + Txt.T(" settings selected", " impostazioni selezionate");
            Find<Button>("Clear").Visibility = n == 0 ? Visibility.Collapsed : Visibility.Visible;
            TextBlock names = Find<TextBlock>("Chosen");
            names.Text = n == 0 ? Txt.T("Choose a level, or tick settings in the menu.", "Scegli un livello o seleziona le impostazioni dal menu.") : string.Join(", ", chosen.Select(t => t.Title.ToString()));
            names.ToolTip = n == 0 ? null : string.Join("\n", chosen.Select(t => t.Title.ToString()));
            Button undo = Find<Button>("UndoAll");
            undo.IsEnabled = !busy;
            undo.Visibility = scan != null && scan.Rows.Any(r => r.HasUndo) ? Visibility.Visible : Visibility.Collapsed;
            ShowBar();
            if (plan == null || busy) return;
            foreach (KeyValuePair<Level, RadioButton> c in cards) c.Value.IsChecked = c.Key == level;
            Shine();
            foreach (Info i in Sections) if (marks.ContainsKey(i.Section)) Mark(i, chosen.Count(t => t.Section == i.Section));
            ShowPlan(chosen);
        }

        // ----- working -----

        async Task ApplySelected()
        {
            await ApplyThese(Ticked());
        }

        async Task ApplyThese(List<Tweak> chosen)
        {
            foreach (Tweak t in chosen.Where(t => t.Warns))
            {
                string warning;
                SetBusy(true);
                try { warning = await Task.Run(() => t.Warning()); } // may count many files
                finally { SetBusy(false); }
                if (warning != null && !Question(warning, Txt.T("Continue", "Continua"), Txt.T("Cancel", "Annulla"))) return;
            }
            bool turnOn = false;
            bool? point;
            if (ProtectionOff())
            {
                point = AskWithout(RestorePoints.Explain(PointProblem.Off, 0), true);
                turnOn = point == true;
            }
            else point = AskPoint();
            while (point != null)
            {
                bool make = point.Value, on = turnOn;
                Say(null, null);
                Working(Txt.T("Applying your settings", "Applico le impostazioni"), "");
                RunReport rep = await Run(() => engine.Apply(chosen, make, on), false);
                if (rep == null || !rep.RestoreStopped) return;
                // Nothing was changed yet, so this is still a free choice.
                bool canTurnOn = rep.Problem == PointProblem.Off && !on;
                point = AskWithout(RestorePoints.Explain(rep.Problem, rep.ProblemCode) + "\n\n" + Txt.T("Nothing was changed.", "Non è stato modificato nulla."), canTurnOn);
                turnOn = canTurnOn && point == true;
            }
        }

        async Task Undo(List<Tweak> tweaks)
        {
            Say(null, null);
            Working(Txt.T("Restoring your original settings", "Ripristino le impostazioni originali"), "");
            await Run(() => engine.Undo(tweaks), true);
        }

        async Task<RunReport> Run(Func<RunReport> work, bool undo)
        {
            SetBusy(true);
            RunReport rep = null;
            string error = null;
            try { rep = await Task.Run(work); } catch (Exception e) { error = e.Message; }
            last = error == null && !rep.Cancelled && !rep.RestoreStopped ? rep : null;
            lastWasUndo = undo;
            if (last != null)
            {
                page = "result";
                fresh = true;
                // What was just undone must not be ticked again, by the level or from before.
                if (undo) { level = Level.Extra; foreach (Result r in rep.Results) boxes[r.Tweak.Id].IsChecked = false; }
            }
            points = null; // there may be a new one
            await Refresh();
            if (error != null) Say(Txt.T("Something went wrong: ", "Qualcosa è andato storto: ") + error, Bad);
            else Say(Describe(rep, undo), rep.Count(Outcome.Failed) > 0 ? Bad : rep.Cancelled || rep.RestoreFailed ? Warn : Good);
            return error == null ? rep : null;
        }

        public static string Describe(RunReport rep, bool undo)
        {
            if (rep.Cancelled) return Txt.T("You declined the administrator request, so nothing was changed.", "Hai rifiutato la richiesta di amministratore: non è stato modificato nulla.")
                + (undo ? "" : Txt.T(" Without a restore point, only the settings marked \"Needs administrator\" ask for it.", " Senza punto di ripristino, la richiedono solo le impostazioni con \"Serve amministratore\"."));
            if (rep.RestoreStopped) return RestorePoints.Explain(rep.Problem, rep.ProblemCode) + Txt.T(" Nothing was changed.", " Non è stato modificato nulla.");
            List<string> s = new List<string>();
            s.Add((undo ? Txt.T("Restored: ", "Impostazioni ripristinate: ") : Txt.T("Applied: ", "Impostazioni applicate: ")) + rep.Count(Outcome.Done) + ".");
            if (rep.Count(Outcome.Declined) > 0) s.Add(Txt.T("The refresh rate was put back.", "La frequenza del monitor è stata ripristinata."));
            // Many of them would push the page off the screen, and the result page lists them all.
            if (rep.Count(Outcome.Failed) > 2) s.Add(Txt.T("Failed: ", "Non riuscite: ") + rep.Count(Outcome.Failed) + Txt.T(". The Result page says why.", ". La pagina Risultato spiega perché."));
            else foreach (Result r in rep.Results.Where(x => x.Outcome == Outcome.Failed)) s.Add(Txt.T("Failed: ", "Non riuscito: ") + r.Tweak.Title + " (" + r.Error + ")");
            if (rep.RestoreFailed) s.Add(RestorePoints.Explain(rep.Problem, rep.ProblemCode) + Txt.T(" The app's Undo buttons still work: they do not use it.", " I pulsanti Ripristina dell'app funzionano comunque: non usano quel punto."));
            if (rep.RestoreMade) s.Add(Txt.T("Windows created a restore point first.", "Prima Windows ha creato un punto di ripristino."));
            if (rep.RestoreSkipped) s.Add(Txt.T("No restore point was created: you chose to apply without it.", "Nessun punto di ripristino creato: hai scelto di applicare senza."));
            if (rep.RestoreRecent) s.Add(Txt.T("No new restore point was created: Windows already has one from the last 24 hours.", "Nessun nuovo punto di ripristino: Windows ne ha già uno delle ultime 24 ore."));
            if (rep.NeedsRestart) s.Add(Txt.T("Restart the PC to finish.", "Riavvia il PC per completare."));
            return string.Join(" ", s);
        }

        // ----- building blocks -----

        static TextBlock Text(string t, Brush colour, double size, bool bold = false)
        {
            return new TextBlock { Text = t, Foreground = colour, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        }

        TextBlock Icon(string glyph, Brush colour, double size)
        {
            TextBlock t = new TextBlock { Text = glyph, Style = (Style)Window.FindResource("Icon"), FontSize = size };
            if (colour != null) t.Foreground = colour;
            return t;
        }

        UIElement Labelled(string glyph, string text)
        {
            StackPanel p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(Icon(glyph, null, 14));
            p.Children.Add(new TextBlock { Text = text, Margin = new Thickness(9, 0, 0, 0) });
            return p;
        }

        static Border Pill(string text, Brush colour)
        {
            TextBlock t = Text(text, colour, 12);
            t.TextWrapping = TextWrapping.NoWrap;
            Color own = ((SolidColorBrush)colour).Color;
            // The plain ones only count or measure something.
            return new Border { Background = colour == White || colour == Soft ? Tint : Palette.Solid(Palette.Clear(own, 0x20)), CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 2, 9, 3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Child = t };
        }

        static Border Box(UIElement child, Brush edge = null)
        {
            return new Border { Background = Panel, BorderBrush = edge ?? Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 0, 8), Child = child };
        }

        static Border Card(UIElement left, UIElement right) { return Box(SideBySide(left, right)); }

        /// A card with a check box: what is ticked stands out as a whole, not only by its small box.
        static Border Choice(Border card, CheckBox box)
        {
            RoutedEventHandler show = (s, e) => { bool on = box.IsChecked == true; card.BorderBrush = on ? Picked : Line; card.Background = on ? PickedPanel : Panel; };
            box.Checked += show;
            box.Unchecked += show;
            show(null, null);
            return card;
        }

        static Grid SideBySide(UIElement left, UIElement right)
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(left);
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            return g;
        }

        static DockPanel Header(string title, string note, UIElement side)
        {
            DockPanel line = new DockPanel { Margin = new Thickness(0, 0, 0, 20) };
            if (side != null) { DockPanel.SetDock(side, Dock.Right); line.Children.Add(side); }
            StackPanel words = new StackPanel();
            TextBlock h = Text(title, Brushes.White, 27, true);
            TextOptions.SetTextFormattingMode(h, TextFormattingMode.Ideal);
            AutomationProperties.SetHeadingLevel(h, AutomationHeadingLevel.Level1);
            words.Children.Add(h);
            TextBlock n = Text(note, Soft, 14);
            n.Margin = new Thickness(0, 4, 0, 0);
            words.Children.Add(n);
            line.Children.Add(words);
            return line;
        }

        static TextBlock Subtitle(string text)
        {
            TextBlock t = Text(text, White, 16, true);
            t.Margin = new Thickness(0, 26, 0, 12);
            AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
            return t;
        }

        // ----- pages -----

        /// On Home the light has the colour of the chosen level, elsewhere the one of the menu entry.
        void Shine()
        {
            Color c = Palette.Deep(page == "home" ? Palette.Of(level) : Palette.Of(page));
            Motion.Shift(near, Palette.Clear(c, Glow));
            Motion.Shift(far, Palette.Clear(c, 0));
        }

        void Show(string key)
        {
            page = key;
            Shine();
            LeaveSearch();
            ShowBar();
            ContentControl host = Find<ContentControl>("Page");
            if (host.Content != pages[key]) { host.Content = pages[key]; Motion.Fade((UIElement)pages[key]); }
            if (key == "result" && fresh) { fresh = false; Window.UpdateLayout(); Motion.Stamp(stamps); }
            if (key == "ram" && !busy) { Task reading = ReadRam(); }
            if (key == "cache" && !busy) { Task reading = ReadCache(); }
            if (key == "dns" && !busy) DnsShown();
            menu[key].IsChecked = true;
            menu[key].BringIntoView();
            Find<ScrollViewer>("Scroll").ScrollToTop();
        }

        void Build()
        {
            Find<StackPanel>("Nav").Children.Clear();
            foreach (IDictionary d in new IDictionary[] { boxes, pages, menu, marks, cards }) d.Clear();
            groups.Clear();
            found = null;
            ToolsToFind();
            Page("home", "\uE80F", Txt.T("Home", "Home"), Home(), null);
            if (last != null) Page("result", "\uE73E", Txt.T("Result", "Risultato"), ResultPage(last, lastWasUndo), null);
            foreach (Info i in Sections)
            {
                List<Scan.Row> rows = scan.Rows.Where(r => r.Tweak.Section == i.Section).ToList();
                if (rows.Count == 0) continue;
                marks[i.Section] = new Border { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                Page(i.Section.ToString(), i.Icon, i.Title.ToString(), SectionPage(i, rows), marks[i.Section]);
            }
            if (scan.Guides.Count > 0) Guides();
            TextBlock tools = Text(Txt.T("Tools", "Strumenti"), Soft, 12);
            tools.Margin = new Thickness(13, 7, 0, 3);
            Find<StackPanel>("Nav").Children.Add(tools);
            if (scan.Checks.Count > 0) Checks();
            // First what looks, then what cleans, then the ways back.
            Page("benchmark", "\uE9D2", Txt.T("Benchmark", "Benchmark"), BenchmarkPage(), null);
            Page("dns", "\uE774", Txt.T("DNS", "DNS"), DnsPage(), null);
            Page("ram", "\uEEA0", Txt.T("RAM cleaner", "Pulizia RAM"), RamPage(), null);
            Page("cache", "\uEDA2", Txt.T("Cache cleaner", "Pulizia cache"), CachePage(), null);
            Page("history", "\uE81C", Txt.T("History", "Cronologia"), HistoryPage(), null);
            Page("points", "\uE74E", Txt.T("Restore points", "Punti di ripristino"), PointsPage(), null);
            Page("profiles", "\uE72D", Txt.T("Profiles", "Profili"), ProfilesPage(), null);
            FitMenu();
        }

        /// Everything moves closer together in a low window, so the tools at the end stay in sight as long as possible.
        void FitMenu()
        {
            // The height of the window decides, not the room in the menu: that changes with what is done here.
            double high = ((FrameworkElement)Window.Content).ActualHeight;
            Find<DockPanel>("Side").Margin = high < 760 ? new Thickness(14, 12, 14, 8) : new Thickness(14, 20, 14, 16);
            StackPanel brand = Find<StackPanel>("Brand");
            brand.Margin = new Thickness(8, 0, 0, high < 760 ? 12 : 22);
            brand.Visibility = high < 700 ? Visibility.Collapsed : Visibility.Visible; // the title bar says it too
            if (menu.Count == 0) return;
            double room = (Find<ScrollViewer>("NavScroll").ActualHeight - 30) / menu.Count;
            double space = Math.Max(2.5, Math.Min(9, Math.Floor(room - 21) / 2));
            foreach (RadioButton b in menu.Values) b.Padding = new Thickness(10, space, 10, space);
        }

        /// The tools have no ticks to find, so the search offers to open them.
        void ToolsToFind()
        {
            StackPanel list = new StackPanel();
            Group group = new Group { Page = list };
            list.Children.Add(Header(Txt.T("Tools", "Strumenti"), Txt.T("Each has its own button and does nothing until you press it.", "Ognuno ha il suo pulsante e non fa nulla finché non lo premi."), null));
            Action<string, Txt, Txt, string> add = (key, title, what, also) =>
            {
                group.Add(list, Card(Words(title.ToString(), what.ToString()), Opens(key, title.ToString(), "open:" + key)), title, what, new Txt(also, ""));
            };
            add("benchmark", new Txt("Benchmark", "Benchmark"), new Txt("Measures your PC, not the FPS of a game, before and after a change.", "Misura il PC, non gli FPS di un gioco, prima e dopo una modifica."), "speed velocità test performance prestazioni score punteggio compare confronta measure lag stutter scatti slow lento");
            add("dns", new Txt("DNS", "DNS"), new Txt("Finds the DNS server that answers fastest, and can set it. Sites can start opening sooner; the ping in a match stays the same.", "Trova il server DNS che risponde più in fretta e può impostarlo. I siti possono iniziare ad aprirsi prima; il ping in partita resta uguale."), "internet network rete connection connessione speed velocità fast veloce slow lento lag test cloudflare google quad9 adguard opendns");
            add("ram", new Txt("RAM cleaner", "Pulizia RAM"), new Txt("Closes the apps you do not need before you play.", "Chiude le app che non ti servono prima di giocare."), "memory memoria free libera close chiudi");
            add("cache", new Txt("Cache cleaner", "Pulizia cache"), new Txt("Frees disk space, removes driver leftovers and resets shaders.", "Libera spazio su disco, elimina i resti dei driver e azzera gli shader."), "clean pulisci files file temp ssd stutter scatti");
            add("history", new Txt("History", "Cronologia"), new Txt("What this app changed and when, with a report to copy.", "Cosa ha modificato l'app e quando, con un rapporto da copiare."), "undo ripristina log help aiuto");
            add("points", new Txt("Restore points", "Punti di ripristino"), new Txt("Windows' own way back.", "Il modo di Windows per tornare indietro."), "undo annulla backup system restore configurazione");
            add("profiles", new Txt("Profiles", "Profili"), new Txt("Save your setup or load a friend's.", "Salva la tua configurazione o carica quella di un amico."), "share condividi chris titus export import esporta importa");
            groups.Add(group);
        }

        /// A button that goes to another page.
        Button Opens(string key, string title, string tag)
        {
            Button open = new Button { Content = Txt.T("Open", "Apri"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = tag };
            AutomationProperties.SetName(open, Txt.T("Open: ", "Apri: ") + title);
            open.Click += (s, e) => { Say(standing, Warn); Show(key); menu[key].Focus(); };
            return open;
        }

        void Guides()
        {
            Group group = new Group();
            string title = Txt.T("Do it yourself", "Da fare a mano");
            StackPanel list = new StackPanel();
            list.Children.Add(Header(title, Txt.T("These are set in the BIOS, in games or in Windows.", "Si impostano nel BIOS, nei giochi o in Windows."), null));
            foreach (Guide g in scan.Guides) group.Add(list, GuideRow(g), g.Title, g.Text);
            group.Page = list;
            groups.Add(group);
            Page("guides", "\uE82D", title, list, null);
        }

        /// What no setting can fix. Only read, like the scan itself.
        void Checks()
        {
            Group group = new Group();
            string title = Txt.T("PC check", "Controllo del PC");
            int look = scan.Checks.Count(c => !c.Fine);
            StackPanel list = new StackPanel();
            list.Children.Add(Header(title, look == 0 ? Txt.T("Nothing needs your attention. The app only reads this and changes nothing.", "Niente richiede la tua attenzione. L'app legge soltanto e non modifica nulla.")
                : Txt.T("Worth a look: ", "Da controllare: ") + look + Txt.T(". The app only reads this and changes nothing.", ". L'app legge soltanto e non modifica nulla."), null));
            foreach (Check c in scan.Checks) group.Add(list, GuideRow(c), c.Title, c.Text);
            group.Page = list;
            groups.Add(group);
            Border mark = look == 0 ? null : Number(look, Warn);
            Page("check", "\uE9D9", title, list, mark);
            if (look > 0) AutomationProperties.SetName(menu["check"], title + ", " + look + Txt.T(" worth a look", " da controllare"));
        }

        void Page(string key, string icon, string title, UIElement content, UIElement mark)
        {
            DockPanel p = new DockPanel();
            if (mark != null) { DockPanel.SetDock(mark, Dock.Right); p.Children.Add(mark); }
            Color own = Palette.Of(key);
            TextBlock i = Icon(icon, Palette.Solid(own), 16);
            i.Width = 28;
            p.Children.Add(i);
            TextBlock t = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            p.Children.Add(t);
            RadioButton b = new RadioButton { Content = p, Style = (Style)Window.FindResource("Nav"), Tag = key, BorderBrush = Palette.Solid(own), Background = Palette.Across(Palette.Clear(Palette.Deep(own), 0x48), Palette.Clear(Palette.Deep(own), 0x14)) };
            AutomationProperties.SetName(b, title);
            b.Click += (s, e) => { Say(standing, Warn); Show(key); };
            // Screen readers choose it without a click.
            b.Checked += (s, e) => { if (page != key && !busy) { Say(standing, Warn); Show(key); } };
            Find<StackPanel>("Nav").Children.Add(b);
            menu[key] = b;
            pages[key] = content;
        }

        /// Low enough not to make its menu entry higher than the others.
        static Border Number(int n, Brush colour)
        {
            Border b = Pill(n.ToString(), colour);
            b.Padding = new Thickness(9, 1, 9, 1);
            return b;
        }

        /// The small mark in the menu: how many are ticked, or a check when nothing is left to do.
        void Mark(Info i, int ticked)
        {
            bool open = scan.ScanOnly != null || scan.Rows.Any(r => r.Tweak.Section == i.Section && CanPick(r));
            marks[i.Section].Child = ticked > 0 ? Number(ticked, White) : open ? null : (UIElement)Icon("\uE73E", Good, 13);
            AutomationProperties.SetName(menu[i.Section.ToString()], i.Title + (ticked > 0 ? ", " + ticked + Txt.T(" selected", " selezionate") : open ? "" : Txt.T(", nothing to do", ", niente da fare")));
        }

        static string LevelName(Level l)
        {
            return l == Level.Basic ? Txt.T("Basic", "Base") : l == Level.Advanced ? Txt.T("Advanced", "Avanzato") : l == Level.Ultra ? "Ultra" : Txt.T("Custom", "Su misura");
        }

        UIElement Home()
        {
            StackPanel p = new StackPanel();
            List<Scan.Row> own = scan.Rows.Where(r => r.Tweak.Section != Section.Games && r.Tweak.Section != Section.Startup && r.Blocked == null).ToList();
            StackPanel stat = new StackPanel { Margin = new Thickness(24, 4, 0, 0), Width = 190 };
            stat.Children.Add(Text(own.Count(r => r.On) + Txt.T(" of ", " su ") + own.Count + Txt.T(" already active", " già attive"), White, 14, true));
            ProgressBar done = new ProgressBar { Maximum = Math.Max(1, own.Count), Value = own.Count(r => r.On), Height = 6, BorderThickness = new Thickness(0), Background = Line, Foreground = Flow, Margin = new Thickness(0, 8, 0, 0) };
            AutomationProperties.SetName(done, Txt.T("Settings already active", "Impostazioni già attive"));
            stat.Children.Add(done);
            p.Children.Add(Header(Txt.T("Choose your level", "Scegli il tuo livello"), Txt.T("Pick one, check the list, press Apply. You can undo everything.", "Scegline uno, controlla la lista, premi Applica. Puoi sempre ripristinare tutto."), stat));

            List<Tweak> lost = scan.Rows.Where(r => r.HasUndo && CanPick(r)).Select(r => r.Tweak).ToList();
            if (lost.Count > 0)
            {
                Button again = new Button { Content = Txt.T("Reapply", "Riapplica"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "reapply" };
                again.Click += async (s, e) => await ApplyThese(lost);
                StackPanel words = new StackPanel();
                words.Children.Add(Text(lost.Count == 1 ? Txt.T("1 setting is no longer active", "1 impostazione non è più attiva") : lost.Count + Txt.T(" settings are no longer active", " impostazioni non sono più attive"), Warn, 15, true));
                words.Children.Add(Text(Txt.T("Changed back by Windows or another program, or the last run was interrupted: ", "Modificate da Windows o da un altro programma, oppure l'ultima operazione è stata interrotta: ") + string.Join(", ", lost.Select(t => t.Title.ToString())), Soft, 13));
                Border box = Card(words, again);
                box.BorderBrush = Warn;
                box.Margin = new Thickness(0, 0, 0, 20);
                p.Children.Add(box);
            }

            UniformGrid levels = new UniformGrid { Rows = 1, Margin = new Thickness(-7, 0, -7, 0) };
            LevelCard(levels, Level.Basic, "\uE930", Txt.T("Safe settings that suit any gaming PC. Start here.", "Impostazioni sicure per ogni PC da gioco. Inizia da qui."));
            LevelCard(levels, Level.Advanced, "\uEC4A", Txt.T("Basic, plus lower input lag and faster response. Uses more power.", "Base, più meno input lag e risposta più rapida. Consuma di più."));
            LevelCard(levels, Level.Ultra, "\uE945", Txt.T("Every performance setting. More heat, fewer visual effects.", "Tutto per le prestazioni. Più calore, meno effetti visivi."));
            LevelCard(levels, Level.Extra, "\uE70F", Txt.T("Tick exactly what you want, one by one, in the menu.", "Seleziona solo quello che vuoi, voce per voce, dal menu."));
            p.Children.Add(levels);

            plan = new StackPanel();
            p.Children.Add(plan);

            if (scan.Specs.Count > 0)
            {
                p.Children.Add(Subtitle(Txt.T("Your PC", "Il tuo PC")));
                UniformGrid specs = new UniformGrid { Rows = 1, Margin = new Thickness(-4, 0, -4, 0) };
                foreach (string[] s in scan.Specs)
                {
                    DockPanel d = new DockPanel();
                    TextBlock i = Icon(s[0], Accent, 20);
                    i.Margin = new Thickness(0, 0, 12, 0);
                    d.Children.Add(i);
                    StackPanel w = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    w.Children.Add(Text(s[1], Soft, 12));
                    w.Children.Add(Text(s[2], White, 13));
                    d.Children.Add(w);
                    Border b = Box(d);
                    b.Padding = new Thickness(14, 11, 12, 12);
                    b.Margin = new Thickness(4, 0, 4, 0);
                    specs.Children.Add(b);
                }
                p.Children.Add(specs);
            }
            return p;
        }

        bool AllOn(Level l) { return scan.Rows.Where(r => Includes(l, r)).All(r => r.On); }

        void LevelCard(UniformGrid grid, Level l, string icon, string text)
        {
            int n = scan.Rows.Count(r => CanPick(r) && Includes(l, r));
            bool done = AllOn(l);
            string state = l == Level.Extra ? Txt.T("You choose", "Scegli tu") : scan.ScanOnly != null ? Txt.T("Scan only", "Solo scansione") : n == 0 ? (done ? Txt.T("All active", "Tutto attivo") : Txt.T("Nothing left to change", "Niente da modificare")) : n + Txt.T(" to change", " da modificare");
            Color hue = Palette.Of(l);
            Brush own = Palette.Solid(hue);
            DockPanel p = new DockPanel();
            TextBlock s = Text(state, l == Level.Extra || scan.ScanOnly != null ? Soft : n == 0 ? Good : own, 13, true);
            s.Margin = new Thickness(0, 10, 0, 0);
            DockPanel.SetDock(s, Dock.Bottom);
            p.Children.Add(s);
            StackPanel words = new StackPanel();
            TextBlock i = Icon(icon, own, 24);
            i.HorizontalAlignment = HorizontalAlignment.Left;
            words.Children.Add(i);
            TextBlock name = Text(LevelName(l), Brushes.White, 19, true);
            name.Margin = new Thickness(0, 10, 0, 4);
            words.Children.Add(name);
            words.Children.Add(Text(text, Soft, 13));
            p.Children.Add(words);
            RadioButton b = new RadioButton { Content = p, Style = (Style)Window.FindResource("LevelCard"), Margin = new Thickness(7, 0, 7, 0), BorderBrush = own, Background = Palette.Lit(Palette.Mix(Palette.Deep(hue), Palette.PanelLow, 0.22), Palette.Mix(Palette.Deep(hue), Palette.PanelLow, 0.07)) };
            // An effect in a template cannot take its colour from the control.
            b.ApplyTemplate();
            Border glow = (Border)b.Template.FindName("glow", b);
            glow.Background = Palette.Solid(Palette.Mix(hue, Palette.Ground, 0.7));
            glow.Effect = new DropShadowEffect { Color = hue, BlurRadius = 30, ShadowDepth = 0, Opacity = 0.55 };
            AutomationProperties.SetName(b, LevelName(l) + ". " + text + " " + state);
            Action choose = () => { if (l == Level.Extra) { level = l; Count(); } else PickLevel(l); };
            b.Click += (o, e) => choose();
            b.Checked += (o, e) => { if (!busy && level != l) choose(); };
            cards[l] = b;
            grid.Children.Add(b);
        }

        /// The list under the levels: exactly what Apply will change.
        void ShowPlan(List<Tweak> chosen)
        {
            plan.Children.Clear();
            if (BenchWaits())
            {
                Border again = Card(Words(Txt.T("Did it help?", "È servito?"), Txt.T("You measured this PC before the restart. Measure it again to see what changed.", "Hai misurato questo PC prima del riavvio. Misuralo di nuovo per vedere cosa è cambiato.")),
                    Opens("benchmark", Txt.T("Benchmark", "Benchmark"), "to-benchmark"));
                again.Margin = new Thickness(0, 20, 0, 0);
                plan.Children.Add(again);
            }
            plan.Children.Add(Subtitle(chosen.Count == 0 ? Txt.T("What will change", "Cosa cambierà") : Txt.T("What will change (", "Cosa cambierà (") + chosen.Count + ")"));
            StackPanel p = new StackPanel();
            foreach (Info i in Sections)
            {
                List<Tweak> here = chosen.Where(t => t.Section == i.Section).ToList();
                if (here.Count == 0) continue;
                DockPanel line = new DockPanel { Margin = new Thickness(0, 5, 0, 5) };
                TextBlock icon = Icon(i.Icon, Palette.Solid(Palette.Of(i.Section.ToString())), 16);
                icon.VerticalAlignment = VerticalAlignment.Top;
                icon.Margin = new Thickness(0, 2, 12, 0);
                line.Children.Add(icon);
                TextBlock title = Text(i.Title.ToString(), White, 13.5, true);
                title.Width = 170;
                line.Children.Add(title);
                line.Children.Add(Text(string.Join("\n", here.Select(t => t.Title.ToString())), Soft, 13.5));
                p.Children.Add(line);
            }
            if (chosen.Count == 0)
                p.Children.Add(level == Level.Extra ? Text(Txt.T("Nothing yet. Open a section in the menu and tick what you want.", "Ancora niente. Apri una sezione dal menu e seleziona quello che vuoi."), Soft, 14)
                    : scan.ScanOnly != null ? Text(scan.ScanOnly, Soft, 14)
                    : !AllOn(level) ? Text(LevelName(level) + Txt.T(" has nothing left to change on this PC. What is not active cannot be used here: open its section to see why.", " non ha altro da modificare su questo PC. Ciò che non è attivo qui non si può usare: apri la sua sezione per vedere perché."), Good, 14)
                    : Text(LevelName(level) + Txt.T(" is already fully active on this PC.", " è già completamente attivo su questo PC."), Good, 14));
            else
            {
                // Said before pressing Apply, so neither the Windows prompt nor the restart comes as a surprise.
                int restart = chosen.Count(t => t.Restart);
                List<string> notes = new List<string>();
                notes.Add(chosen.Any(t => t.Admin) ? Txt.T("Windows will ask for administrator permission.", "Windows chiederà il permesso di amministratore.")
                    : chosen.Any(t => t.Warns) ? Txt.T("Windows may ask for administrator permission.", "Windows potrebbe chiedere il permesso di amministratore.")
                    : Txt.T("Windows will ask for administrator permission only if you want a restore point.", "Windows chiederà il permesso di amministratore solo se vuoi un punto di ripristino."));
                if (restart > 0) notes.Add(restart == 1 ? Txt.T("1 of these starts working after a restart.", "1 di queste funziona solo dopo un riavvio.") : restart + Txt.T(" of these start working after a restart.", " di queste funzionano solo dopo un riavvio."));
                // Whoever applies first can no longer measure how it was before.
                if (!Benchmark.Usable(choices.BenchBefore) && !scan.Rows.Any(r => r.HasUndo)) notes.Add(Txt.T("To see whether it helps, measure first: Tools > Benchmark.", "Per vedere se serve, prima misura: Strumenti > Benchmark."));
                if (notes.Count > 0)
                {
                    TextBlock n = Text(string.Join(" ", notes), Soft, 13);
                    Border line = new Border { Child = n, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 9, 0, 0), Padding = new Thickness(0, 11, 0, 0) };
                    p.Children.Add(line);
                }
            }
            plan.Children.Add(Box(p));
        }

        UIElement SectionPage(Info i, List<Scan.Row> rows)
        {
            StackPanel list = new StackPanel();
            Button all = null;
            // Startup apps are a choice one by one: some of them drive a headset or a mouse.
            // What needs a warning is only ever ticked on its own.
            Func<Scan.Row, bool> together = r => CanPick(r) && !r.Tweak.Warns;
            if (rows.Any(together) && i.Section != Section.Startup)
            {
                all = new Button { Content = Txt.T("Select all", "Seleziona tutto"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0), Tag = "all" };
                all.Click += (s, e) => { foreach (Scan.Row r in rows.Where(together)) boxes[r.Tweak.Id].IsChecked = true; };
            }
            list.Children.Add(Header(i.Title.ToString(), i.Note.ToString(), all));
            Group group = new Group { Page = list, All = all };
            foreach (Scan.Row r in rows) group.Add(list, TweakRow(r), r.Tweak.Title, r.Tweak.Why, i.Title);
            if (i.Section == Section.Network)
                list.Children.Add(group.Link = Card(Words("DNS", Txt.T("Which server finds the address of a site. A faster one can make sites start opening sooner; it does not lower the ping in a match.", "Quale server trova l'indirizzo di un sito. Con uno più veloce i siti possono iniziare ad aprirsi prima; il ping in partita non si abbassa.")), Opens("dns", "DNS", "to-dns")));
            groups.Add(group);
            return list;
        }

        /// What the last press of a button did, line by line, as read back from Windows.
        UIElement ResultPage(RunReport rep, bool undo)
        {
            stamps.Clear();
            int ok = rep.Count(Outcome.Done), all = rep.Results.Count;
            StackPanel p = new StackPanel();
            string head = undo ? Txt.T("back to the original", all == 1 ? "tornata all'originale" : "tornate all'originale") : Txt.T("active", all == 1 ? "attiva" : "attive");
            StackPanel top = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
            TextBlock h = Text(ok + Txt.T(" of ", " su ") + all + " " + head, ok == all ? Good : Warn, 27, true);
            TextOptions.SetTextFormattingMode(h, TextFormattingMode.Ideal);
            AutomationProperties.SetHeadingLevel(h, AutomationHeadingLevel.Level1);
            top.Children.Add(h);
            top.Children.Add(Text(Txt.T("Read back from Windows after the change.", "Riletto da Windows dopo la modifica."), Soft, 14));
            p.Children.Add(top);
            if (rep.NeedsRestart)
            {
                Button now = new Button { Content = Txt.T("Restart now", "Riavvia ora"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "restart" };
                now.Click += (s, e) =>
                {
                    if (Question(Txt.T("Restart the PC now? Save your work and close your games first.", "Riavviare il PC adesso? Prima salva il tuo lavoro e chiudi i giochi."), Txt.T("Restart", "Riavvia"), Txt.T("Not now", "Non ora"))) RestartPc();
                };
                TextBlock why = Text(Txt.T("Saved, but some of these only start working after you restart the PC.", "Salvate, ma alcune funzionano solo dopo il riavvio del PC."), Warn, 14);
                why.VerticalAlignment = VerticalAlignment.Center;
                Border box = Card(why, now);
                box.BorderBrush = Warn;
                p.Children.Add(box);
            }
            if (!undo && ok > 0 && Benchmark.Usable(choices.BenchBefore))
                p.Children.Add(Card(Words(Txt.T("Did it help?", "È servito?"), rep.NeedsRestart ? Txt.T("You measured this PC before. After the restart, measure it again to see what changed.", "Hai già misurato questo PC. Dopo il riavvio misuralo di nuovo per vedere cosa è cambiato.")
                    : Txt.T("You measured this PC before. Measure it again to see what changed.", "Hai già misurato questo PC. Misuralo di nuovo per vedere cosa è cambiato.")), Opens("benchmark", Txt.T("Benchmark", "Benchmark"), "to-benchmark")));
            foreach (Result r in rep.Results)
            {
                bool good = r.Outcome == Outcome.Done;
                DockPanel line = new DockPanel();
                TextBlock mark = Icon(good ? "\uE73E" : "\uE783", good ? Good : Bad, 18);
                stamps.Add(mark);
                mark.Margin = new Thickness(0, 0, 14, 0);
                AutomationProperties.SetName(mark, good ? Txt.T("Done", "Riuscita") : Txt.T("Not done", "Non riuscita"));
                line.Children.Add(mark);
                StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                words.Children.Add(Text(r.Tweak.Title.ToString(), White, 14.5, true));
                string detail = good ? r.Proof : r.Outcome == Outcome.Declined ? Txt.T("Put back, because it was not confirmed.", "Ripristinata, perché non confermata.") : r.Error;
                if (!string.IsNullOrEmpty(detail)) words.Children.Add(Explained(detail, good, undo, 13));
                line.Children.Add(words);
                p.Children.Add(Box(line));
            }
            return p;
        }

        /// What changed, in words. The exact values are in the tooltip and in the copied report.
        static TextBlock Explained(string detail, bool good, bool undo, double size)
        {
            string plain = good ? History.Plain(detail, undo) : detail;
            TextBlock t = Text(plain, good ? Soft : Bad, size);
            if (plain != detail) t.ToolTip = detail;
            return t;
        }

        UIElement TweakRow(Scan.Row r)
        {
            Tweak t = r.Tweak;
            StackPanel words = new StackPanel();
            words.Children.Add(Text(t.Title.ToString(), White, 14.5, true));
            if (t.Why.ToString() != "") words.Children.Add(Text(t.Why.ToString(), Soft, 13));
            bool only = t is TaskStartup;
            string raw = only ? r.Current : r.Blocked ?? (string.IsNullOrEmpty(r.Proof) ? r.Current : r.Proof), state = r.Blocked == null && raw == r.Proof ? History.Plain(raw, false) : raw;
            // The green check already says it.
            if (r.On && state != null && state.StartsWith(Txt.T("Already ", "Già "))) state = null;
            if (!string.IsNullOrEmpty(state))
            {
                TextBlock s = Text(state, r.Blocked != null && !only ? Warn : Paint("#9C92B4"), 12.5);
                s.Margin = new Thickness(0, 3, 0, 0);
                if (state != raw) s.ToolTip = raw;
                if (t.Section == Section.Startup || t.Section == Section.Games) { s.TextWrapping = TextWrapping.NoWrap; s.TextTrimming = TextTrimming.CharacterEllipsis; s.ToolTip = state; }
                words.Children.Add(s);
            }
            CheckBox box = new CheckBox { Content = words, IsEnabled = CanPick(r), Tag = r.On ? "active" : null };
            AutomationProperties.SetName(box, t.Title + (!r.On ? "" : t.Section == Section.Startup ? Txt.T(", does not start with Windows", ", non si avvia con Windows") : Txt.T(", active", ", attivo")));
            AutomationProperties.SetHelpText(box, t.Why + " " + state);
            box.Checked += (s, e) => OnTick();
            box.Unchecked += (s, e) => OnTick();
            boxes[t.Id] = box;

            StackPanel side = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
            bool starts = t.Section == Section.Startup;
            string badge = starts && r.On ? (r.HasUndo ? Txt.T("Turned off by this app", "Disattivata dall'app") : Txt.T("Already off", "Già disattivata")) : starts && r.HasUndo ? Txt.T("Starts again", "Si avvia di nuovo") : r.HasUndo ? (r.On ? Txt.T("Active, set by this app", "Attivo, impostato dall'app") : Txt.T("No longer active", "Non più attivo")) : r.On ? Txt.T("Active", "Attivo") : only ? Txt.T("Only shown", "Solo mostrata") : r.Blocked != null ? Txt.T("Skip", "Da saltare") : t.Section == Section.Startup || t.Section == Section.Games ? "" : t.Level == Level.Extra ? Txt.T("Extra", "Extra") : LevelName(t.Level);
            if (badge != "") side.Children.Add(Pill(badge, r.On ? Good : r.HasUndo || r.Blocked != null && !only ? Warn : only ? Accent : Palette.Solid(Palette.Of(t.Level))));
            List<string> needs = new List<string>();
            if (t.Admin) needs.Add(Txt.T("Needs administrator", "Serve amministratore"));
            if (t.Restart) needs.Add(Txt.T("Needs a restart", "Richiede riavvio"));
            if (needs.Count > 0 && !r.On && !r.HasUndo && r.Blocked == null)
            {
                TextBlock n = Text(string.Join("\n", needs), Soft, 12);
                n.TextAlignment = TextAlignment.Right;
                n.HorizontalAlignment = HorizontalAlignment.Right;
                n.Margin = new Thickness(0, 5, 0, 0);
                side.Children.Add(n);
            }
            if (r.HasUndo)
            {
                Button u = new Button { Content = Txt.T("Undo", "Ripristina"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
                AutomationProperties.SetName(u, Txt.T("Undo: ", "Ripristina: ") + t.Title);
                u.Click += async (s, e) => { if (t.Id == "dns") await PutDnsBack(); else await Undo(new List<Tweak> { t }); };
                side.Children.Add(u);
            }
            return Choice(CardWithMore(box, side, t.Id, t.Title, 36), box);
        }

        // ----- more -----

        /// A card with a "More" button under the setting. What it shows is built when first opened.
        Border CardWithMore(UIElement main, UIElement side, string id, Txt title, double indent)
        {
            Details d = Details.Of(id);
            if (d == null) return Card(main, side);
            StackPanel left = new StackPanel(), all = new StackPanel();
            left.Children.Add(main);
            all.Children.Add(SideBySide(left, side));
            Border panel = null;
            Button more = new Button { Style = (Style)Window.FindResource("Link"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(indent - 4, 5, 0, 0), FontSize = 13, Tag = "more" };
            Action<bool> label = open =>
            {
                StackPanel p = new StackPanel { Orientation = Orientation.Horizontal };
                p.Children.Add(new TextBlock { Text = open ? Txt.T("Less", "Meno") : Txt.T("More", "Altro") });
                TextBlock arrow = Icon(open ? "\uE70E" : "\uE70D", null, 10);
                arrow.Margin = new Thickness(6, 1, 0, 0);
                p.Children.Add(arrow);
                more.Content = p;
                AutomationProperties.SetName(more, (open ? Txt.T("Less about: ", "Meno su: ") : Txt.T("More about: ", "Altro su: ")) + title);
            };
            label(false);
            more.Click += (s, e) =>
            {
                if (panel == null) all.Children.Add(panel = DetailsPanel(id, d, indent));
                else panel.Visibility = panel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                label(panel.Visibility == Visibility.Visible);
                if (panel.Visibility == Visibility.Visible) Motion.Reveal(panel);
            };
            left.Children.Add(more);
            return Box(all);
        }

        Border DetailsPanel(string id, Details d, double indent)
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            Action<string, Txt, Brush> line = (name, text, colour) =>
            {
                int row = g.RowDefinitions.Count;
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                TextBlock n = Text(name, Soft, 13), t = Text(text.ToString(), colour, 13);
                n.Margin = new Thickness(0, row == 0 ? 0 : 7, 20, 0);
                t.Margin = new Thickness(0, row == 0 ? 0 : 7, 0, 0);
                Grid.SetRow(n, row); Grid.SetRow(t, row); Grid.SetColumn(t, 1);
                g.Children.Add(n); g.Children.Add(t);
            };
            string worth = Details.Name(d.Worth);
            line(Txt.T("Usefulness", "Utilità"), new Txt(worth, worth), d.Worth == Worth.High ? Good : d.Worth == Worth.Depends ? Warn : Accent);
            line(Txt.T("What it does", "Cosa fa"), d.What, White);
            line(Txt.T("What to expect", "Cosa aspettarsi"), d.Gain, White);
            if (Hardware.Home && Details.NotForHome.Contains(id)) line("Windows Home", id == "ai-features" ? new Txt("Microsoft does not list Windows Home for the Recall part, so that may have no effect.", "Microsoft non indica Windows Home per la parte su Richiamo, che quindi potrebbe non avere effetto.") : new Txt("Microsoft does not list Windows Home for this setting, so it may have no effect.", "Microsoft non indica Windows Home per questa impostazione, quindi potrebbe non avere effetto."), Warn);
            line(Txt.T("Downside", "Svantaggi"), d.Downside, White);
            line(Txt.T("Forums and tests", "Forum e test"), d.Reports, White);
            if (d.Source != null)
            {
                Button b = new Button { Style = (Style)Window.FindResource("Link"), Content = Txt.T("Read it on ", "Leggi su ") + new Uri(d.Source).Host.Replace("www.", ""), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-4, 5, 0, 0), FontSize = 13, Tag = "source" };
                b.Click += (s, e) => Browse(d.Source);
                Grid.SetRow(b, g.RowDefinitions.Count); Grid.SetColumn(b, 1);
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                g.Children.Add(b);
            }
            return new Border { Child = g, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(indent, 9, 0, 0), Padding = new Thickness(0, 11, 0, 0) };
        }

        /// Shown while scanning, applying and undoing.
        void Working(string title, string text)
        {
            LeaveSearch();
            StackPanel p = new StackPanel { Margin = new Thickness(0, 130, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Width = 440 };
            TextBlock i = Icon("\uE945", Accent, 44);
            i.HorizontalAlignment = HorizontalAlignment.Center;
            p.Children.Add(i);
            TextBlock h = Text(title, Brushes.White, 23, true);
            h.TextAlignment = TextAlignment.Center;
            h.Margin = new Thickness(0, 18, 0, 20);
            p.Children.Add(h);
            workBar = new ProgressBar { Height = 6, BorderThickness = new Thickness(0), Background = Line, Foreground = Flow, IsIndeterminate = Motion.On };
            AutomationProperties.SetName(workBar, title);
            p.Children.Add(workBar);
            workText = Text(text, Soft, 14);
            workText.TextAlignment = TextAlignment.Center;
            workText.Margin = new Thickness(0, 16, 0, 0);
            AutomationProperties.SetLiveSetting(workText, AutomationLiveSetting.Polite);
            p.Children.Add(workText);
            Find<ContentControl>("Page").Content = p;
            Find<ScrollViewer>("Scroll").ScrollToTop();
        }

        void ShowStep(string text, int done, int total)
        {
            if (!busy) return;
            workBar.IsIndeterminate = false;
            workBar.Maximum = Math.Max(1, total);
            Motion.Glide(workBar, done);
            workText.Text = done < total ? (done + 1) + Txt.T(" of ", " di ") + total + ": " + text : text;
            // A long run changes this every second: a screen reader hears only some of it.
            if (total <= 20 || done % 10 == 0 || done >= total) Announce(workText);
        }

        // ----- search -----

        /// Puts the borrowed section pages back the way they were.
        void LeaveSearch()
        {
            if (found == null) return;
            found.Children.Clear();
            found = null;
            foreach (Group g in groups)
            {
                if (g.All != null) g.All.Visibility = Visibility.Visible;
                if (g.Link != null) g.Link.Visibility = Visibility.Visible;
                ((FrameworkElement)g.Page).Margin = new Thickness();
                foreach (KeyValuePair<UIElement, string> r in g.Rows) r.Key.Visibility = Visibility.Visible;
            }
            Find<TextBox>("Search").Text = "";
        }

        void Search()
        {
            string text = Find<TextBox>("Search").Text;
            Find<StackPanel>("SearchHint").Visibility = text == "" ? Visibility.Visible : Visibility.Collapsed;
            Find<Button>("SearchClear").Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
            string[] words = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (scan == null || busy && page != "search") return;
            if (words.Length == 0) { if (found != null || page == "search") Show("home"); return; }
            page = "search";
            Shine();
            ShowBar();
            foreach (RadioButton b in menu.Values) b.IsChecked = false;
            ContentControl host = Find<ContentControl>("Page");
            host.Content = null;
            if (found != null) found.Children.Clear();
            found = new StackPanel();
            int hits = 0;
            foreach (Group g in groups)
            {
                int here = 0;
                foreach (KeyValuePair<UIElement, string> r in g.Rows)
                {
                    bool hit = words.All(w => r.Value.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
                    r.Key.Visibility = hit ? Visibility.Visible : Visibility.Collapsed;
                    if (hit) here++;
                }
                // It would also tick the rows the search is hiding.
                if (g.All != null) g.All.Visibility = Visibility.Collapsed;
                if (g.Link != null) g.Link.Visibility = Visibility.Collapsed; // the tools are found by themselves
                hits += here;
                if (here > 0) found.Children.Add(g.Page);
                ((FrameworkElement)g.Page).Margin = new Thickness(0, 0, 0, 24);
            }
            if (hits == 0) found.Children.Add(Header(Txt.T("Nothing found", "Nessun risultato"), Txt.T("Try another word, such as mouse, FPS or ping.", "Prova un'altra parola, per esempio mouse, FPS o ping."), null));
            host.Content = found;
            Find<ScrollViewer>("Scroll").ScrollToTop();
        }

        // ----- tools -----

        static string Gb(long bytes) { return (bytes / 1073741824.0).ToString("0.0", Culture) + " GB"; }
        static string Size(long bytes) { return bytes >= 1 << 30 ? Gb(bytes) : bytes == 0 ? "0 MB" : Math.Max(1, bytes >> 20) + " MB"; }

        bool RamTicked(Ram.App a) { return Ram.Wanted(a, choices.RamClose ?? new List<string>(), choices.RamKeep ?? new List<string>()); }

        /// Remembered at once: many people close this app right before they play.
        void RamChoose(Ram.App a, bool close)
        {
            List<string> yes = choices.RamClose ?? (choices.RamClose = new List<string>()), no = choices.RamKeep ?? (choices.RamKeep = new List<string>());
            yes.Remove(a.Id); no.Remove(a.Id);
            (close ? yes : no).Add(a.Id);
            if (memory != null) memory.Save();
        }

        /// Looks again and redraws the page. Reading takes a moment, so it never holds up the window.
        async Task ReadRam()
        {
            if (looking) return;
            looking = true;
            try { ram = await Task.Run(LookAtRam); ramError = null; }
            catch (Exception e) { ram = null; ramError = e.Message; }
            finally { looking = false; looked = DateTime.UtcNow; }
            await Released();
            if (!busy) DrawRam();
        }

        void DrawRam() { Redraw("ram", RamPage); }

        /// Waits for the end of a click, for example the one that brought the window to the front: a new page would swallow it.
        async Task Released() { while (Pressing()) await Task.Delay(30); }
        public Func<bool> Pressing = () => Mouse.LeftButton == MouseButtonState.Pressed;

        /// Replaces a page that may be on the screen right now.
        void Redraw(string key, Func<UIElement> make)
        {
            if (!pages.ContainsKey(key)) return;
            pages[key] = make();
            ContentControl host = Find<ContentControl>("Page");
            if (page != key) return;
            // Whoever is using the keyboard stays where they were.
            FrameworkElement on = Keyboard.FocusedElement as FrameworkElement;
            string at = on != null && host.IsKeyboardFocusWithin ? on.Tag as string : null;
            ScrollViewer scroll = Find<ScrollViewer>("Scroll");
            double place = scroll.VerticalOffset;
            host.Content = pages[key];
            Window.UpdateLayout();
            FrameworkElement back = at == null ? null : Tagged(host, at);
            if (back != null) back.Focus();
            // WPF scrolls to whatever gets the focus. The user may have scrolled on since, so stay there.
            scroll.ScrollToVerticalOffset(place);
        }

        static FrameworkElement Tagged(DependencyObject o, string tag)
        {
            FrameworkElement f = o as FrameworkElement;
            if (f != null && f.Focusable && f.Tag as string == tag) return f;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { f = Tagged(VisualTreeHelper.GetChild(o, i), tag); if (f != null) return f; }
            return null;
        }

        UIElement RamPage()
        {
            StackPanel p = new StackPanel();
            p.Children.Add(Header(Txt.T("RAM cleaner", "Pulizia RAM"), Txt.T("Press Clean RAM before you play: it closes the apps ticked below. It never runs by itself.", "Premi Pulisci RAM prima di giocare: chiude le app selezionate qui sotto. Non si avvia mai da sola."), null));
            if (ram == null)
            {
                p.Children.Add(Box(Text(ramError == null ? Txt.T("Reading the memory...", "Lettura della memoria...") : Txt.T("Could not read the memory: ", "Lettura della memoria non riuscita: ") + ramError, ramError == null ? Soft : Bad, 14)));
                return p;
            }
            List<Ram.App> chosen = ram.Apps.Where(RamTicked).ToList();
            StackPanel top = new StackPanel();
            TextBlock free = Text(Gb(ram.Free) + Txt.T(" free of ", " liberi su ") + Math.Round(ram.Total / 1073741824.0) + " GB", Brushes.White, 24, true);
            TextOptions.SetTextFormattingMode(free, TextFormattingMode.Ideal);
            top.Children.Add(free);
            int enough = Ram.Enough(ram);
            top.Children.Add(Text(enough == 2 ? Txt.T("There is plenty. Cleaning will hardly change your FPS.", "Ce n'è in abbondanza. La pulizia cambierà poco o nulla negli FPS.")
                : enough == 1 ? Txt.T("Enough for most games. Cleaning can help the biggest ones.", "Basta per la maggior parte dei giochi. La pulizia può aiutare quelli più pesanti.")
                : Txt.T("Nearly full. Games may stutter: cleaning can help.", "Quasi piena. I giochi possono andare a scatti: la pulizia può aiutare."), enough == 2 ? Good : enough == 1 ? Soft : Warn, 14));
            ProgressBar used = new ProgressBar { Maximum = Math.Max(1, ram.Total), Value = ram.Total - ram.Free, Height = 6, BorderThickness = new Thickness(0), Background = Line, Foreground = enough == 0 ? Warn : Flow, Margin = new Thickness(0, 12, 0, 16) };
            AutomationProperties.SetName(used, Txt.T("Memory in use", "Memoria in uso"));
            top.Children.Add(used);
            Button clean = new Button { Content = Txt.T("Clean RAM", "Pulisci RAM"), Style = (Style)Window.FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Tag = "clean", IsEnabled = chosen.Count > 0 && scan.ScanOnly == null };
            clean.Click += async (s, e) => await CleanRam(chosen);
            top.Children.Add(clean);
            TextBlock what = Text(chosen.Count == 0 ? Txt.T("No app to close. Tick one below if you want to.", "Nessuna app da chiudere. Se vuoi, selezionane una qui sotto.")
                : (chosen.Count == 1 ? Txt.T("Closes 1 app, about ", "Chiude 1 app, circa ") : Txt.T("Closes ", "Chiude ") + chosen.Count + Txt.T(" apps, about ", " app, circa ")) + Size(chosen.Sum(a => a.Bytes)) + ": " + string.Join(", ", chosen.Select(a => a.Name)) + ".", Soft, 13);
            what.Margin = new Thickness(0, 10, 0, 0);
            top.Children.Add(what);
            Border box = Box(top);
            box.Padding = new Thickness(22, 18, 22, 18);
            p.Children.Add(box);

            if (cleaned != null) p.Children.Add(CleanedCard());
            else if (CanReopen()) p.Children.Add(Card(Words(Txt.T("Closed by the last cleaning", "Chiuse dall'ultima pulizia"), string.Join(", ", choices.Closed.Select(c => c.Name))), ReopenButton()));

            p.Children.Add(MemoryCacheCard());

            if (ram.Apps.Count > 0) p.Children.Add(Subtitle(Txt.T("Tick what may be closed", "Seleziona cosa si può chiudere")));
            foreach (Ram.App a in ram.Apps) p.Children.Add(RamRow(a));
            TextBlock never = Text(Txt.T("Never closed: games, anti-cheat, antivirus, drivers and Windows itself.", "Mai chiusi: giochi, anti-cheat, antivirus, driver e Windows stesso.") + (ram.Games.Count == 0 ? "" : Txt.T(" Running now: ", " In esecuzione ora: ") + string.Join(", ", ram.Games) + "."), Soft, 13);
            never.Margin = new Thickness(2, 10, 0, 0);
            p.Children.Add(never);
            return p;
        }

        static StackPanel Words(string title, string text, Brush colour = null)
        {
            StackPanel w = new StackPanel();
            w.Children.Add(Text(title, colour ?? White, 14.5, true));
            if (!string.IsNullOrEmpty(text)) w.Children.Add(Text(text, Soft, 13));
            return w;
        }

        Border RamRow(Ram.App a)
        {
            string note = a.Locked ?? (a.Known == null ? Txt.T("PC Optimizer does not know this app. Tick it only if you can do without it.", "PC Optimizer non conosce questa app. Selezionala solo se puoi farne a meno.") : a.Known.Note == null ? null : a.Known.Note.ToString());
            // Chrome and its relatives forget every window but the last when they are closed one by one.
            if (a.Locked == null && a.Windows > 1 && a.Known != null && a.Known.Browser && a.Known.Open != "") note += Txt.T(" It has ", " Ha ") + a.Windows + Txt.T(" windows: only one comes back when you reopen it, the others are in its history.", " finestre: riaprendolo ne torna solo una, le altre sono nella cronologia.");
            CheckBox tick = new CheckBox { Content = Words(a.Name, note), IsChecked = RamTicked(a), IsEnabled = a.Locked == null, Tag = "ram:" + a.Id };
            AutomationProperties.SetName(tick, a.Name + ", " + Size(a.Bytes) + (note == null ? "" : ". " + note));
            RoutedEventHandler changed = (s, e) => { RamChoose(a, tick.IsChecked == true); DrawRam(); };
            tick.Checked += changed;
            tick.Unchecked += changed;
            return Choice(Card(tick, Pill(Size(a.Bytes), a.Bytes >= 500 << 20 ? White : Soft)), tick);
        }

        UIElement CleanedCard()
        {
            StackPanel w = new StackPanel();
            long gain = cleaned.After - cleaned.Before;
            w.Children.Add(Text(cleaned.Closed.Count == 0 ? Txt.T("Nothing was closed", "Nessuna app chiusa") : Gb(cleaned.Before) + "  \u2192  " + Gb(cleaned.After) + Txt.T(" free", " liberi"), cleaned.Closed.Count == 0 ? Warn : Good, 17, true));
            if (cleaned.Closed.Count > 0)
            {
                w.Children.Add(Text(Txt.T("Closed: ", "Chiuse: ") + string.Join(", ", cleaned.Closed.Select(c => c.Name)) + ".", White, 13));
                if (gain < 100 << 20) w.Children.Add(Text(Txt.T("The free memory hardly changed: other programs took it meanwhile.", "La memoria libera è cambiata poco: nel frattempo l'hanno usata altri programmi."), Soft, 13));
            }
            List<string> earlier = CanReopen() ? choices.Closed.Where(c => cleaned.Closed.All(n => n.Exe != c.Exe)).Select(c => c.Name).ToList() : new List<string>();
            if (earlier.Count > 0) w.Children.Add(Text(Txt.T("Closed earlier: ", "Chiuse prima: ") + string.Join(", ", earlier) + ".", Soft, 13));
            if (cleaned.Asking.Count > 0) w.Children.Add(Text(Txt.T("Still open, perhaps with a question for you: ", "Ancora aperte, forse con una domanda per te: ") + string.Join(", ", cleaned.Asking) + ".", Warn, 13));
            if (cleaned.Running.Count > 0) w.Children.Add(Text(Txt.T("Still running in the background: ", "Ancora attive in background: ") + string.Join(", ", cleaned.Running) + ".", Warn, 13));
            return Card(w, CanReopen() ? ReopenButton() : (UIElement)new StackPanel());
        }

        UIElement MemoryCacheCard()
        {
            Button b = new Button { Content = Txt.T("Empty it", "Svuotala"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "memory-cache", IsEnabled = scan.ScanOnly == null };
            AutomationProperties.SetName(b, Txt.T("Empty Windows' memory cache", "Svuota la cache in memoria di Windows"));
            b.Click += async (s, e) => await EmptyMemoryCache();
            return Card(Words(Txt.T("Windows' memory cache: ", "Cache in memoria di Windows: ") + Gb(ram.Cache), Txt.T("Files you used before, kept ready. Already counted as free above, because games get this memory when they need it. Emptying it rarely helps, and the next things you open load slower. Do not do it during a match. Needs administrator.",
                "File già usati, tenuti pronti. Sopra è già contata come libera, perché i giochi ricevono questa memoria quando serve. Svuotarla aiuta di rado, e le prossime cose che apri si caricano più lentamente. Non farlo durante una partita. Serve amministratore.")), b);
        }

        async Task EmptyMemoryCache()
        {
            SetBusy(true);
            Say(Txt.T("Waiting for your permission...", "In attesa del tuo permesso..."), Soft);
            long before = ram.Cache;
            int flags = 0;
            string error = null;
            try { flags = await Task.Run(EmptyMemory); ram = await Task.Run(LookAtRam); }
            catch (Exception e) { error = e.Message; }
            finally { SetBusy(false); }
            DrawRam();
            if (error == null && flags != Engine.Cancelled && (flags & Engine.BitTweakFailed) != 0) error = Txt.T("Windows error ", "errore di Windows ") + (flags >> 8 & 0xFFFF);
            if (error != null) Say(Txt.T("Could not empty the memory cache: ", "Svuotamento della cache non riuscito: ") + error + ".", Bad);
            else if (flags == Engine.Cancelled) Say(Txt.T("You declined, so the memory cache was not emptied.", "Hai rifiutato, quindi la cache in memoria non è stata svuotata."), Warn);
            else Say(Txt.T("Memory cache: ", "Cache in memoria: ") + Gb(before) + "  \u2192  " + Gb(ram.Cache) + Txt.T(". Windows fills it again as you use the PC.", ". Windows la riempie di nuovo mentre usi il PC."), Good);
        }

        // ----- cache cleaner -----

        bool CacheTicked(DiskCache.Item i) { return DiskCache.Wanted(i, choices.CacheClean ?? new List<string>(), choices.CacheKeep ?? new List<string>()); }

        async Task ReadCache()
        {
            if (measuring) return;
            measuring = true;
            try { caches = await Task.Run(LookAtCache); playing = (await Task.Run(LookAtRam)).Games; cacheError = null; }
            catch (Exception e) { caches = null; cacheError = e.Message; }
            // The rest of the page works without this part.
            try { drivers = await Task.Run(LookAtDrivers); } catch (Exception) { drivers = null; }
            measuring = false;
            looked = DateTime.UtcNow;
            await Released();
            if (!busy) Redraw("cache", CachePage);
        }

        UIElement CachePage()
        {
            StackPanel p = new StackPanel();
            p.Children.Add(Header(Txt.T("Cache cleaner", "Pulizia cache"), Txt.T("Frees disk space. It does not raise FPS. Deleted files cannot be put back, but apps make them again.", "Libera spazio su disco. Non aumenta gli FPS. I file eliminati non si recuperano, ma le app li ricreano."), null));
            if (caches == null)
            {
                p.Children.Add(Box(Text(cacheError == null ? Txt.T("Measuring...", "Misurazione...") : Txt.T("Could not measure the caches: ", "Misurazione delle cache non riuscita: ") + cacheError, cacheError == null ? Soft : Bad, 14)));
                return p;
            }
            List<DiskCache.Item> chosen = caches.Where(CacheTicked).ToList();
            StackPanel top = new StackPanel();
            TextBlock much = Text(chosen.Count == 0 ? Txt.T("Nothing to clean", "Niente da pulire") : Size(chosen.Sum(i => i.Bytes)) + Txt.T(" can be freed", " da liberare"), Brushes.White, 24, true);
            TextOptions.SetTextFormattingMode(much, TextFormattingMode.Ideal);
            much.Margin = new Thickness(0, 0, 0, 14);
            top.Children.Add(much);
            Button clean = new Button { Content = Txt.T("Clean cache", "Pulisci cache"), Style = (Style)Window.FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Tag = "sweep", IsEnabled = chosen.Count > 0 && scan.ScanOnly == null };
            clean.Click += async (s, e) => await Sweep(chosen);
            top.Children.Add(clean);
            Border box = Box(top);
            box.Padding = new Thickness(22, 18, 22, 18);
            p.Children.Add(box);

            if (swept != null)
            {
                StackPanel w = new StackPanel();
                w.Children.Add(Text(Size(swept.Freed) + Txt.T(" deleted", " eliminati"), Good, 17, true));
                if (swept.Kept > 0) w.Children.Add(Text(Txt.T("In use, so left alone: ", "In uso, quindi non toccati: ") + Size(swept.Kept) + ".", Soft, 13));
                if (swept.Open.Count > 0) w.Children.Add(Text(Txt.T("Skipped because they are open: ", "Saltate perché aperte: ") + string.Join(", ", swept.Open) + ".", Warn, 13));
                p.Children.Add(Box(w));
            }

            List<DiskCache.Item> shown = caches.Where(i => !i.Shaders && DiskCache.Listed(i)).OrderByDescending(i => i.Bytes).ToList();
            if (shown.Count > 0) p.Children.Add(Subtitle(Txt.T("Tick what may be deleted", "Seleziona cosa si può eliminare")));
            foreach (DiskCache.Item i in shown) p.Children.Add(CacheRow(i));

            if (drivers != null && (drivers.Files >= 1 << 20 || drivers.Old.Count > 0)) DriverPart(p);
            else if (drivers != null && drivers.Restart) p.Children.Add(Box(Text(Txt.T("A graphics driver is waiting for a restart. Restart the PC to see what is left over from older ones.", "Un driver video aspetta un riavvio. Riavvia il PC per vedere cosa resta di quelli precedenti."), Soft, 13)));

            DiskCache.Item shaders = caches.Single(i => i.Shaders);
            if (DiskCache.Listed(shaders))
            {
                p.Children.Add(Subtitle(Txt.T("A game stutters or shows glitches?", "Un gioco va a scatti o mostra difetti grafici?")));
                Button reset = new Button { Content = Txt.T("Reset shaders", "Azzera shader"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "shaders", IsEnabled = playing.Count == 0 && scan.ScanOnly == null };
                reset.Click += async (s, e) =>
                {
                    if (Question(Txt.T("Reset the shader cache?\n\nIt can fix stutter or glitches that started after a driver or game update. Games build it again, so at first they load slower and may stutter more.",
                        "Azzerare la cache degli shader?\n\nPuò risolvere scatti o difetti grafici comparsi dopo un aggiornamento dei driver o del gioco. I giochi la ricreano: all'inizio si caricano più lentamente e possono andare più a scatti."), Txt.T("Reset", "Azzera"), Txt.T("Cancel", "Annulla"))) await Sweep(new List<DiskCache.Item> { shaders });
                };
                p.Children.Add(Card(Words(Txt.T("Shader cache: ", "Cache degli shader: ") + Size(shaders.Bytes), playing.Count > 0 ? Txt.T("Close the game first: ", "Prima chiudi il gioco: ") + string.Join(", ", playing) + "."
                    : Txt.T("Try it only when the problem began after a driver or game update. If all is well, leave it: games need it to run smoothly.", "Provalo solo se il problema è iniziato dopo un aggiornamento dei driver o del gioco. Se va tutto bene, lasciala: serve ai giochi per essere fluidi.")), reset));
            }
            TextBlock never = Text(Txt.T("Never touched: passwords, logins, history, downloads, the Recycle Bin, saved games and the registry.", "Mai toccati: password, accessi, cronologia, download, Cestino, salvataggi dei giochi e registro."), Soft, 13);
            never.Margin = new Thickness(2, 10, 0, 0);
            p.Children.Add(never);
            return p;
        }

        Border CacheRow(DiskCache.Item i)
        {
            string note = i.Open ? Txt.T("Open now. Close it first, for example with RAM cleaner.", "Ora è aperta. Prima chiudila, per esempio con Pulizia RAM.") : i.Note.ToString();
            CheckBox tick = new CheckBox { Content = Words(i.Name.ToString(), note), IsChecked = CacheTicked(i), IsEnabled = !i.Open, Tag = "cache:" + i.Id };
            AutomationProperties.SetName(tick, i.Name + ", " + Size(i.Bytes) + ". " + note);
            RoutedEventHandler changed = (s, e) =>
            {
                List<string> yes = choices.CacheClean ?? (choices.CacheClean = new List<string>()), no = choices.CacheKeep ?? (choices.CacheKeep = new List<string>());
                yes.Remove(i.Id); no.Remove(i.Id);
                (tick.IsChecked == true ? yes : no).Add(i.Id);
                if (memory != null) memory.Save();
                Redraw("cache", CachePage);
            };
            tick.Checked += changed;
            tick.Unchecked += changed;
            return Choice(Card(tick, Pill(Size(i.Bytes), i.Bytes >= 500 << 20 ? White : Soft)), tick);
        }

        void DriverPart(StackPanel p)
        {
            bool files = drivers.Files >= 1 << 20 && !(choices.CacheKeep ?? new List<string>()).Contains("driver-files"), old = oldDrivers && drivers.Old.Count > 0;
            p.Children.Add(Subtitle(Txt.T("Graphics driver leftovers", "Resti dei driver video")));
            if (drivers.Files >= 1 << 20)
                p.Children.Add(DriverRow("driver-files", Txt.T("Used driver installers", "Programmi di installazione dei driver già usati"), Txt.T("Older than a week. Your driver stays installed. Repairing it, or going back to one in the NVIDIA App, may need a new download.", "Più vecchi di una settimana. Il driver resta installato. Per ripararlo, o per tornare a uno precedente dalla NVIDIA App, potrebbe servire un nuovo download."), drivers.Files, files, on =>
                {
                    List<string> no = choices.CacheKeep ?? (choices.CacheKeep = new List<string>());
                    no.Remove("driver-files");
                    if (!on) no.Add("driver-files");
                    if (memory != null) memory.Save();
                }));
            // Never remembered: this one takes away the way back.
            if (drivers.Old.Count > 0)
                p.Children.Add(DriverRow("old-drivers", Txt.T("Older drivers: ", "Driver precedenti: ") + string.Join(", ", drivers.Old.Select(d => d.Name)), Txt.T("Not in use. Without them you cannot go back if the current driver causes problems.", "Non in uso. Senza, non puoi tornare indietro se il driver attuale dà problemi."), drivers.Old.Sum(d => d.Bytes), old, on => oldDrivers = on));
            Button b = new Button { Content = Txt.T("Delete leftovers", "Elimina i resti"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "drivers", IsEnabled = (files || old) && scan.ScanOnly == null };
            b.Click += async (s, e) =>
            {
                if (!old || Question(Txt.T("Delete the older graphics drivers?\n\n", "Eliminare i driver video precedenti?\n\n") + string.Join("\n", drivers.Old.Select(d => d.Name)) + Txt.T("\n\nThe driver in use stays. But \"Roll Back Driver\" in Windows will no longer work, so do this only if your games run well now.",
                    "\n\nIl driver in uso resta. Però \"Ripristina driver\" di Windows non funzionerà più: fallo solo se ora i giochi vanno bene."), Txt.T("Delete", "Elimina"), Txt.T("Cancel", "Annulla"))) await SweepDrivers(files, old);
            };
            long bytes = (files ? drivers.Files : 0) + (old ? drivers.Old.Sum(d => d.Bytes) : 0);
            p.Children.Add(Card(Words(files || old ? Size(bytes) + Txt.T(" can be freed", " da liberare") : Txt.T("Nothing ticked", "Niente di selezionato"), Txt.T("Needs administrator.", "Serve amministratore.")), b));
        }

        Border DriverRow(string id, string name, string note, long bytes, bool on, Action<bool> changed)
        {
            CheckBox tick = new CheckBox { Content = Words(name, note), IsChecked = on, Tag = "cache:" + id };
            AutomationProperties.SetName(tick, name + ", " + Size(bytes) + ". " + note);
            RoutedEventHandler h = (s, e) => { changed(tick.IsChecked == true); Redraw("cache", CachePage); };
            tick.Checked += h;
            tick.Unchecked += h;
            return Choice(Card(tick, Pill(Size(bytes), bytes >= 500 << 20 ? White : Soft)), tick);
        }

        async Task SweepDrivers(bool files, bool old)
        {
            Func<Drivers.State, long> all = s => s.Files + s.Old.Sum(d => d.Bytes);
            SetBusy(true);
            Say(Txt.T("Waiting for your permission...", "In attesa del tuo permesso..."), Soft);
            long before = all(drivers);
            int flags = 0;
            string error = null;
            try { flags = await Task.Run(() => CleanDrivers(files, old)); drivers = await Task.Run(LookAtDrivers); oldDrivers = false; }
            catch (Exception e) { error = e.Message; }
            finally { SetBusy(false); }
            Redraw("cache", CachePage);
            string freed = Size(Math.Max(0, before - all(drivers)));
            if (error == null && flags != Engine.Cancelled && (flags & Engine.BitTweakFailed) != 0) error = Drivers.Why(flags >> 8 & 0xFFFF);
            if (error != null) Say(Txt.T("Not everything could be deleted: ", "Non è stato possibile eliminare tutto: ") + error + ". " + Txt.T("Deleted: ", "Eliminati: ") + freed + ".", Bad);
            else if (flags == Engine.Cancelled) Say(Txt.T("You declined, so no driver files were deleted.", "Hai rifiutato, quindi nessun file dei driver è stato eliminato."), Warn);
            else Say(Txt.T("Driver leftovers deleted: ", "Resti dei driver eliminati: ") + freed + ".", before > all(drivers) ? Good : Warn);
        }

        async Task Sweep(List<DiskCache.Item> chosen)
        {
            Say(null, null);
            SetBusy(true);
            Working(Txt.T("Cleaning the cache", "Pulizia della cache"), "");
            string error = null;
            bool game = false;
            DiskCache.Report r = null;
            Action<string, int, int> step = (text, done, total) => Window.Dispatcher.BeginInvoke(new Action(() => ShowStep(text, done, total)));
            try
            {
                // A game that started meanwhile is using its shaders.
                game = chosen.Any(i => i.Shaders) && (await Task.Run(LookAtRam)).Games.Count > 0;
                if (!game) { swept = r = await Task.Run(() => CleanCache(chosen, step)); caches = await Task.Run(LookAtCache); }
            }
            catch (Exception e) { error = e.Message; }
            finally { SetBusy(false); }
            pages["cache"] = CachePage();
            Show("cache");
            Window.UpdateLayout();
            menu["cache"].Focus();
            if (error != null) Say(Txt.T("Something went wrong: ", "Qualcosa è andato storto: ") + error, Bad);
            else if (game) Say(Txt.T("A game is running, so nothing was deleted.", "Un gioco è in esecuzione: non è stato eliminato nulla."), Warn);
            else Say(Txt.T("Cache deleted: ", "Cache eliminata: ") + Size(r.Freed) + ".", r.Freed > 0 ? Good : Warn);
        }

        /// Only until the PC restarts: afterwards nobody expects those apps back.
        bool CanReopen() { return choices.Closed != null && choices.Closed.Count > 0 && new DateTime(choices.ClosedAt, DateTimeKind.Utc) > Ram.Started(); }

        Button ReopenButton()
        {
            Button b = new Button { Content = Txt.T("Reopen them", "Riaprile"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "reopen" };
            b.Click += async (s, e) =>
            {
                List<Ram.Closed> apps = choices.Closed;
                SetBusy(true);
                List<string> failed;
                try { failed = await Task.Run(() => ReopenApps(apps)); } finally { SetBusy(false); }
                choices.Closed = null;
                cleaned = null;
                if (memory != null) memory.Save();
                Say(failed.Count == 0 ? Txt.T("Opening them again.", "Le sto riaprendo.") : Txt.T("Could not open: ", "Apertura non riuscita: ") + string.Join(", ", failed) + ".", failed.Count == 0 ? Good : Bad);
                await ReadRam();
            };
            return b;
        }

        /// What this cleaning closed, and what an earlier one closed and is still closed.
        List<Ram.Closed> ToReopen(List<Ram.Closed> now)
        {
            List<Ram.Closed> before = CanReopen() ? choices.Closed : new List<Ram.Closed>();
            Func<Ram.Closed, string, bool> same = (c, exe) => exe.Equals(c.Exe, StringComparison.OrdinalIgnoreCase);
            return now.Concat(before.Where(c => !now.Any(n => same(c, n.Exe)) && !ram.Apps.Any(a => a.Window && same(c, a.Exe)))).ToList();
        }

        async Task CleanRam(List<Ram.App> shown)
        {
            Say(null, null);
            SetBusy(true);
            Working(Txt.T("Cleaning RAM", "Pulizia della RAM"), Txt.T("Asking the apps to close...", "Chiedo alle app di chiudersi..."));
            string error = null;
            Action<string, int, int> step = (text, done, total) => Window.Dispatcher.BeginInvoke(new Action(() => ShowStep(Txt.T("closing ", "chiudo ") + text, done, total)));
            try
            {
                // A game may have started since the page was drawn, so look again; but never close more than was shown.
                HashSet<string> ids = new HashSet<string>(shown.Select(a => a.Id));
                ram = await Task.Run(LookAtRam);
                List<Ram.App> now = ram.Apps.Where(a => ids.Contains(a.Id) && RamTicked(a)).ToList();
                cleaned = await Task.Run(() => CloseApps(now, step));
                ram = await Task.Run(LookAtRam);
                if (cleaned.Closed.Count > 0) { choices.Closed = ToReopen(cleaned.Closed); choices.ClosedAt = DateTime.UtcNow.Ticks; if (memory != null) memory.Save(); }
                pages["ram"] = RamPage();
            }
            catch (Exception e) { error = e.Message; }
            finally { SetBusy(false); }
            Show("ram");
            Window.UpdateLayout();
            menu["ram"].Focus();
            if (error != null) Say(Txt.T("Something went wrong: ", "Qualcosa è andato storto: ") + error, Bad);
            else Say(cleaned.Closed.Count == 0 ? Txt.T("Nothing was closed.", "Nessuna app chiusa.") : Txt.T("Apps closed: ", "App chiuse: ") + cleaned.Closed.Count + Txt.T(". Free memory: ", ". Memoria libera: ") + Gb(cleaned.After) + ".", cleaned.Closed.Count == 0 ? Warn : Good);
        }

        UIElement HistoryPage()
        {
            List<History.Entry> all = new List<History.Entry>();
            try { all = History.Read(engine.LogFile); } catch (Exception) { }
            StackPanel p = new StackPanel();
            Button copy = new Button { Content = Labelled("\uE8C8", Txt.T("Copy report", "Copia rapporto")), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0), Tag = "copy" };
            AutomationProperties.SetName(copy, Txt.T("Copy report", "Copia rapporto"));
            copy.Click += async (s, e) =>
            {
                string dns = null;
                if (engine.Journal.Has("dns")) try { dns = (await Task.Run(LookAtDns)).Provider ?? ""; } catch (Exception) { dns = ""; }
                try { Copy(Report.Of(scan, all, choices, dns)); Say(Txt.T("Report copied. Paste it into a chat to get help. It leaves out your name, network addresses, games and startup apps.", "Rapporto copiato. Incollalo in una chat per farti aiutare. Non contiene il tuo nome, gli indirizzi di rete, i giochi e le app di avvio."), Good); }
                catch (Exception x) { Say(Txt.T("Could not copy: ", "Copia non riuscita: ") + x.Message, Bad); }
            };
            p.Children.Add(Header(Txt.T("History", "Cronologia"), Txt.T("The last 30 times this app applied or undid something.", "Le ultime 30 volte in cui l'app ha applicato o ripristinato qualcosa."), copy));
            if (all.Count == 0) p.Children.Add(Box(Text(Txt.T("Nothing yet.", "Ancora niente."), Soft, 14)));
            Dictionary<string, string> titles = scan.Rows.ToDictionary(r => r.Tweak.Id, r => r.Tweak.Title.ToString());
            foreach (History.Entry e in all.Take(30))
            {
                StackPanel w = new StackPanel();
                DockPanel top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                TextBlock when = Text(e.When.ToString("g"), Soft, 12.5);
                DockPanel.SetDock(when, Dock.Right);
                top.Children.Add(when);
                top.Children.Add(Text(e.Action == "undo" ? Txt.T("Undone", "Ripristinato") : Txt.T("Applied", "Applicato"), White, 15, true));
                w.Children.Add(top);
                if (e.Note != "") w.Children.Add(Text(History.NoteText(e.Note), e.Note == "restore-made" ? Good : e.Note == "restore-skipped" || e.Note == "restore-recent" ? Soft : Warn, 13)); // the user's own choice is no warning
                foreach (History.Item i in e.Items)
                {
                    string title;
                    // A game or app that is gone still has a readable name at the end of its id.
                    if (!titles.TryGetValue(i.Id, out title)) title = i.Id.Substring(i.Id.LastIndexOfAny(new[] { '|', '\\' }) + 1);
                    bool good = i.Outcome == "Done";
                    TextBlock mark = Text(good ? "\u2713" : "\u2717", good ? Good : Bad, 13.5);
                    mark.Width = 18;
                    DockPanel line = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
                    line.Children.Add(mark);
                    line.Children.Add(Text(title, good ? White : Bad, 13.5));
                    w.Children.Add(line);
                    string detail = good ? i.Proof : i.Outcome == "Declined" && i.Error == "" ? Txt.T("Put back, because it was not confirmed.", "Ripristinata, perché non confermata.") : i.Error;
                    if (detail == "") continue;
                    TextBlock d = Explained(detail, good, e.Action == "undo", 12.5);
                    d.Foreground = Soft;
                    d.Margin = new Thickness(19, 0, 0, 0);
                    w.Children.Add(d);
                }
                p.Children.Add(Box(w));
            }
            return p;
        }

        UIElement PointsPage()
        {
            StackPanel p = new StackPanel();
            p.Children.Add(Header(Txt.T("Restore points", "Punti di ripristino"), Txt.T("Windows' own way back, for when Undo in this app is not enough. The app creates one only when you choose \"Create and apply\", and deletes only the ones you tick.", "Il modo di Windows per tornare indietro, se Ripristina in questa app non basta. L'app ne crea uno solo se scegli \"Crea e applica\" ed elimina solo quelli che selezioni."), null));

            StackPanel show = new StackPanel();
            show.Children.Add(Text(Txt.T("See them all", "Vedi l'elenco"), White, 15, true));
            show.Children.Add(Text(Txt.T("Windows shows them only to an administrator, so it asks for your permission. Nothing is changed.", "Windows li mostra solo a un amministratore, quindi chiede il permesso. Non viene modificato nulla."), Soft, 13));
            Button list = new Button { Content = points == null ? Txt.T("Show the list", "Mostra l'elenco") : Txt.T("Read again", "Leggi di nuovo"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "points" };
            list.Click += async (s, e) => await ReadPoints(null);
            p.Children.Add(Card(show, list));

            StackPanel back = new StackPanel();
            back.Children.Add(Text(Txt.T("Go back to one", "Torna a uno di questi"), White, 15, true));
            back.Children.Add(Text(Txt.T("Opens System Restore, where you choose one. Programs and drivers installed since then are removed; your files stay.", "Apre Ripristino configurazione di sistema, dove ne scegli uno. I programmi e i driver installati dopo vengono rimossi; i tuoi file restano."), Soft, 13));
            Button open = new Button { Content = Txt.T("Open System Restore", "Apri Ripristino configurazione"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "rstrui.exe" };
            open.Click += (s, e) => Tool("rstrui.exe");
            p.Children.Add(Card(back, open));
            if (points == null || points.Count == 0)
            {
                StackPanel none = new StackPanel();
                none.Children.Add(Text(points == null ? Txt.T("Windows cannot create one?", "Windows non riesce a crearne uno?") : Txt.T("There are none", "Non ce ne sono"), White, 15, true));
                none.Children.Add(Text(Txt.T("System Protection may be off. You can turn it on for drive C: in the window that opens.", "Protezione sistema potrebbe essere disattivata. Puoi attivarla per l'unità C: nella finestra che si apre."), Soft, 13));
                Button on = new Button { Content = Txt.T("Open System Protection", "Apri Protezione sistema"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "protection" };
                on.Click += (s, e) => Tool("SystemPropertiesProtection.exe");
                p.Children.Add(Card(none, on));
                return p;
            }
            Button delete = new Button { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(18, 14, 0, 8), Tag = "delete" };
            Dictionary<CheckBox, RestorePoint> ticks = new Dictionary<CheckBox, RestorePoint>();
            Action count = () =>
            {
                int n = ticks.Keys.Count(c => c.IsChecked == true);
                delete.IsEnabled = n > 0;
                delete.Content = n == 0 ? Txt.T("Delete selected", "Elimina selezionati") : Txt.T("Delete selected (", "Elimina selezionati (") + n + ")";
            };
            delete.Click += async (s, e) => await RemovePoints(ticks.Where(t => t.Key.IsChecked == true).Select(t => t.Value).ToList());
            p.Children.Add(SideBySide(Subtitle(Txt.T("On this PC (", "Su questo PC (") + points.Count + ")"), delete));
            foreach (RestorePoint r in points)
            {
                StackPanel words = new StackPanel();
                words.Children.Add(Text(string.IsNullOrWhiteSpace(r.Name) ? Txt.T("No name", "Senza nome") : r.Name, White, 14.5, true));
                words.Children.Add(Text(new DateTime(r.Ticks, DateTimeKind.Utc).ToLocalTime().ToString("f") + "  \u00B7  " + r.Kind(), Soft, 13));
                CheckBox tick = new CheckBox { Content = words };
                AutomationProperties.SetName(tick, r.Name + ", " + new DateTime(r.Ticks, DateTimeKind.Utc).ToLocalTime().ToString("f"));
                tick.Checked += (s, e) => count();
                tick.Unchecked += (s, e) => count();
                ticks[tick] = r;
                p.Children.Add(Choice(Card(tick, r.Ours ? (UIElement)Pill(Txt.T("Made by this app", "Creato dall'app"), Good) : new StackPanel()), tick));
            }
            count();
            return p;
        }

        async Task RemovePoints(List<RestorePoint> chosen)
        {
            string names = string.Join("\n", chosen.Take(6).Select(r => "\u2022 " + (r.Name.Length > 45 ? r.Name.Substring(0, 45) + "..." : r.Name) + ", " + new DateTime(r.Ticks, DateTimeKind.Utc).ToLocalTime().ToString("g")));
            if (chosen.Count > 6) names += "\n" + Txt.T("and others: ", "e altri: ") + (chosen.Count - 6);
            string text = (chosen.Count == 1 ? Txt.T("Delete this restore point forever?", "Eliminare per sempre questo punto di ripristino?") : Txt.T("Delete these restore points forever?", "Eliminare per sempre questi punti di ripristino?")) + "\n\n" + names + "\n\n"
                + (points.Count == 1 ? Txt.T("It is the only one: afterwards you cannot take Windows back to an earlier point.", "È l'unico: dopo non potrai più riportare Windows a un punto precedente.")
                    : chosen.Count == points.Count ? Txt.T("These are all of them: afterwards you cannot take Windows back to an earlier point.", "Sono tutti: dopo non potrai più riportare Windows a un punto precedente.")
                    : chosen.Count == 1 ? Txt.T("You will not be able to take Windows back to it.", "Non potrai più riportare Windows a questo punto.")
                    : Txt.T("You will not be able to take Windows back to them.", "Non potrai più riportare Windows a questi punti."))
                + " " + Txt.T("Undo in this app keeps working.", "Ripristina in questa app continua a funzionare.");
            if (Question(text, Txt.T("Delete", "Elimina"), Txt.T("Cancel", "Annulla"))) await ReadPoints(chosen);
        }

        void Browse(string page) { try { OpenPage(page); } catch (Exception x) { Say(Txt.T("Could not open it: ", "Apertura non riuscita: ") + x.Message, Bad); } }

        void Tool(string exe) { try { OpenTool(exe); } catch (System.ComponentModel.Win32Exception x) { if (x.NativeErrorCode != 1223) Say(Txt.T("Could not open it: ", "Apertura non riuscita: ") + x.Message, Bad); } catch (Exception x) { Say(Txt.T("Could not open it: ", "Apertura non riuscita: ") + x.Message, Bad); } }

        /// Reads the list again, after deleting these if there are any.
        async Task ReadPoints(List<RestorePoint> delete)
        {
            SetBusy(true);
            Say(Txt.T("Waiting for your permission...", "In attesa del tuo permesso..."), Soft);
            try
            {
                List<string> ids = delete == null ? null : delete.Select(r => r.Id).ToList();
                List<RestorePoint> now = await Task.Run(() => ids == null ? LoadPoints() : DeletePoints(ids));
                if (now != null) points = now;
                if (now == null) Say(delete == null ? Txt.T("You declined, so the list was not read.", "Hai rifiutato, quindi l'elenco non è stato letto.") : Txt.T("You declined, so nothing was deleted.", "Hai rifiutato, quindi non è stato eliminato nulla."), Warn);
                else if (delete == null) Say(null, null);
                else
                {
                    int kept = ids.Count(i => now.Any(r => r.Id == i));
                    Say(Txt.T("Restore points deleted: ", "Punti di ripristino eliminati: ") + (ids.Count - kept) + "." + (kept == 0 ? "" : Txt.T(" Windows did not delete: ", " Windows non ha eliminato: ") + kept + "."), kept == 0 ? Good : Bad);
                }
            }
            catch (Exception x) { if (delete != null) points = null; Say(Txt.T("Could not read the restore points: ", "Lettura dei punti di ripristino non riuscita: ") + x.Message, Bad); }
            finally { SetBusy(false); }
            pages["points"] = PointsPage();
            if (page == "points") Show("points");
        }

        UIElement ProfilesPage()
        {
            StackPanel p = new StackPanel();
            p.Children.Add(Header(Txt.T("Profiles", "Profili"), Txt.T("Share your setup with friends, or load theirs.", "Condividi la tua configurazione con gli amici o carica la loro."), null));
            Button save = new Button { Content = Txt.T("Save profile", "Salva profilo"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "save" };
            save.Click += (s, e) => SaveProfile();
            Button load = new Button { Content = Txt.T("Load profile", "Carica profilo"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "load" };
            load.Click += (s, e) => LoadProfile();
            StackPanel a = new StackPanel(), b = new StackPanel();
            a.Children.Add(Text(Txt.T("Save your setup", "Salva la tua configurazione"), White, 14.5, true));
            a.Children.Add(Text(Txt.T("Saves the settings that are active or ticked on this PC. Games and startup apps are left out.", "Salva le impostazioni attive o selezionate su questo PC. Giochi e app di avvio sono esclusi."), Soft, 13));
            b.Children.Add(Text(Txt.T("Load a friend's setup", "Carica la configurazione di un amico"), White, 14.5, true));
            b.Children.Add(Text(Txt.T("Replaces your current ticks. Nothing changes until you press Apply.", "Sostituisce le selezioni attuali. Non cambia nulla finché non premi Applica."), Soft, 13));
            p.Children.Add(Card(a, save));
            p.Children.Add(Card(b, load));
            Button titus = new Button { Content = Txt.T("Tick these", "Seleziona"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "titus" };
            titus.Click += (s, e) => TickProfile(Profile.Titus);
            StackPanel c = new StackPanel();
            c.Children.Add(Text(Txt.T("Chris Titus' recommendations", "I consigli di Chris Titus"), White, 14.5, true));
            c.Children.Add(Text(Txt.T("Ticks what this app covers of the Standard preset in his Windows tool. Mostly privacy and fewer extras, not FPS. Read More under each setting first.", "Seleziona ciò che l'app offre del profilo Standard del suo strumento per Windows. Soprattutto privacy e meno extra, non FPS. Prima leggi Altro sotto ogni voce."), Soft, 13));
            p.Children.Add(Card(c, titus));
            return p;
        }

        void SaveProfile()
        {
            string file = PickSave();
            if (file == null) return;
            List<string> ids = Profile.From(scan, Ticked());
            try { Profile.Save(file, ids); Say(Txt.T("Profile saved, settings: ", "Profilo salvato, impostazioni: ") + ids.Count + ".", Good); }
            catch (Exception e) { Say(Txt.T("Could not save: ", "Salvataggio non riuscito: ") + e.Message, Bad); }
        }

        void LoadProfile()
        {
            string file = PickOpen();
            if (file == null) return;
            List<string> ids;
            try { ids = Profile.Load(file); } catch (Exception e) { Say(e.Message, Bad); return; }
            TickProfile(ids);
        }

        void TickProfile(ICollection<string> named)
        {
            // Games and startup apps are personal: no profile saves them, and none may tick them.
            List<string> ids = named.Where(id => !Report.Private(id)).ToList();
            List<Scan.Row> rows = scan.Rows.Where(r => ids.Contains(r.Tweak.Id)).ToList();
            level = Level.Extra;
            Pick(r => ids.Contains(r.Tweak.Id));
            Show("home");
            menu["home"].Focus();
            int active = rows.Count(r => r.On), ticked = rows.Count(CanPick);
            Say(Txt.T("Profile loaded. Ticked: ", "Profilo caricato. Selezionate: ") + ticked + Txt.T(", already active: ", ", già attive: ") + active + Txt.T(", not for this PC: ", ", non adatte a questo PC: ") + (ids.Count - active - ticked) + ".", Good);
        }

        async Task LookForUpdate()
        {
            Button b = Find<Button>("Update");
            b.IsEnabled = false;
            try
            {
                string version = null;
                string target = await Task.Run(() => Updates.Newer(Assembly.GetExecutingAssembly().GetName().Version, out version));
                if (target == null) Say(Txt.T("You have the latest version.", "Hai la versione più recente."), Good);
                else if (Question(Txt.T("Version ", "È disponibile la versione ") + version + Txt.T(" is available. Open its page?", ". Aprire la pagina?"), Txt.T("Open page", "Apri pagina"), Txt.T("Not now", "Non ora"))) OpenPage(target);
            }
            catch (Exception e) { Say(Txt.T("Could not check for updates: ", "Controllo degli aggiornamenti non riuscito: ") + e.Message, Warn); }
            b.IsEnabled = !busy;
        }

        void Remember()
        {
            if (memory == null || scan == null) return;
            memory.Now.Language = Txt.Italian ? "it" : "en";
            memory.Level = level;
            memory.Now.Ticked = level == Level.Extra ? Ticked().Select(t => t.Id).ToList() : null;
            memory.Save();
        }

        static void CopyText(string text)
        {
            // Another program can hold the clipboard for a moment.
            for (int i = 0; ; i++)
                try { Clipboard.SetDataObject(text, true); return; }
                catch (ExternalException) { if (i == 5) throw; System.Threading.Thread.Sleep(60); }
        }

        UIElement GuideRow(Guide g)
        {
            StackPanel words = new StackPanel();
            words.Children.Add(Text(g.Title.ToString(), White, 14.5, true));
            words.Children.Add(Text(g.Text.ToString(), Soft, 13));
            StackPanel side = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
            if (!string.IsNullOrEmpty(g.Status)) side.Children.Add(Pill(g.Status, g.Attention ? Warn : g is Check ? Good : Soft));
            if (g.Link != null)
            {
                Button b = new Button { Content = g.LinkText.ToString(), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
                b.Click += (o, e) => Browse(g.Link);
                side.Children.Add(b);
            }
            return CardWithMore(words, side, g.Id, g.Title, 0);
        }

        bool AskKeepRefresh()
        {
            return Ask(left => Txt.T("Does the picture look right? The old refresh rate comes back in ", "L'immagine è corretta? La vecchia frequenza torna tra ") + left + Txt.T(" seconds.", " secondi."), 15, Txt.T("Keep it", "Mantieni"), Txt.T("Go back", "Torna indietro"));
        }

        /// A question in the app's own style. With a time limit, running out means no.
        bool? AskRestorePoint()
        {
            int answer = Choose(left => Txt.T("Create a Windows restore point before applying?\n\nIt lets you take Windows back to how it is now, even without this app. It can take a minute, and Windows asks for administrator permission.",
                "Creare un punto di ripristino Windows prima di applicare?\n\nPermette di riportare Windows a com'è adesso, anche senza questa app. Può richiedere un minuto e Windows chiede il permesso di amministratore."), 0, 0,
                Txt.T("Create and apply", "Crea e applica"), Txt.T("Apply without it", "Applica senza"), Txt.T("Cancel", "Annulla"));
            return answer == 0 ? true : answer == 1 ? false : (bool?)null;
        }

        bool? AskWithoutPoint(string why, bool canTurnOn)
        {
            string without = Txt.T("Apply without it", "Applica senza"), no = Txt.T("Cancel", "Annulla");
            if (!canTurnOn) return Choose(left => why + "\n\n" + Txt.T("Apply without a restore point? The app's own Undo works anyway.", "Applicare senza punto di ripristino? Ripristina nell'app funziona comunque."), 0, 1, without, no) == 0 ? false : (bool?)null;
            int answer = Choose(left => why + "\n\n" + Txt.T("Turn it on and create one? Windows then uses a small part of the drive for restore points. You can turn it off again in System Protection.", "Attivarla e crearne uno? Windows userà una piccola parte del disco per i punti di ripristino. Puoi disattivarla di nuovo in Protezione sistema."), 0, 0, Txt.T("Turn on and create", "Attiva e crea"), without, no);
            return answer == 0 ? true : answer == 1 ? false : (bool?)null;
        }

        bool Ask(Func<int, string> message, int seconds, string yesText, string noText) { return Choose(message, seconds, 1, yesText, noText) == 0; }

        /// Which button was pressed. The last one is also what Esc, the X and running out of time mean.
        int Choose(Func<int, string> message, int seconds, int focus, params string[] labels)
        {
            int left = seconds, answer = labels.Length - 1;
            Window d = new Window { Owner = Window.IsVisible ? Window : null, Title = "PC Optimizer", ShowActivated = Window.ShowActivated, ShowInTaskbar = !Window.IsVisible, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, Topmost = seconds > 0,
                WindowStartupLocation = seconds > 0 ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner, Background = Window.Background, Foreground = Window.Foreground, FontFamily = Window.FontFamily, FontSize = 14 };
            d.Resources.MergedDictionaries.Add(Window.Resources);
            TextBlock text = new TextBlock { Text = message(left), TextWrapping = TextWrapping.Wrap, MaxWidth = 380 };
            AutomationProperties.SetName(d, message(left));
            d.SourceInitialized += (s, e) => DarkTitleBar(d);
            StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            for (int i = 0; i < labels.Length; i++)
            {
                int which = i;
                Button b = i == 0 ? new Button { Content = labels[i], Style = (Style)Window.FindResource("Primary"), FontSize = 14, Padding = new Thickness(20, 8, 20, 8) }
                    : new Button { Content = labels[i], Margin = new Thickness(12, 0, 0, 0), IsCancel = i == labels.Length - 1 };
                b.Click += (s, e) => { answer = which; d.Close(); };
                buttons.Children.Add(b);
            }
            d.Loaded += (s, e) => buttons.Children[focus].Focus();
            d.Content = new Border { Padding = new Thickness(24), Child = new StackPanel { Children = { text, buttons } } };
            DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (s, e) => { left--; if (left <= 0) d.Close(); else text.Text = message(left); };
            if (seconds > 0) timer.Start();
            Opening(d);
            d.ShowDialog();
            timer.Stop();
            return answer;
        }
    }
}
