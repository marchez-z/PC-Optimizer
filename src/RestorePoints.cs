// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace PCOptimizer
{
    /// Why Windows made no restore point.
    public enum PointProblem { Other, Off, Policy, Service, Space, Busy, SafeMode, Unconfirmed, Stopped }

    public class RestorePoint
    {
        public uint Number;
        public int Type;
        public string Name;
        /// UTC.
        public long Ticks;
        /// Number and time together: a number alone could point at another one by the time it is deleted.
        public string Id { get { return Number + ":" + Ticks; } }
        public bool Ours { get { return Name == RestorePoints.OurName; } }

        public string Kind()
        {
            switch (Type)
            {
                case 0: return Txt.T("App installed or removed", "App installata o rimossa");
                case 1: return Txt.T("App removed", "App rimossa");
                case 7: return Txt.T("Automatic", "Automatico");
                case 10: return Txt.T("Driver installed", "Driver installato");
                case 12: return Txt.T("Settings changed", "Impostazioni modificate");
                case 16: return Txt.T("Made by hand", "Creato a mano");
                case 17:
                case 18: return "Windows Update";
                default: return Txt.T("Other", "Altro");
            }
        }
    }

    /// Windows shows restore points only to an administrator, so the elevated copy reads them and sends them back. It deletes only the ones it is given.
    public static class RestorePoints
    {
        public const string OurName = "PC Optimizer";
        const string Local = @"Local\";
        const int Limit = 1 << 20;

        public static List<RestorePoint> Read(ManagementScope scope)
        {
            List<RestorePoint> all = new List<RestorePoint>();
            using (ManagementObjectSearcher s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM SystemRestore")))
                foreach (ManagementObject o in s.Get())
                {
                    string name = Convert.ToString(o["Description"]);
                    // One damaged entry must not hide the others.
                    if (o["CreationTime"] == null || o["SequenceNumber"] == null) continue;
                    all.Add(new RestorePoint { Number = Convert.ToUInt32(o["SequenceNumber"]), Type = Convert.ToInt32(o["RestorePointType"]), Name = name.Length > 200 ? name.Substring(0, 200) : name,
                        Ticks = ManagementDateTimeConverter.ToDateTime(Convert.ToString(o["CreationTime"])).ToUniversalTime().Ticks });
                }
            return all.OrderByDescending(p => p.Number).ToList();
        }

        static List<RestorePoint> ReadHere()
        {
            ManagementScope scope = new ManagementScope(@"\\.\root\default");
            scope.Connect();
            bool justMade = false;
            try { justMade = Created(DateTime.UtcNow.AddMinutes(-3), 0) == true; } catch (Exception) { }
            object last = justMade ? new RegValue { Hive = Microsoft.Win32.RegistryHive.LocalMachine, Path = SettingsKey, Name = "LastIndex" }.Read() : null;
            return Fresh(() => Read(scope), last is int ? (uint)(int)last : 0, 6000);
        }

        /// Windows' list can miss a restore point made a moment ago, so wait for that number for a while.
        public static List<RestorePoint> Fresh(Func<List<RestorePoint>> read, uint newest, int waitMs)
        {
            for (int waited = 0; ; waited += 500)
            {
                List<RestorePoint> now = read();
                if (newest == 0 || waited >= waitMs || now.Any(p => p.Number >= newest)) return now;
                Thread.Sleep(500);
            }
        }

        // ----- when Windows cannot make one -----

        public const int Disabled = 1058;
        const string SettingsKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
        static object Machine(string path, string name) { return new RegValue { Hive = Microsoft.Win32.RegistryHive.LocalMachine, Path = path, Name = name }.Read(); }
        static bool Is(object value, int number) { return value is int && (int)value == number; }

        /// Turned off by whoever manages this PC.
        public static bool ByPolicy() { return Is(Machine(@"SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore", "DisableSR"), 1); }
        /// A hint only, because the real answer needs an administrator.
        public static bool LooksOff() { try { return Is(Machine(SettingsKey, "RPSessionInterval"), 0) && !ByPolicy(); } catch (Exception) { return false; } }

        /// Windows returns either a plain error number or the same number inside an HRESULT.
        public static int Plain(object code)
        {
            uint c = Convert.ToUInt32(code);
            return (c & 0xFFFF0000) == 0x80070000 ? (int)(c & 0xFFFF) : unchecked((int)c);
        }

        public static PointProblem Why(int code, bool policy, bool service)
        {
            switch (code)
            {
                case Disabled: return policy ? PointProblem.Policy : service ? PointProblem.Service : PointProblem.Off;
                case 112: case unchecked((int)0x8004231F): return PointProblem.Space;
                case 1460: case unchecked((int)0x80042316): return PointProblem.Busy;
                case 10: case 1084: return PointProblem.SafeMode;
                default: return PointProblem.Other;
            }
        }

        /// What the elevated copy returns: bits 4 to 7 say why, bits 8 to 23 carry Windows' number.
        public static int Failure(int code)
        {
            bool policy = false, service = false;
            try { policy = ByPolicy(); service = new[] { "VSS", "swprv" }.Any(s => Is(Machine(@"SYSTEM\CurrentControlSet\Services\" + s, "Start"), 4)); } catch (Exception) { }
            return Engine.BitRestoreFailed | (int)Why(code, policy, service) << 4 | (code & 0xFFFF) << 8;
        }

        static string Drive { get { return Path.GetPathRoot(Environment.SystemDirectory).TrimEnd('\\'); } }

        public static string Explain(PointProblem problem, int code)
        {
            switch (problem)
            {
                case PointProblem.Off: return Txt.T("System Protection is off for drive ", "Protezione sistema è disattivata per l'unità ") + Drive + Txt.T(" so Windows cannot create restore points.", " quindi Windows non può creare punti di ripristino.");
                case PointProblem.Policy: return Txt.T("A policy on this PC turns restore points off. Only whoever manages the PC can change that.", "Un criterio su questo PC disattiva i punti di ripristino. Può cambiarlo solo chi gestisce il PC.");
                case PointProblem.Service: return Txt.T("The Windows service \"Volume Shadow Copy\" is disabled, perhaps by another optimizer, so restore points cannot be created. Set it back to Manual in Services.", "Il servizio di Windows \"Copia shadow del volume\" è disabilitato, forse da un altro programma di ottimizzazione, quindi non si possono creare punti di ripristino. Riportalo su Manuale in Servizi.");
                case PointProblem.Space: return Txt.T("There is not enough space for a restore point. Free some space on drive ", "Non c'è abbastanza spazio per un punto di ripristino. Libera spazio sull'unità ") + Drive;
                case PointProblem.Busy: return Txt.T("Windows is busy with another restore point or backup. Try again in a few minutes.", "Windows sta già creando un punto di ripristino o un backup. Riprova tra qualche minuto.");
                case PointProblem.SafeMode: return Txt.T("Restore points cannot be created in safe mode.", "In modalità provvisoria non si possono creare punti di ripristino.");
                case PointProblem.Unconfirmed: return Txt.T("Windows did not confirm that it created a restore point.", "Windows non ha confermato di aver creato un punto di ripristino.");
                case PointProblem.Stopped: return Txt.T("The administrator part was stopped before it finished, perhaps by an antivirus. It is not certain that a restore point exists.", "La parte con i permessi di amministratore è stata interrotta, forse da un antivirus. Non è certo che esista un punto di ripristino.");
                default: return Txt.T("Windows could not create a restore point", "Windows non è riuscito a creare un punto di ripristino") + (code == 0 ? "." : Txt.T(" (error ", " (errore ") + code + ").");
            }
        }

        /// Windows creates nothing when there already is one from the last 24 hours, unless this value is 0.
        public static RegValue DailyLimit() { return new RegValue { Hive = Microsoft.Win32.RegistryHive.LocalMachine, Path = SettingsKey, Name = "SystemRestorePointCreationFrequency" }; }

        /// Lifts that limit only while the work runs, then puts it back exactly as it was.
        public static void WithoutLimit(RegValue limit, Action work)
        {
            string was = null;
            try { was = limit.Encode(); limit.Write(0, Microsoft.Win32.RegistryValueKind.DWord); }
            catch (Exception) { } // then Windows may skip the new one, and the app says so
            try { work(); }
            finally { if (was != null) limit.Decode(was); }
        }

        [DllImport("SrClient.dll")] static extern int SRRemoveRestorePoint(int number);

        static List<RestorePoint> RemoveHere(List<string> ids) { return Remove(ids, ReadHere, n => SRRemoveRestorePoint((int)n), 3000); }

        /// Deletes the ones with these ids that still exist, and returns what is left.
        public static List<RestorePoint> Remove(List<string> ids, Func<List<RestorePoint>> read, Func<uint, int> remove, int waitMs)
        {
            HashSet<string> removed = new HashSet<string>();
            foreach (RestorePoint p in read().Where(p => ids.Contains(p.Id))) if (remove(p.Number) == 0) removed.Add(p.Id);
            // Windows' list can lag behind for a moment.
            for (int waited = 0; ; waited += 200)
            {
                List<RestorePoint> now = read();
                if (waited >= waitMs || !now.Any(p => removed.Contains(p.Id))) return now;
                Thread.Sleep(200);
            }
        }

        /// The list, after deleting the ones with the given ids, or null when permission was declined.
        public static List<RestorePoint> Load(Engine engine, List<string> delete = null)
        {
            if (Engine.IsElevated()) return delete == null ? ReadHere() : RemoveHere(delete);
            string pipe = "PCOptimizer-" + Guid.NewGuid().ToString("N");
            using (NamedPipeServerStream from = new NamedPipeServerStream(pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, Limit, 0))
            {
                IAsyncResult coming = from.BeginWaitForConnection(null, null);
                int flags = engine.Elevate(new Job { ListPoints = true, DeletePoints = delete, Ids = new List<string>(), JournalDir = engine.Journal.Dir, Signal = Local + pipe });
                if (flags == Engine.Cancelled) return null;
                if ((flags & Engine.BitTweakFailed) != 0 || !coming.AsyncWaitHandle.WaitOne(2000)) throw new IOException(Txt.T("Windows did not return the list.", "Windows non ha restituito l'elenco."));
                from.EndWaitForConnection(coming);
                using (MemoryStream all = new MemoryStream())
                {
                    byte[] part = new byte[8192];
                    for (int n; (n = from.Read(part, 0, part.Length)) > 0 && all.Length < Limit; ) all.Write(part, 0, n);
                    return new JavaScriptSerializer { MaxJsonLength = Limit * 2 }.Deserialize<List<RestorePoint>>(Encoding.UTF8.GetString(all.ToArray())) ?? new List<RestorePoint>();
                }
            }
        }

        /// The elevated side.
        public static int Send(string signal, List<string> delete) { return Send(signal, () => delete == null ? ReadHere() : RemoveHere(delete)); }

        public static int Send(string signal, Func<List<RestorePoint>> read)
        {
            if (!Regex.IsMatch(signal ?? "", @"^Local\\PCOptimizer-[0-9a-f]{32}\z")) return Engine.BitFinished | Engine.BitTweakFailed;
            try
            {
                byte[] b = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(read().Take(500).Select(p => new { p.Number, p.Type, p.Name, p.Ticks })));
                // Anonymous: whoever listens learns nothing about, and gains nothing from, this administrator account.
                using (NamedPipeClientStream to = new NamedPipeClientStream(".", signal.Substring(Local.Length), PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Anonymous))
                {
                    to.Connect(5000);
                    to.Write(b, 0, b.Length);
                    to.Flush();
                }
                return Engine.BitFinished;
            }
            catch (Exception) { return Engine.BitFinished | Engine.BitTweakFailed; }
        }

        /// What Windows wrote down about our own restore point since then: true = created, false = skipped because of a recent one, null = nothing.
        public static bool? Created(DateTime sinceUtc, int waitMs)
        {
            string query = "*[System[Provider[@Name='System Restore'] and (EventID=8194 or EventID=8216) and TimeCreated[@SystemTime>='" + sinceUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture) + "']]]";
            for (int waited = 0; ; waited += 200)
            {
                using (EventLogReader r = new EventLogReader(new EventLogQuery("Application", PathType.LogName, query) { ReverseDirection = true }))
                    for (EventRecord e; (e = r.ReadEvent()) != null; )
                        using (e) if (e.Properties.Count > 1 && Convert.ToString(e.Properties[1].Value) == OurName) return e.Id == 8194;
                if (waited >= waitMs) return null;
                Thread.Sleep(200);
            }
        }
    }
}
