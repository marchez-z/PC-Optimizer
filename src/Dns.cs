// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace PCOptimizer
{
    /// Finds out which DNS server answers fastest. Only asks questions when the user presses the button; changes nothing.
    public static class Dns
    {
        public class Provider { public string Id; public Txt Name, Note; public string[] V4, V6; }

        /// Fixed: the administrator part accepts only these ids, never an address.
        public static readonly List<Provider> Providers = new List<Provider>
        {
            new Provider { Id = "cloudflare", Name = new Txt("Cloudflare", "Cloudflare"), V4 = new[] { "1.1.1.1", "1.0.0.1" }, V6 = new[] { "2606:4700:4700::1111", "2606:4700:4700::1001" } },
            new Provider { Id = "google", Name = new Txt("Google", "Google"), Note = new Txt("Blocks some sites where the law requires it.", "Blocca alcuni siti dove la legge lo impone."), V4 = new[] { "8.8.8.8", "8.8.4.4" }, V6 = new[] { "2001:4860:4860::8888", "2001:4860:4860::8844" } },
            new Provider { Id = "quad9", Name = new Txt("Quad9", "Quad9"), Note = new Txt("Blocks sites known for malware.", "Blocca i siti noti per malware."), V4 = new[] { "9.9.9.9", "149.112.112.112" }, V6 = new[] { "2620:fe::fe", "2620:fe::9" } },
            new Provider { Id = "adguard", Name = new Txt("AdGuard", "AdGuard"), Note = new Txt("Blocks ads and trackers.", "Blocca pubblicità e tracciatori."), V4 = new[] { "94.140.14.14", "94.140.15.15" }, V6 = new[] { "2a10:50c0::ad1:ff", "2a10:50c0::ad2:ff" } },
            new Provider { Id = "opendns", Name = new Txt("OpenDNS", "OpenDNS"), Note = new Txt("By Cisco. Blocks known phishing sites.", "Di Cisco. Blocca i siti di phishing noti."), V4 = new[] { "208.67.222.222", "208.67.220.220" }, V6 = new[] { "2620:119:35::35", "2620:119:53::53" } }
        };

        /// The connection to the internet and its DNS, read without going online.
        public class Now
        {
            /// Windows' id of the network adapter, "{...}", and its name for people.
            public string Adapter, Name;
            public List<string> V4 = new List<string>(), V6 = new List<string>();
            /// False when the router hands out the DNS.
            public bool ByHand;
            /// The first server is the router itself.
            public bool Router;
            /// The provider in use, or null when it is another one.
            public string Provider;
            /// Why this app must not change the DNS here, or null.
            public string Blocked;
        }

        /// One measured server. Times in milliseconds: sites everybody visits, and names nobody asked for before. 0: never answered.
        /// Id is the provider's, or "now" for a DNS in use that is none of them. A server that stays silent is asked only a few times.
        public class Row
        {
            public string Id;
            public Txt Name;
            public bool InUse;
            public double Known, New;
            public int Asked, Lost;
            /// It answers, but refuses everything: some providers leave out whole countries. Not counted as lost.
            public bool Refused;
        }

        public class Report
        {
            public Now Now;
            public List<Row> Rows = new List<Row>();
            /// Something on the way, usually the router, answers in place of every server. Then changing the DNS changes nothing.
            public bool Intercepted;
            public bool Offline;
            /// Id of a provider that is clearly faster than the DNS in use, or null.
            public string Faster;
        }

        // ----- which DNS is in use -----

        /// What Windows says about the connection to the internet. Made up in the tests.
        public class Facts
        {
            /// Null without a connection.
            public string Adapter, Name;
            public bool Vpn, Policy;
            /// Dialled by Windows itself: a built-in VPN or PPPoE. And no way to the internet over IPv4.
            public bool Dialled, NoV4;
            /// Why nothing may be changed on this PC, or null.
            public string ScanOnly;
            public List<string> Servers = new List<string>(), Routers = new List<string>(), Hand = new List<string>();
            /// Servers Windows has no way to, and servers it is told to ask with encryption.
            public List<string> NoWay = new List<string>(), Encrypted = new List<string>();
        }

        /// Changes nothing and sends nothing.
        public static Now Look() { return Look(Read()); }

        public static Now Look(Facts f)
        {
            Now n = new Now { Adapter = f.Adapter, Name = f.Name };
            foreach (string s in f.Servers.Where(s => !Placeholder(s))) (V6(s) ? n.V6 : n.V4).Add(s);
            List<string> used = n.V4.Concat(n.V6).ToList();
            n.ByHand = f.Hand.Any(h => used.Any(u => Same(h, u)));
            n.Router = used.Count > 0 && f.Routers.Any(r => Same(r, used[0]));
            List<string> counted = used.Where(s => !f.NoWay.Contains(s)).ToList();
            Provider p = Providers.FirstOrDefault(x => counted.Count > 0 && counted.All(s => x.V4.Concat(x.V6).Any(a => Same(a, s))));
            n.Provider = p == null ? null : p.Id;

            // The router's own IPv6 address cannot always be told from another device's, so IPv6 is only judged where there is nothing else.
            List<string> home = (n.V4.Count > 0 ? n.V4 : n.V6).Where(s => Private(s) && !f.Routers.Any(r => Same(r, s))).ToList();
            if (f.ScanOnly != null) n.Blocked = f.ScanOnly;
            else if (f.Adapter == null) n.Blocked = Txt.T("This PC is not connected to the internet.", "Questo PC non è connesso a internet.");
            // Before the policy: some VPNs leave a rule for every name as long as they are on.
            else if (f.Vpn) n.Blocked = Txt.T("A VPN is on, and it brings its own DNS. Turn it off to change the DNS of your connection.", "È attiva una VPN, che usa un suo DNS. Disattivala per cambiare il DNS della tua connessione.");
            else if (f.Policy) n.Blocked = Txt.T("A policy on this PC decides the DNS, so the app leaves it alone.", "Un criterio impostato su questo PC decide il DNS: l'app non lo tocca.");
            else if (f.Dialled) n.Blocked = Txt.T("Windows dials this connection itself: a VPN, or PPPoE. It has its own DNS setting, so the app leaves it alone.", "Questa connessione è avviata da Windows: una VPN o PPPoE. Ha una sua impostazione DNS, quindi l'app non la tocca.");
            // The setter insists on an answer over IPv4, and without it one would change only half.
            else if (f.NoV4) n.Blocked = Txt.T("This connection only has IPv6. The app can compare the servers here, but it cannot change the DNS.", "Questa connessione ha solo IPv6. L'app può confrontare i server, ma non cambiare il DNS.");
            else if (used.Any(Loopback)) n.Blocked = Txt.T("A program on this PC answers the DNS questions, for example an ad blocker or a VPN. The app leaves it alone.", "Alle richieste DNS risponde un programma su questo PC, per esempio un blocca pubblicità o una VPN. L'app non lo tocca.");
            else if (home.Count > 0) n.Blocked = Txt.T("Your DNS is on your own network but is not the router, for example an ad blocker at home. The app leaves it alone.", "Il tuo DNS è nella tua rete ma non è il router, per esempio un blocca pubblicità di casa. L'app non lo tocca.");
            else if (used.Any(u => f.Encrypted.Any(e => Same(e, u)))) n.Blocked = Txt.T("Windows encrypts your DNS questions. Another DNS could switch that off, so the app leaves it alone.", "Windows cifra le tue richieste DNS. Con un altro DNS la cifratura potrebbe disattivarsi: l'app non lo tocca.");
            return n;
        }

        static Facts Read()
        {
            Facts f = new Facts { ScanOnly = Hardware.ScanOnly() };
            // Which adapter Windows would use, whatever is installed. A VPN that takes over the connection shows up here too.
            IPAddress v4 = Mine("1.1.1.1"), v6 = Mine("2606:4700:4700::1111");
            if (v4 == null && v6 == null) return f;
            NetworkInterface card = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(c => c.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(v4 ?? v6)));
            if (card == null) return f;
            IPInterfaceProperties ip = card.GetIPProperties();
            f.Adapter = card.Id;
            f.Name = card.Name;
            f.NoV4 = v4 == null;
            f.Dialled = card.NetworkInterfaceType == NetworkInterfaceType.Ppp;
            // One that carries only some of the traffic can still answer the DNS questions, for example Tailscale.
            f.Vpn = !f.Dialled && IsVpn(card.NetworkInterfaceType, card.Description) || NetworkInterface.GetAllNetworkInterfaces().Any(c => c.Id != card.Id && c.OperationalStatus == OperationalStatus.Up
                && IsVpn(c.NetworkInterfaceType, c.Description) && HasServer(c.GetIPProperties().DnsAddresses.Select(a => a.ToString())));
            f.Servers = ip.DnsAddresses.Select(a => a.ToString()).ToList();
            f.NoWay = f.Servers.Where(s => Mine(s) == null).ToList();
            f.Routers = ip.GatewayAddresses.Select(g => g.Address.ToString()).ToList();
            foreach (string family in new[] { "Tcpip", "Tcpip6" })
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + family + @"\Parameters\Interfaces\" + card.Id)) f.Hand.AddRange(ByHand(k));
            const string policy = @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient", rules = "DnsPolicyConfig";
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(policy)) f.Policy = k != null && !string.IsNullOrWhiteSpace(k.GetValue("NameServer") as string);
            foreach (string path in new[] { policy, @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters" })
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(path + "\\" + rules)) f.Policy |= RuleForAll(k);
            // Microsoft does not describe these keys. If they are missing or empty, nothing is encrypted.
            foreach (string kind in new[] { "DohInterfaceSettings", "DohProfileSettings" })
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\" + card.Id + "\\" + kind)) f.Encrypted.AddRange(Encrypted(k));
            return f;
        }

        /// The address this PC would use to reach another one, or null when there is no way. Asks Windows only: connecting UDP sends nothing.
        static IPAddress Mine(string far)
        {
            IPAddress to = IPAddress.Parse(far);
            try
            {
                using (Socket s = new Socket(to.AddressFamily, SocketType.Dgram, ProtocolType.Udp)) { s.Connect(to, 53); return ((IPEndPoint)s.LocalEndPoint).Address; }
            }
            catch (SocketException) { return null; }
        }

        /// The servers somebody typed in for one adapter: for every network, or (Windows 11) for one network, which can be a key below.
        public static List<string> ByHand(RegistryKey adapter)
        {
            List<string> all = new List<string>();
            if (adapter == null) return all;
            foreach (string name in new[] { "NameServer", "ProfileNameServer" })
                all.AddRange((adapter.GetValue(name) as string ?? "").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries));
            foreach (string network in adapter.GetSubKeyNames())
                using (RegistryKey k = adapter.OpenSubKey(network)) all.AddRange(ByHand(k));
            return all;
        }

        /// Every server with an entry of its own, at any depth: ...\Doh\(address) and ...\Doh6\(address).
        public static List<string> Encrypted(RegistryKey settings)
        {
            List<string> all = new List<string>();
            if (settings == null) return all;
            foreach (string name in settings.GetSubKeyNames())
            {
                IPAddress a;
                if (IPAddress.TryParse(name, out a)) all.Add(name);
                else using (RegistryKey k = settings.OpenSubKey(name)) all.AddRange(Encrypted(k));
            }
            return all;
        }

        /// A name resolution rule for "." covers every name. Rules for a few names, as some VPNs leave behind, do not get in the way.
        public static bool RuleForAll(RegistryKey rules)
        {
            if (rules == null) return false;
            foreach (string rule in rules.GetSubKeyNames())
                using (RegistryKey k = rules.OpenSubKey(rule))
                {
                    object names = k == null ? null : k.GetValue("Name");
                    if ((names as string[] ?? new[] { names as string }).Contains(".")) return true;
                }
            return false;
        }

        /// 53 is Windows' number for a purely virtual adapter, which WireGuard and similar VPNs use. Hyper-V's adapters are ordinary connections.
        public static bool IsVpn(NetworkInterfaceType type, string about)
        {
            return type == NetworkInterfaceType.Ppp || type == NetworkInterfaceType.Tunnel || (int)type == 53
                || Regex.IsMatch(about ?? "", @"\bTAP\b|VPN|Wintun|WireGuard|Tunnel|Tailscale|ZeroTier|NordLynx|\bWARP\b|AnyConnect|Fortinet|PANGP|Hamachi", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        static bool V6(string address) { return address.Contains(":"); }

        static bool Same(string a, string b)
        {
            IPAddress x, y;
            return IPAddress.TryParse(a.Split('%')[0], out x) && IPAddress.TryParse(b.Split('%')[0], out y) && x.Equals(y);
        }

        /// Windows shows these three when a connection has no IPv6 DNS. No server is there.
        static bool Placeholder(string s) { return s.StartsWith("fec0:0:0:ffff::", StringComparison.OrdinalIgnoreCase); }

        /// Whether a second adapter brings a DNS of its own.
        public static bool HasServer(IEnumerable<string> servers) { return servers.Any(s => !Placeholder(s)); }

        static bool Loopback(string s) { return IPAddress.IsLoopback(IPAddress.Parse(s)); }

        static bool Private(string s)
        {
            byte[] b = IPAddress.Parse(s).GetAddressBytes();
            if (b.Length == 16) return (b[0] & 0xFE) == 0xFC || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80);
            return b[0] == 10 || (b[0] == 172 && (b[1] & 0xF0) == 16) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && (b[1] & 0xC0) == 64);
        }

        // ----- one question -----

        /// Sends a question to a server and returns its reply, or null after so many milliseconds. Tests put a made-up network here.
        public static Func<string, byte[], int, byte[]> Ask = Udp;
        public static Func<double> Clock = () => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

        /// "What is the address of this name?", with a number nobody can guess. Type 16 asks for a text, kind 3 for one about the server itself.
        public static byte[] Question(string name, byte type = 1, byte kind = 1)
        {
            List<byte> q = new List<byte>(Random(2)) { 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (string part in name.Split('.')) { q.Add((byte)part.Length); q.AddRange(Encoding.ASCII.GetBytes(part)); }
            q.AddRange(new byte[] { 0, 0, type, 0, kind });
            return q.ToArray();
        }

        public class Reply { public int Code, Addresses; public bool Cut; public string Text = ""; }

        /// Null when the data is damaged or does not belong to the question: then somebody else sent it, or it is late.
        public static Reply Read(byte[] question, byte[] data)
        {
            if (data == null || data.Length < question.Length || data[0] != question[0] || data[1] != question[1]) return null;
            // A reply, to an ordinary question, with exactly one question in it.
            if ((data[2] & 0xF8) != 0x80 || data[4] != 0 || data[5] != 1) return null;
            for (int i = 12; i < question.Length; i++) if (Lower(data[i]) != Lower(question[i])) return null;

            Reply r = new Reply { Code = data[3] & 15, Cut = (data[2] & 2) != 0 };
            int at = question.Length;
            for (int left = data[6] << 8 | data[7]; left > 0; left--)
            {
                at = SkipName(data, at);
                if (at < 0 || at + 10 > data.Length) return r.Cut ? r : null;
                int size = data[at + 8] << 8 | data[at + 9];
                int type = data[at] << 8 | data[at + 1];
                at += 10 + size;
                if (at > data.Length) return r.Cut ? r : null;
                if (type == 1 && size == 4) r.Addresses++;
                else if (type == 16) r.Text += Encoding.ASCII.GetString(data, at - size, size);
            }
            return r;
        }

        static int Lower(byte b) { return b >= 'A' && b <= 'Z' ? b + 32 : b; }

        /// Where a name ends, or -1. A link to an earlier name ends it and is never followed, so links in a circle do no harm.
        static int SkipName(byte[] data, int at)
        {
            while (at < data.Length)
            {
                int n = data[at];
                if (n == 0) return at + 1;
                if (n >= 0xC0) return at + 2;
                if (n > 63) return -1;
                at += n + 1;
            }
            return -1;
        }

        static byte[] Random(int count)
        {
            byte[] b = new byte[count];
            using (RandomNumberGenerator r = RandomNumberGenerator.Create()) r.GetBytes(b);
            return b;
        }

        static byte[] Udp(string server, byte[] question, int timeout)
        {
            IPAddress to = IPAddress.Parse(server);
            try
            {
                using (Socket s = new Socket(to.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
                {
                    // SO_RANDOMIZE_PORT: Windows picks a random free port. Choosing one here could make the firewall ask something.
                    try { s.SetSocketOption(SocketOptionLevel.Socket, (SocketOptionName)0x3005, 1); } catch (SocketException) { }
                    s.Bind(new IPEndPoint(to.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0));
                    // From here on Windows drops whatever another address sends.
                    s.Connect(to, 53);
                    byte[] room = new byte[4096];
                    double end = Clock() + timeout;
                    s.Send(question);
                    for (double left = timeout; left > 0; left = end - Clock())
                    {
                        if (!s.Poll((int)(left * 1000), SelectMode.SelectRead)) return null;
                        int n;
                        try { n = s.Receive(room); }
                        catch (SocketException e) { if (e.SocketErrorCode == SocketError.MessageSize) continue; return null; }
                        byte[] data = room.Take(n).ToArray();
                        if (Read(question, data) != null) return data;
                    }
                }
            }
            catch (SocketException) { }
            return null;
        }

        // ----- the scan -----

        const int Second = 1000, Rounds = 4, NewNames = 11, GiveUp = 3;

        static readonly string[] Sites = { "www.google.com", "www.youtube.com", "store.steampowered.com", "discord.com", "www.twitch.tv", "www.epicgames.com", "www.riotgames.com", "www.reddit.com", "www.wikipedia.org", "www.amazon.com", "www.microsoft.com", "open.spotify.com" };

        /// Reserved for examples in books: no server can exist there (RFC 5737, RFC 3849).
        static readonly string[] Nowhere4 = { "192.0.2.1", "198.51.100.7", "203.0.113.9" }, Nowhere6 = { "2001:db8::1", "2001:db8:51::7", "2001:db8:113::9" };

        class Server
        {
            public string Address;
            public Row Row;
            public List<double> Known = new List<double>(), New = new List<double>();
            /// Unanswered questions in a row.
            public int Silent;
            /// How many of them were refused, and whether something else answers under this address.
            public int Refused;
            public bool Dead { get { return Silent >= GiveUp; } }
            public bool Fake;
            public void GivenUp() { Row.Refused = Refused >= GiveUp; Row.Asked += GiveUp; if (!Row.Refused) Row.Lost += GiveUp; }
        }

        static int turn;

        /// Ends a scan that is still running, for example when the window closes. It then throws OperationCanceledException.
        public static void Stop() { Interlocked.Increment(ref turn); }

        /// Starting a new scan ends the one before, so the servers are never asked twice at once.
        public static Report Scan(Action<string, int, int> progress)
        {
            int mine = Interlocked.Increment(ref turn);
            return Scan(Look(), progress, () => Volatile.Read(ref turn) != mine);
        }

        /// One question at a time, so servers never compete with each other; only the first contact asks all of them together.
        public static Report Scan(Now now, Action<string, int, int> progress, Func<bool> stopped)
        {
            Report report = new Report { Now = now };
            if (now.V4.Count + now.V6.Count == 0 || now.Adapter == null) { report.Offline = true; return report; }
            int step = 0, steps = 1 + Rounds * Sites.Length + NewNames;
            Action<string> say = text =>
            {
                if (stopped()) throw new OperationCanceledException();
                if (progress != null) progress(text, step++, steps);
            };
            say(Txt.T("Looking for the servers", "Cerco i server"));

            // IPv6 only where there is nothing else: comparing one server over both would only say how good the connection is.
            bool v6 = now.V4.Count == 0;
            Server inUse = new Server { Address = v6 ? now.V6[0] : now.V4[0] };
            Provider own = Providers.FirstOrDefault(p => p.Id == now.Provider);
            inUse.Row = new Row { Id = own != null ? own.Id : "now", InUse = true, Name = own != null ? own.Name : now.Router ? new Txt("Your router", "Il tuo router") : new Txt("Your DNS now", "Il tuo DNS attuale") };
            List<Server> all = new List<Server> { inUse };
            all.AddRange(Providers.Where(p => p != own).Select(p => new Server { Address = (v6 ? p.V6 : p.V4)[0], Row = new Row { Id = p.Id, Name = p.Name } }));

            int ghosts = 0;
            List<Action> first = all.Select(s => (Action)(() => { for (int i = 0; i < GiveUp && !stopped(); i++) if (Try(s, Sites[i], true) >= 0) break; })).ToList();
            first.AddRange((v6 ? Nowhere6 : Nowhere4).Select(a => (Action)(() => { for (int i = 0; i < 2 && !stopped(); i++) if (Answer(a, Sites[i]) != null) { Interlocked.Increment(ref ghosts); break; } })));
            first.AddRange(all.Where(s => s.Row.Id != "now").Select(s => (Action)(() => s.Fake = Impostor(s))));
            // Threads of their own: the pool of a small processor would start them one after the other.
            Task.WaitAll(first.Select(a => Task.Factory.StartNew(a, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray());
            if (stopped()) throw new OperationCanceledException();

            foreach (Server s in all) if (s.Dead) s.GivenUp();
            report.Offline = all.All(s => s.Dead && !s.Row.Refused);
            // Two signs, because somebody may use one of the reserved ranges at home against the rules. A provider that refuses everything proves nothing.
            report.Intercepted = !report.Offline && ghosts + all.Count(s => s.Fake && !s.Row.Refused) >= 2;
            // The others would only be the same answers under other names.
            if (report.Intercepted) all.RemoveAll(s => s != inUse);
            report.Rows = all.Select(s => s.Row).ToList();
            if (report.Offline) return report;

            double start = Clock();
            for (int round = 0; round < Rounds; round++)
                foreach (string site in Mix(Sites))
                {
                    say(Txt.T("Known sites", "Siti noti"));
                    // The first round only wakes the servers up. On a slow connection the rounds are shorter: the whole scan stays under 15 seconds.
                    foreach (Server s in Mix(all)) if (!stopped() && Clock() - start < (round == 0 ? 2500 : 7500)) Measure(s, site, true, round > 0);
                }
            for (int i = 0; i < NewNames; i++)
            {
                say(Txt.T("New sites", "Siti nuovi"));
                // Names under .com that do not exist. No server can know them, so each one has to go and ask. The first is again not counted.
                foreach (Server s in Mix(all)) if (!stopped() && Clock() - start < 11500) Measure(s, NewName(), false, i > 0);
            }
            foreach (Server s in all) { s.Row.Known = Middle(s.Known); s.Row.New = Middle(s.New); }
            if (!report.Intercepted) report.Faster = Faster(inUse, all);
            return report;
        }

        static string NewName() { return string.Concat(Random(16).Select(b => (char)('a' + b % 26))) + ".com"; }

        static List<T> Mix<T>(IEnumerable<T> list) { return list.Select(x => new { X = x, At = BitConverter.ToInt32(Random(4), 0) }).OrderBy(x => x.At).Select(x => x.X).ToList(); }

        /// Asks a provider something only its own servers know. True for a wrong answer; silence says nothing, because a firewall may drop unusual questions.
        static bool Impostor(Server s)
        {
            string id = s.Row.Id;
            Reply r = id == "google" ? Answer(s.Address, "test.dns.google.com", 16) : id == "cloudflare" || id == "quad9" ? Answer(s.Address, "id.server", 16, 3) : null;
            if (r == null || r.Cut) return false;
            return r.Code != 0 || (id == "google" ? !r.Text.Contains("Google Public DNS") : id == "quad9" ? !r.Text.Contains("pch.net") : r.Text == "");
        }

        static Reply Answer(string server, string name, byte type = 1, byte kind = 1)
        {
            byte[] q = Question(name, type, kind);
            byte[] data = Ask(server, q, Second);
            return data == null ? null : Read(q, data);
        }

        /// Milliseconds until a usable answer, or -1. A known site must have an address; a new name must be found or be known not to exist.
        static double Try(Server s, string name, bool known)
        {
            double begin = Clock();
            Reply r = Answer(s.Address, name);
            double time = Clock() - begin;
            bool good = r != null && (known ? r.Code == 0 && (r.Addresses > 0 || r.Cut) : r.Code == 0 || r.Code == 3);
            s.Silent = good ? 0 : s.Silent + 1;
            s.Refused = r != null && r.Code == 5 ? s.Refused + 1 : 0;
            return good ? time : -1;
        }

        static void Measure(Server s, string name, bool known, bool count)
        {
            if (s.Dead) return;
            double time = Try(s, name, known);
            if (count)
            {
                s.Row.Asked++;
                if (time < 0) { if (s.Refused == 0) s.Row.Lost++; s.Row.Refused = s.Refused >= GiveUp; }
                else (known ? s.Known : s.New).Add(time);
            }
            // It fell silent before anything was counted.
            else if (s.Dead) s.GivenUp();
        }

        static double At(List<double> times, double part)
        {
            if (times.Count == 0) return 0;
            List<double> t = times.OrderBy(x => x).ToList();
            double at = (t.Count - 1) * part;
            int low = (int)at;
            return low + 1 < t.Count ? t[low] + (t[low + 1] - t[low]) * (at - low) : t[low];
        }

        static double Middle(List<double> times) { return At(times, 0.5); }

        /// How far an ordinary answer is from the middle one.
        static double Spread(List<double> times) { return (At(times, 0.75) - At(times, 0.25)) / 2; }

        static double LostPart(Server s) { return s.Row.Asked == 0 ? 0 : (double)s.Row.Lost / s.Row.Asked; }

        /// Nobody notices less than this many milliseconds.
        internal const double Enough = 5;

        static bool Quicker(List<double> a, List<double> b, int least) { return a.Count >= least && b.Count >= least && Middle(b) - Middle(a) > Math.Max(Enough, Spread(a) + Spread(b)); }

        /// Better in both kinds of names, or the DNS in use keeps losing answers and the other one does not. Otherwise nobody.
        static string Faster(Server now, List<Server> all)
        {
            bool loses = now.Row.Refused || now.Row.Lost >= GiveUp && LostPart(now) >= 0.05;
            List<Server> better = all.Where(s => s != now && !s.Dead && !s.Fake && s.Known.Count >= Sites.Length && (s.Row.Lost <= 1 || LostPart(s) <= LostPart(now) / 4)
                && (loses || (Quicker(s.Known, now.Known, Sites.Length) && Quicker(s.New, now.New, 5)))).ToList();
            if (better.Count == 0) return null;
            // Several are often equally good: then the first of the list, not the winner of a coin toss.
            double best = better.Min(s => Middle(s.Known));
            return better.First(s => Middle(s.Known) <= best + Enough).Row.Id;
        }
    }
}
