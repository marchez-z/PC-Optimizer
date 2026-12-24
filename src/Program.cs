// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

[assembly: AssemblyTitle("PC Optimizer")]
[assembly: AssemblyProduct("PC Optimizer")]
[assembly: AssemblyCopyright("Copyright © 2026 marchez-z. GNU GPL version 3 or later.")]
// Without this, .NET behaves like its oldest 4.x version: wrong sizes on a second monitor with another scaling, and no modern https.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyVersion("0.22.0.0")]
// With SystemLibrariesOnly below: a library dropped next to the app (Downloads!) must never be loaded in place of a Windows one.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace PCOptimizer
{
    public static class Program
    {
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int how);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);

        [DllImport("kernel32.dll")] static extern bool SetDefaultDllDirectories(uint flags);

        /// Must be the first thing the program does, in the elevated copy too.
        public static bool SystemLibrariesOnly() { return SetDefaultDllDirectories(0x800); }

        [DllImport("kernel32.dll")] static extern bool SetProcessMitigationPolicy(int policy, ref uint flags, IntPtr size);

        /// Windows' "RedirectionGuard". From here on this process follows no folder link that was made without administrator permission,
        /// so no other program can lead an administrator's work, such as deleting old installers, somewhere else. False where Windows does not have it.
        public static bool TrustedLinksOnly() { uint enforce = 1; return SetProcessMitigationPolicy(16, ref enforce, new IntPtr(4)); }

        /// A web page, or a page of Windows' Settings. Started from an administrator's program, the browser would become one too, and any
        /// program can change what a link opens. Explorer opens it normally.
        public static ProcessStartInfo Link(string page, bool administrator)
        {
            return administrator ? new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + page + "\"") { UseShellExecute = false } : new ProcessStartInfo(page) { UseShellExecute = true };
        }

        static void Problem(Exception e)
        {
            MessageBox.Show(Txt.T("PC Optimizer ran into a problem:", "PC Optimizer ha riscontrato un problema:") + "\n\n" + e.Message, "PC Optimizer", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        /// Opening the app twice must never look like nothing happened.
        static void ShowRunningCopy()
        {
            Process me = Process.GetCurrentProcess();
            Process other = Process.GetProcessesByName(me.ProcessName).FirstOrDefault(p => p.Id != me.Id && p.MainWindowHandle != IntPtr.Zero);
            if (other == null)
            {
                MessageBox.Show(Txt.T("PC Optimizer is already running. Wait a moment and try again.", "PC Optimizer è già in esecuzione. Attendi un momento e riprova."), "PC Optimizer");
                return;
            }
            if (IsIconic(other.MainWindowHandle)) ShowWindow(other.MainWindowHandle, 9);
            SetForegroundWindow(other.MainWindowHandle);
        }

        /// Null when a copy is already open.
        public static Mutex OnlyCopy(string name)
        {
            try
            {
                bool first;
                Mutex m = new Mutex(true, name, out first);
                if (first) return m;
                m.Dispose();
            }
            catch (UnauthorizedAccessException) { } // the open copy was started as administrator
            return null;
        }

        /// .NET loads what a method mentions before running its first line, so this one mentions nothing else.
        [STAThread]
        public static int Main(string[] args)
        {
            SystemLibrariesOnly();
            return Start(args);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Start(string[] args)
        {
            if (Engine.IsElevated()) TrustedLinksOnly();
            Txt.Italian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "it";
            if (args.Length == 2 && args[0] == "--elevated") return Engine.ExecuteArgument(args[1]);

            try { return Run(); } catch (Exception e) { Problem(e); return 1; }
        }

        static int Run()
        {
            using (Mutex only = OnlyCopy("PCOptimizer.SingleInstance"))
            {
                if (only == null) { ShowRunningCopy(); return 0; }
                string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "PCOptimizer");
                Engine engine = new Engine(new Journal(Path.Combine(home, "undo")));
                Settings settings = new Settings(Path.Combine(home, "settings.json"));
                if (settings.Now.Language != null) Txt.Italian = settings.Now.Language == "it";
                Application app = new Application();
                app.DispatcherUnhandledException += (s, e) => { Problem(e.Exception); e.Handled = true; };
                MainWindow w = new MainWindow(engine, () => Scan.ThisPc(engine.Journal), settings);
                w.Window.Loaded += async (s, e) => { w.Window.Activate(); await w.Refresh(); };
                return app.Run(w.Window);
            }
        }
    }
}
