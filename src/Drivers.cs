// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PCOptimizer
{
    /// Leftovers of graphics drivers: installers that were unpacked and used, and older versions Windows still keeps.
    /// Never the driver a graphics card uses, never one that is newer than it, and never a download still waiting to be installed.
    public static class Drivers
    {
        public class Package
        {
            /// The name Windows gave it, such as oem11.inf.
            public string Inf, Provider;
            public Version Version;
            public DateTime Date;
            public bool Used;
            public long Bytes;

            public string Name
            {
                get
                {
                    if (Provider.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase)) return "NVIDIA " + Nvidia(Version).ToString("0.00", CultureInfo.InvariantCulture);
                    return (Provider.StartsWith("Advanced Micro", StringComparison.OrdinalIgnoreCase) ? "AMD" : Provider.StartsWith("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel" : Provider) + " " + Version;
                }
            }
        }

        /// Restart: a graphics driver still waits for a restart, so nothing is offered yet.
        public class State { public long Files; public List<Package> Old = new List<Package>(); public bool Restart; }

        /// Where to look, and what Windows says. Tests use made-up ones.
        public class Place
        {
            public string Drive, Data, Infs;
            public Func<ICollection<string>> Used;
            public Func<string, string> Store;
            public Action<string> Remove;
            public Func<bool> Waiting = () => false;
            public static Place Mine()
            {
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                return new Place { Drive = Path.GetPathRoot(windows), Data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Infs = Path.Combine(windows, "INF"), Used = UsedInfs, Store = StoreFolder, Remove = RemovePackage, Waiting = RestartNeeded };
            }
        }

        const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";

        /// 32.0.16.2147 is what NVIDIA calls 621.47.
        static decimal Nvidia(Version v) { return (v.Build % 10 * 10000 + v.Revision) / 100m; }

        public static State Look() { return Look(Place.Mine(), DiskCache.Limit()); }

        public static State Look(Place at, DateTime limit)
        {
            if (at.Waiting()) return new State { Restart = true };
            List<Package> all = Packages(at);
            State s = new State { Old = Old(all) };
            foreach (Package p in s.Old) p.Bytes = Size(at.Store(Path.Combine(at.Infs, p.Inf)));
            s.Files = Installers(at, all, limit).Sum(u => Size(u));
            return s;
        }

        static long Size(string folder)
        {
            if (folder == null || !Directory.Exists(folder)) return 0;
            List<string> files = new List<string>();
            DiskCache.Collect(folder, files);
            return files.Sum(f => DiskCache.Length(f));
        }

        /// Runs as administrator. Works everything out again by itself instead of trusting a list it was given.
        public static void Clean(bool files, bool old) { Clean(Place.Mine(), DiskCache.Limit(), files, old); }

        public static void Clean(Place at, DateTime limit, bool files, bool old)
        {
            if (at.Waiting()) throw new Win32Exception(NeedsRestart);
            List<Package> all = Packages(at);
            Exception first = null;
            if (files)
                foreach (string unit in Installers(at, all, limit)) Empty(unit, unit);
            if (old)
                foreach (Package p in Old(all)) try { at.Remove(p.Inf); } catch (Win32Exception e) { first = first ?? e; }
            if (first != null) throw first;
        }

        const int NeedsRestart = 3010, InUse = 0x23D;

        /// Windows' error in words. Only its last 16 bits come back from the administrator's side: 0xE000023D, "a device uses this driver",
        /// arrives as 573, and that number alone means a missing system file.
        public static string Why(int code)
        {
            if (code == InUse) return Txt.T("a device still uses an older driver, so Windows kept it", "un dispositivo usa ancora un driver precedente, quindi Windows lo ha tenuto");
            if (code == NeedsRestart) return Txt.T("a graphics driver is waiting for a restart. Restart the PC first", "un driver video aspetta un riavvio. Prima riavvia il PC");
            return Txt.T("Windows error ", "errore di Windows ") + code;
        }

        // ----- drivers Windows keeps -----

        /// Not used by any graphics card this PC knows, and older than every one from the same maker that is: with two cards,
        /// one in between may be meant for the other card. Other makers' "display drivers" are virtual screens and the like.
        static List<Package> Old(List<Package> all)
        {
            return all.Where(p =>
            {
                List<Package> used = all.Where(q => q.Used && q.Provider == p.Provider).ToList();
                return !p.Used && Regex.IsMatch(p.Provider, "^(NVIDIA|Advanced Micro|Intel)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) && used.Count > 0 && used.All(q => q.Version > p.Version && q.Date >= p.Date);
            }).ToList();
        }

        internal static List<Package> Packages(Place at)
        {
            List<Package> all = new List<Package>();
            ICollection<string> used = at.Used();
            string[] infs;
            try { infs = Directory.GetFiles(at.Infs, "oem*.inf"); }
            catch (IOException) { return all; }
            catch (UnauthorizedAccessException) { return all; }
            foreach (string f in infs)
            {
                if (!Regex.IsMatch(Path.GetFileName(f), @"^oem\d+\.inf$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
                Package p = Read(f);
                if (p == null) continue;
                p.Inf = Path.GetFileName(f);
                p.Used = used.Contains(p.Inf, StringComparer.OrdinalIgnoreCase);
                all.Add(p);
            }
            return all;
        }

        static Package Read(string inf)
        {
            try { return Parse(File.ReadAllText(inf, Encoding.Default)); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// Null unless it is a graphics driver whose maker, date and version can be read.
        public static Package Parse(string inf)
        {
            Match section = Regex.Match(inf, @"^\s*\[Version\](.*?)(^\s*\[|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.Singleline);
            Func<string, string> value = key => Regex.Match(section.Groups[1].Value, @"^[ \t]*" + key + @"[ \t]*=[ \t]*([^;\r\n]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline).Groups[1].Value.Trim().Trim('"');
            if (!value("ClassGuid").Equals(DisplayClass, StringComparison.OrdinalIgnoreCase)) return null;
            string maker = value("Provider");
            if (maker.StartsWith("%")) maker = Regex.Match(inf, @"^[ \t]*" + Regex.Escape(maker.Trim('%')) + @"[ \t]*=[ \t]*""([^""\r\n]*)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline).Groups[1].Value;
            string[] ver = value("DriverVer").Split(',');
            Version v;
            DateTime d;
            if (maker == "" || ver.Length != 2 || !Version.TryParse(ver[1].Trim(), out v) || v.Revision < 0 || !DateTime.TryParseExact(ver[0].Trim(), new[] { "MM/dd/yyyy", "M/d/yyyy", "MM-dd-yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return null;
            return new Package { Provider = maker, Version = v, Date = d };
        }

        /// Also counts graphics cards that are not plugged in right now.
        static ICollection<string> UsedInfs()
        {
            List<string> used = new List<string>();
            using (RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey c = root.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + DisplayClass))
                if (c != null) foreach (string n in c.GetSubKeyNames().Where(n => Regex.IsMatch(n, @"^\d{4}$")))
                    using (RegistryKey k = c.OpenSubKey(n)) { string inf = k == null ? null : k.GetValue("InfPath") as string; if (inf != null) used.Add(inf); }
            return used;
        }

        static string StoreFolder(string inf)
        {
            StringBuilder b = new StringBuilder(1024);
            int needed;
            return SetupGetInfDriverStoreLocation(inf, IntPtr.Zero, null, b, b.Capacity, out needed) ? Path.GetDirectoryName(b.ToString()) : null;
        }

        /// A card with a new driver may run on the old one until the restart.
        static bool RestartNeeded()
        {
            uint size, device, type;
            if (CM_Get_Device_ID_List_Size(out size, DisplayClass, 0x300 /* this class, plugged in */) != 0) return true;
            char[] ids = new char[size];
            if (CM_Get_Device_ID_List(DisplayClass, ids, size, 0x300) != 0) return true;
            PropertyKey key = new PropertyKey { Group = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Id = 16 }; // DEVPKEY_Device_IsRebootRequired
            foreach (string id in new string(ids).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                byte yes;
                uint one = 1;
                if (CM_Locate_DevNode(out device, id, 0) == 0 && CM_Get_DevNode_Property(device, ref key, out type, out yes, ref one, 0) == 0 && yes != 0) return true;
            }
            return false;
        }

        /// Without the "force" flag Windows itself refuses when any device still uses the driver, plugged in or not.
        static void RemovePackage(string inf) { if (!SetupUninstallOEMInf(inf, 0, IntPtr.Zero)) throw new Win32Exception(); }

        // ----- installers -----

        /// Folders with one unpacked or downloaded installer each, untouched for a week.
        static List<string> Installers(Place at, List<Package> all, DateTime limit)
        {
            string app = Path.Combine(at.Data, @"NVIDIA Corporation\NVIDIA App\UpdateFramework\ota-artifacts");
            List<string> units = new List<string>();
            // "grd" and "crd" are Game Ready and Studio drivers. The app's own updates are next to them and stay.
            foreach (string kind in new[] { "grd", "crd" })
            {
                units.AddRange(Folders(at, Path.Combine(app, kind), "^[0-9a-f]{32}$"));
                units.AddRange(Folders(at, Path.Combine(app, kind, "post-processing"), "^[0-9a-f]{32}$"));
            }
            units.AddRange(Folders(at, Path.Combine(at.Data, @"NVIDIA Corporation\Downloader"), "^[0-9a-f]{32}$"));
            units.AddRange(Folders(at, Path.Combine(at.Drive, @"NVIDIA\DisplayDriver"), @"^\d{3}\.\d{2}$"));
            // Used means: the same version is installed, or a newer one. One that does not tell its version stays.
            decimal installed = all.Where(p => p.Used && p.Provider.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase)).Select(p => Nvidia(p.Version)).DefaultIfEmpty(0).Max();
            // A download and what was unpacked from it are in two folders with the same name.
            ILookup<string, decimal> versions = units.ToLookup(u => Path.GetFileName(u), u => Newest(u), StringComparer.OrdinalIgnoreCase);
            List<string> done = units.Where(u => { decimal v = versions[Path.GetFileName(u)].Max(); return v > 0 && v <= installed; }).ToList();

            // C:\AMD also holds chipset software, so only these. Their names say "24.5.1", which Windows does not know, but the drivers inside tell.
            Version amd = all.Where(p => p.Used && p.Provider.StartsWith("Advanced Micro", StringComparison.OrdinalIgnoreCase)).Select(p => p.Version).Max();
            done.AddRange(Folders(at, Path.Combine(at.Drive, "AMD"), "^((Non-)?WHQL-)?(AMD|Radeon)-Software-").Where(u =>
            {
                Version v = DiskCache.Top(Path.Combine(u, @"Packages\Drivers\Display"), true).SelectMany(d => Unpacked(d)).Select(p => p.Version).Max();
                return amd != null && v != null && v <= amd;
            }));
            return done.Where(u => DiskCache.Untouched(u, limit)).ToList();
        }

        /// The graphics drivers in a folder, the smallest file first.
        static IEnumerable<Package> Unpacked(string folder)
        {
            return DiskCache.Top(folder, false).Where(f => f.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)).OrderBy(f => DiskCache.Length(f)).Select(f => Read(f)).Where(p => p != null);
        }

        /// The NVIDIA driver version in the names of a folder and the installers in it, or else in the unpacked driver, or 0.
        static decimal Newest(string unit)
        {
            decimal named = new[] { unit }.Concat(DiskCache.Top(unit, false)).Select(f => Regex.Match(Path.GetFileName(f), @"^(\d{3}\.\d{2})(-|$)")).Where(m => m.Success)
                .Select(m => decimal.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
            return named > 0 ? named : Unpacked(Path.Combine(unit, "Display.Driver")).Select(p => Nvidia(p.Version)).FirstOrDefault();
        }

        static IEnumerable<string> Folders(Place at, string parent, string names)
        {
            try
            {
                if (!Directory.Exists(parent)) return new string[0];
                for (string up = parent; up != null && up.Length > at.Drive.Length; up = Path.GetDirectoryName(up)) if (DiskCache.IsLink(up)) return new string[0];
                return Directory.GetDirectories(parent).Where(d => Regex.IsMatch(Path.GetFileName(d), names, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) && !DiskCache.IsLink(d)).ToList();
            }
            catch (IOException) { return new string[0]; }
            catch (UnauthorizedAccessException) { return new string[0]; }
        }

        internal static void Empty(string folder, string unit)
        {
            foreach (string f in DiskCache.Top(folder, false)) Delete(f, unit);
            foreach (string d in DiskCache.Top(folder, true)) Empty(d, unit);
            Delete(folder, unit);
        }

        /// Any program may write in these folders, and this runs as administrator. So a file is opened first, and deleted
        /// only if what was opened really is inside the folder: a link put there a moment ago leads nowhere.
        static void Delete(string path, string unit)
        {
            using (SafeFileHandle h = CreateFile(path, 0x10000 /* DELETE */, 7, IntPtr.Zero, 3, 0x02200000 /* the link itself, folders too */, IntPtr.Zero))
            {
                if (h.IsInvalid) return; // in use
                StringBuilder real = new StringBuilder(33000);
                uint n = GetFinalPathNameByHandle(h, real, real.Capacity, 0);
                if (n == 0 || n >= real.Capacity) return;
                string inside = @"\\?\" + unit;
                if (!(real + "\\").StartsWith(inside + "\\", StringComparison.OrdinalIgnoreCase)) return;
                int how = 0x11; // delete, read-only files too
                SetFileInformationByHandle(h, 21 /* FileDispositionInfoEx */, ref how, 4);
            }
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupUninstallOEMInf(string inf, int flags, IntPtr reserved);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupGetInfDriverStoreLocation(string inf, IntPtr platform, string locale, StringBuilder path, int size, out int needed);
        struct PropertyKey { public Guid Group; public uint Id; }
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_List_SizeW")] static extern int CM_Get_Device_ID_List_Size(out uint size, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_Device_ID_ListW")] static extern int CM_Get_Device_ID_List(string filter, [Out] char[] ids, uint size, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Locate_DevNodeW")] static extern int CM_Locate_DevNode(out uint device, string id, uint flags);
        [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_DevNode_PropertyW")] static extern int CM_Get_DevNode_Property(uint device, ref PropertyKey key, out uint type, out byte value, ref uint size, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string name, uint access, int share, IntPtr security, int how, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, int size, int flags);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetFileInformationByHandle(SafeFileHandle file, int what, ref int value, int size);
    }
}
