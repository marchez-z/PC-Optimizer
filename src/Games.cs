// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace PCOptimizer
{
    /// Finds the installed games: from the launchers, and from Windows' own list of games it has seen running.
    public static class Games
    {
        public class Game
        {
            public string Name, Exe;
            /// Where it is installed, or null when only Windows knows it.
            public string Folder;
        }

        const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        /// Programs next to a game that are not the game.
        static readonly Regex NotTheGame = new Regex(@"unins|setup|install|crash(?!bandicoot|team)|launcher|redist|helper|handler|anti-?cheat|_be$|beservice|start_protected|vconsole|elevate|updater?$|report|dedicated|server$|editor|leagueclient|webview|cefprocess|\blegacy|_legacy", Loose);
        static readonly Regex SkipFolder = new Regex(@"^(engine|.*redist.*|.*_data|content|plugins|mono.*|easyanticheat.*|battleye|directx|dotnet.*|_*installers?|resources|legacy|logs?|\..*)$", Loose);
        /// Things a launcher installs that are not games.
        static readonly Regex NotAGame = new Regex(@"redistributable|steamworks|proton|steam linux|dedicated server|\bsdk\b|steamvr|wallpaper engine|crosshair|3dmark|soundpad|lossless scaling|\bobs studio|riot client|riot vanguard|^vanguard$|launcher|ubisoft connect|^ea app|battle\.net|social club|anti-?cheat", Loose);
        static readonly Regex Publishers = new Regex(@"^(riot games|battlestate|blizzard|electronic arts|rockstar|ubisoft)", Loose);

        public static bool IsGame(string name) { return !string.IsNullOrWhiteSpace(name) && !NotAGame.IsMatch(name); }
        public static bool IsGameExe(string exe) { return !NotTheGame.IsMatch(Path.GetFileNameWithoutExtension(exe)); }

        static string Clean(string name) { return Regex.Replace(name.Replace("\u2122", "").Replace("\u00AE", ""), @"\s+", " ").Trim(); }
        static string Plain(string name) { return Regex.Replace(name, @"[^\p{L}\p{N}]", "").ToLowerInvariant(); }

        static bool Inside(string folder, string exe) { return exe.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }

        /// The program that draws the game, or null when unsure. Looks a few folders deep and gives up on huge trees.
        public static string MainExe(string folder, string name)
        {
            List<FileInfo> all = new List<FileInfo>();
            Queue<KeyValuePair<string, int>> next = new Queue<KeyValuePair<string, int>>();
            next.Enqueue(new KeyValuePair<string, int>(folder, 0));
            for (int looked = 0; next.Count > 0 && looked < 300; looked++)
            {
                KeyValuePair<string, int> d = next.Dequeue();
                try
                {
                    all.AddRange(new DirectoryInfo(d.Key).GetFiles("*.exe").Where(f => IsGameExe(f.Name)));
                    if (d.Value < 5) foreach (string sub in Directory.GetDirectories(d.Key)) if (!SkipFolder.IsMatch(Path.GetFileName(sub))) next.Enqueue(new KeyValuePair<string, int>(sub, d.Value + 1));
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            // StarCraft II starts the real program from the folder of its latest update.
            FileInfo star = all.Where(f => f.Name.Equals("SC2_x64.exe", StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (star != null) return star.FullName;
            // Unreal keeps the real program in Binaries, Unity has a data folder beside it.
            string[] known = { Plain(name), Plain(Path.GetFileName(folder)) };
            FileInfo best = all.OrderByDescending(f => f.Name.EndsWith("-Shipping.exe", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => Directory.Exists(Path.Combine(f.DirectoryName, Path.GetFileNameWithoutExtension(f.Name) + "_Data")))
                .ThenByDescending(f => known.Contains(Plain(Path.GetFileNameWithoutExtension(f.Name))))
                .ThenByDescending(f => f.Length).FirstOrDefault();
            return best == null ? null : best.FullName;
        }

        const string Mode = "_(dx11|dx12|d3d11|d3d12|vulkan|vk)$";

        /// The same game's programs for other graphics modes: "bg3" and "bg3_dx11", or "x64" and "x64_dx12".
        public static List<string> OtherModes(string exe)
        {
            List<string> found = new List<string>();
            try
            {
                string folder = Path.GetDirectoryName(exe), name = Path.GetFileName(exe), plain = Regex.Replace(Path.GetFileNameWithoutExtension(exe), Mode, "", Loose), up = Path.GetDirectoryName(folder);
                found.AddRange(Directory.GetFiles(folder, plain + "*.exe").Where(f => Regex.Replace(Path.GetFileNameWithoutExtension(f), Mode, "", Loose).Equals(plain, StringComparison.OrdinalIgnoreCase)));
                string here = Regex.Replace(Path.GetFileName(folder), Mode, "", Loose);
                if (up != null && here != "") found.AddRange(Directory.GetDirectories(up, here + "*").Where(d => Regex.Replace(Path.GetFileName(d), Mode, "", Loose).Equals(here, StringComparison.OrdinalIgnoreCase)).Select(d => Path.Combine(d, name)).Where(File.Exists));
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            catch (ArgumentException) { }
            return found.Where(f => !f.Equals(exe, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// Name and folder of every finished game in one Steam library.
        public static List<Game> SteamLibrary(string library)
        {
            List<Game> list = new List<Game>();
            string apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps)) return list;
            foreach (string file in Directory.GetFiles(apps, "appmanifest_*.acf"))
                try
                {
                    string text = File.ReadAllText(file, Encoding.UTF8), name = Value(text, "name"), dir = Value(text, "installdir");
                    int state;
                    if (!IsGame(name) || string.IsNullOrEmpty(dir) || !int.TryParse(Value(text, "StateFlags"), out state) || (state & 4) == 0) continue;
                    list.Add(new Game { Name = name, Folder = Path.Combine(apps, "common", dir) });
                }
                catch (Exception) { } // one unreadable file must not hide the other games
            return list;
        }

        static string Value(string text, string key)
        {
            Match m = Regex.Match(text, "\"" + key + "\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", Loose);
            return m.Success ? Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1") : null;
        }

        static IEnumerable<Game> Steam()
        {
            string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (steam == null) return new Game[0];
            HashSet<string> libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(steam) };
            string file = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
            if (File.Exists(file)) foreach (Match m in Regex.Matches(File.ReadAllText(file, Encoding.UTF8), "\"path\"\\s+\"([^\"]+)\"", Loose)) libraries.Add(Path.GetFullPath(m.Groups[1].Value.Replace(@"\\", @"\")));
            return libraries.SelectMany(SteamLibrary);
        }

        /// Epic writes one small file per installed game or add-on.
        public static List<Game> Epic(string manifests)
        {
            List<Game> list = new List<Game>();
            if (!Directory.Exists(manifests)) return list;
            foreach (string file in Directory.GetFiles(manifests, "*.item"))
                try
                {
                    Dictionary<string, object> j = new JavaScriptSerializer { MaxJsonLength = 1 << 24 }.Deserialize<Dictionary<string, object>>(File.ReadAllText(file, Encoding.UTF8));
                    Func<string, string> get = k => { object v; return j.TryGetValue(k, out v) ? Convert.ToString(v) : null; };
                    string folder = get("InstallLocation"), exe = get("LaunchExecutable"), main = get("MainGameAppName");
                    if (!IsGame(get("DisplayName")) || string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(exe) || get("bIsIncompleteInstall") == "True" || !string.IsNullOrEmpty(main) && main != get("AppName")) continue;
                    folder = Path.GetFullPath(folder);
                    list.Add(new Game { Name = get("DisplayName"), Folder = folder, Exe = MainExe(folder, get("DisplayName")) ?? Path.GetFullPath(Path.Combine(folder, exe)) });
                }
                catch (Exception) { }
            return list;
        }

        static IEnumerable<Game> Gog()
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games"))
                if (k != null) foreach (string id in k.GetSubKeyNames())
                    using (RegistryKey g = k.OpenSubKey(id))
                    {
                        string name = g.GetValue("gameName") as string, exe = g.GetValue("exe") as string, folder = g.GetValue("path") as string;
                        // An add-on names the game it belongs to.
                        if (IsGame(name) && !string.IsNullOrEmpty(folder) && !string.IsNullOrEmpty(exe) && string.IsNullOrEmpty(g.GetValue("dependsOn") as string)) yield return new Game { Name = name, Folder = Path.GetFullPath(folder), Exe = exe };
                    }
        }

        /// Riot, Battlestate, Blizzard, EA, Rockstar and Ubisoft: from Windows' list of installed programs.
        static IEnumerable<Game> Programs()
        {
            const string path = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
            foreach (KeyValuePair<RegistryKey, string> at in new[] { new KeyValuePair<RegistryKey, string>(Registry.LocalMachine, path), new KeyValuePair<RegistryKey, string>(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"), new KeyValuePair<RegistryKey, string>(Registry.CurrentUser, path) })
                using (RegistryKey k = at.Key.OpenSubKey(at.Value))
                    if (k != null) foreach (string id in k.GetSubKeyNames())
                        using (RegistryKey g = k.OpenSubKey(id))
                        {
                            string name = g.GetValue("DisplayName") as string, by = g.GetValue("Publisher") as string, folder = g.GetValue("InstallLocation") as string;
                            if (!IsGame(name) || by == null || !Publishers.IsMatch(by) || string.IsNullOrWhiteSpace(folder)) continue;
                            try { folder = Path.GetFullPath(folder.Trim('"', ' ')).TrimEnd('\\'); } catch (Exception) { continue; }
                            // Never search a whole drive or a folder shared by many programs.
                            if (folder.Length > 3 && !Regex.IsMatch(folder, @"^.:\\(program files( \(x86\))?|programdata|windows|users(\\[^\\]+)?)$", Loose)) yield return new Game { Name = name, Folder = folder };
                        }
        }

        static IEnumerable<string> SeenByWindows()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children"))
                if (k != null) foreach (string n in k.GetSubKeyNames())
                    using (RegistryKey g = k.OpenSubKey(n))
                    {
                        string exe = g.GetValue("MatchedExeFullPath") as string;
                        if (exe != null && File.Exists(exe)) yield return exe;
                    }
        }

        /// A name for a game only Windows knows.
        static string NameOf(string exe)
        {
            string name = null;
            try { name = FileVersionInfo.GetVersionInfo(exe).ProductName; } catch (Exception) { }
            if (string.IsNullOrWhiteSpace(name) || Regex.IsMatch(name, "bootstrap|unity|unreal|openjdk|java|zulu|platform", Loose)) name = Regex.Replace(Path.GetFileNameWithoutExtension(exe), "-Win(64|32|GDK)-Shipping$", "", Loose);
            return name;
        }

        /// Joins both sources. What Windows saw running beats a guess; "keep" lists programs that must stay, whatever they are.
        public static List<Game> Join(IEnumerable<Game> installed, IEnumerable<string> seen, Func<string, bool> keep)
        {
            List<string> ran = seen.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            HashSet<string> done = new HashSet<string>(StringComparer.OrdinalIgnoreCase), folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<Game> all = new List<Game>();
            Action<string, string> add = (name, exe) => { if (done.Add(exe)) all.Add(new Game { Name = Clean(name), Exe = exe }); };
            foreach (Game g in installed)
            {
                if (!folders.Add(g.Folder) || !Directory.Exists(g.Folder)) continue;
                List<string> own = ran.Where(x => Inside(g.Folder, x) && IsGameExe(x)).ToList();
                if (own.Count == 0)
                {
                    // A shop may name the game's launcher instead of the game.
                    bool named = g.Exe != null && File.Exists(g.Exe);
                    string exe = named && IsGameExe(g.Exe) ? g.Exe : MainExe(g.Folder, g.Name) ?? (named ? g.Exe : null);
                    if (exe != null) own.Add(exe);
                }
                own.AddRange(own.SelectMany(OtherModes).ToList());
                own = own.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (string exe in own) add(own.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() < own.Count ? g.Name + " (" + Path.GetFileName(Path.GetDirectoryName(exe)) + ")" : own.Count == 1 ? g.Name : g.Name + " (" + Path.GetFileNameWithoutExtension(exe) + ")", exe);
            }
            foreach (string exe in ran) if (!done.Contains(exe) && (IsGameExe(exe) || keep(exe))) add(IsGameExe(exe) ? NameOf(exe) : Path.GetFileNameWithoutExtension(exe), exe);
            return all.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static List<Game> Find(Func<string, bool> keep)
        {
            List<Game> installed = new List<Game>();
            foreach (Func<IEnumerable<Game>> source in new Func<IEnumerable<Game>>[] { Steam, () => Epic(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests")), Gog, Programs })
                try { installed.AddRange(source()); } catch (Exception) { } // a broken launcher must not hide the others
            return Join(installed, SeenByWindows().ToList(), keep);
        }
    }
}
