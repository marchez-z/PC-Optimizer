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
                    all.Add(new RestorePoint { Number = Convert.ToUInt32(o["SequenceNumber"]), Type = Convert.ToInt32(o["RestorePointType"]), Name = name.Length > 200 ? name.Substring(0, 200) : name,
                        Ticks = ManagementDateTimeConverter.ToDateTime(Convert.ToString(o["CreationTime"])).ToUniversalTime().Ticks });
                }
            return all.OrderByDescending(p => p.Number).ToList();
        }

        static List<RestorePoint> ReadHere()
        {
            ManagementScope scope = new ManagementScope(@"\\.\root\default");
            scope.Connect();
            return Read(scope);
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
