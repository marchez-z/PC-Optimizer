// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PCOptimizer
{
    public partial class MainWindow
    {
        /// Reads which DNS is in use (offline), measures the servers (online), and changes the DNS as administrator.
        public Func<Dns.Now> LookAtDns = Dns.Look;
        public Func<Action<string, int, int>, Dns.Report> ScanDns = Dns.Scan;
        public Func<string, RunReport> SetDns;
        public Func<RunReport> UndoDns;
        /// What Undo would bring back, in words, from the undo file. Null or an error: not known.
        public Func<string> OldDns;
        Dns.Now dns;
        Dns.Report dnsScan; // kept while the app is open, also through a refresh
        string dnsError, dnsScanError, dnsDrawn;
        int dnsReads;
        TextBlock dnsVerdict;

        /// The page came on the screen.
        void DnsShown() { Task reading = ReadDns(); }

        async Task ReadDns()
        {
            // An older reading that comes back late must not hide a newer one.
            int turn = ++dnsReads;
            Dns.Now now = null;
            string error = null;
            try { now = await Task.Run(LookAtDns); } catch (Exception e) { error = e.Message; }
            if (turn != dnsReads) return;
            dns = now;
            dnsError = error;
            // Another connection, for example a VPN: what was measured says nothing about it.
            if (dns != null && dnsScan != null && dnsScan.Now.Adapter != dns.Adapter) dnsScan = null;
            // Coming back to the window reads again. An unchanged page stays as it is.
            await Released();
            if (turn == dnsReads && !busy && dnsDrawn != DnsSeen()) Redraw("dns", DnsPage);
        }

        /// What the page shows of the DNS in use.
        string DnsSeen() { return dns == null ? dnsError : string.Join("|", dns.ByHand, dns.Adapter, dns.Name, dns.Provider, dns.Blocked, string.Join(",", dns.V4), string.Join(",", dns.V6)); }

        async Task CompareDns()
        {
            if (busy) return;
            Say(null, null);
            SetBusy(true);
            Working(Txt.T("Comparing DNS servers", "Confronto dei server DNS"), Txt.T("This only asks questions. Nothing is changed.", "Fa solo domande. Non modifica nulla."));
            bool stop = false;
            CanCancel(Txt.T("About 15 seconds.", "Circa 15 secondi."), "dns-cancel", () => { stop = true; Dns.Stop(); });
            Action<string, int, int> step = (text, done, total) =>
            {
                if (stop) throw new OperationCanceledException();
                Window.Dispatcher.BeginInvoke(new Action(() => ShowStep(text, done, total)));
            };
            // Nothing is changed, so the window may be closed meanwhile.
            scanning = true;
            try
            {
                Dns.Report r = await Task.Run(() => ScanDns(step));
                // Cancelled at the last question: the scan still ends, but with answers missing.
                if (!stop) { dnsScan = r; dns = r.Now; dnsError = dnsScanError = null; dnsReads++; }
            }
            catch (OperationCanceledException) { } // Cancel, or the window closes. An earlier result stays.
            catch (Exception e) { dnsScan = null; dnsScanError = e.Message; }
            finally { scanning = false; SetBusy(false); }
            pages["dns"] = DnsPage();
            Show("dns");
            Window.UpdateLayout();
            menu["dns"].Focus();
            if (stop) Say(Txt.T("Cancelled.", "Annullato."), Warn);
            else if (dnsVerdict != null) Announce(dnsVerdict);
        }

        /// To: the chosen provider, or null for the way back.
        async Task ChangeDns(Func<RunReport> work, Dns.Provider to)
        {
            SetBusy(true);
            Say(Txt.T("Waiting for your permission. The change then takes a few seconds.", "In attesa del tuo permesso. Poi la modifica richiede qualche secondo."), Soft);
            RunReport rep = null;
            string error = null;
            try { rep = await Task.Run(work); } catch (Exception e) { error = e.Message; }
            // Also after a failure: the page shows what Windows uses now, not what was asked for.
            await ReadDns();
            await Refresh();
            Result failed = rep == null ? null : rep.Results.FirstOrDefault(r => r.Outcome == Outcome.Failed);
            if (failed != null) error = failed.Error ?? "";
            string stuck = engine.Journal.Has("dns") ? Txt.T(" If sites stop opening, press Undo DNS change.", " Se i siti non si aprono più, premi Ripristina il vecchio DNS.") : "";
            if (error != null) Say((to == null ? Txt.T("Putting the old DNS back did not work. ", "Il ripristino del vecchio DNS non è riuscito. ") : Txt.T("Changing the DNS did not work. ", "La modifica del DNS non è riuscita. ")) + error, Bad);
            else if (rep.Cancelled) Say(Txt.T("You declined, so the DNS was not changed.", "Hai rifiutato, quindi il DNS non è stato modificato."), Warn);
            else if (rep.Count(Outcome.Done) == 0) Say(Txt.T("The DNS was not changed.", "Il DNS non è stato modificato."), Warn);
            else if (to == null) Say(Txt.T("Your old DNS is back.", "È tornato il tuo vecchio DNS."), Good);
            // For example the router's own DNS over IPv6, next to the new one.
            else if (dns != null && dns.Provider != to.Id) Say(to.Name + Txt.T(" is set, but Windows can still ask another DNS too. The change may do little.", " è impostato, ma Windows può ancora chiedere anche a un altro DNS. La modifica può cambiare poco.") + stuck, Warn);
            else Say(Txt.T("Done: this PC now uses ", "Fatto: ora questo PC usa ") + to.Name + "." + stuck, Good);
        }

        async Task UseDns(Dns.Provider p)
        {
            string where = string.IsNullOrEmpty(dns.Name) ? "" : " (" + dns.Name + ")";
            string ask = Txt.T("Use ", "Usare ") + p.Name + "?\n\n"
                + Txt.T("Windows then asks " + p.Name + " where to find the sites you open, for the connection in use" + where + " and every network it joins. " + p.Name + " sees their names, as your DNS does now.",
                    "Windows chiederà a " + p.Name + " dove trovare i siti che apri, per la connessione in uso" + where + " e ogni rete a cui si collega. " + p.Name + " ne vede i nomi, come il DNS attuale.")
                + (p.Note == null ? "" : "\n\n" + p.Note + Txt.T(" It can also block a site you need.", " Può bloccare anche un sito che ti serve."))
                + "\n\n" + Txt.T("These can stop working: sign-in pages of hotel or public Wi-Fi, names at work or school, and names of devices at home.", "Possono smettere di funzionare: le pagine di accesso del Wi-Fi di hotel o luoghi pubblici, i nomi al lavoro o a scuola e quelli dei dispositivi di casa.")
                + "\n\n" + Txt.T("Windows asks for administrator permission next. Undo is one press on this page.", "Ora Windows chiede il permesso di amministratore. Per ripristinare basta un clic su questa pagina.");
            if (!Question(ask, Txt.T("Use ", "Usa ") + p.Name, Txt.T("Cancel", "Annulla"))) return;
            await ChangeDns(() => SetDns(p.Id), p);
        }

        /// What undo would bring back, for every question that comes before it: any program can edit the undo file. Empty when not known.
        string DnsComesBack(string lead)
        {
            string old = null;
            if (OldDns != null) try { old = OldDns(); } catch (Exception) { }
            return string.IsNullOrEmpty(old) ? "" : "\n\n" + lead + old;
        }

        async Task PutDnsBack()
        {
            string ask = Txt.T("Put your old DNS back?", "Ripristinare il vecchio DNS?") + DnsComesBack(Txt.T("This comes back: ", "Torna questo: "))
                + "\n\n" + Txt.T("Windows asks for administrator permission next.", "Ora Windows chiede il permesso di amministratore.");
            if (Question(ask, Txt.T("Undo", "Ripristina"), Txt.T("Cancel", "Annulla"))) await ChangeDns(UndoDns, null);
        }

        static string Ms(double ms) { return ms < 1 ? Txt.T("under 1 ms", "meno di 1 ms") : Math.Round(ms) + " ms"; }
        static bool Measured(double ms) { return ms > 0 && !double.IsNaN(ms) && !double.IsInfinity(ms); }
        static bool Silent(Dns.Row r) { return r.Refused || r.Lost >= r.Asked || !Measured(r.Known); }
        static string WhySilent(Dns.Row r) { return r.Refused ? Txt.T("Not available in your country or on your connection.", "Non disponibile nel tuo Paese o con la tua connessione.") : Txt.T("No answer.", "Nessuna risposta."); }
        /// Both times count the same; a server that never answered comes last.
        static double DnsTime(Dns.Row r) { return Silent(r) ? double.MaxValue : r.Known + (Measured(r.New) ? r.New : r.Known); }

        /// The DNS was changed after it was measured, here or in Windows.
        bool DnsMoved() { return dns != null && (dns.ByHand != dnsScan.Now.ByHand || !dns.V4.SequenceEqual(dnsScan.Now.V4) || !dns.V6.SequenceEqual(dnsScan.Now.V6)); }
        bool DnsInUse(Dns.Row r) { return DnsMoved() ? dns.Provider != null && r.Id == dns.Provider : r.InUse; }

        UIElement DnsPage()
        {
            dnsDrawn = DnsSeen();
            StackPanel p = new StackPanel();
            dnsVerdict = null;
            p.Children.Add(Header(Txt.T("DNS", "DNS"), Txt.T("DNS finds the address of every site you open. With a faster server, sites can start opening sooner. It does not lower the ping in a match.", "Il DNS trova l'indirizzo dei siti che apri. Con un server più veloce possono iniziare ad aprirsi prima. Il ping in partita non si abbassa."), null));
            p.Children.Add(DnsTop());
            if (dns != null && dns.Blocked != null) p.Children.Add(Box(Words(Txt.T("The app does not change this DNS", "L'app non modifica questo DNS"), dns.Blocked)));
            if (dnsScanError != null)
            {
                StackPanel why = Words(Txt.T("The scan did not work", "Scansione non riuscita"), dnsScanError, Bad);
                dnsVerdict = (TextBlock)why.Children[0];
                AutomationProperties.SetLiveSetting(dnsVerdict, AutomationLiveSetting.Polite);
                p.Children.Add(Box(why));
            }
            if (dnsScan != null) DnsResult(p);
            return p;
        }

        Border DnsTop()
        {
            StackPanel top = new StackPanel(), now = new StackPanel();
            now.Children.Add(Text(Txt.T("DNS in use", "DNS in uso"), Soft, 13));
            List<string> addresses = dns == null ? new List<string>() : dns.V4.Count > 0 ? dns.V4 : dns.V6;
            Dns.Provider known = dns == null ? null : Dns.Providers.FirstOrDefault(x => x.Id == dns.Provider);
            TextBlock name = Text(dns == null ? (dnsError == null ? Txt.T("Reading...", "Lettura...") : Txt.T("Could not be read", "Lettura non riuscita"))
                : addresses.Count == 0 ? Txt.T("None found", "Nessuno trovato") : known != null ? known.Name.ToString() : dns.Router ? Txt.T("Your router", "Il tuo router") : addresses[0], Brushes.White, 24, true);
            if (name.Text.Contains(":")) name.FontSize = 17; // an IPv6 address
            TextOptions.SetTextFormattingMode(name, TextFormattingMode.Ideal);
            now.Children.Add(name);
            string from = dns == null ? dnsError : addresses.Count == 0 ? Txt.T("Check that this PC is connected.", "Controlla che il PC sia connesso.")
                : string.Join("  \u00B7  ", new[] { dns.ByHand ? Txt.T("Set in Windows", "Impostato in Windows") : dns.Router ? null : Txt.T("From the router", "Dal router"), dns.Name, string.Join(", ", addresses.Skip(known == null && !dns.Router ? 1 : 0).Take(known == null && !dns.Router ? 1 : 2)) }.Where(x => !string.IsNullOrEmpty(x)));
            if (from != null) now.Children.Add(Text(from, dnsError == null ? Soft : Bad, 13));
            UIElement side = new StackPanel();
            if (UndoDns != null && engine.Journal.Has("dns"))
            {
                Button undo = new Button { Content = Txt.T("Undo DNS change", "Ripristina il vecchio DNS"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), Tag = "dns-undo" };
                undo.Click += async (s, e) => await PutDnsBack();
                side = undo;
            }
            top.Children.Add(SideBySide(now, side));

            Button go = new Button { Content = Txt.T("Scan DNS", "Scansiona DNS"), Style = (Style)Window.FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0), Tag = "dns-scan" };
            go.Click += async (s, e) => await CompareDns();
            top.Children.Add(go);
            TextBlock what = Text(Txt.T("Takes about 15 seconds. Asks your DNS, Cloudflare, Google, Quad9, AdGuard and OpenDNS for well-known and made-up site names, and tests whether something answers in their place. They see your internet address, as any site does.",
                "Dura circa 15 secondi. Chiede al tuo DNS, a Cloudflare, Google, Quad9, AdGuard e OpenDNS dove si trovano siti molto noti e siti inventati, e prova se qualcosa risponde al loro posto. Vedono il tuo indirizzo internet, come ogni sito."), Soft, 13);
            what.Margin = new Thickness(0, 10, 0, 0);
            top.Children.Add(what);
            Border box = Box(top);
            box.Padding = new Thickness(22, 18, 22, 18);
            return box;
        }

        void DnsResult(StackPanel p)
        {
            List<Dns.Row> rows = dnsScan.Rows.OrderBy(DnsTime).ToList();
            Dns.Row mine = rows.FirstOrDefault(r => r.InUse), best = rows.FirstOrDefault(r => r.Id != null && r.Id == dnsScan.Faster);
            bool offline = dnsScan.Offline || rows.All(Silent);
            string title, text;
            Brush colour = Good;
            if (offline && !dnsScan.Offline && rows.Any(r => r.Refused))
            {
                title = Txt.T("No server can be used here", "Qui nessun server è utilizzabile");
                text = Txt.T("The connection works, but the servers refused to answer. Perhaps this network does not allow them, for example at work or at school.", "La connessione funziona, ma i server hanno rifiutato di rispondere. Forse questa rete non li permette, per esempio al lavoro o a scuola.");
                colour = Warn;
            }
            else if (offline)
            {
                title = Txt.T("No server answered", "Nessun server ha risposto");
                text = Txt.T("Check the internet connection, then press Scan DNS.", "Controlla la connessione a internet, poi premi Scansiona DNS.");
                colour = Warn;
            }
            else if (dnsScan.Intercepted)
            {
                title = Txt.T("Changing the DNS here changes nothing", "Qui cambiare DNS non cambia nulla");
                text = Txt.T("Something answers for every server, usually the router, or an ad blocker or antivirus on this PC. This is not a fault.", "Qualcosa risponde al posto di ogni server: di solito il router, oppure un blocca pubblicità o un antivirus su questo PC. Non è un guasto.")
                    + (mine != null && !Silent(mine) && mine.Known <= 30 ? Txt.T(" Known sites are already answered quickly. If pages still load slowly, look at the Wi-Fi or the internet line first.", " Ai siti noti risponde già in fretta. Se le pagine si caricano lentamente, controlla prima il Wi-Fi o la linea internet.") : "");
                colour = White;
            }
            else if (DnsMoved())
            {
                title = Txt.T("The DNS changed after this scan", "Il DNS è cambiato dopo questa scansione");
                text = Txt.T("The times below are from before. Press Scan DNS to compare.", "I tempi qui sotto sono di prima. Premi Scansiona DNS per confrontare.");
                colour = White;
            }
            else if (best != null)
            {
                title = best.Name + Txt.T(" is clearly faster", " è nettamente più veloce");
                text = mine == null ? "" : Silent(mine) ? Txt.T("Your DNS now: ", "Il tuo DNS attuale: ") + WhySilent(mine)
                    : Txt.T("Known sites: ", "Siti noti: ") + Ms(best.Known) + Txt.T(" instead of ", " invece di ") + Ms(mine.Known) + "."
                        + (Measured(best.New) && Measured(mine.New) ? Txt.T(" New sites: ", " Siti nuovi: ") + Ms(best.New) + Txt.T(" instead of ", " invece di ") + Ms(mine.New) + "." : "");
                if (!CanSetDns())
                {
                    text = (text + Txt.T(" Only a comparison: the app does not change the DNS here.", " Solo un confronto: qui l'app non modifica il DNS.")).Trim();
                    colour = White;
                }
            }
            else if (mine == null || Silent(mine))
            {
                title = mine == null ? Txt.T("No server is clearly faster", "Nessun server è nettamente più veloce") : Txt.T("Your DNS did not answer", "Il tuo DNS non ha risposto");
                text = mine == null ? "" : mine.Refused ? WhySilent(mine) + (CanSetDns() ? Txt.T(" Choose another one below.", " Scegline un altro qui sotto.") : "")
                    : Txt.T("Press Scan DNS once more.", "Premi ancora Scansiona DNS.") + (CanSetDns() ? Txt.T(" If it stays like this, choose another one below.", " Se resta così, scegline un altro qui sotto.") : "");
                colour = mine == null ? White : Warn;
            }
            else if (mine.Lost >= 3 && mine.Lost * 20 >= mine.Asked)
            {
                title = Txt.T("Your DNS lost some answers", "Il tuo DNS ha perso alcune risposte");
                text = Txt.T("No other server was clearly better, so the cause may be your connection, for example the Wi-Fi. Press Scan DNS once more.", "Nessun altro server è andato nettamente meglio: la causa può essere la connessione, per esempio il Wi-Fi. Premi ancora Scansiona DNS.");
                colour = Warn;
            }
            else if (rows[0] != mine && rows.Any(r => !Silent(r) && (mine.Known - r.Known > Dns.Enough || Measured(r.New) && mine.New - r.New > Dns.Enough)))
            {
                title = Txt.T("No server is clearly faster", "Nessun server è nettamente più veloce");
                text = Txt.T("Some times are shorter, but not clearly for both known and new sites. There is no need to change.", "Alcuni tempi sono più brevi, ma non nettamente sia per i siti noti sia per quelli nuovi. Non serve cambiare.");
                colour = White;
            }
            else
            {
                title = Txt.T("Your DNS is already fine", "Il tuo DNS va già bene");
                text = rows[0] == mine ? Txt.T("It answered fastest. There is nothing to change.", "Ha risposto più in fretta di tutti. Non c'è nulla da cambiare.")
                    : Txt.T("The differences are too small to notice.", "Le differenze sono troppo piccole per notarle.");
            }
            StackPanel verdict = new StackPanel();
            dnsVerdict = Text(title, colour, 17, true);
            AutomationProperties.SetLiveSetting(dnsVerdict, AutomationLiveSetting.Polite);
            AutomationProperties.SetHeadingLevel(dnsVerdict, AutomationHeadingLevel.Level2);
            verdict.Children.Add(dnsVerdict);
            if (text != "") verdict.Children.Add(Text(text, White, 13));
            // Not part of the copied text: these name buttons.
            if (best != null && !offline && !dnsScan.Intercepted && !DnsMoved() && CanSetDns()) verdict.Children.Add(Text(Txt.T("To switch, press Use this one next to its name below. Nothing changes until then.", "Per passare a questo, premi Usa questo accanto al suo nome qui sotto. Fino ad allora non cambia nulla."), White, 13));
            if ((offline || mine != null && Silent(mine) && !DnsMoved()) && UndoDns != null && engine.Journal.Has("dns")) verdict.Children.Add(Text(Txt.T("If sites stopped opening after you changed the DNS, press Undo DNS change.", "Se i siti non si aprono più da quando hai cambiato DNS, premi Ripristina il vecchio DNS."), White, 13));
            p.Children.Add(Box(verdict));
            if (offline) return;
            // The other times would be the router's too, under somebody else's name.
            if (dnsScan.Intercepted) rows = rows.Where(DnsInUse).ToList();
            if (rows.Count == 0) return;
            Button copy = new Button { Content = Txt.T("Copy result", "Copia risultato"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0), Tag = "dns-copy" };
            copy.Click += (s, e) =>
            {
                try { Copy(string.Join("\r\n", new[] { "PC Optimizer - DNS", title, text, "" }.Concat(rows.Select(DnsLine)))); Say(Txt.T("Result copied. It leaves out your network addresses.", "Risultato copiato. Non contiene i tuoi indirizzi di rete."), Good); }
                catch (Exception x) { Say(Txt.T("Could not copy: ", "Copia non riuscita: ") + x.Message, Bad); }
            };
            verdict.Children.Add(copy);

            p.Children.Add(Subtitle(dnsScan.Intercepted ? Txt.T("How fast it answers", "Quanto in fretta risponde") : Txt.T("Fastest first", "Dal più veloce")));
            double slowest = rows.Where(r => !Silent(r)).Select(DnsTime).DefaultIfEmpty(1).Max();
            foreach (Dns.Row r in rows) p.Children.Add(DnsRow(r, slowest));
            p.Children.Add(Note(Txt.T("Known sites: names many people ask for. New sites: names the server has to look up first. Less time is better.", "Siti noti: nomi che chiedono in tanti. Siti nuovi: nomi che il server deve prima cercare. Meno tempo è meglio.")));
            if (!dnsScan.Intercepted) p.Children.Add(Note(Txt.T("The fastest DNS can lead to a download server further away: if downloads get slower, undo the change. A browser or VPN with a DNS of its own does not use this one.",
                "Il DNS più veloce può portarti a un server di download più lontano: se i download rallentano, ripristina quello vecchio. I browser e le VPN con un DNS proprio non usano questo.")));
        }

        string DnsLabel(Dns.Row r) { return r.InUse && !DnsInUse(r) && Dns.Providers.All(x => x.Id != r.Id) ? Txt.T("Your DNS before", "Il tuo DNS di prima") : r.Name.ToString(); }

        /// One server in the copied text. Never an address.
        string DnsLine(Dns.Row r)
        {
            return DnsLabel(r) + (DnsInUse(r) ? Txt.T(" (in use)", " (in uso)") : "") + ": " + (Silent(r) ? WhySilent(r) : Txt.T("known sites ", "siti noti ") + Ms(r.Known) + (Measured(r.New) ? Txt.T(", new sites ", ", siti nuovi ") + Ms(r.New) : "")
                + (r.Lost > 0 ? Txt.T(", lost answers: ", ", risposte perse: ") + r.Lost + Txt.T(" of ", " su ") + r.Asked : ""));
        }

        static TextBlock Note(string text)
        {
            TextBlock t = Text(text, Soft, 13);
            t.Margin = new Thickness(2, 10, 0, 0);
            return t;
        }

        Border DnsRow(Dns.Row r, double slowest)
        {
            Dns.Provider known = Dns.Providers.FirstOrDefault(x => x.Id == r.Id);
            bool mine = DnsInUse(r), silent = Silent(r);
            StackPanel left = Words(DnsLabel(r), silent ? WhySilent(r) : known == null || known.Note == null ? null : known.Note.ToString());
            left.VerticalAlignment = VerticalAlignment.Center;
            if (!silent && !dnsScan.Intercepted)
            {
                // Quiet on purpose: the numbers next to it say the same.
                ProgressBar bar = new ProgressBar { Maximum = slowest, Value = DnsTime(r), Height = 4, BorderThickness = new Thickness(0), Background = Line, Foreground = mine ? Paint("#B44CFF") : Paint("#7D66AD"), Margin = new Thickness(0, 9, 0, 2), Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetName(bar, Txt.T("Answer time, compared", "Tempo di risposta, a confronto"));
                left.Children.Add(bar);
            }

            // The widths are the same in every row, so names, bars and times line up.
            StackPanel times = new StackPanel { MinWidth = 150, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
            if (!silent)
            {
                times.Children.Add(Pill(Txt.T("known sites ", "siti noti ") + Ms(r.Known), White));
                if (Measured(r.New)) times.Children.Add(Pill(Txt.T("new sites ", "siti nuovi ") + Ms(r.New), White));
                if (r.Lost > 0) times.Children.Add(Pill(Txt.T("lost answers: ", "risposte perse: ") + r.Lost + Txt.T(" of ", " su ") + r.Asked, r.Lost * 20 > r.Asked ? Warn : Soft));
                foreach (Border pill in times.Children.OfType<Border>().Skip(1)) pill.Margin = new Thickness(0, 5, 0, 0);
            }

            Border end = new Border { Width = 128, VerticalAlignment = VerticalAlignment.Center };
            if (mine) end.Child = Pill(Txt.T("In use", "In uso"), Good);
            else if (known != null && !silent && CanSetDns())
            {
                Button use = new Button { Content = Txt.T("Use this one", "Usa questo"), HorizontalAlignment = HorizontalAlignment.Right, Tag = "dns:" + r.Id };
                AutomationProperties.SetName(use, Txt.T("Use this one: ", "Usa questo: ") + known.Name);
                use.Click += async (s, e) => await UseDns(known);
                end.Child = use;
            }
            Border card = Card(left, SideBySide(times, end));
            if (r.Id != null && r.Id == dnsScan.Faster && !DnsMoved()) card.BorderBrush = Paint("#7A45C4");
            return card;
        }

        bool CanSetDns() { return SetDns != null && dns != null && dns.Blocked == null && scan.ScanOnly == null && !dnsScan.Intercepted; }
    }
}
