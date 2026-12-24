// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace PCOptimizer
{
    /// Uninstalls OneDrive with Microsoft's own uninstaller, then clears what it leaves behind. Personal files are never deleted.
    /// Runs as the user: OneDrive belongs to one account. Only a copy installed for everybody asks for administrator permission, by itself.
    public class OneDriveTweak : Tweak
    {
        /// Everything it touches, so that tests can use a made-up PC.
        public class Pc
        {
            /// Program folder of this account, and those of a copy for everybody.
            public string Own;
            public List<string> Shared = new List<string>();
            /// Leftover folders and files.
            public List<string> Extra = new List<string>();
            /// Cleared if possible, but shared by all accounts, so another one may own it and keep it.
            public List<string> Common = new List<string>();
            /// Whether an installer is still at work, or null.
            public Func<bool> Busy;
            /// Windows' own copy of the installer. Never deleted: undo needs it, and Windows would put it back.
            public List<string> Setups = new List<string>();
            /// Put before every registry path below CurrentUser.
            public string Root = "";
            /// Trash: where files in use are moved to. TempParent: a folder shared by all accounts, removed when it ends up empty.
            public string Profile, Trash, TempParent;
            /// Desktop, Documents and so on, where Windows has them now.
            public List<string> KnownFolders = new List<string>();
            public Func<bool> HasPackage;
            public Action RemovePackage;
            /// Runs a program and waits for it: path, arguments, as administrator.
            public Action<string, string, bool> Run;
            public int WaitMs = 90000;
            public Func<bool> Administrator = () => false;
        }

        const string Family = "Microsoft.OneDriveSync_8wekyb3d8bbwe", Sidebar = "{018D5C66-4533-4307-9B53-224DE2ED1FE6}", Settings = @"Software\Microsoft\OneDrive";
        static readonly string[] Keys = { Settings, @"Software\Classes\CLSID\" + Sidebar, @"Software\Classes\WOW6432Node\CLSID\" + Sidebar, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace\" + Sidebar };
        static readonly string[][] Values = { new[] { "Environment", "OneDrive" }, new[] { "Environment", "OneDriveConsumer" }, new[] { "Environment", "OneDriveCommercial" },
            new[] { @"Software\Microsoft\Windows\CurrentVersion\Run", "OneDrive" }, new[] { @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "OneDrive" } };
        const string StateKey = "onedrive|OneDrive", Missing = "missing", Mine = "user", Everybody = "machine";
        const FileAttributes OnlineOnly = (FileAttributes)0x400000 | FileAttributes.Offline;

        readonly Pc pc;
        public OneDriveTweak(Pc pc) { this.pc = pc; Present = () => !IsOn(); Warns = true; }

        public static Pc ThisPc()
        {
            Func<Environment.SpecialFolder, string> at = Environment.GetFolderPath;
            string local = at(Environment.SpecialFolder.LocalApplicationData), windows = at(Environment.SpecialFolder.Windows), sid;
            using (System.Security.Principal.WindowsIdentity me = System.Security.Principal.WindowsIdentity.GetCurrent()) sid = me.User.Value;
            return new Pc
            {
                Own = Path.Combine(local, @"Microsoft\OneDrive"),
                Shared = { Path.Combine(at(Environment.SpecialFolder.ProgramFiles), "Microsoft OneDrive"), Path.Combine(at(Environment.SpecialFolder.ProgramFilesX86), "Microsoft OneDrive") },
                Common = { Path.Combine(at(Environment.SpecialFolder.CommonApplicationData), "Microsoft OneDrive") },
                Busy = () => Process.GetProcessesByName("OneDriveSetup").Length > 0,
                Extra = { Path.Combine(Path.GetPathRoot(windows), "OneDriveTemp", sid), Path.Combine(at(Environment.SpecialFolder.Programs), "OneDrive.lnk") },
                Setups = { Path.Combine(windows, @"System32\OneDriveSetup.exe"), Path.Combine(windows, @"SysWOW64\OneDriveSetup.exe") },
                Profile = at(Environment.SpecialFolder.UserProfile),
                Trash = Path.GetTempPath(), TempParent = Path.Combine(Path.GetPathRoot(windows), "OneDriveTemp"),
                KnownFolders = new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic }.Select(at).ToList(),
                HasPackage = () => Native.HasPackage(Family),
                RemovePackage = () => RunProgram(Path.Combine(windows, @"System32\WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -Command \"Get-AppxPackage -Name Microsoft.OneDriveSync | Remove-AppxPackage\"", false),
                Run = RunProgram,
                Administrator = Engine.StartedAsAdministrator
            };
        }

        static void RunProgram(string exe, string arguments, bool admin)
        {
            ProcessStartInfo si = new ProcessStartInfo(exe, arguments) { UseShellExecute = admin, CreateNoWindow = true };
            if (admin) si.Verb = "runas";
            try { using (Process p = Process.Start(si)) p.WaitForExit(180000); }
            catch (Win32Exception e)
            {
                if (e.NativeErrorCode == 1223) throw new InvalidOperationException(Txt.T("You declined the administrator request.", "Hai rifiutato la richiesta di amministratore."));
                throw;
            }
        }

        // ----- what is there -----

        bool InstalledMine() { return File.Exists(Path.Combine(pc.Own, "OneDrive.exe")); }
        string SharedFolder() { return pc.Shared.FirstOrDefault(d => File.Exists(Path.Combine(d, "OneDrive.exe"))); }
        bool Installed() { return InstalledMine() || SharedFolder() != null; }

        /// What an uninstalled OneDrive left for this account.
        List<string> Leftovers()
        {
            List<string> left = new List<string>();
            foreach (string k in Keys) using (RegistryKey r = Registry.CurrentUser.OpenSubKey(pc.Root + k)) if (r != null) left.Add(@"HKCU\" + k);
            // The switch in StartupApproved does nothing without its program, and the Startup apps section may have just written it.
            foreach (string[] v in Values.Where(v => !v[0].Contains("StartupApproved"))) using (RegistryKey r = Registry.CurrentUser.OpenSubKey(pc.Root + v[0])) if (r != null && r.GetValue(v[1]) != null) left.Add(@"HKCU\" + v[0] + "|" + v[1]);
            if (Directory.Exists(pc.Own)) left.Add(pc.Own);
            left.AddRange(pc.Extra.Where(p => (Directory.Exists(p) || File.Exists(p)) && !Vault(p)));
            if (pc.HasPackage()) left.Add(Family);
            return left;
        }

        static bool IsDisk(string file) { return file.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".vhd", StringComparison.OrdinalIgnoreCase); }

        /// OneDrive keeps the Personal Vault as an encrypted disk file in its temporary folder. Files in it may exist nowhere else.
        static bool Vault(string folder)
        {
            try { return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.vhd*", SearchOption.AllDirectories).Any(IsDisk); }
            catch (UnauthorizedAccessException) { return true; }
            catch (IOException) { return true; }
        }

        /// The folders with the user's files. Must be read before the settings that name them are gone.
        List<string> UserFolders()
        {
            List<string> all = new List<string> { Path.Combine(pc.Profile, "OneDrive") };
            foreach (string[] v in Values.Where(v => v[0] == "Environment")) using (RegistryKey r = Registry.CurrentUser.OpenSubKey(pc.Root + v[0])) if (r != null) all.Add(r.GetValue(v[1]) as string);
            using (RegistryKey r = Registry.CurrentUser.OpenSubKey(pc.Root + Settings + @"\Accounts"))
                if (r != null) foreach (string n in r.GetSubKeyNames()) using (RegistryKey a = r.OpenSubKey(n)) all.Add(a.GetValue("UserFolder") as string);
            List<string> good = new List<string>();
            foreach (string f in all.Where(f => !string.IsNullOrWhiteSpace(f)))
                try { string full = Path.GetFullPath(f).TrimEnd('\\'); if (full.Length > 3 && !Within(full, pc.Profile) && Directory.Exists(full) && !good.Contains(full, StringComparer.OrdinalIgnoreCase)) good.Add(full); }
                catch (Exception) { } // not a path
            return good;
        }

        /// Is path the folder, or somewhere below it?
        static bool Within(string folder, string path) { return (path.TrimEnd('\\') + "\\").StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase); }

        public override string Blocked()
        {
            if (!Installed()) return null;
            // Its uninstaller is in a folder that any program can change, so it must never run as administrator.
            if (pc.Administrator()) return Txt.T("The app was started as administrator. Close it and open it normally to remove OneDrive.", "L'app è stata avviata come amministratore. Chiudila e aprila normalmente per rimuovere OneDrive.");
            List<string> roots = UserFolders();
            return pc.KnownFolders.Any(k => !string.IsNullOrEmpty(k) && roots.Any(r => Within(r, k)))
                ? Txt.T("OneDrive holds your Desktop, Documents, Pictures, Videos or Music. First open OneDrive's settings, choose \"Manage backup\" and stop it for every folder.", "OneDrive contiene Desktop, Documenti, Immagini, Video o Musica. Prima apri le impostazioni di OneDrive, scegli \"Gestisci backup\" e interrompilo per ogni cartella.") : null;
        }

        public override bool IsOn() { return !Installed() && Leftovers().Count == 0; }
        public override string Current()
        {
            return Installed() ? Txt.T("Installed", "Installato") : Leftovers().Count == 0 ? Txt.T("Not installed", "Non installato") : Txt.T("Already uninstalled, but it left some things behind", "Già disinstallato, ma ha lasciato dei residui");
        }
        public override Dictionary<string, string> Capture() { return new Dictionary<string, string> { { StateKey, InstalledMine() ? Mine : SharedFolder() != null ? Everybody : Missing } }; }
        protected override string Show(string value) { return value == Missing ? Txt.T("not installed", "non installato") : Txt.T("installed", "installato"); }
        /// For one account or for everybody: back is back.
        public override bool Restored(Dictionary<string, string> saved, Dictionary<string, string> now) { return (saved[StateKey] == Missing) == (now[StateKey] == Missing); }
        /// Leftovers cannot be put back, only the program can.
        public override bool CanUndo(Dictionary<string, string> saved) { string was; return saved.TryGetValue(StateKey, out was) && was != Missing; }

        /// Files in the OneDrive folders, and how many of them exist only online. Reading attributes downloads nothing.
        public static void Count(IEnumerable<string> folders, int most, out int files, out int online)
        {
            files = online = 0;
            Stack<string> next = new Stack<string>(folders);
            // Linked folders can lead in circles, hence the second limit.
            for (int looked = 0; next.Count > 0 && files < most && looked < most; looked++)
                try
                {
                    DirectoryInfo d = new DirectoryInfo(next.Pop());
                    foreach (FileInfo f in d.EnumerateFiles()) if (!Junk(f.Name)) { files++; if ((f.Attributes & OnlineOnly) != 0) online++; }
                    foreach (DirectoryInfo s in d.EnumerateDirectories()) next.Push(s.FullName);
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
        }

        /// Only Windows' and OneDrive's own markers, not somebody's file.
        static bool Junk(string name) { return name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals(".849C9593-D756-4E56-8D6E-42412F2A707B", StringComparison.OrdinalIgnoreCase); }

        public override string Warning()
        {
            const int most = 100000;
            List<string> folders = UserFolders();
            int files, online;
            Count(folders, most, out files, out online);
            List<string> s = new List<string>();
            s.Add(Installed() ? Txt.T("Remove OneDrive from this PC?", "Rimuovere OneDrive da questo PC?") : Txt.T("Clear what OneDrive left behind on this PC?", "Eliminare ciò che OneDrive ha lasciato su questo PC?"));
            if (SharedFolder() != null) s.Add(Txt.T("It was installed for everybody, so every account on this PC loses it. Windows asks for administrator permission.", "È stato installato per tutti, quindi lo perdono tutti gli account di questo PC. Windows chiede il permesso di amministratore."));
            if (pc.Extra.Any(Vault)) s.Add(Txt.T("OneDrive's Personal Vault is on this PC. Its file is not deleted, but without OneDrive it does not open: first check at onedrive.com that everything in it is there.", "Su questo PC c'è il Vault personale di OneDrive. Il suo file non viene eliminato, ma senza OneDrive non si apre: prima controlla su onedrive.com che ci sia tutto."));
            if (files > 0) s.Add(Txt.T("Your files are not deleted. This folder stays: ", "I tuoi file non vengono eliminati. Questa cartella resta: ") + string.Join(", ", folders));
            if (online > 0) s.Add((files >= most ? Txt.T("At least ", "Almeno ") : "") + online + Txt.T(" of the files in it are only online. Without OneDrive they do not open from this PC: check at onedrive.com that they are there, and download what you need.", " dei file che contiene sono solo online. Senza OneDrive non si aprono da questo PC: controlla su onedrive.com che ci siano e scarica quelli che ti servono."));
            s.Add(!Installed() ? Txt.T("This cannot be undone.", "Non si può annullare.")
                : pc.Setups.Any(File.Exists) ? Txt.T("Undo installs OneDrive again, but you have to sign in and choose your settings again.", "Ripristina reinstalla OneDrive, ma dovrai accedere e scegliere di nuovo le impostazioni.")
                : Txt.T("This PC has no OneDrive installer, so Undo will not work: you would have to download it from Microsoft.", "Questo PC non ha il programma di installazione di OneDrive, quindi Ripristina non funzionerà: dovresti scaricarlo da Microsoft."));
            return string.Join("\n\n", s);
        }

        // ----- changing it -----

        /// The installer that came with this copy, or else Windows' own.
        string Setup(string folder)
        {
            string own = !Directory.Exists(folder) ? null : Directory.GetDirectories(folder).Select(d => Path.Combine(d, "OneDriveSetup.exe")).Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            return own ?? pc.Setups.FirstOrDefault(File.Exists);
        }

        bool Wait(Func<bool> done)
        {
            // The installer hands over to a second copy of itself, so its end proves nothing.
            for (int waited = 0; !done(); waited += 250) { if (waited >= pc.WaitMs) return false; Thread.Sleep(250); }
            return true;
        }

        public override void Apply()
        {
            string blocked = Blocked();
            if (blocked != null) throw new InvalidOperationException(blocked);
            List<string> folders = UserFolders();
            if (InstalledMine()) Uninstall(pc.Own, "/uninstall", false);
            string shared = SharedFolder();
            if (shared != null) Uninstall(shared, "/uninstall /allusers", true);
            if (!Wait(() => !Installed())) throw new InvalidOperationException(Txt.T("OneDrive's own uninstaller did not remove it. Try Settings > Apps > Installed apps.", "Il programma di disinstallazione di OneDrive non lo ha rimosso. Prova da Impostazioni > App > App installate."));

            if (pc.HasPackage()) try { pc.RemovePackage(); } catch (Exception) { }
            foreach (string k in Keys) try { Registry.CurrentUser.DeleteSubKeyTree(pc.Root + k, false); } catch (Exception) { }
            foreach (string[] v in Values) try { using (RegistryKey r = Registry.CurrentUser.OpenSubKey(pc.Root + v[0], true)) if (r != null) r.DeleteValue(v[1], false); } catch (Exception) { }
            // Files the uninstaller still holds are free a moment later.
            if (pc.Busy != null) Wait(() => !pc.Busy());
            for (int waited = 0; ; waited += 500)
            {
                foreach (string p in pc.Extra.Concat(pc.Common).Concat(new[] { pc.Own })) Clear(p);
                if (waited >= 5000 || waited >= pc.WaitMs || Leftovers().Count == 0) break;
                Thread.Sleep(500);
            }
            if (pc.TempParent != null) RemoveIfEmpty(pc.TempParent);
            foreach (string f in folders) if (!pc.KnownFolders.Any(k => !string.IsNullOrEmpty(k) && Within(f, k))) RemoveIfEmpty(f);
            List<string> left = Leftovers();
            if (left.Count > 0) throw new InvalidOperationException((Txt.T("OneDrive is gone, but this could not be cleared: ", "OneDrive è stato rimosso, ma questo non si è potuto eliminare: ") + string.Join(", ", left.Select(Shown)) + Txt.T(". Restart the PC and try again.", ". Riavvia il PC e riprova.")));
        }

        /// Without the user's name or account number, because errors end up in the report people share.
        string Shown(string path) { return Within(pc.Profile, path) ? "%USERPROFILE%" + path.Substring(pc.Profile.TrimEnd('\\').Length) : pc.TempParent != null && Within(pc.TempParent, path) ? pc.TempParent : path; }

        void Uninstall(string folder, string arguments, bool admin)
        {
            // Asked for as administrator, so only from a folder that needs an administrator to change.
            string setup = Setup(folder);
            if (setup == null) throw new InvalidOperationException(Txt.T("OneDrive's uninstaller was not found.", "Il programma di disinstallazione di OneDrive non è stato trovato."));
            pc.Run(setup, arguments, admin);
        }

        /// Deletes one of OneDrive's own files or folders. A file still in use can be moved, though not deleted, so it goes to the temporary folder.
        void Clear(string path)
        {
            if (IsDisk(path)) return;
            if (File.Exists(path)) { Discard(path); return; }
            if (!Directory.Exists(path)) return;
            try
            {
                // A link is removed, never followed.
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                {
                    foreach (string f in Directory.GetFiles(path).Where(f => !IsDisk(f))) Discard(f);
                    foreach (string d in Directory.GetDirectories(path)) Clear(d);
                }
                File.SetAttributes(path, FileAttributes.Directory);
                Directory.Delete(path, false);
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        void Discard(string file)
        {
            try { File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); return; }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            try { File.Move(file, Path.Combine(pc.Trash, "OneDrive-" + Guid.NewGuid().ToString("N") + ".tmp")); }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        /// The user's own folder goes only when nothing of the user is in it.
        static void RemoveIfEmpty(string folder)
        {
            try
            {
                if (Directory.GetDirectories(folder).Length > 0) return;
                string[] files = Directory.GetFiles(folder);
                if (files.Any(f => !Junk(Path.GetFileName(f)))) return;
                foreach (string f in files) { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
                File.SetAttributes(folder, FileAttributes.Directory);
                Directory.Delete(folder, false);
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        public override void Restore(Dictionary<string, string> saved)
        {
            string was;
            if (!saved.TryGetValue(StateKey, out was) || was != Mine && was != Everybody || Installed()) return;
            string setup = pc.Setups.FirstOrDefault(File.Exists);
            if (setup == null) throw new InvalidOperationException(Txt.T("Windows has no OneDrive installer on this PC. Download it from onedrive.com.", "Windows non ha il programma di installazione di OneDrive su questo PC. Scaricalo da onedrive.com."));
            pc.Run(setup, was == Everybody ? "/allusers /silent" : "/silent", was == Everybody);
            if (!Wait(Installed)) throw new InvalidOperationException(Txt.T("OneDrive was not installed. Try again, or download it from onedrive.com.", "OneDrive non è stato installato. Riprova o scaricalo da onedrive.com."));
        }
    }
}
