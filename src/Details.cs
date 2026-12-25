// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;

namespace PCOptimizer
{
    /// How much a setting is worth, judged from tests and forum reports.
    public enum Worth { High, Depends, Comfort }

    /// What the "More" button shows. Say only what a source or Windows itself supports; when no test was found, say so.
    public class Details
    {
        public Worth Worth;
        public Txt What, Gain, Downside, Reports;
        /// Page with the test or discussion behind Reports, or null.
        public string Source;

        /// Settings that use a policy Microsoft documents only for Pro, Enterprise and Education.
        public static readonly HashSet<string> NotForHome = new HashSet<string> { "update-sharing", "widgets", "diagnostic-data", "ai-features", "activity-history" };

        static readonly Dictionary<string, Details> all = new Dictionary<string, Details>();

        /// For games and startup apps the part before "|" is enough: they all work the same way.
        public static Details Of(string id)
        {
            Details d;
            if (id != null && id.StartsWith("startup|task|", StringComparison.Ordinal)) id = "startup-task";
            return id != null && all.TryGetValue(id.Split('|')[0], out d) ? d : null;
        }

        public static string Name(Worth w)
        {
            return w == Worth.High ? Txt.T("High, if not already set", "Alta, se non è già a posto") : w == Worth.Depends ? Txt.T("Depends on the PC", "Dipende dal PC") : Txt.T("Comfort, not FPS", "Comodità, non FPS");
        }

        static void Add(string id, Worth worth, string source, Txt what, Txt gain, Txt downside, Txt reports)
        {
            all.Add(id, new Details { Worth = worth, Source = source, What = what, Gain = gain, Downside = downside, Reports = reports });
        }

        static Details()
        {
            Txt none = new Txt("We found no reliable test of this one.", "Non abbiamo trovato test affidabili su questa.");
            Txt notFps = new Txt("Not a performance setting, so there is nothing to measure.", "Non riguarda le prestazioni, quindi non c'è nulla da misurare.");

            // ----- FPS and smoothness
            Add("refresh-rate", Worth.High, "https://www.nvidia.com/en-us/geforce/guides/system-latency-optimization-guide",
                new Txt("Sets every monitor to the highest rate it offers at its current resolution. Windows can stay at 60 Hz after a new monitor, cable or driver.", "Imposta ogni monitor alla frequenza più alta per la risoluzione attuale. Windows può restare a 60 Hz dopo un cambio di monitor, cavo o driver."),
                new Txt("At 144 Hz you see a new image every 7 ms instead of every 17 ms at 60 Hz.", "A 144 Hz vedi una nuova immagine ogni 7 ms invece di ogni 17 ms a 60 Hz."),
                new Txt("Slightly more power. If the right rate is missing, try a DisplayPort cable.", "Consuma un po' di più. Se la frequenza giusta non compare, prova un cavo DisplayPort."),
                new Txt("Monitors stuck at 60 Hz are a common question on help forums. NVIDIA's own latency guide also says to use the highest rate.", "I monitor bloccati a 60 Hz sono una domanda comune nei forum. Anche la guida NVIDIA sulla latenza consiglia la frequenza massima."));
            Add("game-mode", Worth.Depends, "https://windowsforum.com/news/windows-11-game-mode-raises-1-lows-not-average-fps.437707/",
                new Txt("Gives the game priority and holds back driver installs and restart messages while you play.", "Dà priorità al gioco e rimanda installazioni di driver e avvisi di riavvio mentre giochi."),
                new Txt("Fewer deep FPS drops when other programs are open. Average FPS stays about the same.", "Meno cali forti di FPS con altri programmi aperti. La media degli FPS resta quasi uguale."),
                new Txt("If one game stutters, try it with Game Mode off.", "Se un gioco va a scatti, provalo con la Modalità gioco disattivata."),
                new Txt("In a test on one laptop, the lowest FPS rose by 9% in CS2 and by almost half in Forza Horizon 5. Two other games did not change. Some forum users still prefer it off.", "In un test su un portatile, gli FPS minimi sono saliti del 9% in CS2 e di quasi metà in Forza Horizon 5. Altri due giochi non sono cambiati. Alcuni utenti la preferiscono disattivata."));
            Add("background-recording", Worth.Depends, "https://www.pcworld.com/article/3315624/gaming/game-bar-for-windows-10-review.html",
                new Txt("Stops Game Bar from recording all the time just to be able to save the last moments.", "Impedisce a Game Bar di registrare di continuo per poter salvare gli ultimi momenti."),
                new Txt("A few FPS back if it was on. It is off by default, so many PCs gain nothing.", "Qualche FPS in più se era attiva. Di norma è disattivata, quindi molti PC non guadagnano nulla."),
                new Txt("You can no longer save the last 30 seconds with Game Bar.", "Non puoi più salvare gli ultimi 30 secondi con Game Bar."),
                new Txt("PCWorld lost 1 to 4 FPS while recording on a budget PC. The effect is smaller with a fast graphics card.", "PCWorld ha perso da 1 a 4 FPS registrando su un PC economico. Con una scheda video veloce pesa meno."));
            Add("windowed-games", Worth.Depends, "https://support.microsoft.com/en-us/topic/3f006843-2c7e-4ed0-9a5e-f9389e535952",
                new Txt("Moves DirectX 10 and 11 games in a window or borderless to the newer way of showing frames.", "Fa usare ai giochi DirectX 10 e 11 in finestra o senza bordi il metodo più recente per mostrare i fotogrammi."),
                new Txt("Less input lag in those games. No change in DirectX 12 or exclusive full screen.", "Meno input lag in quei giochi. Nessun cambiamento con DirectX 12 o a schermo intero esclusivo."),
                new Txt("If a game misbehaves, turn it off just for that game in Settings > System > Display > Graphics.", "Se un gioco dà problemi, disattivala solo per quello in Impostazioni > Sistema > Schermo > Grafica."),
                new Txt("Microsoft says it lowers latency. We found few user reports, and one mention of tearing in some games.", "Microsoft dice che riduce la latenza. Abbiamo trovato poche opinioni di utenti e un caso di tearing in alcuni giochi."));
            Add("variable-refresh", Worth.Depends, "https://devblogs.microsoft.com/directx/os-variable-refresh-rate/",
                new Txt("Lets the monitor follow the FPS in full-screen DirectX 11 games that do not support this themselves.", "Permette al monitor di seguire gli FPS nei giochi DirectX 11 a schermo intero che non lo supportano da soli."),
                new Txt("Smoother motion in those games only. G-SYNC or FreeSync must also be on in the graphics card's app.", "Più fluidità solo in quei giochi. G-SYNC o FreeSync va attivato anche nell'app della scheda video."),
                new Txt("Variable refresh can make some OLED monitors flicker.", "La frequenza variabile può causare sfarfallio su alcuni monitor OLED."),
                new Txt("Microsoft made it for games without their own support. Forum users disagree on whether to leave it on for every game.", "Microsoft l'ha pensata per i giochi che non lo supportano da soli. Nei forum i pareri sono divisi: non tutti la lasciano attiva per ogni gioco."));
            Add("gpu-scheduling", Worth.Depends, "https://www.engadget.com/2300281/hardware-accelerated-gpu-scheduling-not-best-fit-cheap-gpu-reason/",
                new Txt("The graphics card organizes its own work instead of Windows doing it.", "La scheda video organizza da sola il proprio lavoro, invece di Windows."),
                new Txt("Needed for DLSS Frame Generation. Otherwise average FPS hardly changes.", "Serve per DLSS Frame Generation. Altrimenti la media degli FPS cambia pochissimo."),
                new Txt("Uses more graphics memory. With 6 or 8 GB it can cause stutter, so test your games.", "Usa più memoria video. Con 6 o 8 GB può causare scatti: prova i tuoi giochi."),
                new Txt("Tom's Hardware measured less than 1% either way in 2020. In a newer test on a card with 8 GB, turning it off freed almost 1 GB and textures loaded properly again, but cost 3 to 5 FPS.", "Tom's Hardware ha misurato meno dell'1% di differenza nel 2020. In un test più recente su una scheda da 8 GB, disattivarla ha liberato quasi 1 GB e le texture si caricavano bene, ma con 3-5 FPS in meno."));
            Add("nvidia-max-power", Worth.Depends, "https://forums.guru3d.com/threads/any-reason-not-to-enable-prefer-max-performance-for-individual-game-profiles-thanks.442502/",
                new Txt("Stops the NVIDIA card from lowering its speed when a program does not need all of it.", "Impedisce alla scheda NVIDIA di rallentare quando un programma non la usa tutta."),
                new Txt("Can remove stutter in light or older games. Demanding games already run at full speed.", "Può eliminare gli scatti nei giochi leggeri o vecchi. Quelli pesanti usano già la velocità massima."),
                new Txt("The card uses more power, even on the desktop. The fans may run more often.", "La scheda consuma di più, anche sul desktop. Le ventole possono girare più spesso."),
                new Txt("On Guru3D three users say it cured stutter, one of them in videos, and two had none without it. Several set it only for the games that need it.", "Su Guru3D tre utenti dicono che ha eliminato gli scatti, uno di loro nei video, e due non ne avevano neanche senza. Diversi la usano solo per i giochi che ne hanno bisogno."));

            // ----- input lag
            Add("mouse-acceleration", Worth.Depends, "https://www.howtogeek.com/321763/what-is-enhance-pointer-precision-in-windows/",
                new Txt("Windows moves the pointer farther when you move the mouse faster. This makes it depend on distance only.", "Windows sposta di più il puntatore se muovi il mouse più in fretta. Così conta solo la distanza."),
                new Txt("Steadier aim in games that use the Windows pointer. Games with raw input ignore this setting.", "Mira più costante nei giochi che usano il puntatore di Windows. Quelli con input diretto (raw input) la ignorano."),
                new Txt("The pointer feels different on the desktop for a few days.", "Per qualche giorno il puntatore sembrerà diverso sul desktop."),
                new Txt("Commonly recommended for shooters. It changes how aiming feels, not how fast the mouse responds.", "Molto consigliata per gli sparatutto. Cambia la sensazione della mira, non la velocità di risposta del mouse."));
            Add("shortcut-popups", Worth.Comfort, null,
                new Txt("Turns off the keyboard shortcuts for Sticky Keys, Filter Keys and Toggle Keys, not the features themselves.", "Disattiva le scorciatoie di Tasti permanenti, Filtro tasti e Segnali acustici, non le funzioni."),
                new Txt("Pressing Shift many times, or holding it, no longer throws you out of a game.", "Premere Maiusc più volte, o tenerlo premuto, non ti fa più uscire dal gioco."),
                new Txt("If you need these features, turn them on in Settings > Accessibility.", "Se ti servono, puoi attivarle in Impostazioni > Accessibilità."), notFps);
            Add("controller-game-bar", Worth.Comfort, null,
                new Txt("The Xbox button on a controller no longer opens Game Bar.", "Il pulsante Xbox del controller non apre più Game Bar."),
                new Txt("No accidental overlay in the middle of a match.", "Nessuna finestra aperta per sbaglio durante una partita."),
                new Txt("You need the keyboard (Win+G) to open Game Bar. On newer Windows versions, holding the button may still open Task View.", "Per aprire Game Bar serve la tastiera (Win+G). Nelle versioni più recenti di Windows, tenere premuto il pulsante può ancora aprire Visualizzazione attività."), notFps);
            Add("nvidia-one-frame", Worth.Depends, "https://www.nvidia.com/en-us/geforce/guides/system-latency-optimization-guide",
                new Txt("The processor may prepare only one frame in advance, so your input waits less before you see it.", "Il processore prepara un solo fotogramma in anticipo, quindi i tuoi comandi aspettano meno prima di comparire."),
                new Txt("Less input lag when the graphics card is at its limit. None when the processor is the limit.", "Meno input lag quando la scheda video è al limite. Nessun effetto se il limite è il processore."),
                new Txt("With a slow processor it can cost a little smoothness.", "Con un processore lento può togliere un po' di fluidità."),
                new Txt("NVIDIA says Reflex works better and replaces it, so use Reflex in games that have it. We found no good test of this exact setting.", "NVIDIA dice che Reflex funziona meglio e la sostituisce: usalo nei giochi che lo hanno. Non abbiamo trovato buoni test su questa precisa impostazione."));

            // ----- power
            Add("power-plan", Worth.Depends, "https://steamcommunity.com/discussions/forum/11/4526764179304024614",
                new Txt("Adds a plan called PC Optimizer and switches to it. It is Windows' High performance, plus: drives never sleep and timers cannot wake the PC. Your screen and sleep times stay.", "Aggiunge il piano PC Optimizer e lo attiva. È Prestazioni elevate di Windows, ma i dischi non vanno in sospensione e i timer non riattivano il PC. I tempi di schermo e sospensione restano i tuoi."),
                new Txt("Often nothing, sometimes a few FPS in games limited by the processor.", "Spesso nulla, a volte qualche FPS nei giochi limitati dal processore."),
                new Txt("More power and heat when idle. Scheduled tasks no longer wake the PC. Settings may no longer let you change the power mode. Laptops and Ryzen X3D are skipped.", "Più consumo e calore a riposo. Le attività pianificate non riattivano più il PC. In Impostazioni la \"Modalità risparmio energia\" potrebbe risultare bloccata. Portatili e Ryzen X3D vengono saltati."),
                new Txt("In a Steam discussion one user went from 55 to 60 FPS, while about three others call the difference negligible.", "In una discussione su Steam un utente è passato da 55 a 60 FPS, mentre circa altri tre parlano di differenza trascurabile."));
            Add("power-mode", Worth.Depends, "https://www.asus.com/support/FAQ/1046445",
                new Txt("Sets Settings > System > Power & battery > Power mode to Best performance, only for when the laptop is plugged in.", "Imposta su Prestazioni ottimali la modalità in Impostazioni > Sistema > Alimentazione e batteria, solo quando il portatile è collegato."),
                new Txt("Windows then favours speed over saving power. It may help in games limited by the processor, so compare before and after.", "Windows preferisce la velocità al risparmio di energia. Può aiutare nei giochi limitati dal processore: confronta prima e dopo."),
                new Txt("More heat, fan noise and power. The laptop maker's app, such as Armoury Crate, has separate modes of its own.", "Più calore, rumore e consumo. L'app del produttore, come Armoury Crate, ha altre modalità proprie."),
                new Txt("ASUS recommends it for gaming, with the charger connected. We found no reliable test that shows more FPS.", "ASUS la consiglia per giocare, con il caricatore collegato. Non abbiamo trovato test affidabili che mostrino più FPS."));
            Add("usb-power-saving", Worth.Depends, "https://community.frame.work/t/bluetooth-mouse-lag/12933/4",
                new Txt("Windows can put idle USB devices to sleep. This keeps mouse, keyboard and headset awake.", "Windows può sospendere i dispositivi USB inattivi. Così mouse, tastiera e cuffie restano svegli."),
                new Txt("Helps only if a device cuts out or wakes up slowly. Normal input lag does not change.", "Aiuta solo se un dispositivo si disconnette o si risveglia lentamente. L'input lag normale non cambia."),
                new Txt("Slightly more power. Battery use on laptops is not affected.", "Consuma un po' di più. Sui portatili non cambia nulla a batteria."),
                new Txt("Mixed: it fixed a laggy Bluetooth mouse for a Framework user, but did nothing for someone with USB dropouts on Microsoft's forum.", "Pareri misti: ha risolto il lag di un mouse Bluetooth a un utente Framework, ma non le disconnessioni USB di un altro sul forum Microsoft."));
            Add("pcie-power-saving", Worth.Depends, null,
                new Txt("Keeps the connection to the graphics card and SSD fully on instead of letting it rest when idle.", "Tiene sempre attivo il collegamento con scheda video e SSD, invece di farlo riposare quando è inattivo."),
                new Txt("Usually nothing you can feel. It can help on the few PCs where waking up causes stutter.", "Di solito nulla di percepibile. Può aiutare sui pochi PC in cui il risveglio causa scatti."),
                new Txt("Slightly more power when idle.", "Consuma un po' di più a riposo."),
                new Txt("Only single reports, such as one HP user whose stutter stopped. We found no test showing higher FPS.", "Solo casi singoli, come un utente HP a cui sono spariti gli scatti. Nessun test trovato mostra più FPS."));
            Add("power-throttling", Worth.Depends, "https://learn.microsoft.com/en-us/windows/win32/procthread/quality-of-service",
                new Txt("Windows can run background programs more slowly to save energy. This turns that off for all of them.", "Windows può rallentare i programmi in background per risparmiare energia. Così smette di farlo per tutti."),
                new Txt("Little on a desktop PC: Microsoft describes this slowdown mostly for battery use. The game in front and apps that play sound are not slowed down anyway.", "Poco su un PC fisso: Microsoft descrive questo rallentamento soprattutto per l'uso a batteria. Il gioco in primo piano e le app con audio non vengono comunque rallentati."),
                new Txt("Background programs may take more processor time from the game. Laptops are skipped.", "I programmi in background possono togliere più processore al gioco. I portatili vengono saltati."), none);

            // ----- network
            Add("update-sharing", Worth.Depends, "https://support.microsoft.com/en-us/windows/delivery-optimization-in-windows-dbcaf188-0cf9-427a-b791-a7c5d740a48c",
                new Txt("Windows can send parts of its updates to other PCs. This makes it use only Microsoft's servers.", "Windows può inviare parti degli aggiornamenti ad altri PC. Così usa solo i server di Microsoft."),
                new Txt("Prevents ping spikes only if sharing with PCs on the internet was on. Normally Windows shares only inside your home network.", "Evita picchi di ping solo se era attiva la condivisione con PC su Internet. Di norma Windows condivide solo nella rete di casa."),
                new Txt("With several PCs at home, each one downloads its own updates.", "Con più PC in casa, ognuno scarica i propri aggiornamenti."),
                new Txt("Forum users do report lag from this feature. For one of them, turning sharing off was not enough.", "Nei forum c'è chi segnala lag dovuto a questa funzione. A un utente non è bastato disattivare la condivisione."));
            Add("wifi-power-saving", Worth.Depends, null,
                new Txt("Keeps the Wi-Fi adapter at full power instead of letting it rest between data.", "Tiene la scheda Wi-Fi a piena potenza invece di farla riposare tra un dato e l'altro."),
                new Txt("Can remove short ping spikes. A network cable helps far more.", "Può eliminare brevi picchi di ping. Un cavo di rete aiuta molto di più."),
                new Txt("Slightly more power. Battery use on laptops is not affected.", "Consuma un po' di più. Sui portatili non cambia nulla a batteria."),
                new Txt("A common tip on network forums, with mixed results: spikes can also come from the router, driver or adapter.", "Consiglio comune nei forum di rete, con risultati misti: i picchi possono dipendere anche da router, driver o scheda."));
            Add("ethernet-power-saving", Worth.Depends, "https://www.intel.com/content/www/us/en/support/articles/000093989/processors.html",
                new Txt("Turns off Energy Efficient Ethernet, which lets the wired connection rest when it is quiet.", "Disattiva Energy Efficient Ethernet, che fa riposare la connessione via cavo quando c'è poco traffico."),
                new Txt("Can help if your wired connection slows down or drops for a moment. A stable connection does not get faster.", "Può aiutare se la connessione via cavo rallenta o cade per un attimo. Una connessione stabile non diventa più veloce."),
                new Txt("Slightly more power.", "Consuma un po' di più."),
                new Txt("Intel recommends it for sudden speed drops on its I225-V chip and says it helped most customers it worked with. One user with the newer I226-V saw no change.", "Intel lo consiglia per i cali improvvisi di velocità del chip I225-V e dice che ha aiutato la maggior parte dei clienti seguiti. Un utente con il più recente I226-V non ha notato differenze."));

            // ----- lighter Windows
            Add("end-task", Worth.Comfort, null,
                new Txt("Adds \"End task\" to the right-click menu of programs on the taskbar.", "Aggiunge \"Termina attività\" al menu del tasto destro dei programmi sulla barra."),
                new Txt("Close a frozen game without opening Task Manager.", "Chiudi un gioco bloccato senza aprire Gestione attività."),
                new Txt("Unsaved work in the program you close is lost.", "Il lavoro non salvato nel programma che chiudi va perso."), notFps);
            Add("widgets", Worth.Comfort, null,
                new Txt("Turns off the news and weather panel, which runs on parts of Edge in the background.", "Disattiva il pannello con notizie e meteo, che usa componenti di Edge in background."),
                new Txt("A bit of free memory. Useful mainly with 8 GB of RAM or less.", "Un po' di memoria libera. Utile soprattutto con 8 GB di RAM o meno."),
                new Txt("No weather or news on the taskbar.", "Niente meteo né notizie sulla barra."),
                new Txt("Often recommended, but we found no test showing higher FPS.", "Spesso consigliata, ma non abbiamo trovato test che mostrino più FPS."));
            Add("edge-background", Worth.Comfort, null,
                new Txt("Edge no longer preloads when Windows starts or keeps running after you close it.", "Edge non si precarica più all'avvio di Windows e non resta attivo dopo la chiusura."),
                new Txt("A bit of free memory. Useful mainly with 8 GB of RAM or less.", "Un po' di memoria libera. Utile soprattutto con 8 GB di RAM o meno."),
                new Txt("Edge opens more slowly, and its extensions cannot send notifications while it is closed.", "Edge si apre più lentamente e le sue estensioni non inviano notifiche quando è chiuso."), none);
            Add("onedrive", Worth.Comfort, "https://support.microsoft.com/en-us/office/turn-off-disable-or-uninstall-onedrive-f32a17ce-3336-40fe-9c38-6efb09f944b0",
                new Txt("Runs Microsoft's own uninstaller, then clears OneDrive's settings, leftover folders and File Explorer entry. Windows' own OneDrive installer stays, so that Undo works.", "Avvia la disinstallazione ufficiale di Microsoft, poi elimina impostazioni, cartelle rimaste e voce in Esplora file. Resta il programma di installazione incluso in Windows, che serve per Ripristina."),
                new Txt("One less program in the background and at startup. Do not expect more FPS.", "Un programma in meno in background e all'avvio. Non aspettarti più FPS."),
                new Txt("Files no longer sync or back up. Files that are only online do not open from this PC, only at onedrive.com. After Undo you must sign in again.", "I file non vengono più sincronizzati né salvati nel backup. Quelli solo online non si aprono da questo PC, ma solo su onedrive.com. Dopo Ripristina devi accedere di nuovo."),
                new Txt("Microsoft says that uninstalling deletes no files, and that they stay available at onedrive.com.", "Microsoft dice che la disinstallazione non elimina file e che restano disponibili su onedrive.com."));
            Add("transparency", Worth.Comfort, null,
                new Txt("Makes the taskbar, Start and windows solid instead of see-through.", "Rende la barra, Start e le finestre opache invece che trasparenti."),
                new Txt("A smoother desktop on weak or built-in graphics. Nothing in full-screen games.", "Desktop più fluido con grafica debole o integrata. Nulla nei giochi a schermo intero."),
                new Txt("Windows looks plainer.", "Windows ha un aspetto più semplice."),
                new Txt("Forum users and guides agree that it helps older PCs and hardly matters on modern ones.", "Utenti e guide concordano: aiuta i PC vecchi e conta pochissimo su quelli moderni."));
            Add("animations", Worth.Comfort, null,
                new Txt("Windows open and close at once, and most sliding effects stop. Some older menus may still fade in.", "Le finestre si aprono e chiudono subito e quasi tutti gli effetti di scorrimento spariscono. Alcuni menu più vecchi possono ancora sfumare."),
                new Txt("The desktop feels faster. FPS in games does not change.", "Il desktop sembra più veloce. Gli FPS nei giochi non cambiano."),
                new Txt("Windows looks more abrupt.", "Windows sembra più brusco."),
                new Txt("A matter of taste on forums: some always turn them off, others keep them.", "Nei forum è questione di gusti: alcuni le disattivano sempre, altri le tengono."));
            Add("fast-startup", Worth.Depends, "https://www.majorgeeks.com/content/page/the_truth_about_windows_fast_startup_leave_it_on_or_turn_it_off.html",
                new Txt("At shutdown Windows saves part of itself to start faster next time. This makes it shut down completely.", "Allo spegnimento Windows salva una parte di sé per avviarsi prima. Così si spegne del tutto."),
                new Txt("Can fix driver, update and dual-boot problems that return after every shutdown. It does not raise FPS.", "Può risolvere problemi di driver, aggiornamenti e doppio sistema che tornano a ogni spegnimento. Non aumenta gli FPS."),
                new Txt("Startup takes a few seconds longer with an SSD, more with a hard disk.", "L'avvio dura qualche secondo in più con un SSD, di più con un disco fisso."),
                new Txt("MajorGeeks calls it safe to keep, and suggests turning it off only for problems like these.", "MajorGeeks dice che si può tenere e suggerisce di disattivarlo solo per problemi come questi."));

            // ----- privacy and ads
            Add("suggested-content", Worth.Comfort, null,
                new Txt("Stops Windows from adding promoted apps. For suggestions in the Windows 11 Start menu, also use the setting for tips and offers.", "Impedisce a Windows di aggiungere app sponsorizzate. Per i suggerimenti nel menu Start di Windows 11 usa anche l'impostazione su consigli e offerte."),
                new Txt("A cleaner Start menu. FPS does not change.", "Un menu Start più pulito. Gli FPS non cambiano."),
                new Txt("None. Apps that are already installed stay.", "Nessuno. Le app già installate restano."), notFps);
            Add("tips", Worth.Comfort, null,
                new Txt("Turns off tips and Microsoft offers in Start, Settings and File Explorer.", "Disattiva consigli e offerte Microsoft in Start, Impostazioni ed Esplora file."),
                new Txt("Fewer interruptions. FPS does not change.", "Meno interruzioni. Gli FPS non cambiano."),
                new Txt("You may miss a tip about a new Windows feature. OneDrive messages in File Explorer may be hidden too.", "Potresti perderti un consiglio su una novità di Windows. Possono sparire anche i messaggi di OneDrive in Esplora file."), notFps);
            Add("advertising-id", Worth.Comfort, null,
                new Txt("Turns off the number that lets apps recognize you for advertising, and offers based on your diagnostic data.", "Disattiva il codice con cui le app ti riconoscono per la pubblicità e le offerte basate sui tuoi dati di diagnostica."),
                new Txt("More privacy. FPS does not change.", "Più privacy. Gli FPS non cambiano."),
                new Txt("You still see ads, but they are less personal.", "Vedi comunque pubblicità, ma meno personalizzata."), notFps);
            Add("web-search", Worth.Comfort, null,
                new Txt("Start search no longer sends what you type to Bing or shows web results.", "La ricerca di Start non invia più a Bing ciò che scrivi e non mostra risultati web."),
                new Txt("Cleaner results. FPS does not change.", "Risultati più puliti. Gli FPS non cambiano."),
                new Txt("Quick answers such as weather or conversions disappear, and File Explorer stops suggesting past searches. Newer Windows versions have their own switch in Settings > Privacy & security.", "Spariscono risposte rapide come meteo o conversioni, ed Esplora file non suggerisce più le ricerche precedenti. Le versioni più recenti di Windows hanno un'opzione in Impostazioni > Privacy e sicurezza."), notFps);
            Add("diagnostic-data", Worth.Comfort, null,
                new Txt("Limits the data Windows sends to Microsoft to the required minimum.", "Limita i dati che Windows invia a Microsoft al minimo obbligatorio."),
                new Txt("More privacy. FPS does not change.", "Più privacy. Gli FPS non cambiano."),
                new Txt("You cannot join the Windows Insider program while this is on.", "Finché è attiva non puoi partecipare al programma Windows Insider."), notFps);

            // ----- from Chris Titus' WinUtil
            const string titus = "https://winutil.christitus.com/code-reference/tweaks/essential-tweaks/";
            Add("folder-discovery", Worth.Comfort, "https://www.windowslatest.com/2024/03/04/windows-11-can-open-big-folders-in-file-explorer-faster-if-you-turn-off-folder-discovery/",
                new Txt("Windows looks at the files in a folder to choose a layout for it. This gives every folder the general layout.", "Windows guarda i file di una cartella per scegliere come mostrarla. Così tutte usano la visualizzazione generica."),
                new Txt("Folders with hundreds or thousands of files can open sooner. FPS does not change.", "Le cartelle con centinaia o migliaia di file possono aprirsi prima. Gli FPS non cambiano."),
                new Txt("Photo and music folders lose their special columns, and Downloads is no longer grouped by date. Folders you have opened before may keep their look.", "Le cartelle di foto e musica perdono le colonne speciali e Download non è più raggruppata per data. Quelle già aperte possono restare come prima."),
                new Txt("In Chris Titus' Standard preset, and a tip known since Windows XP. We found no measured times.", "Nel profilo Standard di Chris Titus, ed è un trucco noto dai tempi di Windows XP. Non abbiamo trovato tempi misurati."));
            Add("classic-menu", Worth.Comfort, "https://winutil.christitus.com/code-reference/tweaks/z--advanced-tweaks---caution/rightclickmenu/",
                new Txt("Brings back the full Windows 10 menu when you right-click a file or the desktop.", "Riporta il menu completo di Windows 10 quando fai clic destro su un file o sul desktop."),
                new Txt("One click less for programs such as 7-Zip. FPS does not change.", "Un clic in meno per programmi come 7-Zip. Gli FPS non cambiano."),
                new Txt("Looks older. The Windows update of November 2026 broke the earlier way of doing this, and another one could do the same.", "Ha un aspetto più vecchio. L'aggiornamento di Windows di novembre 2026 ha reso inutile il metodo precedente, e un altro potrebbe fare lo stesso."),
                new Txt("In Chris Titus' Advanced preset. A matter of taste.", "Nel profilo Advanced di Chris Titus. È questione di gusti."));
            Add("wpbt", Worth.Comfort, titus + "wpbt/",
                new Txt("The motherboard can hand Windows a program to run at every start, even after a clean install. This blocks it.", "La scheda madre può far eseguire a Windows un programma a ogni avvio, anche dopo una reinstallazione. Così viene bloccato."),
                new Txt("The PC maker's tools do not come back by themselves. FPS does not change.", "I programmi del produttore non tornano da soli. Gli FPS non cambiano."),
                new Txt("Leave it off on a laptop with theft protection. Programs already installed stay.", "Non usarla su un portatile con antifurto. I programmi già installati restano."),
                new Txt("In Chris Titus' Standard preset, mainly for security. Microsoft does not describe this setting for home users.", "Nel profilo Standard di Chris Titus, soprattutto per sicurezza. Microsoft non la descrive per gli utenti privati."));
            Add("telemetry-service", Worth.Comfort, titus + "telemetry/",
                new Txt("Turns off \"Connected User Experiences and Telemetry\", which collects and sends usage data.", "Disattiva \"Esperienze utente connesse e telemetria\", che raccoglie e invia dati d'uso."),
                new Txt("More privacy and a bit less background work. We found no test showing higher FPS.", "Più privacy e un po' meno lavoro in background. Nessun test trovato mostra più FPS."),
                new Txt("An older report says Xbox achievements stop unlocking. If that happens, press Undo and restart.", "Secondo una vecchia segnalazione gli obiettivi Xbox non si sbloccano più. Se succede, premi Ripristina e riavvia."),
                new Txt("In Chris Titus' Standard preset. A user on Microsoft's forum says some data is still sent.", "Nel profilo Standard di Chris Titus. Un utente del forum Microsoft dice che alcuni dati vengono inviati comunque."));
            Add("activity-history", Worth.Comfort, titus + "activity/",
                new Txt("Stops Windows from keeping its own list of your activities. It does not touch the recent files in Start, File Explorer and right-click menus.", "Impedisce a Windows di tenere un proprio elenco delle tue attività. Non tocca i file recenti in Start, Esplora file e menu del tasto destro."),
                new Txt("More privacy. FPS does not change.", "Più privacy. Gli FPS non cambiano."),
                new Txt("You cannot continue an activity from another device. Clipboard history still works.", "Non puoi riprendere un'attività da un altro dispositivo. La cronologia degli Appunti funziona ancora."),
                new Txt("In Chris Titus' Standard preset. Microsoft describes it as a privacy setting.", "Nel profilo Standard di Chris Titus. Microsoft la descrive come impostazione di privacy."));
            Add("app-tracking", Worth.Comfort, titus + "telemetry/",
                new Txt("Turns off \"Let Windows improve Start and search results by tracking app launches\".", "Disattiva l'opzione con cui Windows migliora Start e la ricerca in base alle app che avvii."),
                new Txt("More privacy. FPS does not change.", "Più privacy. Gli FPS non cambiano."),
                new Txt("Start does not show your most used apps, and Run (Win+R) does not remember commands.", "Start non mostra le app più usate ed Esegui (Win+R) non ricorda i comandi."),
                new Txt("Part of the telemetry entry in Chris Titus' Standard preset.", "Fa parte della voce telemetria nel profilo Standard di Chris Titus."));
            Add("typing-data", Worth.Comfort, titus + "telemetry/",
                new Txt("Turns off online speech recognition and the personal dictionary built from your typing, handwriting and contacts.", "Disattiva il riconoscimento vocale online e il dizionario personale creato da digitazione, scrittura a mano e contatti."),
                new Txt("More privacy. FPS does not change.", "Più privacy. Gli FPS non cambiano."),
                new Txt("Voice typing (Win+H) needs it. Word suggestions are less personal.", "La digitazione vocale (Win+H) ne ha bisogno. I suggerimenti di parole sono meno personali."),
                new Txt("Part of the telemetry entry in Chris Titus' Standard preset.", "Fa parte della voce telemetria nel profilo Standard di Chris Titus."));
            Add("feedback-requests", Worth.Comfort, titus + "telemetry/",
                new Txt("Sets \"Windows should ask for my feedback\" to Never.", "Imposta su Mai la frequenza con cui Windows chiede un feedback."),
                new Txt("Fewer interruptions. FPS does not change.", "Meno interruzioni. Gli FPS non cambiano."),
                new Txt("None. You can still open the Feedback Hub yourself.", "Nessuno. Puoi sempre aprire l'Hub di feedback."),
                new Txt("Part of the telemetry entry in Chris Titus' Standard preset.", "Fa parte della voce telemetria nel profilo Standard di Chris Titus."));
            Add("location", Worth.Comfort, titus + "location/",
                new Txt("The same as turning off Location services in Settings, for everyone who uses this PC.", "Come disattivare i servizi di posizione in Impostazioni, per tutti gli utenti di questo PC."),
                new Txt("More privacy. FPS does not change.", "Più privacy. Gli FPS non cambiano."),
                new Txt("Local weather, maps, the automatic time zone and Find my device stop working. So may apps that scan Wi-Fi networks. Do not use this on a laptop you might lose.", "Meteo locale, mappe, fuso orario automatico e Trova il mio dispositivo non funzionano più, e forse le app che analizzano il Wi-Fi. Non usarla se temi di perdere il portatile."),
                new Txt("In Chris Titus' Standard preset. He also turns off the location service itself, which this app leaves alone.", "Nel profilo Standard di Chris Titus. Lui disattiva anche il servizio di posizione, che questa app non tocca."));
            Add("ai-features", Worth.Comfort, "https://learn.microsoft.com/en-us/windows/client-management/manage-notepad",
                new Txt("Uses two Windows policies: one hides AI in Notepad, the other stops Recall from saving your screen.", "Usa due criteri di Windows: uno nasconde l'IA nel Blocco note, l'altro impedisce a Richiamo di salvare lo schermo."),
                new Txt("More privacy. Recall exists only on Copilot+ PCs and is off until you turn it on.", "Più privacy. Richiamo esiste solo sui PC Copilot+ ed è spento finché non lo attivi."),
                new Txt("No rewriting or summaries in Notepad. Undo does not bring back deleted Recall pictures.", "Niente riscrittura o riassunti nel Blocco note. Ripristina non recupera le immagini di Richiamo eliminate."),
                new Txt("Chris Titus' Advanced preset goes further and removes Copilot and other apps. This version can be undone.", "Il profilo Advanced di Chris Titus va oltre e rimuove Copilot e altre app. Questa versione si può annullare."));

            // ----- games and startup apps
            Add("gpu", Worth.Depends, null,
                new Txt("Tells Windows to run this game on the faster of the two graphics cards.", "Dice a Windows di usare per questo gioco la più veloce delle due schede video."),
                new Txt("A very big gain if the game was using the slow one. Nothing if it already used the right one, as most do.", "Un guadagno enorme se il gioco usava quella lenta. Nulla se usava già quella giusta, come quasi sempre accade."),
                new Txt("On a laptop the game uses more battery. Some games, such as Roblox, move to a new folder with every update: tick them again then.", "Su un portatile il gioco consuma più batteria. Alcuni giochi, come Roblox, cambiano cartella a ogni aggiornamento: in quel caso selezionali di nuovo."),
                new Txt("Not needed on most desktop PCs. Check it if one game runs far worse than expected.", "Non serve sulla maggior parte dei PC fissi. Controllala se un gioco va molto peggio del previsto."));
            Add("startup", Worth.Comfort, null,
                new Txt("Stops this program from opening with Windows, the same way Task Manager does.", "Impedisce a questo programma di aprirsi con Windows, come fa Gestione attività."),
                new Txt("Faster startup and more free memory. FPS changes only if the program was busy in the background.", "Avvio più rapido e più memoria libera. Gli FPS cambiano solo se il programma lavorava in background."),
                new Txt("Leave on what your mouse, headset, graphics card or cloud files need.", "Lascia attivo ciò che serve a mouse, cuffie, scheda video o file nel cloud."),
                new Txt("It depends on the program. Launchers and updaters are usually fine to turn off.", "Dipende dal programma. Launcher e programmi di aggiornamento di solito si possono disattivare."));

            Add("startup-task", Worth.Comfort, "https://learn.microsoft.com/en-us/windows/win32/api/taskschd/nf-taskschd-iregisteredtask-run",
                new Txt("Windows' Task Scheduler starts this program when you sign in.", "L'Utilità di pianificazione di Windows avvia questo programma quando accedi."),
                new Txt("To stop it, look for a start with Windows option in the program itself, or disable the task in Task Scheduler.", "Per fermarlo, cerca nel programma l'opzione di avvio con Windows, oppure disabilita l'attività nell'Utilità di pianificazione."),
                new Txt("Some programs also use their task to open normally, and may not open while it is disabled. Enabling it again puts that right.", "Alcuni programmi usano l'attività anche per aprirsi normalmente, e potrebbero non aprirsi finché è disabilitata. Riabilitarla risolve."),
                new Txt("Microsoft's documentation says that a disabled task cannot be started at all. That is why this app only shows it.", "La documentazione Microsoft dice che un'attività disabilitata non può essere avviata in alcun modo. Per questo l'app la mostra soltanto."));

            // ----- do it yourself
            Add("guide-xbox", Worth.Depends, "https://devblogs.microsoft.com/directx/navigating-the-redesigned-graphics-settings-page",
                new Txt("Opens the Windows page where each game can get the faster graphics card.", "Apre la pagina di Windows in cui assegnare a ogni gioco la scheda video più potente."),
                new Txt("A very big gain if the game was using the slow one. Nothing if it already used the right one, as most do.", "Un guadagno enorme se il gioco usava quella lenta. Nulla se usava già quella giusta, come quasi sempre accade."),
                new Txt("On a laptop the game uses more battery. Close the game before you change it.", "Su un portatile il gioco consuma più batteria. Chiudi il gioco prima di cambiarla."),
                new Txt("Microsoft does not describe how Windows saves this choice for Store games, so the app leaves it to Windows' own page.", "Microsoft non descrive come Windows salva questa scelta per i giochi dello Store, quindi l'app la lascia alla pagina di Windows."));
            Add("guide-ram", Worth.High, "https://www.pcgamer.com/hardware/memory/rampocalypse-be-damned-ive-tested-a-range-of-games-to-see-if-slow-ddr5-will-ruin-my-gaming-experience",
                new Txt("New RAM runs at a slower basic speed until you turn on its fast profile, called XMP or EXPO, in the BIOS.", "La RAM nuova funziona a una velocità di base finché non attivi nel BIOS il suo profilo veloce, chiamato XMP o EXPO."),
                new Txt("From nothing to almost 20% more FPS, most when the processor is the limit.", "Da nulla a quasi il 20% di FPS in più, soprattutto quando il limite è il processore."),
                new Txt("A few PCs become unstable. If yours crashes, go back to the basic speed.", "Alcuni PC diventano instabili. Se il tuo si blocca, torna alla velocità di base."),
                new Txt("With a very fast graphics card, PC Gamer saw no real difference in three games and 19% more FPS in Hogwarts Legacy at 1080p.", "Con una scheda video molto veloce, PC Gamer non ha visto vere differenze in tre giochi e il 19% di FPS in più in Hogwarts Legacy a 1080p."));
            Add("guide-latency", Worth.High, "https://www.nvidia.com/en-us/geforce/guides/system-latency-optimization-guide",
                new Txt("The game keeps fewer frames waiting, so what you do shows up sooner.", "Il gioco tiene meno fotogrammi in attesa, quindi ciò che fai compare prima."),
                new Txt("The strongest input lag setting when the graphics card is at its limit.", "L'impostazione più efficace contro l'input lag quando la scheda video è al limite."),
                new Txt("FPS can drop slightly.", "Gli FPS possono calare leggermente."),
                new Txt("Published tests range from a few milliseconds to half the total delay, depending on the game.", "I test pubblicati vanno da pochi millisecondi a metà del ritardo totale, a seconda del gioco."));
            Add("guide-polling", Worth.Depends, "https://godotengine.org/article/fixing-high-polling-rate-mice-on-windows/",
                new Txt("How often the mouse reports its movement to the PC.", "Quante volte il mouse comunica i movimenti al PC."),
                new Txt("NVIDIA puts 125 Hz up to about 3 ms behind 1000 Hz on average. Most gaming mice already use 1000 Hz.", "Secondo NVIDIA, 125 Hz è in media fino a circa 3 ms più lento di 1000 Hz. Quasi tutti i mouse da gioco usano già 1000 Hz."),
                new Txt("Wireless mice use more battery. 4000 and 8000 Hz also load the processor.", "I mouse wireless consumano più batteria. A 4000 e 8000 Hz lavora di più anche il processore."),
                new Txt("The makers of the Godot engine say that above 1000 to 2000 Hz many games, new ones too, can lose a lot of FPS on Windows 11 while the mouse moves.", "Gli autori del motore Godot dicono che oltre 1000-2000 Hz molti giochi, anche nuovi, possono perdere molti FPS su Windows 11 mentre muovi il mouse."));
            Add("guide-rebar", Worth.Depends, "https://www.techpowerup.com/review/nvidia-pci-express-resizable-bar-performance-test/27.html",
                new Txt("Lets the processor reach all of the graphics card's memory at once instead of in small pieces.", "Permette al processore di usare tutta la memoria della scheda video insieme, invece che a piccoli pezzi."),
                new Txt("A few percent more FPS on average. Much more in a few games. Very important for Intel Arc cards.", "Qualche punto percentuale di FPS in più in media, molto di più in alcuni giochi. Molto importante per le schede Intel Arc."),
                new Txt("A few games run slightly slower. Windows must start in UEFI mode, or it may not start.", "Alcuni giochi vanno leggermente più lenti. Windows deve avviarsi in modalità UEFI, altrimenti potrebbe non partire."),
                new Txt("Tests from 2021 found about 2 to 4% on average, with big differences between games.", "I test del 2021 hanno trovato in media circa il 2-4%, con grandi differenze tra i giochi."));
            // ----- PC check
            Add("check-secure-boot", Worth.Depends, "https://support.activision.com/articles/trusted-platform-module-and-secure-boot",
                new Txt("Two switches in the BIOS. Secure Boot starts only trusted software, TPM 2.0 is a security chip. Some anti-cheats check both.", "Due interruttori nel BIOS. Secure Boot avvia solo software attendibile, TPM 2.0 è un chip di sicurezza. Alcuni anti-cheat li controllano entrambi."),
                new Txt("Battlefield 6 and all online play in Call of Duty: Warzone work. No FPS change.", "Funzionano Battlefield 6 e tutto il gioco online di Call of Duty: Warzone. Gli FPS non cambiano."),
                new Txt("If the drive is encrypted, Windows can ask for the BitLocker recovery key: have it ready. If \"BIOS Mode\" in System Information is not UEFI, ask for help first: Windows may not start.", "Se il disco è cifrato, Windows può chiedere la chiave di ripristino BitLocker: tienila pronta. Se \"Modalità BIOS\" in System Information non è UEFI, prima chiedi aiuto: Windows potrebbe non avviarsi."),
                new Txt("EA and Activision both list them as requirements. Activision warns that wrong BIOS changes can stop the PC from starting.", "EA e Activision li indicano entrambi come requisiti. Activision avverte che modifiche sbagliate al BIOS possono impedire l'avvio del PC."));
            Add("check-monitor", Worth.High, "https://devblogs.microsoft.com/directx/optimizing-hybrid-laptop-performance-with-cross-adapter-scan-out-caso/",
                new Txt("Looks at which graphics card each monitor is plugged into. Ports on the motherboard belong to the slower graphics inside the processor.", "Guarda a quale scheda video è collegato ogni monitor. Le porte sulla scheda madre sono della grafica più lenta dentro il processore."),
                new Txt("Every image no longer has to be copied to the other graphics first: more FPS and less delay.", "Le immagini non devono più essere copiate prima sull'altra grafica: più FPS e meno ritardo."),
                new Txt("None. A second monitor that only shows a chat or video may stay where it is.", "Nessuno. Un secondo monitor che mostra solo chat o video può restare dov'è."),
                new Txt("Microsoft gained 16% FPS on average on laptops by removing one of the two copies. On forums, a cable in the wrong port is a common cause of very low FPS.", "Sui portatili Microsoft ha guadagnato in media il 16% di FPS eliminando una delle due copie. Nei forum, il cavo nella porta sbagliata è una causa comune di FPS molto bassi."));
            Add("check-memory", Worth.Depends, "https://www.noobfeed.com/hardware/single-dual-ddr5-gaming-performance",
                new Txt("Counts the memory sticks. Two work side by side, one cannot.", "Conta i moduli di memoria. Due lavorano in parallelo, uno solo no."),
                new Txt("Fewer deep FPS drops when the processor is the limit. Little or nothing when the graphics card is.", "Meno cali forti di FPS quando il limite è il processore. Poco o nulla quando è la scheda video."),
                new Txt("A second stick costs money. It should be the same model, or both may run slower or not start.", "Un secondo modulo costa. Dovrebbe essere dello stesso modello, altrimenti entrambi possono andare più piano o non partire."),
                new Txt("In one test, Cyberpunk 2077 rose from 102 to 120 FPS and its lowest FPS from 54 to 86. In CS2 and Arc Raiders the average hardly changed, but was steadier.", "In un test, Cyberpunk 2077 è salito da 102 a 120 FPS e i suoi FPS minimi da 54 a 86. In CS2 e Arc Raiders la media è cambiata pochissimo, ma era più stabile."));
            Add("check-crashes", Worth.Depends, "https://learn.microsoft.com/en-us/troubleshoot/windows-client/performance/event-id-41-restart",
                new Txt("Reads Windows' own log for blue screens, sudden shutdowns and graphics drivers that stopped responding.", "Legge nel registro di Windows le schermate blu, gli spegnimenti improvvisi e i driver video che hanno smesso di rispondere."),
                new Txt("Microsoft's advice: turn off overclocking, then check the memory, the temperatures and the power supply.", "I consigli di Microsoft: disattiva l'overclock, poi controlla memoria, temperature e alimentatore."),
                new Txt("A sudden shutdown can also be a power cut, an empty battery or a held power button.", "Uno spegnimento improvviso può essere anche un'interruzione di corrente, la batteria scarica o il tasto di accensione tenuto premuto."),
                new Txt("For graphics driver restarts, several users on Microsoft's forum were helped by going back to an earlier driver. There is no confirmed fix.", "Per i riavvii del driver video, diversi utenti nel forum di Microsoft hanno risolto tornando a un driver precedente. Non c'è una soluzione confermata."));
            Add("check-drives", Worth.Depends, "https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/msft-physicaldisk",
                new Txt("Shows what Windows says about the health of each drive, and the free space where Windows is.", "Mostra cosa dice Windows sullo stato di ogni disco e lo spazio libero in quello di Windows."),
                new Txt("Time to copy your files before a drive fails. No FPS change.", "Il tempo di copiare i file prima che un disco si rompa. Gli FPS non cambiano."),
                new Txt("A drive can also fail without any warning, so keep a copy of what matters.", "Un disco può rompersi anche senza preavviso: tieni sempre una copia di ciò che conta."),
                notFps);
            Add("check-restart", Worth.Comfort, "https://learn.microsoft.com/en-us/troubleshoot/windows-client/setup-upgrade-and-drivers/fast-startup-causes-system-hibernation-shutdown-fail",
                new Txt("Shows how long Windows and its drivers have been running without a real restart.", "Mostra da quanto Windows e i suoi driver sono attivi senza un vero riavvio."),
                new Txt("Driver and Windows changes that wait for a restart start working.", "Entrano in funzione le modifiche a driver e Windows in attesa di un riavvio."),
                new Txt("Save your work first.", "Prima salva il tuo lavoro."),
                new Txt("Microsoft says Shut down saves the running Windows core and brings it back, while Restart builds it anew.", "Microsoft spiega che Arresta salva il nucleo di Windows e poi lo riprende, mentre Riavvia lo ricrea da zero."));
            Add("dns", Worth.Comfort, "https://adguard-dns.io/en/blog/best-dns-servers-for-gaming.html",
                new Txt("Tells Windows which server to ask for the addresses of sites and game servers.", "Dice a Windows a quale server chiedere gli indirizzi di siti e server di gioco."),
                new Txt("Sites can start opening sooner. The ping in a match stays the same.", "I siti possono iniziare ad aprirsi prima. Il ping in partita resta uguale."),
                new Txt("The sign-in page of hotel Wi-Fi, work names and the router's name may stop opening. Undo brings them back.", "La pagina di accesso del Wi-Fi in hotel, i nomi del lavoro e quello del router possono non aprirsi più. Ripristina li riporta."),
                new Txt("AdGuard, who sells DNS, says itself that it does not lower the ping in a match. Pinggy says the same. We found no before and after test.", "Anche AdGuard, che vende DNS, dice che non abbassa il ping in partita. Lo scrive anche Pinggy. Non abbiamo trovato prove prima e dopo."));
            Add("guide-widgets", Worth.Comfort, null,
                new Txt("Hides the weather and news button on the taskbar.", "Nasconde il pulsante con meteo e notizie sulla barra."),
                new Txt("A cleaner taskbar. It works at once, without a restart.", "Una barra più pulita. Funziona subito, senza riavvio."),
                new Txt("No weather or news on the taskbar. The same switch brings them back.", "Niente meteo né notizie sulla barra. Lo stesso interruttore li riattiva."),
                new Txt("Newer Windows 11 versions protect this switch, so tweaking apps can no longer change it.", "Le versioni più recenti di Windows 11 proteggono questo interruttore: le app di ottimizzazione non possono più cambiarlo."));
            Add("guide-cleanup", Worth.Comfort, titus + "diskcleanup/",
                new Txt("Opens the Windows page that finds temporary files, old updates and large unused files.", "Apre la pagina di Windows che trova file temporanei, vecchi aggiornamenti e file grandi non usati."),
                new Txt("More free space. FPS changes only if the disk was almost full.", "Più spazio libero. Gli FPS cambiano solo se il disco era quasi pieno."),
                new Txt("Deleted files are gone. Check the Downloads folder before you tick it.", "I file eliminati non si recuperano. Controlla la cartella Download prima di selezionarla."),
                new Txt("Chris Titus' Standard preset does this automatically and also removes the way back from old updates.", "Il profilo Standard di Chris Titus lo fa in automatico ed elimina anche la possibilità di annullare i vecchi aggiornamenti."));
            Add("guide-memory-integrity", Worth.Depends, "https://www.tomshardware.com/uk/news/windows-vbs-harms-performance-rtx-4090",
                new Txt("Windows checks drivers in a protected area, so harmful ones cannot take over the PC.", "Windows controlla i driver in un'area protetta, così quelli dannosi non possono prendere il controllo del PC."),
                new Txt("Turning it off usually gives a few percent more FPS, or nothing.", "Disattivarla dà di solito qualche punto percentuale di FPS in più, o nulla."),
                new Txt("Less protection against serious malware, and some anti-cheats will not start.", "Meno protezione contro malware gravi, e alcuni anti-cheat non si avviano."),
                new Txt("Tom's Hardware saw up to 10% in the worst cases. PCWorld found almost no difference across ten games.", "Tom's Hardware ha visto fino al 10% nei casi peggiori. PCWorld non ha trovato quasi differenze in dieci giochi."));
        }
    }
}
