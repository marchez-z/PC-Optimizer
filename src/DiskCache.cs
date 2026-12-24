// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PCOptimizer
{
    /// Deletes files that apps make again by themselves. Only folders named here are ever touched, only for this account,
    /// and never through a link. Logins, passwords, history, downloads and saved games are in other folders.
    public static class DiskCache
    {
        public class Item
        {
            /// The name the choice is remembered under.
            public string Id;
            public Txt Name, Note;
            /// Ticked until the user decides otherwise.
            public bool Clean = true;
            /// Programs that use these files. While one runs, they are left alone.
            public string[] Programs = new string[0];
            /// Emptied completely, or, when Old is set, only of what nobody has touched for a week.
            public List<string> Folders = new List<string>();
            public bool Old, Shaders;
            public long Bytes;
            public bool Open;
        }

        public class Report { public long Freed, Kept; public List<string> Open = new List<string>(); }

        /// The three places where Windows keeps an account's app data. Tests use a made-up one.
        public class Home
        {
            public string Local, Roaming, Low;
            /// What setup programs left for Windows to move at the next restart.
            public string[] Waiting = new string[0];
            public static Home Mine()
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return new Home { Local = local, Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Low = Path.Combine(Path.GetDirectoryName(local), "LocalLow"), Waiting = AtRestart() };
            }

            static string[] AtRestart()
            {
                try
                {
                    using (RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    using (RegistryKey k = root.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager"))
                        return (k == null ? null : k.GetValue("PendingFileRenameOperations") as string[]) ?? new string[0];
                }
                catch (SecurityException) { return new string[0]; }
                catch (UnauthorizedAccessException) { return new string[0]; }
                catch (IOException) { return new string[0]; }
            }
        }

        /// What browsers, and apps built like one, can make again. Everything beside these folders may be a login or a setting.
        static readonly string[] Web = { "Cache", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache", "GraphiteDawnCache", "GrShaderCache", "ShaderCache", "GPUPersistentCache" };

        internal static bool IsLink(string path) { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }

        static List<string> Sub(string folder, string pattern)
        {
            try { return Directory.Exists(folder) ? Directory.GetDirectories(folder).Where(d => Regex.IsMatch(Path.GetFileName(d), pattern, RegexOptions.IgnoreCase) && !IsLink(d)).ToList() : new List<string>(); }
            catch (UnauthorizedAccessException) { return new List<string>(); }
            catch (IOException) { return new List<string>(); }
        }

        static List<string> WebFolders(params string[] roots)
        {
            return roots.Concat(roots.SelectMany(r => Sub(r, @"^(Default|Profile \d+|Guest Profile)$"))).SelectMany(r => Web.Select(w => Path.Combine(r, w))).ToList();
        }

        static readonly Txt Slower = new Txt("Websites load a little slower the first time. You stay signed in.", "I siti si caricano un po' più lentamente la prima volta. Resti connesso ai tuoi account."),
            Images = new Txt("Images in its store load again. You stay signed in.", "Le immagini del negozio vengono ricaricate. Resti connesso."),
            Music = new Txt("Songs load again when you play them. Spotify users report that offline downloads are in another folder, which stays.", "I brani vengono ricaricati quando li ascolti. Secondo gli utenti di Spotify i download offline sono in un'altra cartella, che resta."),
            Opens = new Txt("It opens a little slower the first time. You stay signed in.", "Si apre un po' più lentamente la prima volta. Resti connesso.");

        public static List<Item> Items(Home h)
        {
            Func<string, string> local = p => Path.Combine(h.Local, p), roaming = p => Path.Combine(h.Roaming, p), low = p => Path.Combine(h.Low, p);
            Func<string, string, string, Item> browser = (name, program, root) => new Item { Id = name, Name = new Txt(name, name), Note = Slower, Programs = new[] { program }, Folders = WebFolders(local(root)) };
            string opera = roaming(@"Opera Software\Opera Stable"), gx = roaming(@"Opera Software\Opera GX Stable");
            // From the website and from the Microsoft Store. "Storage", with the downloaded songs, is never named here.
            string[] spotify = { local("Spotify"), local(@"Packages\SpotifyAB.SpotifyMusic_zpdnekdrzrea0\LocalCache\Spotify") };
            return new List<Item>
            {
                browser("Google Chrome", "chrome", @"Google\Chrome\User Data"), browser("Microsoft Edge", "msedge", @"Microsoft\Edge\User Data"),
                browser("Brave", "brave", @"BraveSoftware\Brave-Browser\User Data"), browser("Vivaldi", "vivaldi", @"Vivaldi\User Data"),
                new Item { Id = "Opera", Name = new Txt("Opera", "Opera"), Note = Slower, Programs = new[] { "opera" }, Folders = WebFolders(new[] { local(@"Opera Software\Opera Stable"), local(@"Opera Software\Opera GX Stable"), opera, gx }.Concat(Sub(Path.Combine(gx, "_side_profiles"), "")).ToArray()) },
                new Item { Id = "Firefox", Name = new Txt("Firefox", "Firefox"), Note = Slower, Programs = new[] { "firefox" }, Folders = Sub(local(@"Mozilla\Firefox\Profiles"), "").Select(p => Path.Combine(p, "cache2")).ToList() },
                new Item { Id = "Steam", Name = new Txt("Steam", "Steam"), Note = Images, Programs = new[] { "steam", "steamwebhelper" }, Folders = WebFolders(local(@"Steam\htmlcache")) },
                new Item { Id = "Epic Games", Name = new Txt("Epic Games", "Epic Games"), Note = Images, Programs = new[] { "EpicGamesLauncher", "EpicWebHelper" }, Folders = WebFolders(Sub(local(@"EpicGamesLauncher\Saved"), @"^webcache(_\d+)?$").ToArray()) },
                new Item { Id = "Discord", Name = new Txt("Discord", "Discord"), Clean = false, Note = new Txt("Another cleaner warns that this can clear your favorite GIFs. You stay signed in.", "Un altro programma di pulizia avvisa che può cancellare le GIF preferite. Resti connesso."), Programs = new[] { "Discord", "DiscordPTB", "DiscordCanary" }, Folders = WebFolders(roaming("discord"), roaming("discordptb"), roaming("discordcanary")) },
                new Item { Id = "Spotify", Name = new Txt("Spotify", "Spotify"), Clean = false, Note = Music, Programs = new[] { "Spotify" }, Folders = spotify.Select(s => Path.Combine(s, "Data")).Concat(WebFolders(spotify.Concat(spotify.Select(s => Path.Combine(s, "Browser"))).ToArray())).ToList() },
                new Item { Id = "Microsoft Teams", Name = new Txt("Microsoft Teams", "Microsoft Teams"), Note = Opens, Programs = new[] { "ms-teams" }, Folders = Sub(local(@"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams"), "^EBWebView$").SelectMany(w => WebFolders(new[] { w }.Concat(Sub(w, "^WV2Profile_")).ToArray())).ToList() },
                new Item { Id = "temp", Name = new Txt("Old temporary files", "Vecchi file temporanei"), Old = true, Note = new Txt("Only what nobody has touched for a week. Newer ones may still be in use.", "Solo quelli non toccati da una settimana. I più recenti potrebbero servire ancora."), Folders = { local("Temp") } },
                new Item { Id = "reports", Name = new Txt("Old crash reports", "Vecchi rapporti di errore"), Old = true, Note = new Txt("Older than a week. Only useful to find out why a program crashed.", "Più vecchi di una settimana. Servono solo a capire perché un programma si è bloccato."),
                    Folders = { local("CrashDumps"), local(@"Microsoft\Windows\WER\ReportArchive"), local(@"Microsoft\Windows\WER\ReportQueue") } },
                new Item { Id = "shaders", Name = new Txt("Shader cache", "Cache degli shader"), Shaders = true, Clean = false, Folders =
                {
                    local("D3DSCache"), local(@"NVIDIA\DXCache"), local(@"NVIDIA\GLCache"), low(@"NVIDIA\DXCache"), low(@"NVIDIA\PerDriverVersion\DXCache"), low(@"NVIDIA\PerDriverVersion\GLCache"),
                    low(@"AMD\DxCache"), local(@"AMD\DxCache"), local(@"AMD\DxcCache"), local(@"AMD\VkCache"), local(@"AMD\GLCache"), low(@"Intel\ShaderCache")
                } }
            };
        }

        static bool Running(string program)
        {
            Process[] all = Process.GetProcessesByName(program);
            foreach (Process p in all) p.Dispose();
            return all.Length > 0;
        }

        /// How much there is. Only looks.
        public static List<Item> Look() { return Look(Home.Mine(), Running, Limit()); }

        public static List<Item> Look(Home h, Func<string, bool> running, DateTime limit)
        {
            List<Item> all = Items(h);
            foreach (Item i in all)
            {
                i.Open = i.Programs.Any(running);
                i.Bytes = Units(h, i, limit).SelectMany(Inside).Sum(f => f.Length);
            }
            return all;
        }

        /// A week ago, or when Windows started if that was earlier: a program running since then may still need its files.
        internal static DateTime Limit() { DateTime week = DateTime.UtcNow.AddDays(-7), start = Ram.Started(); return start < week ? start : week; }

        /// Less than a megabyte is not worth a line on the page, and what is not on the page is never deleted.
        public static bool Listed(Item i) { return i.Bytes >= 1 << 20; }

        public static bool Wanted(Item i, ICollection<string> clean, ICollection<string> keep) { return !i.Shaders && !i.Open && Listed(i) && (clean.Contains(i.Id) || !keep.Contains(i.Id) && i.Clean); }

        public static Report Clean(List<Item> items, Action<string, int, int> progress) { return Clean(Home.Mine(), items, Running, Limit(), progress); }

        public static Report Clean(Home h, List<Item> items, Func<string, bool> running, DateTime limit, Action<string, int, int> progress)
        {
            Report r = new Report();
            for (int n = 0; n < items.Count; n++)
            {
                Item i = items[n];
                progress(i.Name.ToString(), n, items.Count);
                // It may have been opened since the page was drawn.
                if (i.Programs.Any(running)) { r.Open.Add(i.Name.ToString()); continue; }
                if (!CleanItem(h, i, running, limit, r)) r.Open.Add(i.Name.ToString());
            }
            progress(Txt.T("Checking the result", "Controllo il risultato"), items.Count, items.Count);
            return r;
        }

        /// False when its program was opened before everything was gone.
        static bool CleanItem(Home h, Item i, Func<string, bool> running, DateTime limit, Report r)
        {
            int n = 0;
            foreach (string unit in Units(h, i, limit))
            {
                List<FileInfo> files = Inside(unit);
                // A folder in Temp goes as a whole or not at all: half of it could break the program it belongs to.
                if (i.Old && files.Any(f => InUse(f.FullName))) { r.Kept += files.Sum(f => f.Length); continue; }
                foreach (FileInfo f in files)
                {
                    if (++n % 200 == 0 && i.Programs.Any(running)) return false;
                    if (Delete(f.FullName)) r.Freed += f.Length; else r.Kept += f.Length;
                }
                if (!i.Old) foreach (string d in Top(unit, true)) RemoveEmpty(d);
                // Protected programs write to Temp\Low, and only Windows can make that folder properly.
                else if (!Path.GetFileName(unit).Equals("Low", StringComparison.OrdinalIgnoreCase)) RemoveEmpty(unit);
            }
            return true;
        }

        /// A program that unpacked its files here long ago may be running right now, and Windows only locks some of them.
        static bool InUse(string file)
        {
            try
            {
                FileAttributes a = File.GetAttributes(file);
                bool fixedFile = (a & FileAttributes.ReadOnly) != 0;
                if (fixedFile) File.SetAttributes(file, a & ~FileAttributes.ReadOnly);
                // Changes nothing in it. Refused while anybody has it open, or runs it.
                try { using (new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.None)) return false; }
                finally { if (fixedFile) File.SetAttributes(file, a); }
            }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }

        /// What cannot be deleted stays exactly as it was, read-only mark included.
        static bool Delete(string file)
        {
            FileAttributes a = 0;
            try
            {
                a = File.GetAttributes(file);
                if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, a & ~FileAttributes.ReadOnly);
                File.Delete(file);
                return true;
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { } // in use
            try { if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, a); }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            return false;
        }

        internal static long Length(string file) { try { return new FileInfo(file).Length; } catch (IOException) { return 0; } catch (UnauthorizedAccessException) { return 0; } }

        /// The folders of one item that exist and are really there, not links to somewhere else.
        static List<string> Roots(Home h, Item i)
        {
            return i.Folders.Where(f =>
            {
                string home = new[] { h.Local, h.Roaming, h.Low }.FirstOrDefault(r => f.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase));
                if (home == null || !Directory.Exists(f)) return false;
                try { for (string at = f; at != null && at.Length > home.Length; at = Path.GetDirectoryName(at)) if (IsLink(at)) return false; }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                return true;
            }).ToList();
        }

        internal static string[] Top(string folder, bool folders)
        {
            try { return folders ? Directory.GetDirectories(folder) : Directory.GetFiles(folder); }
            catch (IOException) { return new string[0]; }
            catch (UnauthorizedAccessException) { return new string[0]; }
        }

        /// What is deleted together: a whole cache, or one old file or folder in Temp.
        static List<string> Units(Home h, Item i, DateTime limit)
        {
            List<string> roots = Roots(h, i);
            return !i.Old ? roots : roots.SelectMany(f => Top(f, false).Concat(Top(f, true))).Where(e => !Awaited(h, e) && Untouched(e, limit)).ToList();
        }

        /// Compares only the name: setup programs often note the folders before it in their short form.
        static bool Awaited(Home h, string unit)
        {
            string name = "\\" + Path.GetFileName(unit) + "\\";
            return h.Waiting.Any(w => (w + "\\").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        static List<FileInfo> Inside(string unit)
        {
            List<FileInfo> all = new List<FileInfo>();
            if (Directory.Exists(unit)) Collect(unit, all); else all.Add(new FileInfo(unit));
            return all.Where(f => f.Exists).ToList();
        }

        internal static void Collect(string folder, List<string> all)
        {
            List<FileInfo> files = new List<FileInfo>();
            Collect(folder, files);
            all.AddRange(files.Select(f => f.FullName));
        }

        /// Windows lists size and kind together with the names. Asking for every file again would take many times longer.
        static void Collect(string folder, List<FileInfo> all)
        {
            FileSystemInfo[] here;
            try { here = new DirectoryInfo(folder).GetFileSystemInfos(); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            foreach (FileSystemInfo e in here)
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                FileInfo f = e as FileInfo;
                if (f != null) all.Add(f); else Collect(e.FullName, all);
            }
        }

        /// Nothing in it was made or changed after the limit. What cannot be read, or holds a link, counts as in use.
        internal static bool Untouched(string path, DateTime limit)
        {
            try
            {
                if (IsLink(path)) return false;
                if (File.Exists(path)) return File.GetLastWriteTimeUtc(path) < limit && File.GetCreationTimeUtc(path) < limit;
                // Its own date changes when something inside is deleted, so only the time it was made counts.
                return Directory.GetCreationTimeUtc(path) < limit && Directory.GetFileSystemEntries(path).All(e => Untouched(e, limit));
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static void RemoveEmpty(string folder)
        {
            try
            {
                if (IsLink(folder)) return;
                foreach (string d in Directory.GetDirectories(folder)) RemoveEmpty(d);
                if (Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder, false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
