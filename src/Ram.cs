// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace PCOptimizer
{
    /// Frees memory by closing apps that are not needed while playing. It never pushes running programs out of memory:
    /// that only makes the number look better, and they have to load it all again. Emptying Windows' cache is a separate button.
    public static class Ram
    {
        public class Proc { public int Id, Parent; public long Started, Bytes; public string Path; public string Name { get { return System.IO.Path.GetFileNameWithoutExtension(Path); } } }

        /// An app this program knows how to close and open again.
        public class Known
        {
            public string Name;
            /// Program names, the one that starts the app first.
            public string[] Exes;
            /// Ticked until the user decides otherwise.
            public bool Close = true;
            public bool Launcher, Browser;
            /// How to ask it to quit, for apps with a command of their own.
            public string Quit;
            /// Arguments for opening it again: always, and when it had no window.
            public string Open = "", Hidden = "";
            /// Programs in other folders that belong to it.
            public string[] Helpers = new string[0];
            public Txt Note;
            /// Why it must stay open right now, or null.
            public Func<Txt> Busy;
        }

        static readonly Txt Tabs = new Txt("Private windows and unsent forms are lost.", "Le finestre private e i moduli non inviati vanno persi."),
            Gecko = new Txt("Private windows and unsent forms are lost. Reopened, it may ask you to choose Restore previous session in its History menu.", "Le finestre private e i moduli non inviati vanno persi. Alla riapertura potresti dover scegliere Ripristina la sessione precedente nel menu Cronologia."),
            Paused = new Txt("Closing it pauses its downloads.", "Chiudendolo, i suoi download vanno in pausa."),
            Talk = new Txt("You may need it to talk while playing.", "Può servirti per parlare mentre giochi.");

        static Known Web(string name, string exe, string open = "--restore-last-session") { return new Known { Name = name, Exes = new[] { exe }, Browser = true, Open = open, Note = Tabs }; }
        static Known Fox(string name, string exe) { Known k = Web(name, exe, ""); k.Note = Gecko; return k; }

        public static List<Known> Apps = new List<Known>
        {
            Web("Google Chrome", "chrome"), Web("Microsoft Edge", "msedge"), Web("Brave", "brave"), Web("Vivaldi", "vivaldi"), Web("Opera", "opera", ""),
            Fox("Firefox", "firefox"), Fox("LibreWolf", "librewolf"), Fox("Zen Browser", "zen"),
            new Known { Name = "Spotify", Exes = new[] { "Spotify" } },
            new Known { Name = "iTunes", Exes = new[] { "iTunes" } },
            new Known { Name = "Steam", Exes = new[] { "steam" }, Launcher = true, Quit = "-shutdown", Hidden = "-silent", Note = Paused, Busy = SteamLoads },
            new Known { Name = "Epic Games", Exes = new[] { "EpicGamesLauncher" }, Launcher = true, Helpers = new[] { "EpicWebHelper" }, Note = Paused },
            new Known { Name = "Battle.net", Exes = new[] { "Battle.net" }, Launcher = true, Note = Paused },
            new Known { Name = "EA app", Exes = new[] { "EADesktop" }, Launcher = true, Note = Paused },
            new Known { Name = "Ubisoft Connect", Exes = new[] { "upc" }, Launcher = true, Note = Paused },
            new Known { Name = "GOG Galaxy", Exes = new[] { "GalaxyClient" }, Launcher = true, Note = Paused },
            new Known { Name = "Riot Client", Exes = new[] { "RiotClientServices", "Riot Client" }, Launcher = true, Hidden = "--launch-background-mode", Note = Paused },
            new Known { Name = "Xbox", Exes = new[] { "XboxPcApp" }, Launcher = true },
            new Known { Name = "WhatsApp", Exes = new[] { "WhatsApp", "WhatsApp.Root" } },
            new Known { Name = "Telegram", Exes = new[] { "Telegram" }, Quit = "-quit", Hidden = "-startintray" },
            new Known { Name = "Discord", Exes = new[] { "Discord" }, Close = false, Hidden = "--start-minimized", Note = Talk },
            new Known { Name = "TeamSpeak", Exes = new[] { "TeamSpeak", "ts3client_win64" }, Close = false, Note = Talk },
            new Known { Name = "Microsoft Teams", Exes = new[] { "ms-teams" }, Close = false, Note = Talk },
            new Known { Name = "Slack", Exes = new[] { "slack" }, Close = false, Note = Talk }
        };

        /// Something that uses memory and may be closed.
        public class App
        {
            /// The name the choice is remembered under.
            public string Id, Name;
            /// The program that starts it, and its name in the Microsoft Store when it comes from there.
            public string Exe, Model;
            public Known Known;
            public List<Proc> All = new List<Proc>();
            public bool Window;
            /// How many windows it shows.
            public int Windows;
            /// Why it stays open whatever was chosen, or null.
            public string Locked;
            public long Bytes { get { return All.Sum(p => p.Bytes); } }
        }

        public class State { public long Total, Free, Cache; public List<App> Apps = new List<App>(); public List<string> Games = new List<string>(); }

        /// Enough to open an app again, also after this program was closed.
        public class Closed { public string Name, Exe, Model, Args; }

        public class Report { public long Before, After; public List<Closed> Closed = new List<Closed>(); public List<string> Asking = new List<string>(), Running = new List<string>(); }

        const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        /// Never offered: drivers and their tools, what protects the PC, and what games depend on.
        static readonly Regex Never = new Regex(@"\\(nvidia|amd|ati technologies|realtek|intel|logi|logitech|logioptions\w*|lghub|razer|corsair|steelseries|asus|asustek|armoury|msi|gigabyte|hyperx|wooting|roccat|elgato|nahimic|dolby)([ ._-][^\\]*)?\\"
            + @"|defender|antivir|\\eset|avast|\\avg|kaspersky|bitdefender|norton|mcafee|malwarebytes|vanguard|anti-?cheat|battleye|faceit|\bvpn|wireguard|exitlag|noping|rivatuner|afterburner"
            // These run other people's work, such as Minecraft or a script: nothing says what, and it could not be opened again.
            + @"|\\(javaw?|pythonw?|node|electron|dotnet|autohotkey\w*)\.exe$", Loose);
        static readonly Regex GameFolder = new Regex(@"\\(steamapps\\common|xboxgames|riot games|epic games|gog galaxy\\games|ea games|origin games|ubisoft game launcher\\games)\\([^\\]+)\\|\\(roblox)\\versions\\[^\\]+\\robloxplayer", Loose);

        /// What runs before a game's own window or beside it: its launcher, lobby or anti-cheat starter.
        static readonly Regex Starts = new Regex(@"launcher|^leagueclient|^start_protected_game$|_be$", Loose);

        /// Tor Browser calls itself firefox.exe, but forgets everything when it closes.
        static bool Is(Known k, Proc p) { return k.Exes.Contains(p.Name, StringComparer.OrdinalIgnoreCase) && p.Path.IndexOf(@"\Tor Browser\", StringComparison.OrdinalIgnoreCase) < 0; }

        /// The name a choice is remembered under. Many apps are called launcher.exe, so the folder counts too, but not its version number.
        static string Key(string path) { return Regex.Replace(path.ToLowerInvariant(), @"\d+([._]\d+)+", "#"); }

        /// The game this program belongs to, or null.
        public static string GameOf(string path)
        {
            Match m = GameFolder.Match(path);
            if (!m.Success) return null;
            string name = m.Groups[3].Success ? "Roblox" : m.Groups[2].Value;
            // Launchers live next to their games.
            return Regex.IsMatch(name, @"^(riot client|launcher|directxredist|steamworks shared)$", Loose) ? null : name;
        }

        static bool Under(string folder, string path) { return path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }

        /// Sorts what is running into apps that may be closed and games. Everything it needs from Windows is passed in.
        public static State Sort(List<Proc> all, Func<int, bool> window, Func<Proc, bool> ours, Func<string, string> title, Dictionary<string, string> games, int me)
        {
            State s = new State();
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            List<Proc> rest = new List<Proc>();
            foreach (Proc p in all)
            {
                string game, folder = GameOf(p.Path);
                // Windows' own list of games holds the odd browser or launcher.
                if (Apps.Any(k => Is(k, p))) game = null;
                // Roblox waits in the tray all day when it starts with Windows.
                else if (folder == "Roblox" && !window(p.Id)) game = null;
                else if (games.TryGetValue(p.Path, out game)) { }
                // Wallpapers and crosshairs come from Steam too, but nobody plays them.
                else if (folder != null && Games.IsGame(folder.Replace('_', ' ')) && (Games.IsGameExe(p.Path) || Starts.IsMatch(p.Name))) game = folder;
                if (game != null) s.Games.Add(game);
                if (game == null && folder == null && p.Id != me && !Under(windows, p.Path)) rest.Add(p);
            }
            s.Games = s.Games.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            ILookup<int, Proc> children = all.ToLookup(p => p.Parent);
            HashSet<int> taken = new HashSet<int>();
            foreach (Known k in Apps) foreach (List<Proc> mains in Copies(k, rest.Where(p => Is(k, p)).ToList()))
            {
                if (!mains.All(ours) || mains.All(p => taken.Contains(p.Id))) continue;
                string exe = mains.OrderBy(p => Array.FindIndex(k.Exes, e => e.Equals(p.Name, StringComparison.OrdinalIgnoreCase))).First().Path;
                bool first = s.Apps.All(x => x.Known != k);
                App a = new App { Id = first ? k.Name : Key(exe), Name = first ? k.Name : k.Name + " (" + FolderName(exe) + ")", Known = k, Exe = exe, All = Family(mains, children, rest, k.Helpers) };
                Txt busy = k.Busy == null ? null : k.Busy();
                if (k.Launcher && s.Games.Count > 0) a.Locked = Txt.T("Stays open while a game is running.", "Resta aperto finché un gioco è in esecuzione.");
                else if (busy != null) a.Locked = busy.ToString();
                foreach (Proc p in a.All) taken.Add(p.Id);
                s.Apps.Add(a);
            }
            // Anything else with a window is offered too, but only the user can tick it.
            foreach (IGrouping<string, Proc> g in rest.Where(p => !taken.Contains(p.Id) && !Never.IsMatch(p.Path)).GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToList())
            {
                if (g.All(p => taken.Contains(p.Id)) || !g.Any(p => window(p.Id)) || !g.All(ours)) continue;
                App a = new App { Id = Key(g.Key), Name = title(g.Key), Exe = g.Key, All = Family(g.ToList(), children, rest, new string[0]).Where(p => !taken.Contains(p.Id)).ToList() };
                foreach (Proc p in a.All) taken.Add(p.Id);
                s.Apps.Add(a);
            }
            foreach (App a in s.Apps)
            {
                a.Window = a.All.Any(p => window(p.Id));
                // Nothing to press X on, and a browser that is ended does not bring its tabs back.
                if (a.Known != null && a.Known.Browser && !a.Window) a.Locked = Txt.T("Has no window open. Whether it stays in the background is chosen in its own settings.", "Non ha finestre aperte. Se resta in background si sceglie nelle sue impostazioni.");
            }
            s.Apps = s.Apps.OrderByDescending(a => a.Bytes).ToList();
            return s;
        }

        /// The same browser can be installed twice, such as Chrome and Chrome Beta: each is closed and opened on its own.
        static IEnumerable<List<Proc>> Copies(Known k, List<Proc> mains)
        {
            if (mains.Count == 0) return new List<Proc>[0];
            if (!k.Browser) return new[] { mains };
            return mains.GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key.Length).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.ToList()).ToList();
        }

        static string FolderName(string exe)
        {
            string folder = Path.GetDirectoryName(exe);
            if (Regex.IsMatch(Path.GetFileName(folder), "^(application|browser|bin)$", Loose)) folder = Path.GetDirectoryName(folder);
            return Path.GetFileName(folder);
        }

        /// These programs and the ones they started, but only from their own folder: a browser may have started anything.
        static List<Proc> Family(List<Proc> mains, ILookup<int, Proc> children, List<Proc> allowed, string[] helpers)
        {
            HashSet<int> may = new HashSet<int>(allowed.Select(p => p.Id));
            List<string> folders = mains.Select(p => Path.GetDirectoryName(p.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Dictionary<int, Proc> found = mains.ToDictionary(p => p.Id);
            Queue<Proc> next = new Queue<Proc>(mains);
            while (next.Count > 0)
            {
                Proc parent = next.Dequeue();
                // Windows reuses numbers: a child is never older than its parent.
                foreach (Proc c in children[parent.Id].Where(c => c.Started >= parent.Started && may.Contains(c.Id) && !found.ContainsKey(c.Id)))
                    if (folders.Any(f => Under(f, c.Path)) || c.Name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase) || helpers.Contains(c.Name, StringComparer.OrdinalIgnoreCase)) { found[c.Id] = c; next.Enqueue(c); }
            }
            return found.Values.ToList();
        }

        /// What was chosen by hand wins; until then only well-known apps are closed.
        public static bool Wanted(App a, ICollection<string> close, ICollection<string> keep)
        {
            return a.Locked == null && (close.Contains(a.Id) || !keep.Contains(a.Id) && a.Known != null && a.Known.Close);
        }

        /// 2 = plenty, 1 = fine for most games, 0 = nearly full.
        public static int Enough(State s) { double gb = s.Free / 1073741824.0; return gb >= 8 ? 2 : gb >= 3 ? 1 : 0; }

        /// When Windows was started.
        public static DateTime Started() { return DateTime.UtcNow - TimeSpan.FromMilliseconds(GetTickCount64()); }

        static Dictionary<string, string> installed;

        /// The memory and the apps of this PC. Only looks.
        public static State Look()
        {
            if (installed == null)
            {
                Dictionary<string, string> found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try { foreach (Games.Game g in Games.Find(e => false).Concat(Games.Xbox())) found[g.Exe] = g.Name; } catch (Exception) { }
                installed = found;
            }
            Dictionary<int, int> shown = new Dictionary<int, int>();
            Windows((h, id) => { int n; shown.TryGetValue(id, out n); shown[id] = n + 1; });
            State s = Sort(Processes(), shown.ContainsKey, Ours, Title, installed, Process.GetCurrentProcess().Id);
            foreach (App a in s.Apps) { a.Model = StoreName(a.All); a.Windows = a.All.Sum(p => shown.ContainsKey(p.Id) ? shown[p.Id] : 0); }
            ReadMemory(s);
            return s;
        }

        static void ReadMemory(State s)
        {
            MEMORYSTATUSEX m = new MEMORYSTATUSEX { dwLength = 64 };
            if (GlobalMemoryStatusEx(ref m)) { s.Total = (long)m.ullTotalPhys; s.Free = (long)m.ullAvailPhys; }
            // The cache is kept in eight lists, one for each priority. The usual number for it also counts memory that is in use.
            long[] lists = new long[22];
            int needed;
            if (NtQuerySystemInformation(80, lists, lists.Length * 8, out needed) == 0) s.Cache = lists.Skip(5).Take(8).Sum() * Environment.SystemPageSize;
        }

        /// Throws away what Windows keeps in memory from files used before. Needs an administrator.
        public static void EmptyCache()
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token)) throw new System.ComponentModel.Win32Exception();
            try
            {
                TOKEN_PRIVILEGE p = new TOKEN_PRIVILEGE { Count = 1, Attributes = 2 };
                if (!LookupPrivilegeValue(null, "SeProfileSingleProcessPrivilege", out p.Luid) || !AdjustTokenPrivileges(token, false, ref p, 0, IntPtr.Zero, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
                int error = Marshal.GetLastWin32Error(); // also set when it "worked" without giving anything
                if (error != 0) throw new System.ComponentModel.Win32Exception(error);
            }
            finally { CloseHandle(token); }
            int purge = 4, status = NtSetSystemInformation(80, ref purge, 4);
            if (status != 0) throw new System.ComponentModel.Win32Exception((int)RtlNtStatusToDosError(status));
        }

        /// The name Windows shows for a program.
        static string Title(string exe)
        {
            string name = null;
            try { name = FileVersionInfo.GetVersionInfo(exe).FileDescription; } catch (Exception) { }
            return string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(exe) : name.Trim();
        }

        /// Steam's own notes about each game: 256 and 1024 mean an update is running or half done.
        static Txt SteamLoads()
        {
            bool loads = false;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\Apps"))
                    if (k != null) foreach (string id in k.GetSubKeyNames())
                        using (RegistryKey g = k.OpenSubKey(id)) if (g != null && g.GetValue("Updating") is int && (int)g.GetValue("Updating") != 0) loads = true;
            }
            catch (Exception) { }
            return loads ? new Txt("Stays open: it is downloading or updating a game.", "Resta aperto: sta scaricando o aggiornando un gioco.") : null;
        }

        // ----- closing and opening again -----

        /// How long an app has to close by itself, and how long after its last window it may still tidy up.
        public static int Patience = 15000, Tidy = 3000;

        /// Not from an administrator's program: Steam's folder can be changed by any program, and what is in it would run as administrator.
        public static string QuitCommand(App a, bool administrator) { return Quits(a) && !administrator ? a.Known.Quit : null; }

        /// Asks each app to close, like pressing its X. An app that asks something, such as saving a file, stays open.
        /// Known apps that only hide are ended once they have no window left; the others never are. Neither are browsers:
        /// they may still be saving, and one that was cut off does not bring its tabs back.
        public static Report Close(List<App> apps, Action<string, int, int> progress)
        {
            State before = new State();
            ReadMemory(before);
            Report r = new Report { Before = before.Free };
            bool administrator = Engine.StartedAsAdministrator();
            foreach (App a in apps)
            {
                string quit = QuitCommand(a, administrator);
                if (quit != null) try { Launch(a.Exe, quit); continue; } catch (Exception) { }
                AskToClose(a);
            }
            Stopwatch time = Stopwatch.StartNew();
            Dictionary<App, long> hidden = new Dictionary<App, long>();
            List<App> left = apps.ToList();
            while (left.Count > 0 && time.ElapsedMilliseconds < Patience)
            {
                progress(string.Join(", ", left.Select(a => a.Name)), apps.Count - left.Count, apps.Count);
                Thread.Sleep(200);
                HashSet<int> shown = Showing();
                foreach (App a in left.ToList())
                {
                    List<Proc> alive = a.All.Where(Alive).ToList();
                    if (alive.Count == 0) { left.Remove(a); continue; }
                    if (alive.Any(p => shown.Contains(p.Id))) { hidden.Remove(a); continue; }
                    if (!hidden.ContainsKey(a)) hidden[a] = time.ElapsedMilliseconds;
                    // An app with its own quit command is closing properly and must not be cut off.
                    if (a.Known == null || Quits(a) || time.ElapsedMilliseconds - hidden[a] < Tidy) continue;
                    if (a.Known.Browser) { left.Remove(a); continue; }
                    foreach (Proc p in alive) End(p);
                }
            }
            Thread.Sleep(700); // Windows needs a moment to hand the memory back, and some apps start themselves again
            List<Proc> now = Processes();
            HashSet<int> last = Showing();
            foreach (App a in apps)
            {
                List<Proc> alive = a.All.Where(Alive).Concat(now.Where(p => p.Path.Equals(a.Exe, StringComparison.OrdinalIgnoreCase))).ToList();
                bool shut = a.Known != null && a.Known.Browser && !alive.Any(p => last.Contains(p.Id));
                if (alive.Count == 0 || shut) r.Closed.Add(new Closed { Name = a.Name, Exe = a.Exe, Model = a.Model, Args = a.Known == null ? "" : a.Window ? a.Known.Open : a.Known.Hidden });
                if (alive.Count > 0) (alive.Any(p => last.Contains(p.Id)) ? r.Asking : r.Running).Add(a.Name);
            }
            State after = new State();
            ReadMemory(after);
            r.After = after.Free;
            return r;
        }

        /// It has a command of its own to quit. Not for Store apps, which are not started by their file.
        static bool Quits(App a) { return a.Known != null && a.Known.Quit != null && a.Model == null; }

        /// The program, or the same one in the folder of a newer version: Discord and others move there when they update.
        public static string Current(string exe)
        {
            if (File.Exists(exe)) return exe;
            try
            {
                string folder = Path.GetDirectoryName(exe), up = Path.GetDirectoryName(folder);
                Match m = Regex.Match(Path.GetFileName(folder), @"^(.*?)\d+(\.\d+)+$");
                if (!m.Success || !Directory.Exists(up)) return null;
                return new DirectoryInfo(up).GetDirectories(m.Groups[1].Value + "*").Where(d => Regex.IsMatch(d.Name.Substring(m.Groups[1].Length), @"^\d+(\.\d+)+$"))
                    .OrderByDescending(d => d.CreationTimeUtc).Select(d => Path.Combine(d.FullName, Path.GetFileName(exe))).FirstOrDefault(File.Exists);
            }
            catch (Exception) { return null; }
        }

        /// Opens the apps again and returns the names of those that did not start. One that is already on the screen is left alone.
        public static List<string> Reopen(IEnumerable<Closed> apps)
        {
            List<string> failed = new List<string>();
            HashSet<int> shown = Showing();
            HashSet<string> open = new HashSet<string>(Processes().Where(p => shown.Contains(p.Id)).Select(p => p.Path), StringComparer.OrdinalIgnoreCase);
            foreach (Closed c in apps)
                try
                {
                    string exe = Current(c.Exe);
                    if (exe != null && open.Contains(exe)) continue;
                    string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    if (!string.IsNullOrEmpty(c.Model)) Launch(explorer, "shell:AppsFolder\\" + c.Model);
                    else if (exe == null) failed.Add(c.Name);
                    // Started from an administrator's program, it would become one too. Explorer opens it normally.
                    else if (Engine.IsElevated()) Launch(explorer, "\"" + exe + "\"");
                    else Launch(exe, c.Args ?? "");
                }
                catch (Exception) { failed.Add(c.Name); }
            return failed;
        }

        static void Launch(string exe, string args)
        {
            using (Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })) { }
        }

        static void AskToClose(App a)
        {
            HashSet<int> ids = new HashSet<int>(a.All.Where(Alive).Select(p => p.Id));
            List<IntPtr> all = new List<IntPtr>();
            Windows((h, id) => { if (ids.Contains(id)) all.Add(h); });
            // Browsers bring back the window that closed last, so the one used last goes last. Windows lists it first.
            all.Reverse();
            // A window that belongs to another one closes with it, unless that one is hidden and nobody can close it.
            // A window that is switched off is waiting for an answer in another one.
            foreach (IntPtr h in all) if (!all.Contains(GetWindow(h, 4)) && IsWindowEnabled(h)) PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero);
        }

        // ----- Windows -----

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct TOKEN_PRIVILEGE { public int Count; public long Luid; public int Attributes; }
        struct RECT { public int Left, Top, Right, Bottom; }
        delegate bool EachWindow(IntPtr hwnd, IntPtr param);

        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("ntdll.dll")] static extern int NtSetSystemInformation(int what, ref int value, int size);
        [DllImport("ntdll.dll")] static extern uint RtlNtStatusToDosError(int status);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LookupPrivilegeValue(string system, string name, out long luid);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool none, ref TOKEN_PRIVILEGE now, int size, IntPtr before, IntPtr needed);
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int what, [Out] long[] buffer, int size, out int needed);
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int what, IntPtr buffer, int size, out int needed);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint code);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(IntPtr h, ref int size, StringBuilder name);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr token);
        [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int what, out int value, int size, out int needed);
        [DllImport("user32.dll")] static extern bool EnumWindows(EachWindow each, IntPtr param);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint which);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int id);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr w, IntPtr l);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

        /// Every window a person could see, also minimized or on another virtual desktop.
        static void Windows(Action<IntPtr, int> each)
        {
            EnumWindows((h, x) =>
            {
                RECT r; int cloak, id;
                if (!IsWindowVisible(h) || GetWindowTextLength(h) == 0 || (GetWindowLong(h, -20) & 0x80) != 0 || !GetWindowRect(h, out r) || r.Right <= r.Left || r.Bottom <= r.Top) return true;
                if (DwmGetWindowAttribute(h, 14, out cloak, 4) == 0 && cloak != 0 && cloak != 2) return true;
                GetWindowThreadProcessId(h, out id);
                each(h, id);
                return true;
            }, IntPtr.Zero);
        }

        static HashSet<int> Showing() { HashSet<int> ids = new HashSet<int>(); Windows((h, id) => ids.Add(id)); return ids; }

        /// Everything running for this user's session. The memory is what each program has for itself, as Task Manager shows it.
        /// The usual performance counters are missing on some PCs, so this asks Windows directly.
        public static List<Proc> Processes()
        {
            List<Proc> all = new List<Proc>();
            int size = 1 << 20, needed, session = Process.GetCurrentProcess().SessionId;
            for (int i = 0; i < 8; i++)
            {
                IntPtr b = Marshal.AllocHGlobal(size);
                try
                {
                    int status = NtQuerySystemInformation(5, b, size, out needed);
                    if (status == unchecked((int)0xC0000004)) { size = Math.Max(size * 2, needed + 65536); continue; }
                    if (status != 0) break;
                    for (int at = 0; ; )
                    {
                        IntPtr p = IntPtr.Add(b, at);
                        if (Marshal.ReadInt32(p, 100) == session)
                        {
                            Proc x = new Proc { Bytes = Marshal.ReadInt64(p, 8), Started = Marshal.ReadInt64(p, 32), Id = (int)Marshal.ReadInt64(p, 80), Parent = (int)Marshal.ReadInt64(p, 88) };
                            x.Path = With(x.Id, h => { StringBuilder s = new StringBuilder(1024); int n = s.Capacity; return QueryFullProcessImageName(h, 0, s, ref n) ? s.ToString() : null; });
                            if (x.Path != null) all.Add(x);
                        }
                        int next = Marshal.ReadInt32(p, 0);
                        if (next == 0) break;
                        at += next;
                    }
                    break;
                }
                finally { Marshal.FreeHGlobal(b); }
            }
            return all;
        }

        /// Opens a program for its name and times only, like Task Manager does.
        static T With<T>(int id, Func<IntPtr, T> work, uint access = 0x1000)
        {
            IntPtr h = OpenProcess(access, false, id);
            if (h == IntPtr.Zero) return default(T);
            try { return work(h); } finally { CloseHandle(h); }
        }

        /// False for programs running as administrator: this one may not close them.
        static bool Ours(Proc p)
        {
            return Engine.IsElevated() || With(p.Id, h =>
            {
                IntPtr token; int elevated, n;
                if (!OpenProcessToken(h, 8, out token)) return false;
                try { return GetTokenInformation(token, 20, out elevated, 4, out n) && elevated == 0; } finally { CloseHandle(token); }
            });
        }

        static bool Same(IntPtr h, Proc p) { long created, a, b, c; return GetProcessTimes(h, out created, out a, out b, out c) && created == p.Started && a == 0; }

        static bool Alive(Proc p) { return With(p.Id, h => Same(h, p)); }

        static void End(Proc p) { With(p.Id, h => Same(h, p) && TerminateProcess(h, 0), 0x1001); }

        static string StoreName(List<Proc> all)
        {
            return all.Where(p => p.Path.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(p => With(p.Id, h => { StringBuilder s = new StringBuilder(256); int n = s.Capacity; return GetApplicationUserModelId(h, ref n, s) == 0 ? s.ToString() : null; })).FirstOrDefault(m => m != null);
        }
    }
}
