// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace PCOptimizer
{
    /// Sets the DNS server of the connection to the internet, as administrator, and puts the earlier one back.
    /// Only the DNS page chooses a server. In the scan it shows up only while it can be undone.
    public class DnsTweak : Tweak
    {
        public enum Heard { Nothing, Refused, Sites }

        /// Everything it touches, so that tests can use a made-up PC.
        public class Pc
        {
            public RegistryHive Hive = RegistryHive.LocalMachine;
            public string Root = @"SYSTEM\CurrentControlSet\";
            public Func<Dns.Now> Look = Dns.Look;
            /// Whether Windows has this adapter right now. An unplugged or disabled one keeps its settings in the registry.
            public Func<string, bool> Connected = id => NetworkInterface.GetAllNetworkInterfaces().Any(n => n.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            /// Adapter, IPv6 or IPv4, and the servers with commas between them. Empty = automatic.
            public Action<string, bool, string> Set = SetServers;
            /// The administrator part starts without knowing the PC, and then Look cannot tell whether a company manages it.
            public Action Prepare = Hardware.Read;
            /// Whether Windows can find a few well-known names, and what these servers make of them.
            public Func<bool> Works = NamesFound;
            public Func<string[], Heard> Answers = Listen;
            /// Milliseconds between two looks at whether Windows wrote a change down.
            public int Pause = 100;
            /// Makes Windows forget the answers of the earlier server.
            public Action Flush = () => DnsFlushResolverCache();
        }

        /// How the administrator part says what went wrong. Its exit code has room for one Windows error number.
        public const int NoAnswer = 9002, Refused = 9005, Offline = 1231, Moved = 1229, Stuck = 1359, Left = 5023, Ignored = 50;
        const string Text = "String:";
        static readonly Regex Key = new Regex(@"^(\{[0-9A-F]{8}(?:-[0-9A-F]{4}){3}-[0-9A-F]{12}\})\|IPv([46])\z", RegexOptions.CultureInvariant);
        static readonly string[] Names = { "www.microsoft.com", "www.google.com", "www.cloudflare.com" };
        static readonly bool[] Kinds = { false, true };

        class Part { public string Adapter, Value; public bool V6; }

        readonly Pc pc;
        Dictionary<string, string> originals;
        /// Id of the provider to set, or null when nobody chose one.
        public string Asked { get; private set; }

        public DnsTweak(Pc pc)
        {
            this.pc = pc;
            Id = "dns"; Section = Section.Network; Level = Level.Extra; Admin = true;
            Title = new Txt("DNS server", "Server DNS");
            Why = new Txt("Finds the addresses of sites and game servers. It does not lower the ping during a match.", "Trova gli indirizzi di siti e server di gioco. Non abbassa il ping durante la partita.");
            Present = () => false;
        }

        /// The administrator part also hands over the saved originals: it changes nothing that could not be put back.
        public DnsTweak Choose(string provider, Dictionary<string, string> saved = null) { Asked = provider; originals = saved; return this; }

        // ----- reading -----

        static string KeyOf(string adapter, bool v6) { return adapter.ToUpperInvariant() + (v6 ? "|IPv6" : "|IPv4"); }

        RegistryKey Open(string path)
        {
            using (RegistryKey b = RegistryKey.OpenBaseKey(pc.Hive, RegistryView.Registry64)) return b.OpenSubKey(pc.Root + path);
        }

        static string Folder(string adapter, bool v6) { return @"Services\Tcpip" + (v6 ? "6" : "") + @"\Parameters\Interfaces\" + adapter; }

        /// The adapter has to be one that Windows knows, whoever names it.
        bool Exists(string adapter)
        {
            if (adapter == null || !Key.IsMatch(KeyOf(adapter, false))) return false;
            using (RegistryKey k = Open(Folder(adapter, false))) return k != null;
        }

        string Read(string adapter, bool v6, string name = "NameServer")
        {
            return new RegValue { Hive = pc.Hive, Path = pc.Root + Folder(adapter, v6), Name = name, Kind = RegistryValueKind.String }.Encode();
        }

        /// Windows 11 can also have a DNS for one Wi-Fi network only. It counts while the adapter itself has none, so it is never changed.
        bool OwnPerNetwork(string adapter, bool v6) { return Servers(Read(adapter, v6, "ProfileNameServer")).Length > 0; }

        /// The name in Windows' network settings, in quotation marks.
        string NameOf(string adapter)
        {
            using (RegistryKey k = Open(@"Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}\" + adapter + @"\Connection")) return "\"" + ((k == null ? null : k.GetValue("Name") as string) ?? "?") + "\"";
        }

        static string[] Servers(string value) { return value == RegValue.Missing ? new string[0] : value.Substring(Text.Length).Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries); }

        /// Servers of one kind that can also be put back: at most four real addresses of single computers.
        static bool Valid(string value, bool v6)
        {
            if (value != RegValue.Missing && !value.StartsWith(Text, StringComparison.Ordinal) || value.Length > 256) return false;
            string[] all = Servers(value);
            return all.Length <= 4 && all.All(s => IsServer(s, v6));
        }

        static bool IsServer(string s, bool v6)
        {
            IPAddress a;
            // TryParse alone also takes "1", "0x7f.1" and "[::1]:53".
            if (!Regex.IsMatch(s, v6 ? @"^[0-9A-Fa-f:.]+(%[0-9]{1,9})?\z" : @"^(0|[1-9][0-9]{0,2})(\.(0|[1-9][0-9]{0,2})){3}\z") || !IPAddress.TryParse(s, out a) || IPAddress.IsLoopback(a)) return false;
            if (v6) return a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6Multicast && !a.IsIPv4MappedToIPv6 && !a.Equals(IPAddress.IPv6Any);
            byte first = a.GetAddressBytes()[0];
            return first > 0 && first < 224;
        }

        static string Plain(string server) { IPAddress a; return IPAddress.TryParse(server, out a) ? a.ToString() : server; }
        /// "Not set" and "empty" both mean automatic, and Windows may write a list in its own way.
        static bool Same(string a, string b) { return Servers(a).Select(Plain).SequenceEqual(Servers(b).Select(Plain)); }

        static Dns.Provider ProviderOf(string value)
        {
            return Dns.Providers.FirstOrDefault(p => new[] { p.V4, p.V6 }.Any(own => Same(value, Text + string.Join(",", own))));
        }

        Dns.Provider Wanted { get { return Dns.Providers.FirstOrDefault(p => p.Id == Asked); } }

        /// Checks undo data, which any program can edit, before the first of it is used.
        static List<Part> Parts(Dictionary<string, string> saved)
        {
            List<Part> all = new List<Part>();
            foreach (KeyValuePair<string, string> p in saved)
            {
                Match m = Key.Match(p.Key);
                bool v6 = m.Groups[2].Value == "6";
                if (!m.Success || p.Value == null || !Valid(p.Value, v6)) throw new InvalidDataException(Txt.T("The saved DNS cannot be used, so the DNS stays as it is.", "Il DNS salvato non è utilizzabile, quindi il DNS resta com'è."));
                all.Add(new Part { Adapter = m.Groups[1].Value, V6 = v6, Value = p.Value });
            }
            return all;
        }

        bool Back(Part p) { return Same(Read(p.Adapter, p.V6), p.Value); }

        // ----- for the scan and the pages -----

        public override string Blocked()
        {
            if (Asked == null) return (IsOn() ? Current() + ". " : "") + Txt.T("Choose the server on the DNS page.", "Scegli il server nella pagina DNS.");
            if (Wanted == null) return Txt.T("This DNS server is not on the app's list.", "Questo server DNS non è nella lista dell'app.");
            Dns.Now now = pc.Look();
            if (now.Blocked != null) return now.Blocked;
            if (!Exists(now.Adapter)) return Txt.T("No internet connection was found.", "Non è stata trovata una connessione a internet.");
            if (Kinds.Any(v6 => !Valid(Read(now.Adapter, v6), v6))) return Txt.T("The DNS in use is unusual and could not be put back later.", "Il DNS in uso è insolito e non si potrebbe ripristinare.");
            return null;
        }

        /// IPv4 decides. IPv6 is only set where it works, and always before IPv4, so that a change cut short does not look finished.
        public override bool IsOn()
        {
            string adapter = pc.Look().Adapter;
            Dns.Provider p = Exists(adapter) ? ProviderOf(Read(adapter, false)) : null;
            return p != null && (Asked == null || p.Id == Asked);
        }

        public override string Current()
        {
            string adapter = pc.Look().Adapter;
            return !Exists(adapter) ? Txt.T("No connection", "Nessuna connessione") : Show(Read(adapter, false));
        }

        public override Dictionary<string, string> Capture()
        {
            string adapter = pc.Look().Adapter;
            Dictionary<string, string> now = new Dictionary<string, string>();
            if (Exists(adapter)) foreach (bool v6 in Kinds) now[KeyOf(adapter, v6)] = Read(adapter, v6);
            return now;
        }

        /// Never an address: this ends up in the history.
        protected override string Show(string value)
        {
            Dns.Provider p = ProviderOf(value);
            return p != null ? p.Name.ToString() : Servers(value).Length == 0 ? Txt.T("automatic", "automatico") : Txt.T("another server", "un altro server");
        }

        public override string Proof(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            return string.Join(", ", before.Where(p => after.ContainsKey(p.Key) && !Same(p.Value, after[p.Key])).Select(p => Label(p.Key) + ": " + Show(p.Value) + " → " + Show(after[p.Key])));
        }

        /// What undo puts back, with the addresses. Only for the screen. Null when nothing is left to put back.
        public string Before(Dictionary<string, string> saved)
        {
            List<Part> all = Parts(saved).Where(p => Exists(p.Adapter) && !Back(p)).ToList();
            if (all.Count == 0) return null;
            string automatic = Txt.T("automatic", "automatico"), here = (pc.Look().Adapter ?? "").ToUpperInvariant();
            Func<Part, string> one = p => Servers(p.Value).Length > 0 ? string.Join(", ", Servers(p.Value)) : OwnPerNetwork(p.Adapter, p.V6) ? Txt.T("the one set for this network in Windows", "quello impostato in Windows per questa rete") : automatic;
            // The adapter is only named when it is not simply the one in use.
            return string.Join("\n", all.GroupBy(p => p.Adapter).Select(g => (g.Key == here ? "" : NameOf(g.Key) + ": ")
                + (g.All(p => one(p) == automatic) ? Txt.T("automatic, from the router", "automatico, dal router") : string.Join("; ", g.Select(p => "IPv" + (p.V6 ? "6" : "4") + ": " + one(p))))));
        }

        /// The adapter in use may be another one by now, so every saved one is read again. One that left Windows for good has nothing to restore.
        public override bool Restored(Dictionary<string, string> saved, Dictionary<string, string> now) { return Parts(saved).All(p => !Exists(p.Adapter) || Back(p)); }

        public override string Gone(Dictionary<string, string> saved, Dictionary<string, string> now)
        {
            List<Part> all = Parts(saved);
            Func<Func<Part, bool>, string> names = which => string.Join(", ", all.Where(which).Select(p => NameOf(p.Adapter)).Distinct());
            string away = names(p => Exists(p.Adapter) && !pc.Connected(p.Adapter) && !Back(p)), removed = names(p => !Exists(p.Adapter));
            return ((away == "" ? "" : Txt.T("Unplugged or turned off: ", "Scollegato o disattivato: ") + away + Txt.T(". Connect it, then undo once more: its old DNS stays saved. ", ". Collegalo, poi ripristina di nuovo: il suo vecchio DNS resta salvato. "))
                + (removed == "" ? "" : Txt.T("No longer in this PC: ", "Non più in questo PC: ") + removed + ".")).Trim();
        }

        /// False when this server was already in use before.
        public override bool CanUndo(Dictionary<string, string> saved)
        {
            Dns.Provider p = saved.Where(s => s.Key.EndsWith("|IPv4")).Select(s => ProviderOf(s.Value)).FirstOrDefault();
            return p == null || p.Id != Asked;
        }

        public override string Explain(int code)
        {
            switch (code)
            {
                case NoAnswer: return Txt.T("The new DNS did not answer here, so your old one is back.", "Il nuovo DNS qui non ha risposto, quindi è tornato quello vecchio.");
                case Refused: return Txt.T("The new DNS does not work with your connection, so your old one is back.", "Il nuovo DNS non funziona con la tua connessione, quindi è tornato quello vecchio.");
                case Offline: return Txt.T("No site could be found, not even with your old DNS. Check the internet connection. Your DNS is the same as before.", "Non è stato trovato nessun sito, nemmeno con il tuo vecchio DNS. Controlla la connessione a internet. Il tuo DNS è quello di prima.");
                case Moved: return Txt.T("The PC switched to another connection meanwhile, so nothing was changed. Try again.", "Nel frattempo il PC è passato a un'altra connessione, quindi non è stato modificato nulla. Riprova.");
                case Left:
                    // The administrator part found the reason, but only its number comes back. It is usually still there to be read.
                    string reason = null;
                    try { reason = Blocked(); } catch (Exception) { }
                    return Txt.T("Nothing was changed. ", "Non è stato modificato nulla. ") + (reason ?? Txt.T("Something on this PC changed while Windows asked for permission, for example a VPN. Try again.", "Qualcosa su questo PC è cambiato mentre Windows chiedeva il permesso, per esempio una VPN. Riprova."));
                case Ignored: return Txt.T("Windows did not accept the new DNS, so your DNS is the same as before.", "Windows non ha accettato il nuovo DNS, quindi il tuo DNS è quello di prima.");
                case Stuck: return Txt.T("The new DNS did not answer here, and your old one could not be put back. Press Undo DNS change.", "Il nuovo DNS qui non ha risposto e non è stato possibile ripristinare quello vecchio. Premi Ripristina il vecchio DNS.");
                case 0: return Txt.T("The change was interrupted or refused, and the new DNS was not checked. If it is in use and sites do not open, press Undo DNS change.", "La modifica è stata interrotta o rifiutata e il nuovo DNS non è stato controllato. Se è in uso e i siti non si aprono, premi Ripristina il vecchio DNS.");
            }
            return null;
        }

        // ----- as administrator -----

        public override void Apply()
        {
            Dns.Provider p = Wanted;
            // From here to the first Put nothing is changed, and Left says so.
            if (p == null || originals == null) throw new Win32Exception(Left);
            pc.Prepare();
            string adapter = pc.Look().Adapter;
            // Wi-Fi can become cable while Windows asks for permission.
            if (!Exists(adapter) || Kinds.Any(v6 => !originals.ContainsKey(KeyOf(adapter, v6)))) throw new Win32Exception(Moved);
            try { Parts(originals); } catch (InvalidDataException) { throw new Win32Exception(Left); }
            if (Blocked() != null) throw new Win32Exception(Left);

            string old4 = Read(adapter, false), old6 = Read(adapter, true);
            bool worked = pc.Works();
            // Asked before the change too, so that names usually never stop working. A broken old DNS may be replaced.
            Heard heard = pc.Answers(p.V4);
            int why = heard == Heard.Refused ? Refused : worked ? NoAnswer : Offline;
            if (heard != Heard.Sites) throw new Win32Exception(why);
            bool six = pc.Answers(p.V6) == Heard.Sites, good = false;
            try
            {
                if (six) Put(adapter, true, Text + string.Join(",", p.V6));
                Put(adapter, false, Text + string.Join(",", p.V4));
                pc.Flush();
                good = pc.Works() && pc.Answers(p.V4) == Heard.Sites;
            }
            finally { if (!good) PutBack(adapter, old4, old6); }
            if (!good) throw new Win32Exception(why);
        }

        /// Leaves alone what is already as wanted. Microsoft does not say that an empty list means automatic, nor how fast Windows writes it down, so it is read back.
        void Put(string adapter, bool v6, string value)
        {
            if (Same(Read(adapter, v6), value)) return;
            pc.Set(adapter, v6, string.Join(",", Servers(value)));
            for (int tries = 0; !Same(Read(adapter, v6), value); tries++)
            {
                if (tries == 20) throw new Win32Exception(Ignored);
                Thread.Sleep(pc.Pause);
            }
        }

        void PutBack(string adapter, string old4, string old6)
        {
            try
            {
                Put(adapter, false, old4);
                Put(adapter, true, old6);
                pc.Flush();
            }
            catch (Exception) { throw new Win32Exception(Stuck); }
        }

        public override void Restore(Dictionary<string, string> saved)
        {
            Exception first = null;
            foreach (Part p in Parts(saved))
                try { if (Exists(p.Adapter) && pc.Connected(p.Adapter)) Put(p.Adapter, p.V6, p.Value); }
                catch (Exception e) { first = first ?? e; }
            pc.Flush();
            if (first != null) throw first;
        }

        // ----- Windows -----

        /// DNS_INTERFACE_SETTINGS, version 1.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct Settings
        {
            public uint Version;
            public ulong Flags;
            [MarshalAs(UnmanagedType.LPWStr)] public string Domain, NameServer, SearchList;
            public uint RegistrationEnabled, RegisterAdapterName, EnableLlmnr, QueryAdapterName;
            [MarshalAs(UnmanagedType.LPWStr)] public string ProfileNameServer;
        }

        [DllImport("iphlpapi.dll")] static extern int SetInterfaceDnsSettings(Guid adapter, [In] ref Settings settings);
        [DllImport("dnsapi.dll")] static extern bool DnsFlushResolverCache();

        /// The documented way, one kind of address at a time. It touches only the adapter's own server list.
        static void SetServers(string adapter, bool v6, string servers)
        {
            Settings s = new Settings { Version = 1, Flags = v6 ? 3u : 2u, NameServer = servers };
            int code = SetInterfaceDnsSettings(new Guid(adapter), ref s);
            if (code != 0) throw new Win32Exception(code);
        }

        static bool NamesFound()
        {
            // Just after a change Windows can need a moment.
            for (Stopwatch w = Stopwatch.StartNew(); w.ElapsedMilliseconds < 5000; Thread.Sleep(300))
            {
                DnsFlushResolverCache();
                List<Task<IPAddress[]>> all = Names.Select(n => System.Net.Dns.GetHostAddressesAsync(n)).ToList();
                for (long end = w.ElapsedMilliseconds + 2500; all.Count > 0 && w.ElapsedMilliseconds < end; )
                {
                    int i = Task.WaitAny(all.ToArray(), 500);
                    if (i < 0) continue;
                    if (all[i].Status == TaskStatus.RanToCompletion && all[i].Result.Length > 0) return true;
                    all.RemoveAt(i);
                }
            }
            return false;
        }

        /// The best that any of these servers makes of a few well-known names. A refusal is no silence: some providers leave out whole countries.
        public static Heard Listen(string[] servers)
        {
            return servers.AsParallel().Select(s =>
            {
                Heard best = Heard.Nothing;
                foreach (string name in Names)
                {
                    byte[] question = Dns.Question(name);
                    Dns.Reply r = Dns.Read(question, Dns.Ask(s, question, 1000));
                    if (r != null && r.Code == 0 && r.Addresses > 0) return Heard.Sites;
                    if (r != null && r.Code == 5) best = Heard.Refused;
                }
                return best;
            }).Max();
        }
    }

    public partial class Engine
    {
        public Func<DnsTweak> MakeDns = () => new DnsTweak(new DnsTweak.Pc());

        /// Uses the servers of one of Dns.Providers. Undo covers it, so there is no restore point and no talk of one.
        public RunReport SetDns(string providerId)
        {
            return Logged("apply", () =>
            {
                RunReport rep = DoApply(new List<Tweak> { MakeDns().Choose(providerId ?? "") }, false, false);
                rep.RestoreSkipped = false;
                return rep;
            });
        }

        public RunReport UndoDns() { return Undo(new List<Tweak> { MakeDns() }); }

        /// What UndoDns puts back, in words, to be shown before it is pressed. Null when there is nothing to undo or the undo data makes no sense.
        public string OldDns()
        {
            DnsTweak t = MakeDns();
            try { return Journal.Has(t.Id) ? t.Before(Journal.Load(t.Id)) : null; } catch (Exception) { return null; }
        }
    }
}
