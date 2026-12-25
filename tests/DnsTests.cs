// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using PCOptimizer;

static partial class Tests
{
    /// A made-up network with its own clock, so a scan of 15 seconds takes no time.
    class FakeNet
    {
        /// Milliseconds for a known and for a new name, by address; a missing address never answers. Every loses-th answer gets lost.
        public Dictionary<string, double[]> Speed = new Dictionary<string, double[]>();
        public Dictionary<string, int> Loses = new Dictionary<string, int>();
        public Dictionary<string, int> Asked = new Dictionary<string, int>();
        public double Now;
        /// How much answers differ from one another, in milliseconds.
        public double Shake = 1;
        public Func<byte[], byte[]> Reply = q => DnsAnswer(q, 0, 1);
        /// What a server says when asked who it is; null keeps silent.
        public Dictionary<string, string> Who = new Dictionary<string, string> { { "1.1.1.1", "MXP" }, { "8.8.8.8", "Thanks for using Google Public DNS." }, { "9.9.9.9", "res100.mxp1.rrdns.pch.net" } };
        /// These answer everything with "refused".
        public List<string> Refuse = new List<string>();

        public byte[] Ask(string server, byte[] question, int timeout)
        {
            lock (this)
            {
                int n;
                Asked.TryGetValue(server, out n);
                Asked[server] = ++n;
                double[] ms;
                int loses;
                if (!Speed.TryGetValue(server, out ms) || (Loses.TryGetValue(server, out loses) && n % loses == 0)) { Now += timeout; return null; }
                if (Refuse.Contains(server)) { Now += ms[0]; return DnsAnswer(question, 5, 0); }
                if (question[question.Length - 3] == 16) { string who; Now += ms[0]; return Who.TryGetValue(server, out who) ? who == null ? null : DnsText(question, who) : DnsAnswer(question, 4, 0); }
                // New names are 16 letters under .com.
                bool made = question[12] == 16;
                Now += (made ? ms[1] : ms[0]) + (n % 5 - 2) * Shake;
                return made ? DnsAnswer(question, 3, 0) : Reply(question);
            }
        }

        public Dns.Report Scan(Dns.Now now, Action<string, int, int> progress = null, Func<bool> stopped = null)
        {
            Func<string, byte[], int, byte[]> ask = Dns.Ask;
            Func<double> clock = Dns.Clock;
            Dns.Ask = Ask;
            Dns.Clock = () => { lock (this) return Now; };
            try { return Dns.Scan(now, progress, stopped ?? (() => false)); } finally { Dns.Ask = ask; Dns.Clock = clock; }
        }
    }

    /// A correct reply with so many addresses, each pointing back at the name in the question.
    static byte[] DnsAnswer(byte[] question, int code, int addresses)
    {
        List<byte> d = new List<byte>(question);
        d[2] = 0x81; d[3] = (byte)(0x80 | code); d[7] = (byte)addresses;
        for (int i = 0; i < addresses; i++) d.AddRange(new byte[] { 0xC0, 12, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 198, 18, 0, 1 });
        return d.ToArray();
    }

    static byte[] DnsText(byte[] question, string text)
    {
        List<byte> d = new List<byte>(DnsAnswer(question, 0, 0));
        d[7] = 1;
        d.AddRange(new byte[] { 0xC0, 12, 0, 16, 0, question[question.Length - 1], 0, 0, 0, 0, 0, (byte)(text.Length + 1), (byte)text.Length });
        d.AddRange(System.Text.Encoding.ASCII.GetBytes(text));
        return d.ToArray();
    }

    static byte[] With(byte[] data, int at, byte value) { byte[] d = (byte[])data.Clone(); d[at] = value; return d; }

    /// A home network: the router is also the DNS server.
    static Dns.Facts HomeNet(params string[] servers)
    {
        return new Dns.Facts { Adapter = "{A}", Name = "Ethernet", Servers = servers.ToList(), Routers = new List<string> { "192.168.1.1", "fe80::1%7" } };
    }

    static void DnsTests()
    {
        Check(Dns.Providers.Select(p => p.Id).Distinct().Count() == Dns.Providers.Count, "dns: every provider has its own id");
        Check(Dns.Providers.All(p => p.V4.Concat(p.V6).All(a => { System.Net.IPAddress x; return System.Net.IPAddress.TryParse(a, out x) && x.ToString() == a; })), "dns: every address is written the way Windows writes it");
        DnsReplyTests();
        DnsLookTests();
        DnsScanTests();
    }

    static void DnsReplyTests()
    {
        byte[] q = Dns.Question("www.example.com"), good = DnsAnswer(q, 0, 2);
        Dns.Reply r = Dns.Read(q, good);
        Check(q.Length == 33 && r != null && r.Code == 0 && r.Addresses == 2 && !r.Cut, "dns reply: a good one is understood");
        Check(Enumerable.Range(0, 20).Select(i => Dns.Question("a.com")).Select(x => x[0] << 8 | x[1]).Distinct().Count() > 15, "dns question: every one has another number");
        byte[] odd = With(good, good.Length - 5, 3).Take(good.Length - 1).ToArray();
        Check(Dns.Read(q, odd) != null && Dns.Read(q, odd).Addresses == 1, "dns reply: an address of three numbers is none");
        Check(Dns.Read(q, DnsAnswer(q, 3, 0)).Code == 3, "dns reply: 'no such name' is understood");
        byte[] loud = (byte[])good.Clone();
        for (int i = 13; i < 16; i++) loud[i] -= 32;
        Check(Dns.Read(q, loud) != null, "dns reply: capital letters in the name do not matter");
        Check(Dns.Read(q, With(good, 0, (byte)(good[0] + 1))) == null && Dns.Read(q, With(good, 1, (byte)(good[1] + 1))) == null, "dns reply: another number is refused");
        Check(Dns.Read(q, With(good, 18, (byte)'q')) == null && Dns.Read(q, With(good, q.Length - 3, 28)) == null, "dns reply: the answer to another question is refused");
        Check(Dns.Read(q, q) == null && Dns.Read(q, With(good, 5, 0)) == null && Dns.Read(q, With(good, 5, 2)) == null, "dns reply: a question, or one with no or two questions in it, is refused");
        Check(Dns.Read(q, null) == null && Dns.Read(q, new byte[0]) == null && Enumerable.Range(0, good.Length).All(n => Dns.Read(q, good.Take(n).ToArray()) == null), "dns reply: cut anywhere without saying so, it is refused");
        Dns.Reply cut = Dns.Read(q, With(good, 2, 0x83).Take(good.Length - 5).ToArray());
        Check(cut != null && cut.Cut && cut.Addresses == 1, "dns reply: one that says it was shortened still counts");
        // The name of the first answer points at itself, or one byte further.
        Check(Dns.Read(q, With(good, q.Length + 1, (byte)q.Length)) != null && Dns.Read(q, With(good, q.Length + 1, (byte)(q.Length + 1))) != null, "dns reply: names that point in a circle end the reading");
        Check(Dns.Read(q, With(good, q.Length, 0x80)) == null && Dns.Read(q, With(With(good, 6, 255), 7, 255)) == null, "dns reply: impossible names and counts are refused");
        byte[] who = Dns.Question("id.server", 16, 3);
        Check(Dns.Read(who, DnsText(who, "MXP")).Text.Contains("MXP") && Dns.Read(Dns.Question("id.server"), DnsText(who, "MXP")) == null, "dns reply: a text is read, and only for the question about it");
        Random random = new Random(6);
        bool threw = false;
        for (int i = 0; i < 20000 && !threw; i++)
        {
            byte[] bad = DnsAnswer(q, 0, 3);
            if (i % 2 == 0) for (int k = random.Next(1, 6); k > 0; k--) bad[random.Next(bad.Length)] = (byte)random.Next(256);
            else { byte[] tail = new byte[random.Next(5000)]; random.NextBytes(tail); bad = DnsAnswer(q, 0, 0).Concat(tail).ToArray(); bad[6] = (byte)random.Next(256); bad[7] = (byte)random.Next(256); }
            try { Dns.Read(q, bad); } catch (Exception) { threw = true; }
        }
        Check(!threw, "dns reply: 20000 damaged ones cause no error");
    }

    static void DnsLookTests()
    {
        Dns.Now n = Dns.Look(HomeNet("192.168.1.1", "fec0:0:0:ffff::1%1", "fec0:0:0:ffff::2%1", "FEC0:0:0:FFFF::3%1"));
        Check(n.Blocked == null && n.Router && !n.ByHand && n.Provider == null && n.V4.Count == 1 && n.V6.Count == 0, "dns now: a home router is fine, Windows' placeholders are left out");
        Dns.Facts f = HomeNet("1.0.0.1", "1.1.1.1");
        f.Hand.AddRange(new[] { "1.0.0.1", "1.1.1.1" });
        n = Dns.Look(f);
        Check(n.Provider == "cloudflare" && n.ByHand && !n.Router && n.Blocked == null && n.V4[0] == "1.0.0.1", "dns now: a provider set by hand is recognised, in Windows' order");
        Check(!Dns.Look(HomeNet("1.1.1.1", "192.168.1.1")).Router, "dns now: the router as the second server is not called the one in use");
        f = HomeNet("1.1.1.1");
        f.Hand.Add("9.9.9.9");
        Check(!Dns.Look(f).ByHand, "dns now: an old entry that is not in use does not count as set by hand");
        Check(Dns.Look(HomeNet("1.1.1.1", "8.8.8.8")).Provider == null && Dns.Look(HomeNet("81.0.0.1")).Provider == null, "dns now: a mix, or an unknown server, is no provider");
        f = HomeNet("1.1.1.1", "2001:db8::5");
        bool mixed = Dns.Look(f).Provider == null;
        f.NoWay.Add("2001:db8::5");
        Check(mixed && Dns.Look(f).Provider == "cloudflare", "dns now: another IPv6 server counts, unless Windows has no way to it");
        f = HomeNet("2606:4700:4700::1111");
        Check(Dns.Look(f).Provider == "cloudflare", "dns now: a provider over IPv6 only");

        Func<Dns.Facts, string, bool> blocked = (x, word) => { string b = Dns.Look(x).Blocked; return b != null && b.Contains(word); };
        Check(blocked(new Dns.Facts(), "not connected"), "dns blocked: no connection");
        f = HomeNet("192.168.1.1"); f.Vpn = true;
        Check(blocked(f, "VPN is on"), "dns blocked: a VPN");
        f = HomeNet("192.168.1.1"); f.Policy = true;
        Check(blocked(f, "policy"), "dns blocked: a policy");
        f.Vpn = true;
        Check(blocked(f, "VPN is on"), "dns blocked: a VPN that brings a rule for every name is named, not the rule");
        f = HomeNet("81.0.0.1"); f.Dialled = true;
        Check(blocked(f, "PPPoE"), "dns blocked: a connection that Windows dials is not simply called a VPN");
        f = HomeNet("2001:db8::53"); f.NoV4 = true;
        Check(blocked(f, "only has IPv6"), "dns blocked: only IPv6, where the setter would refuse every server");
        f.NoV4 = false;
        Check(Dns.Look(f).Blocked == null, "dns blocked: not when only the DNS is IPv6");
        Check(!Dns.HasServer(new[] { "fec0:0:0:ffff::1%1" }) && !Dns.HasServer(new string[0]) && Dns.HasServer(new[] { "fec0:0:0:ffff::1%1", "100.100.100.100" }), "dns vpn: next to the connection it counts only with a DNS of its own");
        f = HomeNet("192.168.1.1"); f.ScanOnly = "managed"; f.Vpn = true;
        Check(blocked(f, "managed"), "dns blocked: a company's PC, before anything else");
        Check(new[] { "127.0.0.1", "127.0.2.2", "::1" }.All(s => blocked(HomeNet(s), "program on this PC")) && blocked(HomeNet("192.168.1.1", "127.0.0.1"), "program on this PC"), "dns blocked: a program on this PC, also as the second server");
        Check(new[] { "192.168.1.53", "10.0.0.2", "172.16.0.9", "172.31.0.9", "100.100.100.100", "fd00::53" }.All(s => blocked(HomeNet(s), "ad blocker at home")) && blocked(HomeNet("192.168.1.1", "192.168.1.53"), "ad blocker at home"), "dns blocked: another device at home, also as the second server");
        Check(new[] { "172.32.0.1", "100.128.0.1", "192.169.0.1", "11.0.0.1", "fe80::1%7" }.All(s => Dns.Look(HomeNet(s)).Blocked == null) && Dns.Look(HomeNet("192.168.1.1", "fd00::1")).Blocked == null, "dns blocked: not for public servers, nor for the router's IPv6 address");
        f = HomeNet("1.1.1.1"); f.Encrypted.Add("1.1.1.1");
        bool secret = blocked(f, "encrypts");
        f.Encrypted[0] = "9.9.9.9";
        Check(secret && Dns.Look(f).Blocked == null, "dns blocked: encryption is on for the server in use, not for an old one");
        Txt.Italian = true;
        f = HomeNet("127.0.0.1");
        bool italian = blocked(f, "programma su questo PC");
        Txt.Italian = false;
        Check(italian, "dns blocked: in Italian too");

        System.Net.NetworkInformation.NetworkInterfaceType wire = System.Net.NetworkInformation.NetworkInterfaceType.Ethernet;
        Check(new[] { "TAP-Windows Adapter V9", "WireGuard Tunnel", "Cisco AnyConnect Virtual Miniport Adapter", "ProtonVPN Tunnel" }.All(a => Dns.IsVpn(wire, a)) && Dns.IsVpn((System.Net.NetworkInformation.NetworkInterfaceType)53, "Something"), "dns vpn: known by type or name");
        Check(!new[] { "Realtek Gaming 2.5GbE Family Controller", "Hyper-V Virtual Ethernet Adapter", "Intel(R) Wi-Fi 6E AX211 160MHz", "Killer E3100G", "Remote NDIS based Internet Sharing Device", null }.Any(a => Dns.IsVpn(wire, a)), "dns vpn: ordinary adapters are not taken for one");

        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Scratch + @"\DnsLook"))
        {
            Check(Dns.ByHand(k).Count == 0 && Dns.ByHand(null).Count == 0 && !Dns.RuleForAll(k) && !Dns.RuleForAll(null), "dns registry: nothing set, nothing found");
            k.SetValue("NameServer", "9.9.9.9,149.112.112.112");
            using (RegistryKey net = k.CreateSubKey("5745")) net.SetValue("ProfileNameServer", "8.8.8.8 8.8.4.4");
            Check(Dns.ByHand(k).SequenceEqual(new[] { "9.9.9.9", "149.112.112.112", "8.8.8.8", "8.8.4.4" }), "dns registry: servers for every network and for a single one are both found");
            using (RegistryKey rule = k.CreateSubKey("{1}")) rule.SetValue("Name", new[] { ".example.net" });
            bool some = Dns.RuleForAll(k);
            using (RegistryKey rule = k.CreateSubKey("{2}")) rule.SetValue("Name", new[] { "." });
            Check(!some && Dns.RuleForAll(k), "dns registry: only a rule for every name counts as a policy");
            using (RegistryKey doh = k.CreateSubKey(@"Doh\Doh")) using (RegistryKey doh6 = k.CreateSubKey(@"Doh\Doh6")) { }
            using (RegistryKey doh = k.OpenSubKey("Doh"))
            {
                bool none = Dns.Encrypted(doh).Count == 0 && Dns.Encrypted(null).Count == 0;
                using (k.CreateSubKey(@"Doh\Doh\1.1.1.1")) using (k.CreateSubKey(@"Doh\Doh6\2606:4700:4700::1111")) { }
                Check(none && Dns.Encrypted(doh).SequenceEqual(new[] { "1.1.1.1", "2606:4700:4700::1111" }), "dns registry: encrypted servers are found, empty keys mean none");
            }
        }
    }

    static void DnsScanTests()
    {
        Func<Dns.Now> home = () => Dns.Look(HomeNet("192.168.1.1"));
        Func<Dictionary<string, double[]>> usual = () => new Dictionary<string, double[]> { { "192.168.1.1", new double[] { 40, 90 } }, { "1.1.1.1", new double[] { 12, 40 } }, { "8.8.8.8", new double[] { 14, 45 } }, { "9.9.9.9", new double[] { 25, 60 } }, { "94.140.14.14", new double[] { 30, 80 } }, { "208.67.222.222", new double[] { 20, 50 } } };

        FakeNet net = new FakeNet { Speed = usual() };
        List<int> steps = new List<int>();
        int total = 0;
        Dns.Report r = net.Scan(home(), (text, done, all) => { steps.Add(done); total = all; });
        Dns.Row mine = r.Rows.Single(x => x.InUse), cloudflare = r.Rows.Single(x => x.Id == "cloudflare");
        Check(!r.Offline && !r.Intercepted && r.Faster == "cloudflare" && r.Rows.Count == 6, "dns scan: a clearly faster provider is named");
        Check(mine.Id == "now" && mine.Name.ToString() == "Your router" && Math.Abs(mine.Known - 40) < 2 && Math.Abs(mine.New - 90) < 2 && Math.Abs(cloudflare.Known - 12) < 2, "dns scan: the middle times are right");
        Check(r.Rows.All(x => x.Asked == 46 && x.Lost == 0) && net.Asked["1.1.1.1"] == 61 && net.Asked["94.140.14.14"] == 60, "dns scan: every server gets the same few questions, the first round is not counted (" + net.Asked["1.1.1.1"] + ")");
        Check(steps.SequenceEqual(Enumerable.Range(0, total)), "dns scan: the progress goes up one by one to the end");

        net = new FakeNet { Speed = usual(), Loses = new Dictionary<string, int> { { "192.168.1.1", 6 } } };
        net.Speed["192.168.1.1"] = new double[] { 8, 30 };
        r = net.Scan(home());
        mine = r.Rows.Single(x => x.InUse);
        Check(mine.Lost >= 3 && r.Faster == "cloudflare", "dns scan: a DNS that keeps losing answers is worse, however quick (" + mine.Lost + " of " + mine.Asked + ")");
        net = new FakeNet { Speed = usual(), Loses = net.Speed.Keys.ToDictionary(a => a, a => 6) };
        net.Speed["192.168.1.1"] = new double[] { 8, 30 };
        Check(net.Scan(home()).Faster == null, "dns scan: when all lose answers it is the connection, and nobody wins");
        net = new FakeNet { Speed = usual(), Loses = new Dictionary<string, int> { { "192.168.1.1", 22 } } };
        net.Speed["192.168.1.1"] = new double[] { 8, 30 };
        r = net.Scan(home());
        Check(r.Rows.Single(x => x.InUse).Lost == 2 && r.Faster == null, "dns scan: two lost answers are no reason to change a quick DNS");
        net = new FakeNet { Speed = usual(), Loses = new Dictionary<string, int> { { "1.1.1.1", 6 } } };
        r = net.Scan(home());
        Check(r.Rows.Single(x => x.Id == "cloudflare").Lost >= 3 && r.Faster == "google", "dns scan: a provider that keeps losing answers is not named, however quick");

        net = new FakeNet { Speed = usual() };
        net.Speed["192.168.1.1"] = new double[] { 15, 90 };
        Check(net.Scan(home()).Faster == null, "dns scan: better only for new names is not enough");
        net.Speed["192.168.1.1"] = new double[] { 40, 41 };
        Check(net.Scan(home()).Faster == null, "dns scan: better only for known sites is not enough");
        net = new FakeNet { Speed = usual(), Shake = 9 };
        net.Speed["192.168.1.1"] = new double[] { 22, 50 };
        foreach (string a in net.Speed.Keys.Where(a => a != "192.168.1.1").ToList()) net.Speed[a] = new double[] { 20, 44 };
        Check(net.Scan(home()).Faster == null, "dns scan: a difference smaller than the usual ups and downs is none");
        // 12 and 16 milliseconds: far more than the 5 that anybody notices, so here only the ups and downs decide.
        Func<double, string> shaken = shake => { FakeNet x = new FakeNet { Speed = usual(), Shake = shake }; foreach (string a in x.Speed.Keys.ToList()) x.Speed[a] = a == "192.168.1.1" ? new double[] { 42, 66 } : new double[] { 30, 50 }; return x.Scan(home()).Faster; };
        Check(shaken(1) == "cloudflare" && shaken(12) == null, "dns scan: the same difference counts on a steady connection and not on an unsteady one");
        net = new FakeNet { Speed = usual() };
        net.Speed["94.140.14.14"] = new double[] { 10, 38 };
        Check(net.Scan(home()).Faster == "cloudflare", "dns scan: among equally good ones the first of the list, not a coin toss");

        net = new FakeNet { Speed = usual() };
        net.Speed.Remove("8.8.8.8");
        r = net.Scan(home());
        Dns.Row dead = r.Rows.Single(x => x.Id == "google");
        Check(dead.Asked == 3 && dead.Lost == 3 && dead.Known == 0 && net.Asked["8.8.8.8"] == 4 && r.Faster == "cloudflare", "dns scan: a dead server is given up after three questions");
        net.Speed.Remove("192.168.1.1");
        r = net.Scan(home());
        Check(!r.Offline && r.Rows.Single(x => x.InUse).Lost == 3 && r.Faster == "cloudflare", "dns scan: the DNS in use is dead, the others are not");
        net.Speed.Clear();
        net.Now = 0; net.Asked.Clear();
        r = net.Scan(home());
        Check(r.Offline && !r.Intercepted && r.Faster == null && net.Asked.Values.All(n => n <= 4), "dns scan: offline is noticed after the first questions");
        net.Asked.Clear();
        Check(net.Scan(Dns.Look(new Dns.Facts())).Offline && net.Asked.Count == 0, "dns scan: without a connection nothing is asked");
        net.Speed = usual();
        net.Reply = q => DnsAnswer(q, 2, 0);
        Check(net.Scan(home()).Offline, "dns scan: a router that only answers 'failed' is no connection");

        string[] ghosts = { "192.0.2.1", "198.51.100.7", "203.0.113.9" };
        net = new FakeNet { Speed = usual() };
        foreach (string a in ghosts) net.Speed[a] = new double[] { 1, 1 };
        r = net.Scan(home());
        Check(r.Intercepted && r.Faster == null && r.Rows.Count == 1 && r.Rows[0].InUse && r.Rows[0].Known > 0 && net.Asked["1.1.1.1"] == 2, "dns scan: a router that answers for servers that cannot exist is noticed, and nobody else gets a time");
        foreach (string a in ghosts.Skip(1)) net.Speed.Remove(a);
        Check(!net.Scan(home()).Intercepted, "dns scan: one such address alone proves nothing");
        net = new FakeNet { Speed = usual(), Loses = ghosts.ToDictionary(a => a, a => 2) };
        foreach (string a in ghosts) net.Speed[a] = new double[] { 1, 1 };
        Check(net.Scan(home()).Intercepted, "dns scan: a lost answer does not hide the router");
        net = new FakeNet { Speed = usual(), Who = new Dictionary<string, string>() };
        r = net.Scan(home());
        Check(r.Intercepted && r.Faster == null && r.Rows.Count == 1, "dns scan: a router that only answers for well-known servers is noticed by the wrong answers");
        net.Who = new Dictionary<string, string> { { "1.1.1.1", null }, { "8.8.8.8", null }, { "9.9.9.9", null } };
        Check(!net.Scan(home()).Intercepted, "dns scan: silence to unusual questions proves nothing");
        net.Who = new Dictionary<string, string> { { "8.8.8.8", "Thanks for using Google Public DNS." }, { "9.9.9.9", "res100.mxp1.rrdns.pch.net" } };
        r = net.Scan(home());
        Check(!r.Intercepted && r.Rows.Count == 6 && r.Faster == "google", "dns scan: a single provider with a wrong answer is not recommended");

        net = new FakeNet { Speed = usual(), Refuse = { "1.1.1.1", "9.9.9.9" } };
        r = net.Scan(home());
        Dns.Row no = r.Rows.Single(x => x.Id == "cloudflare");
        Check(!r.Offline && !r.Intercepted && no.Refused && no.Lost == 0 && no.Known == 0 && no.New == 0 && r.Faster == "google" && r.Rows.Count(x => x.Refused) == 2, "dns scan: a provider that refuses this country is neither lost, nor recommended, nor an impostor");
        net.Refuse = new List<string> { "192.168.1.1" };
        r = net.Scan(home());
        Check(r.Rows.Single(x => x.InUse).Refused && r.Faster == "cloudflare", "dns scan: the DNS in use refuses, the others do not");

        net.Refuse = net.Speed.Keys.ToList();
        r = net.Scan(home());
        Check(!r.Offline && r.Faster == null && r.Rows.All(x => x.Refused), "dns scan: when all refuse, that is not the same as offline");

        net = new FakeNet { Speed = usual() };
        net.Speed["8.8.8.8"] = new double[] { 21, 60 };
        r = net.Scan(Dns.Look(HomeNet("8.8.8.8")));
        Check(r.Rows.Count == 5 && r.Rows.Single(x => x.InUse).Id == "google" && r.Faster == "cloudflare", "dns scan: a provider in use is measured once");
        net = new FakeNet { Speed = usual() };
        r = net.Scan(Dns.Look(HomeNet("192.168.1.1", "fd00::1")));
        Check(net.Asked.Keys.All(a => !a.Contains(":")), "dns scan: IPv6 servers are left alone where IPv4 works");
        net = new FakeNet();
        foreach (Dns.Provider p in Dns.Providers) net.Speed[p.V6[0]] = new double[] { 10, 30 };
        net.Speed["fe80::1%7"] = new double[] { 30, 60 };
        foreach (Dns.Provider p in Dns.Providers.Take(3)) net.Who[p.V6[0]] = net.Who[p.V4[0]];
        r = net.Scan(Dns.Look(HomeNet("fe80::1%7")));
        Check(!r.Offline && r.Faster == "cloudflare" && net.Asked.Keys.All(a => a.Contains(":")), "dns scan: a connection with IPv6 only");

        net = new FakeNet { Speed = usual() };
        foreach (string a in net.Speed.Keys.ToList()) net.Speed[a] = new double[] { 600, 900 };
        net.Scan(home());
        // The first contact is asked at once; the made-up clock adds it up: three dead ends twice, six servers once, three questions who they are.
        Check(net.Now < 6000 + 9 * 610 + 12500, "dns scan: a very slow connection does not make it longer (" + Math.Round(net.Now / 1000) + " s)");

        int asked = 0;
        bool stopped = false;
        net = new FakeNet { Speed = usual() };
        try { net.Scan(home(), (text, done, all) => asked = done, () => asked >= 5); } catch (OperationCanceledException) { stopped = true; }
        Check(stopped && asked == 5, "dns scan: stops at once when it is told to");
    }

    /// A made-up PC with two adapters: its registry is the test's own scratch key, and its internet is a list of servers that are dead.
    class DnsLab
    {
        public const string Wifi = "{0A0A0A0A-1111-2222-3333-444444444444}", Cable = "{0B0B0B0B-1111-2222-3333-444444444444}";
        public readonly Dns.Now Now = new Dns.Now { Adapter = Wifi };
        public readonly HashSet<string> Dead = new HashSet<string>(), Refusing = new HashSet<string>(), Unplugged = new HashSet<string>();
        public readonly List<string> Sets = new List<string>();
        public bool Online = true, V6 = true, Deaf;
        public int Flushed, Prepared;
        /// Runs just before a server list is written.
        public Action<string, bool, string> OnSet = (a, v6, s) => { };
        /// Windows says yes to this list and does nothing.
        public Func<string, bool> Lazy = s => false;
        public readonly DnsTweak.Pc Pc;
        public readonly Engine Engine;
        public Job Last;
        readonly string root = Scratch + @"\dns" + Guid.NewGuid().ToString("N") + "\\";

        public DnsLab()
        {
            foreach (string a in new[] { Wifi, Cable }) { Write(a, false, null); Write(a, true, null); }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(root + @"Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}\" + Wifi + @"\Connection")) k.SetValue("Name", "My Wi-Fi");
            Pc = new DnsTweak.Pc
            {
                Hive = RegistryHive.CurrentUser, Root = root, Look = () => Now, Connected = a => !Unplugged.Contains(a), Flush = () => Flushed++, Prepare = () => Prepared++, Pause = 0,
                Set = (a, v6, s) => { OnSet(a, v6, s); Sets.Add(a + (v6 ? "6" : "4")); if (!Lazy(s)) Write(a, v6, s); },
                Works = () => Online && !Deaf && Answers((Read(Now.Adapter, false) ?? "").Split(',')) == DnsTweak.Heard.Sites,
                Answers = Answers
            };
            Engine = new Engine(NewJournal()) { MakeDns = Tweak, Elevate = Elevated };
        }
        public DnsTweak Tweak() { return new DnsTweak(Pc); }
        /// Hands the job over as text, as the real one does.
        public int Elevated(Job j)
        {
            System.Web.Script.Serialization.JavaScriptSerializer json = new System.Web.Script.Serialization.JavaScriptSerializer();
            Last = json.Deserialize<Job>(json.Serialize(j));
            return Engine.Execute(Last, new List<Tweak> { Tweak() });
        }
        DnsTweak.Heard Answers(string[] servers) { return !Online ? DnsTweak.Heard.Nothing : servers.Max(s => Dead.Contains(s) || !V6 && s.Contains(":") ? DnsTweak.Heard.Nothing : Refusing.Contains(s) ? DnsTweak.Heard.Refused : DnsTweak.Heard.Sites); }
        string Folder(string a, bool v6) { return root + @"Services\Tcpip" + (v6 ? "6" : "") + @"\Parameters\Interfaces\" + a; }
        public void Write(string a, bool v6, string servers, string name = "NameServer") { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Folder(a, v6))) if (servers == null) k.DeleteValue(name, false); else k.SetValue(name, servers); }
        public string Read(string a, bool v6, string name = "NameServer") { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Folder(a, v6))) return k == null ? null : (string)k.GetValue(name); }
        public void Remove(string a) { foreach (bool v6 in new[] { false, true }) Registry.CurrentUser.DeleteSubKeyTree(Folder(a, v6)); }
        public string All { get { return string.Join(" ", new[] { Wifi, Cable }.SelectMany(a => new[] { Read(a, false), Read(a, true) }).Select(s => string.IsNullOrEmpty(s) ? "-" : s)); } }
        public bool Saved { get { return Engine.Journal.Has("dns"); } }
    }

    static bool Did(RunReport r) { return r.Results.Count == 1 && r.Results[0].Outcome == Outcome.Done; }

    /// Refuses this undo data, changes nothing, and does not keep it.
    static bool Refuses(string key, string value)
    {
        DnsLab x = new DnsLab();
        x.Engine.SetDns("quad9");
        string was = x.All, before = x.Engine.OldDns();
        x.Sets.Clear();
        x.Engine.Journal.Write("dns", new Dictionary<string, string> { { DnsLab.Cable + "|IPv4", "String:8.8.8.8" }, { key, value } });
        if (before == null || x.Engine.OldDns() != null) return false;
        RunReport r = x.Engine.UndoDns();
        return r.Count(Outcome.Failed) == 1 && x.Sets.Count == 0 && x.All == was && !x.Saved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RawDns { public uint Version; public ulong Flags; public IntPtr Domain, NameServer, SearchList; public uint A, B, C, D; public IntPtr ProfileNameServer; }
    [DllImport("iphlpapi.dll")] static extern int GetInterfaceDnsSettings(Guid adapter, ref RawDns settings);
    [DllImport("iphlpapi.dll")] static extern void FreeInterfaceDnsSettings(ref RawDns settings);

    /// Setting and undoing, on a made-up registry.
    static void DnsSetTests()
    {
        const string cloud4 = "1.1.1.1,1.0.0.1", cloud6 = "2606:4700:4700::1111,2606:4700:4700::1001", google4 = "8.8.8.8,8.8.4.4", google6 = "2001:4860:4860::8888,2001:4860:4860::8844";
        DnsLab x = new DnsLab();
        string saved = null;
        x.OnSet = (a, v6, s) => saved = saved ?? (x.Saved ? "yes" : "no");
        RunReport r = x.Engine.SetDns("cloudflare");
        Check(Did(r) && x.All == cloud4 + " " + cloud6 + " - -" && x.Sets[0].EndsWith("6") && x.Flushed > 0, "dns set: both kinds, IPv6 first, only on the adapter in use, and Windows forgets old answers");
        Check(saved == "yes", "dns set: the original is on the disk before anything changes");
        Check(x.Last.Dns == "cloudflare" && !new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(x.Last).Contains("1.1.1.1") && !r.RestoreSkipped, "dns set: only the provider's id is handed over, and no word about a restore point");
        Check(r.Results[0].Proof == "IPv4: automatic → Cloudflare, IPv6: automatic → Cloudflare", "dns set: the proof names the provider: " + r.Results[0].Proof);
        Check(x.Engine.OldDns() == "automatic, from the router" && x.Prepared == 1, "dns undo: says beforehand what comes back");
        int flushed = x.Flushed;
        r = x.Engine.UndoDns();
        Check(Did(r) && x.All == "- - - -" && !x.Saved && x.Flushed > flushed && r.Results[0].Proof == "IPv4: Cloudflare → automatic, IPv6: Cloudflare → automatic" && x.Engine.OldDns() == null, "dns undo: automatic again");
        string log = File.ReadAllText(x.Engine.LogFile);
        Check(log.Contains("Done\tdns\tIPv4: automatic → Cloudflare") && !log.Contains("1.1.1.1") && !log.Contains("restore-skipped"), "dns: the history names providers, not addresses");

        x = new DnsLab();
        x.Write(DnsLab.Wifi, false, "192.168.1.5 9.9.9.9"); x.Write(DnsLab.Wifi, true, "2001:db8::5");
        x.Write(DnsLab.Wifi, false, "192.168.1.9", "ProfileNameServer");
        x.Engine.SetDns("cloudflare");
        string first = x.All;
        r = x.Engine.SetDns("google");
        Check(Did(r) && x.All == google4 + " " + google6 + " - -" && r.Results[0].Proof == "IPv4: Cloudflare → Google, IPv6: Cloudflare → Google", "dns switch: from one provider to another");
        Check(x.Engine.OldDns() == "IPv4: 192.168.1.5, 9.9.9.9; IPv6: 2001:db8::5" && Did(x.Engine.UndoDns()) && x.All == "192.168.1.5,9.9.9.9 2001:db8::5 - -" && !x.Saved, "dns switch: undo goes back to what was typed in by hand, not to the first provider");
        Check(File.ReadAllText(x.Engine.LogFile).Contains("IPv4: Google → another server") && !File.ReadAllText(x.Engine.LogFile).Contains("192.168"), "dns: an address typed in by hand stays out of the history");
        Check(x.Read(DnsLab.Wifi, false, "ProfileNameServer") == "192.168.1.9", "dns: the server of one Wi-Fi network is never touched");
        x.Now.V4.Add("192.168.1.99");
        Check(x.Engine.UndoDns().Results.Count == 0, "dns undo: nothing saved, nothing done");

        x = new DnsLab { V6 = false };
        x.Write(DnsLab.Wifi, true, "2001:db8::5");
        Check(Did(x.Engine.SetDns("quad9")) && x.All == "9.9.9.9,149.112.112.112 2001:db8::5 - -", "dns set: without working IPv6 its servers stay as they are");
        x.Now.V4.Add("192.168.1.99");
        Check(Did(x.Engine.UndoDns()) && x.All == "- 2001:db8::5 - -", "dns undo: also when the router gives out other addresses by now");
        // The provider.
        x = new DnsLab();
        foreach (string id in new[] { "nope", "1.2.3.4", "", null, "Cloudflare" })
            Check(x.Engine.SetDns(id).Count(Outcome.Failed) == 1 && x.Sets.Count == 0 && !x.Saved, "dns set: refuses the unknown id '" + id + "'");
        x.Engine.Journal.Save("dns", x.Tweak().Capture());
        Func<string, string, int> job = (dns, dir) => Engine.Execute(new Job { Ids = new List<string> { "dns" }, Dns = dns, JournalDir = dir }, new List<Tweak> { x.Tweak() });
        Check(new[] { "nope", "6.6.6.6", null }.All(id => (job(id, x.Engine.Journal.Dir) & Engine.BitTweakFailed) != 0) && x.Sets.Count == 0, "dns: the administrator part refuses unknown ids by itself");
        Check((job("google", NewJournal().Dir) & Engine.BitTweakFailed) != 0 && x.Sets.Count == 0, "dns: the administrator part changes nothing without a saved original");
        Dictionary<string, string> original = x.Engine.Journal.Load("dns");
        x.Engine.Journal.Write("dns", new Dictionary<string, string> { { DnsLab.Wifi + "|IPv4", "String:evil.example" }, { DnsLab.Wifi + "|IPv6", RegValue.Missing } });
        Check((job("google", x.Engine.Journal.Dir) & Engine.BitTweakFailed) != 0 && x.Sets.Count == 0, "dns: nor with an original that could not be put back later");
        x.Engine.Journal.Write("dns", original);
        Check(job("google", x.Engine.Journal.Dir) == Engine.BitFinished && x.Sets.Count == 2, "dns: and does its work with both");

        // The adapter.
        x = new DnsLab();
        x.Now.Adapter = null;
        Check(x.Engine.SetDns("google").Count(Outcome.Failed) == 1 && x.Sets.Count == 0, "dns set: no connection, no change");
        foreach (string bad in new[] { "Wi-Fi", "{0C0C0C0C-1111-2222-3333-444444444444}", @"..\..\Evil", DnsLab.Wifi + @"\x", DnsLab.Wifi + "\n" })
        {
            x.Now.Adapter = bad;
            Check(x.Engine.SetDns("google").Count(Outcome.Failed) == 1 && x.Sets.Count == 0 && !x.Saved, "dns set: refuses an adapter Windows does not have: " + bad.Trim());
        }
        x.Now.Adapter = DnsLab.Wifi;
        x.Engine.Elevate = j => { x.Now.Adapter = DnsLab.Cable; int code = x.Elevated(j); x.Now.Adapter = DnsLab.Wifi; return code; };
        r = x.Engine.SetDns("google");
        Check(r.Count(Outcome.Failed) == 1 && x.Sets.Count == 0 && !x.Saved && r.Results[0].Error.Contains("another connection"), "dns set: changes nothing when Wi-Fi became cable while Windows asked");
        x.Engine.Elevate = x.Elevated;
        x.Now.Blocked = "company";
        r = x.Engine.SetDns("google");
        Check(r.Results[0].Error == "company" && x.Sets.Count == 0 && !x.Saved, "dns set: left alone where the scan says so, with the reason");
        x.Now.Blocked = null;
        foreach (bool still in new[] { true, false })
        {
            x.Engine.Elevate = j => { x.Now.Blocked = "A VPN is on."; int code = x.Elevated(j); if (!still) x.Now.Blocked = null; return code; };
            r = x.Engine.SetDns("google");
            string said = r.Results[0].Error;
            Check(r.Count(Outcome.Failed) == 1 && x.Sets.Count == 0 && !x.Saved && said.StartsWith("Nothing was changed. ") && !said.Contains("Undo") && said.Contains(still ? "A VPN is on." : "Try again"), "dns set: a VPN turned on while Windows asked: " + said);
            x.Now.Blocked = null;
        }
        x.Engine.Elevate = j => Engine.Cancelled;
        Check(x.Engine.SetDns("google").Cancelled && !x.Saved && x.All == "- - - -", "dns set: declined, so nothing changed and nothing is saved");

        // Undo from another connection, and for an adapter that is away.
        x = new DnsLab();
        x.Write(DnsLab.Cable, false, "9.9.9.9");
        x.Engine.SetDns("google");
        x.Now.Adapter = DnsLab.Cable;
        Check(x.Engine.OldDns() == "\"My Wi-Fi\": automatic, from the router", "dns undo: names an adapter that is not the one in use");
        Check(Did(x.Engine.UndoDns()) && x.All == "- - 9.9.9.9 -" && !x.Saved, "dns undo: from the cable, the Wi-Fi is restored and the cable is left alone");
        x.Now.Adapter = DnsLab.Wifi; x.Engine.SetDns("google");
        x.Now.Adapter = DnsLab.Cable; x.Engine.SetDns("google");
        x.Unplugged.Add(DnsLab.Wifi);
        r = x.Engine.UndoDns();
        Check(r.Count(Outcome.Failed) == 1 && x.Saved && x.All == google4 + " " + google6 + " 9.9.9.9 -" && r.Results[0].Error.Contains("\"My Wi-Fi\""), "dns undo: an unplugged adapter keeps its undo data and is named: " + r.Results[0].Error);
        x.Unplugged.Clear();
        Check(Did(x.Engine.UndoDns()) && x.All == "- - 9.9.9.9 -" && !x.Saved, "dns undo: works once it is back");
        x.Now.Adapter = DnsLab.Wifi; x.Engine.SetDns("google");
        x.Remove(DnsLab.Wifi); x.Now.Adapter = DnsLab.Cable;
        r = x.Engine.UndoDns();
        Check(Did(r) && !x.Saved && r.Results[0].Proof.Contains("No longer in this PC"), "dns undo: an adapter that left Windows for good does not keep the undo waiting for ever");

        x = new DnsLab();
        x.Write(DnsLab.Wifi, false, "9.9.9.9");
        x.Engine.SetDns("google"); x.Remove(DnsLab.Wifi); x.Now.Adapter = DnsLab.Cable;
        Check(Did(x.Engine.UndoDns()) && !x.Saved && x.Sets.Count == 2, "dns undo: also when its old DNS was typed in by hand");
        x = new DnsLab();
        x.Write(DnsLab.Wifi, false, "9.9.9.9");
        x.Engine.SetDns("google"); x.Write(DnsLab.Wifi, false, "9.9.9.9"); x.Write(DnsLab.Wifi, true, null); x.Unplugged.Add(DnsLab.Wifi);
        r = x.Engine.UndoDns();
        Check(Did(r) && !x.Saved && !r.Results[0].Proof.Contains("Connect it") && r.Results[0].Proof.IndexOf("9.9.9") < 0, "dns undo: nobody is asked to connect an adapter that already has its old DNS");

        // Undo files that somebody edited.
        foreach (string bad in new[] { "String:evil.example", "String:1", "String:0x7f.1", "String:127.0.0.1", "String:0.0.0.0", "String:224.0.0.1", "String:255.255.255.255", "String:1.1.1.1\n", "String:2606:4700:4700::1111", "String:1.1.1.1,1.1.1.2,1.1.1.3,1.1.1.4,1.1.1.5", "String:" + new string(' ', 300), "DWord:1", "" })
            Check(Refuses(DnsLab.Wifi + "|IPv4", bad), "dns undo: refuses the saved value " + (bad.Length > 60 ? "that is too long" : bad.Trim()));
        foreach (string bad in new[] { "String:ff02::1", "String:::", "String:::1", "String:::ffff:1.2.3.4", "String:[2606:4700:4700::1111]:53", "String:1.1.1.1" }) Check(Refuses(DnsLab.Wifi + "|IPv6", bad), "dns undo: refuses the saved value " + bad);
        foreach (string bad in new[] { "Wi-Fi|IPv4", DnsLab.Wifi, DnsLab.Wifi + "|IPv5", @"LocalMachine\Software|IPv4", @"..\" + DnsLab.Wifi + "|IPv4" }) Check(Refuses(bad, "String:8.8.8.8"), "dns undo: refuses the saved name " + bad);

        // Self-repair.
        x = new DnsLab();
        x.Write(DnsLab.Wifi, false, "192.168.1.5"); x.Write(DnsLab.Wifi, true, "2001:db8::5");
        foreach (string s in cloud4.Split(',')) x.Dead.Add(s);
        r = x.Engine.SetDns("cloudflare");
        Check(r.Count(Outcome.Failed) == 1 && x.All == "192.168.1.5 2001:db8::5 - -" && !x.Saved && r.Results[0].Error.Equals("The new DNS did not answer here, so your old one is back."), "dns set: a server that does not answer is never used: " + r.Results[0].Error);
        foreach (string s in google4.Split(',')) x.Refusing.Add(s);
        r = x.Engine.SetDns("google");
        Check(r.Count(Outcome.Failed) == 1 && x.Sets.Count == 0 && !x.Saved && r.Results[0].Error == "The new DNS does not work with your connection, so your old one is back.", "dns set: a provider that refuses this country is never used");
        x.Refusing.Clear();
        x.OnSet = (a, v6, s) => x.Deaf = s == google4;
        r = x.Engine.SetDns("google");
        Check(r.Count(Outcome.Failed) == 1 && x.Sets.Count == 4 && x.All == "192.168.1.5 2001:db8::5 - -" && !x.Saved && r.Results[0].Error== "The new DNS did not answer here, so your old one is back.", "dns set: names no longer found afterwards, so the old servers are put back without a second question");
        x.Sets.Clear();
        x.OnSet = (a, v6, s) => { if (!v6) throw new System.ComponentModel.Win32Exception(5); };
        r = x.Engine.SetDns("google");
        Check(r.Count(Outcome.Failed) == 1 && x.All == "192.168.1.5 2001:db8::5 - -" && r.Results[0].Error.Contains("(access denied)") && !x.Saved, "dns set: a refusal by Windows half way leaves nothing behind");
        x.OnSet = (a, v6, s) => { x.Deaf = s == google4; if (s.StartsWith("192.")) throw new System.ComponentModel.Win32Exception(5); };
        r = x.Engine.SetDns("google");
        Check(r.Count(Outcome.Failed) == 1 && x.Saved && r.Results[0].Error.Contains("Press Undo DNS change."), "dns set: when the old servers cannot be put back it says so and keeps the undo data");
        x.OnSet = (a, v6, s) => { }; x.Deaf = false;
        Check(Did(x.Engine.UndoDns()) && x.All == "192.168.1.5 2001:db8::5 - -", "dns undo: then works");
        x = new DnsLab { Online = false };
        r = x.Engine.SetDns("google");
        Check(r.Count(Outcome.Failed) == 1 && x.Sets.Count == 0 && !x.Saved && r.Results[0].Error.Contains("Check the internet connection") && !r.Results[0].Error.Contains("Google"), "dns set: without internet nothing changes and the server is not blamed");
        x.Online = true; x.Engine.SetDns("google"); x.Online = false;
        Check(Did(x.Engine.UndoDns()) && x.All == "- - - -", "dns undo: works without internet");
        x = new DnsLab();
        x.Write(DnsLab.Wifi, false, "192.168.1.5"); x.Dead.Add("192.168.1.5");
        Check(Did(x.Engine.SetDns("google")), "dns set: a broken old server can be replaced");

        x = new DnsLab();
        x.OnSet = (a, v6, s) => x.Deaf = s == google4;
        r = x.Engine.SetDns("google");
        Check(r.Count(Outcome.Failed) == 1 && x.Read(DnsLab.Wifi, false) == "" && !x.Saved, "dns set: put back to the router's DNS, it leaves no undo behind");

        // Windows still finds names, for example over IPv6, but the new server went silent.
        x = new DnsLab();
        x.Pc.Works = () => true;
        x.OnSet = (a, v6, s) => { if (s == google4) foreach (string one in google4.Split(',')) x.Dead.Add(one); };
        r = x.Engine.SetDns("google");
        Check(r.Count(Outcome.Failed) == 1 && x.All == "- - - -" && !x.Saved, "dns set: the new server itself has to answer afterwards, too");

        // One of two adapters refuses its old servers.
        x = new DnsLab();
        x.Engine.SetDns("google"); x.Now.Adapter = DnsLab.Cable; x.Engine.SetDns("google");
        x.OnSet = (a, v6, s) => { if (a == DnsLab.Wifi) throw new System.ComponentModel.Win32Exception(5); };
        r = x.Engine.UndoDns();
        Check(r.Count(Outcome.Failed) == 1 && x.Saved && x.All == google4 + " " + google6 + " - -" && r.Results[0].Error.Contains("(access denied)"), "dns undo: one adapter that refuses does not keep the other from getting its DNS back");
        x.OnSet = (a, v6, s) => { };
        Check(Did(x.Engine.UndoDns()) && x.All == "- - - -", "dns undo: and the refused one can be tried again");

        // Windows says yes and does nothing.
        x = new DnsLab { Lazy = s => s == google4 };
        r = x.Engine.SetDns("google");
        Check(r.Count(Outcome.Failed) == 1 && !x.Saved && x.All == "- - - -" && r.Results[0].Error.StartsWith("Windows did not accept"), "dns set: a change that Windows ignores is noticed: " + r.Results[0].Error);
        x.Lazy = s => s == "";
        x.Engine.SetDns("google");
        Check(x.Engine.UndoDns().Count(Outcome.Failed) == 1 && x.Saved, "dns undo: if an empty list did not mean automatic, it would be noticed and the original kept");
        x.Lazy = s => false;
        Check(Did(x.Engine.UndoDns()) && x.All == "- - - -", "dns undo: and works later");

        // Ended in the middle.
        x = new DnsLab();
        x.OnSet = (a, v6, s) => { if (!v6) throw new OutOfMemoryException(); };
        x.Engine.Elevate = j => { x.Write(DnsLab.Wifi, true, google6); return Engine.ExitFlags(-1); };
        r = x.Engine.SetDns("google");
        Check(r.Count(Outcome.Failed) == 1 && x.Saved && !x.Tweak().IsOn(), "dns set: killed after the first half, it is not called done and can be undone");
        x.OnSet = (a, v6, s) => { }; x.Engine.Elevate = x.Elevated;
        Check(Did(x.Engine.UndoDns()) && x.All == "- - - -", "dns undo: after that, too");
        x.Engine.Elevate = j => { x.Write(DnsLab.Wifi, false, google4); return Engine.ExitFlags(-1); };
        r = x.Engine.SetDns("google");
        Check(r.Count(Outcome.Failed) == 1 && x.Saved && r.Results[0].Error.Contains("was not checked"), "dns set: killed before the check, it is not called done either");

        // Left alone.
        x = new DnsLab();
        x.Write(DnsLab.Wifi, false, "1.1.1.1,8.8.8.8 9.9.9.9");
        Check(Did(x.Engine.SetDns("google")) && Did(x.Engine.UndoDns()) && x.All == "1.1.1.1,8.8.8.8,9.9.9.9 - - -", "dns undo: a mixed list comes back whole and in the same order");
        x.Sets.Clear();
        x.Write(DnsLab.Wifi, false, "1.1.1.1,8.8.8.8,9.9.9.9,1.0.0.1,8.8.4.4");
        Check(x.Engine.SetDns("google").Results[0].Error.Contains("unusual") && x.Sets.Count == 0 && !x.Saved, "dns set: a list too long to put back is not replaced");
        x.Write(DnsLab.Wifi, false, "127.0.0.1");
        Check(x.Engine.SetDns("google").Results[0].Error.Contains("unusual") && x.Sets.Count == 0 && !x.Saved, "dns set: a server that undo would refuse is not replaced");
        x = new DnsLab();
        x.Write(DnsLab.Wifi, false, "1.1.1.1 1.0.0.1"); x.Write(DnsLab.Wifi, true, cloud6);
        Check(Did(x.Engine.SetDns("cloudflare")) && !x.Saved, "dns set: already in use, so there is nothing to undo");

        // Where it must not turn up.
        Tweak real = Catalogue.Build().Single(t => t.Id == "dns");
        Check(real.Admin && real.Level == Level.Extra && !real.Restart && !real.Present() && Catalogue.Build(true).Count(t => t.Id == "dns") == 1 && !Profile.Titus.Contains("dns"), "dns: known to both parts, in no level and in no preset");
        x = new DnsLab();
        Func<Scan> scan = () => Scan.Of(new List<Tweak> { x.Tweak() }, x.Engine.Journal);
        Check(scan().Rows.Count == 0, "dns: not in the scan of somebody who never used it");
        x.Engine.SetDns("google");
        Scan.Row row = scan().Rows.Single();
        Check(row.On && row.HasUndo && row.Blocked == "Google. Choose the server on the DNS page.", "dns: in the scan while it can be undone: " + row.Blocked);
        Check(Profile.From(scan(), new List<Tweak>()).Count == 0, "dns: never saved in a profile");
        x.Write(DnsLab.Wifi, false, "9.9.9.10");
        row = scan().Rows.Single();
        Check(!row.On && row.HasUndo && row.Blocked != null, "dns: changed by somebody else, it can be undone but not ticked or reapplied");
        Check(x.Engine.Apply(new List<Tweak> { x.Tweak() }, false).Count(Outcome.Failed) == 1 && x.All.StartsWith("9.9.9.10 "), "dns: applied without a server, it changes nothing");
        Check(x.Engine.Undo(scan().Rows.Where(q => q.HasUndo).Select(q => q.Tweak).ToList()).Count(Outcome.Done) == 1 && x.All == "- - - -", "dns: undo everything covers it, with what a new scan finds");

        // What a server's reply counts as, on a made-up network.
        Func<string, byte[], int, byte[]> ask = Dns.Ask;
        try
        {
            Dns.Ask = (server, q, ms) =>
            {
                if (server == "silent") return null;
                List<byte> b = new List<byte>(q);
                b[2] = 0x81; b[3] = (byte)(server == "refuses" ? 0x85 : 0x80);
                if (server != "good") return b.ToArray();
                b[7] = 1;
                b.AddRange(new byte[] { 0xC0, 12, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 1, 2, 3, 4 });
                return b.ToArray();
            };
            Check(DnsTweak.Listen(new[] { "silent" }) == DnsTweak.Heard.Nothing && DnsTweak.Listen(new[] { "empty" }) == DnsTweak.Heard.Nothing && DnsTweak.Listen(new[] { "silent", "refuses" }) == DnsTweak.Heard.Refused && DnsTweak.Listen(new[] { "refuses", "good" }) == DnsTweak.Heard.Sites, "dns: only an address counts as an answer, and a refusal is told from silence");
        }
        finally { Dns.Ask = ask; }

        // The shape of what is handed to Windows, checked by reading this PC's own settings with it.
        Type shape = typeof(DnsTweak.Settings);
        Check(Marshal.SizeOf(shape) == 64 && (int)Marshal.OffsetOf(shape, "Flags") == 8 && (int)Marshal.OffsetOf(shape, "NameServer") == 24 && (int)Marshal.OffsetOf(shape, "ProfileNameServer") == 56 && Marshal.SizeOf(typeof(RawDns)) == 64, "dns: Windows' settings have the size it expects");
        using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces"))
            foreach (string id in k.GetSubKeyNames())
                using (RegistryKey a = k.OpenSubKey(id))
                {
                    Guid adapter;
                    string servers = a.GetValue("NameServer") as string;
                    RawDns raw = new RawDns { Version = 1 };
                    if (string.IsNullOrEmpty(servers) || !Guid.TryParse(id, out adapter)) continue;
                    int code = GetInterfaceDnsSettings(adapter, ref raw);
                    if (code != 0) { Console.WriteLine("  an adapter Windows does not read: " + code); continue; }
                    Check(Marshal.PtrToStringUni(raw.NameServer) == servers, "dns: Windows reads the same servers as the registry");
                    FreeInterfaceDnsSettings(ref raw);
                }
    }

    static async Task DnsPageTests(string shots)
    {
        Engine e = NewEngine();
        List<Tweak> tweaks = new List<Tweak> { Reg("one", "W1", 1, false) };
        Txt.Italian = false;
        string only = null;
        MainWindow m = new MainWindow(e, () => { Scan s = Scan.Of(tweaks, e.Journal); s.ScanOnly = only; return s; });
        Check(m.SetDns == e.SetDns && m.UndoDns == e.UndoDns && m.OldDns == e.OldDns, "dns page: connected to the part that sets the DNS");
        // From here on nothing in this test can reach the real one.
        m.SetDns = null; m.UndoDns = null; m.OldDns = null;
        e.Elevate = job => { throw new InvalidOperationException("a page test asked for administrator rights"); };
        int looks = 0, scans = 0;
        Dns.Now latest = null;
        string asked = null, set = null;
        bool answer = false;
        Dns.Now now = new Dns.Now { Adapter = "{a}", Name = "Ethernet", V4 = { "192.168.1.1" } };
        Func<Dns.Now> copy = () => new Dns.Now { Adapter = now.Adapter, Name = now.Name, V4 = now.V4.ToList(), V6 = now.V6.ToList(), ByHand = now.ByHand, Router = now.Router, Provider = now.Provider, Blocked = now.Blocked };
        Dns.Report made = null;
        Func<Dns.Row[], Dns.Report> report = rows => new Dns.Report { Rows = rows.ToList() };
        Func<Dns.Row> router = () => new Dns.Row { Id = "now", Name = new Txt("Your DNS now", "Il tuo DNS attuale"), InUse = true, Known = 31, New = 74, Asked = 40 };
        Func<string, double, double, Dns.Row> row = (id, known, fresh) => new Dns.Row { Id = id, Name = Dns.Providers.Single(x => x.Id == id).Name, Known = known, New = fresh, Asked = 40 };
        Func<Dns.Row[]> five = () => new[] { router(), row("quad9", 18, 52), row("cloudflare", 12, 38), row("google", 14, 41), row("adguard", 35, 90), row("opendns", 24, 60) };
        m.LookAtDns = () => { Dns.Now read = copy(); latest = read; looks++; return read; };
        Func<Dns.Now> look = m.LookAtDns;
        m.ScanDns = step => { scans++; step("Cloudflare", 0, 6); made.Now = copy(); return made; };
        Func<string, string, string, bool> real = m.Question;
        m.Question = (t, y, n) => { asked = t; return answer; };
        m.Window.ShowActivated = false; m.Window.ShowInTaskbar = false; m.Window.WindowStartupLocation = WindowStartupLocation.Manual; m.Window.Left = -5000; m.Window.Top = 0;
        m.Window.Show();
        await m.Refresh();
        ContentControl page = (ContentControl)m.Window.FindName("Page");
        TextBlock msg = (TextBlock)m.Window.FindName("Message");
        Func<List<string>> words = () => { m.Window.UpdateLayout(); return Words(page).ToList(); };
        Func<List<Button>> uses = () => { m.Window.UpdateLayout(); return All<Button>(page).Where(b => b.Tag is string && ((string)b.Tag).StartsWith("dns:")).ToList(); };
        Func<string, Button> tagged = tag => { m.Window.UpdateLayout(); return All<Button>(page).SingleOrDefault(b => (string)b.Tag == tag); };
        // Until the page has read the DNS so many times more and shows what it read last.
        Func<int, int, Task> seen = (before, times) => Until(() => page.IsEnabled && looks >= before + times && m.DnsOnScreen == latest);
        Func<Dns.Report, Task> scan = async r => { made = r; int before = scans, read = looks; Click(tagged("dns-scan")); await Until(() => scans > before); await seen(read, 1); };
        Func<Task> refresh = async () => { int read = looks; await m.Refresh(); await seen(read, 1); };
        // A change reads it twice: right after, and at the end of the new scan.
        Func<string, string, Task> change = async (tag, text) => { int read = looks; Click(tagged(tag)); await Until(() => msg.Text.StartsWith(text)); await seen(read, 2); };

        Check(looks == 0, "dns page: reads nothing before it is opened");
        Open(m, "dns");
        await Until(() => words().Contains("192.168.1.1"));
        Check(words().Any(w => w.StartsWith("DNS finds the address of every site you open.")), "dns page: says what DNS is");
        Check(scans == 0 && words().Any(w => w.StartsWith("From the router") && w.EndsWith("Ethernet")) && uses().Count == 0 && tagged("dns-undo") == null, "dns page: opening it reads the DNS in use and asks no server");
        Shot(m.Window, Path.Combine(shots, "dns-en-first.png"), 840);
        // Reading again, as on every return to the window, must not swap the button under the mouse.
        Func<Task> again = async () => { Open(m, "home"); int n = looks; Open(m, "dns"); await seen(n, 1); };
        object drawn = page.Content;
        await again();
        Check(page.Content == drawn, "dns page: stays as it is while the DNS is the same");
        now.Name = "Wi-Fi"; await again();
        Check(page.Content != drawn && words().Any(w => w.EndsWith("Wi-Fi")), "dns page: shows another connection at once");
        now.Name = "Ethernet"; await again();

        // Without the part that sets the DNS there is nothing to press.
        Dns.Report clear = report(five()); clear.Faster = "cloudflare";
        await scan(clear);
        Check(words().Contains("Cloudflare is clearly faster") && uses().Count == 0 && !words().Any(w => w.Contains("Use this one")), "dns page: no buttons when nothing can set the DNS, and none is named");
        m.SetDns = id => { set = id; return new RunReport { Cancelled = true }; };
        await scan(clear);
        Check(words().Contains("Known sites: 12 ms instead of 31 ms. New sites: 38 ms instead of 74 ms.") && words().Any(w => w.StartsWith("To switch, press Use this one")) && string.Join(",", uses().Select(b => (string)b.Tag)) == "dns:cloudflare,dns:google,dns:quad9,dns:opendns,dns:adguard", "dns page: fastest first, and every other server can be chosen");
        Check(words().Contains("In use") && !words().Any(w => w.StartsWith("lost answers")), "dns page: marks the DNS in use and is silent about losses that did not happen");
        Shot(m.Window, Path.Combine(shots, "dns-en-result.png"), 1120);

        // The copied text has names and times, and nothing about the network.
        string copied = null;
        m.Copy = t => copied = t;
        Click(tagged("dns-copy"));
        Check(copied.Contains("Cloudflare is clearly faster") && copied.Contains("Cloudflare: known sites 12 ms, new sites 38 ms") && copied.Contains("Your DNS now (in use): known sites 31 ms") && copied.IndexOf("Cloudflare: ") < copied.IndexOf("AdGuard: ") && !copied.Contains("192.168") && !copied.Contains("Ethernet") && msg.Text.StartsWith("Result copied"), "dns page: the result can be copied, without addresses: " + copied);
        Action<string> kept = m.Copy; m.Copy = t => { throw new InvalidOperationException("in use"); }; Click(tagged("dns-copy")); m.Copy = kept;
        Check(msg.Text == "Could not copy: in use", "dns page: says when copying fails");

        // Choosing one.
        Click(tagged("dns:adguard"));
        Check(set == null && asked.StartsWith("Use AdGuard?") && asked.Contains("(Ethernet)") && asked.Contains("Blocks ads") && asked.Contains("hotel or public Wi-Fi") && asked.Contains("devices at home") && asked.Contains("administrator") && asked.Contains("Undo is one press"), "dns page: says what changes before anything happens");
        answer = true; await change("dns:cloudflare", "You declined");
        Check(set == "cloudflare" && tagged("dns-undo") == null && uses().Count == 5 && words().Contains("Cloudflare is clearly faster"), "dns page: a declined prompt changes nothing and keeps the results");
        m.SetDns = id => new RunReport { Results = { new Result { Tweak = tweaks[0], Outcome = Outcome.Failed, Error = "The new DNS did not answer here, so your old one is back." } } };
        await change("dns:cloudflare", "Changing the DNS did not work. The");
        Check(msg.Text == "Changing the DNS did not work. The new DNS did not answer here, so your old one is back." && words().Contains("192.168.1.1"), "dns page: a failure says why, and shows the DNS that is really in use");
        m.SetDns = id => new RunReport();
        await change("dns:cloudflare", "The DNS was not changed.");
        m.SetDns = id => { throw new InvalidOperationException("no luck"); };
        await change("dns:cloudflare", "Changing the DNS did not work. no luck");
        Check(page.IsEnabled && uses().Count == 5, "dns page: an exception while setting leaves the page usable");
        m.SetDns = id => { now.V4 = new List<string> { "1.1.1.1", "1.0.0.1" }; now.ByHand = true; now.Provider = id; e.Journal.Save("dns", new Dictionary<string, string> { { "x", "y" } }); return new RunReport { Results = { new Result { Tweak = tweaks[0], Outcome = Outcome.Done } } }; };
        m.UndoDns = () => { now.V4 = new List<string> { "192.168.1.1" }; now.ByHand = false; now.Provider = null; e.Journal.Delete("dns"); return new RunReport { Results = { new Result { Tweak = tweaks[0], Outcome = Outcome.Done } } }; };
        await change("dns:cloudflare", "Done: this PC now uses Cloudflare.");
        Check(words().Contains("The DNS changed after this scan") && tagged("dns:cloudflare") == null && tagged("dns:google") != null && tagged("dns-undo") != null && words().Count(w => w == "In use") == 1 && words().Contains("Your DNS before") && !words().Contains("Your DNS now") && words().Any(w => w.StartsWith("Set in Windows") && w.EndsWith("1.1.1.1, 1.0.0.1")), "dns page: after the change it shows the new DNS, calls the times old, and offers the way back");
        Shot(m.Window, Path.Combine(shots, "dns-en-changed.png"), 1120);
        Func<string, RunReport> whole = m.SetDns;
        m.SetDns = id => { RunReport r = whole(id); now.V6.Add("fd00::1"); now.Provider = null; return r; };
        await change("dns:google", "Google is set, but Windows can still ask another DNS too");
        Check(words().Count(w => w == "In use") == 0, "dns page: does not call it done while another DNS is still in use");
        now.V6.Clear(); now.Provider = "cloudflare"; now.V4 = new List<string> { "1.1.1.1", "1.0.0.1" }; m.SetDns = whole;
        Txt.Italian = true; await refresh();
        Check(words().Contains("DNS in uso") && words().Contains("Il DNS è cambiato dopo questa scansione") && uses().Count == 4, "dns page: the results survive a refresh and a change of language");
        Txt.Italian = false; await refresh();

        // The way back shows what returns.
        m.OldDns = () => "from the router";
        answer = false; asked = null; Click(tagged("dns-undo"));
        Check(asked.Contains("This comes back: from the router") && now.Provider == "cloudflare", "dns page: undo shows what comes back, and asks first");
        m.OldDns = () => { throw new InvalidDataException("x"); };
        answer = true; await change("dns-undo", "Your old DNS is back.");
        Check(!asked.Contains("This comes back") && tagged("dns-undo") == null && words().Contains("192.168.1.1") && words().Contains("Cloudflare is clearly faster"), "dns page: undo works even when its file cannot be read, and the results fit again");

        // Every other verdict.
        Dns.Report fine = report(new[] { router(), row("cloudflare", 30, 70), row("google", 33, 80) });
        await scan(fine);
        Check(words().Contains("Your DNS is already fine") && words().Contains("The differences are too small to notice."), "dns page: small differences are called small");
        fine = report(new[] { router(), row("cloudflare", 30, 38) });
        await scan(fine);
        Check(words().Contains("No server is clearly faster") && !words().Contains("The differences are too small to notice.") && uses().Count == 1, "dns page: 38 ms instead of 74 ms for new sites is not called too small to notice");
        fine = report(new[] { router(), row("cloudflare", 30, 70) }); foreach (Dns.Row r in fine.Rows) r.Lost = 7;
        await scan(fine);
        Check(words().Contains("Your DNS lost some answers") && !words().Contains("Your DNS is already fine") && words().Any(w => w.Contains("may be your connection")), "dns page: a DNS that keeps losing answers is not called fine");
        fine = report(new[] { router(), row("google", 53, 80) }); fine.Rows[0].Lost = 1; fine.Rows[1].Lost = 40;
        await scan(fine);
        Check(words().Contains("It answered fastest. There is nothing to change.") && words().Contains("No answer.") && words().Contains("lost answers: 1 of 40") && uses().Count == 0, "dns page: a server that never answered cannot be chosen");
        Dns.Report dead = report(new[] { router(), row("google", 14, 41) }); dead.Rows[0].Lost = 40; dead.Faster = "google";
        await scan(dead);
        Check(words().Contains("Your DNS now: No answer.") && uses().Count == 1, "dns page: a silent DNS can be replaced");
        fine = report(new[] { router(), row("quad9", 0, 0), row("google", 33, 80) }); fine.Rows[1].Refused = true;
        await scan(fine);
        Check(words().Contains("Not available in your country or on your connection.") && !words().Contains("No answer.") && string.Join(",", uses().Select(b => (string)b.Tag)) == "dns:google" && words().Count(w => w.StartsWith("known sites")) == 2, "dns page: a provider that refuses this connection has no times and cannot be chosen");
        Shot(m.Window, Path.Combine(shots, "dns-en-refused.png"), 840);
        Dns.Report caught = report(new[] { router(), row("cloudflare", 0.6, 30), row("google", 0.6, 31) }); caught.Rows[0].Known = 0.6; caught.Intercepted = true; caught.Faster = "cloudflare";
        await scan(caught);
        Check(words().Contains("Changing the DNS here changes nothing") && words().Any(w => w.EndsWith("Known sites are already answered quickly. If pages still load slowly, look at the Wi-Fi or the internet line first.")) && uses().Count == 0 && !words().Any(w => w.Contains("Cloudflare is") || w == "Cloudflare") && words().Contains("known sites under 1 ms"), "dns page: a router that answers for everyone gives no winner and no buttons");
        Shot(m.Window, Path.Combine(shots, "dns-en-intercepted.png"), 840);
        Dns.Report off = report(new Dns.Row[0]); off.Offline = true;
        await scan(off);
        Check(words().Contains("No server answered") && uses().Count == 0 && tagged("dns-copy") == null && !words().Any(w => w.Contains("Undo DNS change")), "dns page: offline is said plainly");
        // As on hotel Wi-Fi: the new DNS may be the reason, so the way back is named.
        e.Journal.Save("dns", new Dictionary<string, string> { { "x", "y" } });
        await scan(off);
        Check(words().Contains("If sites stopped opening after you changed the DNS, press Undo DNS change.") && (string)tagged("dns-undo").Content == "Undo DNS change", "dns page: offline after a change names the way back");
        Shot(m.Window, Path.Combine(shots, "dns-en-offline.png"), 700);
        Txt.Italian = true; await refresh();
        Check(words().Any(w => w.EndsWith("premi Ripristina il vecchio DNS.")) && (string)tagged("dns-undo").Content == "Ripristina il vecchio DNS", "dns page: and in Italian");
        Txt.Italian = false; e.Journal.Delete("dns"); await refresh();
        dead.Rows[1].Lost = 40;
        await scan(dead);
        Check(words().Contains("No server answered") && uses().Count == 0, "dns page: no winner when every answer was lost");
        dead.Rows[1].Refused = true;
        await scan(dead);
        Check(words().Contains("No server can be used here") && !words().Any(w => w.Contains("Check the internet connection")), "dns page: servers that refuse are not called a missing connection");
        dead.Rows[1].Refused = false;
        Func<Action<string, int, int>, Dns.Report> works = m.ScanDns;
        m.ScanDns = step => { scans++; throw new InvalidOperationException("no socket"); };
        await scan(null);
        Check(words().Contains("The scan did not work") && words().Contains("no socket") && tagged("dns-scan").IsEnabled, "dns page: a failed scan says why and can be repeated");
        m.ScanDns = works;

        // Not here: the reason is shown, scanning still works.
        now.Blocked = "A VPN is on.";
        await scan(clear);
        Check(words().Contains("A VPN is on.") && words().Contains("Cloudflare is clearly faster") && words().Any(w => w.EndsWith("Only a comparison: the app does not change the DNS here.")) && uses().Count == 0, "dns page: where the DNS must stay it says why and still measures");
        Shot(m.Window, Path.Combine(shots, "dns-en-blocked.png"), 840);
        dead.Rows[1].Lost = 0; dead.Faster = null;
        await scan(dead);
        Check(words().Contains("Press Scan DNS once more.") && !words().Any(w => w.Contains("choose another one")), "dns page: where nothing can be chosen it does not ask to choose");
        await scan(clear);
        now.Blocked = null; only = "Not this Windows."; await refresh();
        Check(uses().Count == 0, "dns page: nothing can be chosen on an unsupported Windows");
        only = null; await refresh();
        Check(uses().Count == 5, "dns page: the choice is back afterwards");

        // A second press, or another page, while the servers are being asked.
        System.Threading.ManualResetEventSlim gate = new System.Threading.ManualResetEventSlim();
        int began = scans;
        m.ScanDns = step => { scans++; step("Google", 1, 6); gate.Wait(5000); made.Now = copy(); return made; };
        int earlier = looks;
        Button go = tagged("dns-scan"); Click(go);
        await Until(() => words().Contains("2 of 6: Google"));
        StackPanel nav = (StackPanel)m.Window.FindName("Nav");
        Check(!nav.IsEnabled && All<Button>(page).Count() == 1 && tagged("dns-cancel").IsCancel && scans == began + 1, "dns page: shows its progress, and only Cancel can be pressed");
        Shot(m.Window, Path.Combine(shots, "dns-en-working.png"), 700);
        Click(go);
        await Task.Delay(100);
        Check(scans == began + 1, "dns page: a second press does not start a second scan");
        gate.Set();
        await seen(earlier, 1);
        Check(words().Contains("Cloudflare is clearly faster"), "dns page: the result is there afterwards");
        gate.Reset();
        m.ScanDns = step => { scans++; step("Google", 1, 6); gate.Wait(5000); step("Google", 2, 6); return report(new[] { router() }); };
        Click(tagged("dns-scan"));
        await Until(() => tagged("dns-cancel") != null && words().Contains("2 of 6: Google"));
        Click(tagged("dns-cancel")); gate.Set();
        await Until(() => nav.IsEnabled);
        Check(msg.Text == "Cancelled." && words().Contains("Cloudflare is clearly faster") && tagged("dns-scan") != null, "dns page: Cancel stops the scan and keeps the earlier result");

        gate.Reset();
        m.ScanDns = step => { scans++; step("Google", 1, 6); gate.Wait(5000); Dns.Report part = report(new[] { router() }); part.Now = copy(); return part; };
        Click(tagged("dns-scan"));
        await Until(() => tagged("dns-cancel") != null && words().Contains("2 of 6: Google"));
        Click(tagged("dns-cancel")); gate.Set();
        await Until(() => nav.IsEnabled);
        Check(msg.Text == "Cancelled." && words().Contains("Cloudflare is clearly faster") && !words().Contains("Your DNS is already fine"), "dns page: Cancel at the last question keeps the earlier result, too");

        // Two readings at once, and the older one ends last.
        System.Threading.ManualResetEventSlim slow = new System.Threading.ManualResetEventSlim(), entered = new System.Threading.ManualResetEventSlim(), left = new System.Threading.ManualResetEventSlim();
        m.LookAtDns = () => { entered.Set(); slow.Wait(5000); left.Set(); return new Dns.Now { Adapter = now.Adapter, Name = "Old reading", V4 = { "192.168.1.1" } }; };
        Open(m, "ram"); Open(m, "dns");
        await Until(() => entered.IsSet);
        m.LookAtDns = look;
        await again();
        slow.Set();
        await Until(() => left.IsSet);
        await Task.Delay(60);
        Check(m.DnsOnScreen == latest && !words().Any(w => w.EndsWith("Old reading")), "dns page: a slow old reading does not hide a newer one");

        // A click that is under way ends on the page it began on.
        bool down = true; m.Pressing = () => down;
        object shown = page.Content; string usual = now.Name;
        now.Name = "Renamed"; Open(m, "ram"); Open(m, "dns");
        await Until(() => latest.Name == "Renamed");
        await Task.Delay(100);
        Check(page.Content == shown, "dns page: no new page while the mouse button is down");
        down = false;
        await Until(() => words().Any(w => w.Contains("Renamed")));
        Check(page.Content != shown, "dns page: but right after it");
        now.Name = usual; await again();

        // Another connection makes the old times worthless.
        now.Adapter = "{b}"; now.Name = "Wi-Fi"; Open(m, "ram"); Open(m, "dns");
        await Until(() => words().Any(w => w.EndsWith("Wi-Fi")));
        Check(!words().Contains("Cloudflare is clearly faster") && uses().Count == 0, "dns page: another connection drops the old results");
        m.LookAtDns = () => { throw new InvalidOperationException("no registry"); };
        Open(m, "ram"); Open(m, "dns");
        await Until(() => words().Contains("no registry"));
        Check(words().Contains("Could not be read") && tagged("dns-scan").IsEnabled, "dns page: says when the DNS cannot be read");
        m.LookAtDns = look;

        // The smallest window, then Italian, with losses and a DNS that can be put back.
        clear.Rows[4].Lost = 5;
        e.Journal.Save("dns", new Dictionary<string, string> { { "x", "y" } });
        m.ScanDns = works; m.Window.Width = m.Window.MinWidth;
        Open(m, "ram"); Open(m, "dns");
        await scan(clear);
        Check(Fits(page), "dns page: nothing is cut off in the smallest window, English");
        Shot(m.Window, Path.Combine(shots, "dns-en-small.png"), 1180);
        Txt.Italian = true; await refresh();
        Check(words().Contains("Cloudflare è nettamente più veloce") && words().Contains("siti noti 12 ms") && words().Contains("Dal più veloce") && Fits(page), "dns page: nothing is cut off in the smallest window, Italian");
        Shot(m.Window, Path.Combine(shots, "dns-it-small.png"), 1180);
        m.Window.Width = 1220;
        Shot(m.Window, Path.Combine(shots, "dns-it-result.png"), 1120);
        answer = false; Click(tagged("dns:quad9"));
        Check(asked.StartsWith("Usare Quad9?") && asked.Contains("Blocca i siti noti per malware. Può bloccare anche un sito"), "dns page: the question is in Italian too");
        // The real question, to look at: it closes itself, which means no.
        bool? sure = null; double tall = 0;
        m.Opening = d =>
        {
            d.WindowStartupLocation = WindowStartupLocation.Manual; d.Left = -5000; d.Top = 0;
            d.Loaded += (s, e1) => d.Dispatcher.BeginInvoke(new Action(() => { tall = d.ActualHeight; Shot(d, Path.Combine(shots, "dns-it-question.png"), d.ActualHeight); d.Close(); }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        };
        Func<string, string, string, bool> pretend = m.Question; set = null;
        m.Question = (t, y, n) => { sure = real(t, y, n); return sure.Value; };
        Click(tagged("dns:quad9"));
        await Until(() => sure != null);
        m.Question = pretend;
        Check(sure == false && set == null && tall > 0 && tall < 512, "dns page: the question fits a small screen, and closing it means no: " + tall);
        await scan(caught);
        Check(words().Contains("Qui cambiare DNS non cambia nulla") && uses().Count == 0, "dns page: the router's case in Italian");
        // The usual case: the router, by its name and not only by its number. Then long names and addresses.
        now.Adapter = "{c}"; now.Name = "Ethernet"; now.V4 = new List<string> { "192.168.1.1" }; now.Router = true; now.ByHand = false; now.Provider = null; e.Journal.Delete("dns");
        m.Window.Width = 1220; Open(m, "ram"); Open(m, "dns");
        await Until(() => words().Contains("Il tuo router"));
        Check(words().Contains("Ethernet  \u00B7  192.168.1.1") && words().Any(w => w.StartsWith("Il DNS trova l'indirizzo")), "dns page: names the router");
        Shot(m.Window, Path.Combine(shots, "dns-it-first.png"), 840);
        now.Name = "vEthernet (Realtek PCIe 2.5GbE Family Controller - Virtual Switch) 12"; now.V4.Clear(); now.V6 = new List<string> { "2001:0db8:85a3:1111:2222:8a2e:0370:7334", "2001:0db8:85a3:1111:2222:8a2e:0370:7335" }; now.Router = false; now.ByHand = true;
        e.Journal.Save("dns", new Dictionary<string, string> { { "x", "y" } });
        m.Window.Width = m.Window.MinWidth; Open(m, "ram"); Open(m, "dns");
        await Until(() => words().Any(w => w.StartsWith("Impostato in Windows")));
        Check(Fits(page) && tagged("dns-undo") != null, "dns page: long names and addresses fit in the smallest window");
        Shot(m.Window, Path.Combine(shots, "dns-it-long.png"), 640);
        Txt.Italian = false;
        m.Window.Close();
        await DnsUndoQuestions();
    }

    /// Whatever starts the undo first shows the addresses from the undo file, which any program can edit.
    static async Task DnsUndoQuestions()
    {
        DnsLab x = new DnsLab();
        x.Write(DnsLab.Wifi, false, "203.0.113.5");
        x.Engine.SetDns("google");
        MainWindow m = new MainWindow(x.Engine, () => Scan.Of(new List<Tweak> { x.Tweak() }, x.Engine.Journal));
        string asked = null;
        bool answer = false;
        m.LookAtDns = () => x.Now;
        m.Question = (t, y, n) => { asked = t; return answer; };
        m.Window.ShowActivated = false; m.Window.ShowInTaskbar = false; m.Window.WindowStartupLocation = WindowStartupLocation.Manual; m.Window.Left = -5000; m.Window.Top = 0;
        m.Window.Show();
        await m.Refresh();
        x.Sets.Clear();
        Click((Button)m.Window.FindName("UndoAll"));
        Check(asked != null && asked.Contains("This DNS comes back: IPv4: 203.0.113.5") && x.Sets.Count == 0, "dns: undo everything shows the addresses first: " + asked);
        Open(m, "Network");
        m.Window.UpdateLayout();
        Button one = All<Button>((ContentControl)m.Window.FindName("Page")).Single(b => AutomationProperties.GetName(b) == "Undo: DNS server");
        asked = null; Click(one);
        Check(asked != null && asked.Contains("This comes back: IPv4: 203.0.113.5") && x.Sets.Count == 0, "dns: so does Undo next to the setting: " + asked);
        answer = true; Click(one);
        await Until(() => !x.Saved && ((TextBlock)m.Window.FindName("Message")).Text == "Your old DNS is back.");
        Check(!x.Saved && x.All == "203.0.113.5 - - -", "dns: and then puts them back");
        m.Window.Close();
    }

    /// No pill, button or word sticks out of the page.
    static bool Fits(ContentControl page)
    {
        page.UpdateLayout();
        return All<FrameworkElement>(page).Where(f => f.IsVisible && f.ActualWidth > 0 && (f is Button || f is TextBlock)).All(f =>
        {
            double left = f.TranslatePoint(new Point(), page).X;
            return left >= -1 && left + f.ActualWidth <= page.ActualWidth + 1 && LayoutInformation.GetLayoutClip(f) == null;
        });
    }
}
