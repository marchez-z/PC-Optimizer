# PC Optimizer (0.23, test version)

Scans a Windows 11 PC, shows which gaming settings can be improved, and applies the level you choose with one button. English and Italian.

**Download / Scarica: [PCOptimizer.exe](https://github.com/marchez-z/PC-Optimizer/releases/download/v0.23/PCOptimizer.exe)** or, with a short guide, [PCOptimizer.zip](https://github.com/marchez-z/PC-Optimizer/releases/download/v0.23/PCOptimizer.zip). The green **Code** button downloads only the source code, not the app.

## Use it

1. Download `PCOptimizer.exe` and open it, or extract `PCOptimizer.zip` into an empty folder first. Nothing to install. The app is not signed, so Windows may show "Windows protected your PC": choose **More info**, then **Run anyway**. If the message says **Smart App Control** (Controllo intelligente delle app), see below.
2. Choose a level on the Home page. The list below it shows exactly what will change, and whether Windows will ask for permission or a restart is needed. To see later whether it helped, first press **Measure before** under **Benchmark**.
3. Press **Apply** and choose whether Windows should create a restore point first. If Windows cannot create one, the app changes nothing, says why, and offers to turn on System Protection when that is the reason. A result page then lists every change, read back from Windows; point at a line to see the exact values. Windows asks for administrator permission when a restore point or an administrator setting is included.

### Blocked by Smart App Control?

Some Windows 11 PCs have Smart App Control on. It blocks every app that Microsoft does not know yet and that has no digital signature, which includes this one for now. Windows [offers no exception for a single app](https://support.microsoft.com/en-us/topic/what-is-smart-app-control-285ea03d-fa88-4d56-882e-6698afdb7003). Please wait for a signed version: Smart App Control protects the whole PC, and the app never touches it.

## What has been tested

This is a test version. Besides more than 900 automatic tests, version 0.20 runs on two real Windows 11 PCs, and restore points work on both. Turning on System Protection where it was off, the new classic right-click menu, and removing OneDrive and undoing it were also tested on a real PC and work.

**Not tried on a real PC yet:** changing the DNS and putting it back (only in automatic tests so far), closing and reopening real apps with the RAM cleaner, the cache cleaner on real caches, deleting graphics driver leftovers, emptying the memory cache (these too only in automatic tests), laptops and their power mode setting, PCs with only AMD or Intel graphics, games from Epic, GOG, Blizzard, EA, Rockstar, Ubisoft and Xbox, and changing the power plan, the refresh rate or the NVIDIA settings. Every test of the benchmark was measured on one PC only, so the limits for a clear difference come from that PC. Its verdict was only tried there with nothing changed in between, and without the graphics card and the drive. A complete run with all eight tests, and a comparison with a restart in between, have not been done yet. The DNS scan has been tried on one network only, where the router answers for every server. If something does not work, use **History > Copy report** and open an [issue](https://github.com/marchez-z/PC-Optimizer/issues).

## Levels

- **Basic:** safe settings that suit any gaming PC.
- **Advanced:** Basic, plus lower input lag and faster response. Uses more power.
- **Ultra:** every performance setting. More heat, fewer visual effects.
- **Custom:** tick settings one by one in the menu. Changing any tick by hand switches to Custom.

Some things are never part of a level and are only changed if you tick them: Fast Startup, the controller button, web results, diagnostic data, uninstalling OneDrive, most settings taken from Chris Titus, games and startup apps. The DNS server is only changed on its own page.

## Tools

- **More**, under every setting, explains what it does, what to expect, its downside, and what tests and forum users report. A link opens the source in the browser.
- **Search** (Ctrl+F) finds settings and tools.
- **PC check** looks for what no setting can fix: Secure Boot and TPM for anti-cheats, a monitor plugged into the motherboard, a single memory stick, recent crashes, worn or full drives, and a long time without a restart. It only reads. **Copy report** includes it.
- **Benchmark** shows whether a change really made the PC faster. Press **Measure before**, apply a level, restart, wait two minutes and press **Measure after**; each measurement takes about 45 seconds. It tests the processor, memory, graphics card, drive, reaction time and opening a program, five rounds each, and says Better, Worse or No clear difference for every test, or Too uneven to tell when the rounds differ too much. A difference only counts when it is larger than the limit of that test and the rounds before and after do not overlap. **No clear difference is a normal result:** many settings do not change raw speed. It does not measure the FPS inside a game, and there is no total score. It needs no administrator permission, changes no setting and sends nothing. It writes a temporary file of up to 256 MB that Windows deletes when the test ends, and skips the drive tests when less than 2 GB is free. It does not measure while a game is running, and compares nothing when the hardware, the Windows build or the power source changed, or other programs were much busier during one of the two. The result also names what this app changed in between. **Copy result** puts it on the clipboard with the PC's parts, but without your name, games and startup apps. **Start over** deletes both results.
- **DNS** finds the server that answers fastest and can set it. Sites can start opening sooner; **it does not lower the ping in a match.** Nothing is sent until you press **Scan DNS**. For about 15 seconds it then asks the DNS you use now, Cloudflare, Google, Quad9, AdGuard and OpenDNS for 12 well-known sites and for made-up names, plus a few test questions that show whether something on your network answers in their place. The servers see your internet address, as any site you visit does. If your router answers for all of them, the app says that changing the DNS changes nothing and names no winner. **Use this one** sets a server for the connection in use, after asking for administrator permission. It looks up a few well-known names through the new server and puts the old DNS back by itself when that fails. **Undo DNS change** returns to the DNS you had before the app changed it, also without internet. Sign-in pages of hotel Wi-Fi and names at work or at home can stop working with another DNS, and Quad9, AdGuard and OpenDNS block some sites on purpose. The app leaves the DNS alone on company PCs, when a policy sets it, with a VPN, on PPPoE and IPv6-only connections, with encrypted DNS in Windows, and with an ad blocker on the PC or at home. **Copy result** puts the times on the clipboard, without network addresses. A browser or VPN with a DNS of its own does not follow the change.
- **History** lists the last 30 times you applied or undid something, and the reason if it failed. **Copy report** puts the PC's parts, settings and recent history on the clipboard for a chat. It also has the benchmark results and, if the app changed the DNS, the name of the provider. It leaves out names, network addresses, games and startup apps.
- **RAM cleaner** closes the apps you do not need before a game, with one press, and can open them again afterwards. You see the list first. Well-known apps such as browsers and Spotify are ticked, everything else only if you tick it, and your choice is remembered. Apps are asked to close normally: one that asks something, such as saving a file, stays open. Well-known apps that only hide are then ended, except browsers, which are left alone, and Steam and Telegram, which are told to quit. With several Chrome, Edge or Brave windows open, only one comes back; the others are in the browser's history. Games, anti-cheat, antivirus, drivers and Windows are never closed, and launchers stay open while a game is running. It never pushes running programs out of memory, because they then have to load it all again. With plenty of free memory it hardly changes the FPS, and says so. A separate button empties Windows' memory cache, after asking for administrator permission. That rarely helps: Windows gives this memory to games by itself.
- **Cache cleaner** frees disk space with one press: the web caches of browsers, Steam, Epic Games and Microsoft Teams, temporary files and crash reports older than a week, and, only if you tick them, Discord and Spotify. It does not raise FPS. Apps that are open are skipped, links are never followed, and passwords, logins, history, downloads and saved games are never touched. A separate button, after asking for administrator permission, deletes **graphics driver leftovers**: used NVIDIA and AMD installers and, only if you tick them, older driver versions. The driver in use always stays, but without the older ones Windows cannot roll back to them. Nothing is deleted while a graphics driver waits for a restart, and installers that were never used, or whose version cannot be read, stay. Deleted files cannot be put back, but apps make them again. **Reset shaders** is separate and asks first: it can fix stutter or glitches after a driver or game update, but games then build their shaders again and may stutter more at first.
- **Restore points** lists Windows' restore points after asking for permission, marks the ones made by this app, and opens System Restore. It can delete the ones you tick, after a confirmation; it never deletes any by itself. Windows normally creates at most one restore point a day; the app lifts that limit only while it creates one, then puts it back.
- **Profiles** saves the active and ticked settings to a file for a friend. Loading one replaces your ticks; nothing changes until **Apply**. **Chris Titus' recommendations** ticks what the app covers of the Standard preset in his [WinUtil](https://github.com/ChrisTitusTech/winutil).
- **Reapply** appears on the Home page when Windows or another program changed a setting back.
- **Restart now** appears on the result page when a setting needs a restart. It asks first.

The app keeps its files in `%LOCALAPPDATA%\PCOptimizer`: `undo` for the original values, including the old DNS addresses, `history.txt`, and `settings.json` for the language, animations on or off, the level, your ticks, your choices in the cleaners, the apps the RAM cleaner closed last, and the two benchmark results with the processor, graphics card, amount of RAM and Windows build they were measured on. DNS scans are not saved.

**Undo** next to a setting, or **Undo everything**, puts back your original values, even after a restart. They are kept in `%LOCALAPPDATA%\PCOptimizer\undo`, so do not delete that folder while you want to undo.

## Sections

- **FPS and smoothness:** refresh rate, Game Mode, background recording, windowed games, variable refresh rate, GPU scheduling, NVIDIA maximum performance
- **Input lag:** mouse acceleration, Sticky Keys popup, controller button, NVIDIA one-frame queue
- **Power:** the PC Optimizer power plan (Windows' High performance, plus: drives never sleep, timers cannot wake the PC; screen and sleep times stay as they were), USB, PCI Express, power throttling, Windows' best performance mode for laptops while plugged in
- **Network and ping:** update sharing, Wi-Fi and wired power saving, and a link to the DNS page
- **Lighter Windows:** End task, widgets, Edge in the background (only shown when Edge is installed), uninstalling OneDrive, transparency, animations, Fast Startup, folder discovery, classic right-click menu, motherboard programs (WPBT)
- **Privacy and ads:** suggested apps, tips and offers, advertising ID, web results, diagnostic data, telemetry service, activity history, app tracking, typing and voice data, feedback requests, location, AI in Notepad and Recall
- **Games:** which ones always use the faster graphics card, only on PCs with two graphics cards. Finds games from Steam, Epic (old and new launcher), GOG, Riot, Battlestate, Blizzard, EA, Rockstar and Ubisoft, and any other game Windows has seen running. Xbox and Game Pass games are set on Windows' own page
- **Startup apps:** classic programs and Microsoft Store apps, including the ones already off; antivirus, anti-cheat, hardware and cloud programs carry a warning. Programs started by Task Scheduler at sign-in are shown, but not changed
- **Do it yourself:** RAM speed, in-game latency, mouse polling, Resizable BAR, widgets, disk clean-up, Memory Integrity

Update sharing, widgets, Edge, web results, diagnostic data, activity history and the AI setting use Windows policies. Windows or Edge may then say "managed by your organization". That is expected, and undo removes it.

Newer Windows 11 versions protect the widgets setting: no app can change it, even with administrator permission. The app then skips it and opens the right Settings page under **Do it yourself** instead. It never switches that protection off.

## Uninstalling OneDrive

The only setting that uninstalls something, and never part of a level. It runs Microsoft's own uninstaller, then clears OneDrive's settings, leftover folders and File Explorer entry for this account.

- **Your files are never deleted.** The OneDrive folder is removed only if it is empty. The app says beforehand how many files in it exist only online: those no longer open from the PC, only at onedrive.com.
- It refuses while Desktop, Documents, Pictures, Videos or Music are inside OneDrive. Stop the folder backup in OneDrive's settings first.
- **Undo** installs OneDrive again with the installer included in Windows, which is why that file stays. You have to sign in again. Leftovers of a OneDrive that was already uninstalled cannot be put back.
- The files and settings of other accounts on the same PC are not touched. If OneDrive was installed for everybody, all accounts lose the program; the app says so first.
- A Personal Vault file is never deleted.

## What it never does

- Turn off Defender, UAC, Windows Update or Memory Integrity.
- Uninstall apps (except OneDrive, if you tick it), delete personal files, stay running in the background, or go online by itself. The DNS scan and the check after changing the DNS only run when you press their buttons. Source links open in your browser when you press them. (An update button can be switched on, see below. It only connects when pressed.)
- Change a PC managed by a company or school, or a Windows version it was not tested on, such as 26H1 on new ARM laptops. There it only scans.

## Left out of Chris Titus' presets

- Telling Defender never to send samples, and turning off error reports: less protection, and crashes are harder to solve.
- Turning off SharedAccess (mobile hotspot) and other small services: they normally only run when needed.
- Clean-up that runs by itself or removes the way back from old updates, and removing Copilot or other apps: these cannot be undone.
- "ConsumerFeatures": Microsoft does not support that policy on Windows Pro. "No suggested apps and ads" does the job.
- The old Start menu layout: his own tool says it no longer works on newer Windows versions.
- Hiding Microsoft Store search results: his guide says it may affect other Store functions.

## Safety

- The elevated part only accepts the names of settings it knows. It refuses undo folders on other computers and undo values of an unexpected type or size. For the DNS it accepts only the name of one of the five providers, never an address; the old DNS comes back from the undo data, which may only hold real server addresses.
- Only Windows' own libraries are loaded, never files lying next to the app. The tests run with fake libraries beside the program to prove it.
- When it works as administrator, the app follows no folder links made without administrator permission (Windows' RedirectionGuard). Opened with "Run as administrator", it does not remove OneDrive.
- An old temporary folder is left whole if any file in it is in use.
- Undo data is kept whenever a setting may have changed, even if the elevated part is killed or crashes. If a monitor is unplugged meanwhile, undo names it with its original refresh rate.
- Undoing the power plan switches back to the earlier plan, unless you chose another one meanwhile, and deletes the one the app made. A plan the user chose, such as Ultimate Performance, is never replaced.
- A value the app could not put back later is never replaced.
- **Known limit:** a harmful program that already runs on the PC could replace the app, or add a file to its folder, before you approve the administrator prompt. The app refuses to ask for permission when it finds a `PCOptimizer.exe.config` next to it, but no check of this kind is complete. This applies to every app that is not installed in Program Files. Keep it in a folder of its own, and get it only from somebody you trust.

## Build it

    powershell -ExecutionPolicy Bypass -File build.ps1 -Test

This uses the compiler included with Windows. The tests only touch their own scratch data, including a throwaway power plan that is never switched to and is deleted again, never real settings, and refuse to run elevated. The build also makes `dist/PCOptimizer.zip`, ready to send: the app plus the note in `share`. To add a setting, add one entry in `src/Catalogue.cs`; its `Level` decides which levels include it. Its text for **More** goes in `src/Details.cs` under the same id; the tests fail if it is missing.

## Before sharing it widely

**Update button.** It stays hidden until you give it an address:

1. Put a small text file on a site you control, reachable over https: `{"Version":"1.0","Page":"https://same-site/where-to-get-it"}`. The page must be on the same site.
2. Set `Updates.Address` in `src/Tools.cs` to the address of that file, then build.

The button compares versions and offers to open the page. It never downloads a program by itself.

**Signing.** With a code signing certificate installed in Windows:

    .\build.ps1 -SignWith (Get-Item Cert:\CurrentUser\My\<thumbprint>)

## Licence

Copyright (C) 2026 marchez-z

PC Optimizer is free software: you can redistribute it and/or modify it under the terms of the [GNU General Public License](LICENSE.txt) as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version. It is distributed in the hope that it will be useful, but without any warranty; without even the implied warranty of merchantability or fitness for a particular purpose.

In short: use it, change it and share it. If you share it, changed or not, keep the copyright notice and this licence, and make your source code available under the same terms.

The settings marked as Chris Titus' recommendations are based on his [WinUtil](https://github.com/ChrisTitusTech/winutil) (MIT licence).
