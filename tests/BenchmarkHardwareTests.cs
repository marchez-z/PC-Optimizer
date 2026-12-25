// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using PCOptimizer;

/// The parts of the graphics card and drive measures that can be tested in no time. Neither the graphics card nor 256 MB of the drive is used.
static partial class Tests
{
    static void BenchmarkHardwareTests()
    {
        GraphicsPieces();
        GraphicsChoice();
        DriveFiles();
        DriveFailures();
        DriveCleanUp();
        Libraries();
    }

    /// Made-up cards, from far slower than any with DirectX 11 to far faster than today's.
    static void GraphicsPieces()
    {
        const double piece = 128.0 * 16 * 16 * 256; // what BenchmarkGraphics.cs counts for one
        double longest = 0, throttled = 0;
        bool settled = true, fits = true;
        foreach (double speed in new[] { 0.02, 0.1, 0.5, 1, 5, 35, 100, 300 })
        {
            int groups = 64, before = 0;
            for (int i = 0; i < 30; i++)
            {
                longest = Math.Max(longest, 16 * groups * piece / (speed * 1e12));
                before = groups;
                groups = Benchmark.Next(groups, groups * piece / (speed * 1e12));
            }
            settled &= groups == before;
            fits &= groups >= 1 && groups <= 65535;
            throttled = Math.Max(throttled, 16 * groups * piece / (speed * 1e11));
        }
        Check(settled, "graphics: the size of the pieces settles");
        Check(fits, "graphics: never more pieces than DirectX allows");
        Check(longest < 0.5, "graphics: one request stays far below 2 seconds on slow graphics too (" + longest.ToString("0.00") + " s)");
        Check(throttled < 1, "graphics: also when the card suddenly runs at a tenth of its speed (" + throttled.ToString("0.00") + " s)");
        Check(Benchmark.Next(1, 9) == 1, "graphics: at least one piece");
    }

    static byte[] Adapter(string name, int vendor, int flags)
    {
        byte[] about = new byte[512];
        Encoding.Unicode.GetBytes(name).CopyTo(about, 0);
        BitConverter.GetBytes(vendor).CopyTo(about, 256);
        BitConverter.GetBytes(flags).CopyTo(about, 280 + 3 * IntPtr.Size);
        return about;
    }

    static void GraphicsChoice()
    {
        Check(Benchmark.Real(Adapter("NVIDIA", 0x10de, 0)) && Benchmark.Real(Adapter("Intel", 0x8086, 0)), "graphics: a real card is measured");
        Check(!Benchmark.Real(Adapter("Microsoft Basic Render Driver", 0x1414, 2)), "graphics: the processor is not measured as a graphics card");
        Check(!Benchmark.Real(Adapter("Microsoft Basic Render Driver", 0x1414, 0)), "graphics: nor when the driver is missing");
        Check(!Benchmark.Real(Adapter("Other", 0x1234, 2)), "graphics: nor any other software card");
    }

    static string[] Temporary(string folder) { return Directory.GetFiles(folder, "benchmark-*.tmp"); }

    static bool FailsWith<T>(Action a) where T : Exception
    {
        try { a(); } catch (T) { return true; } catch (Exception e) { Console.WriteLine("      " + e.GetType().Name); }
        return false;
    }

    static void DriveFiles()
    {
        Check(Benchmark.DriveFile.Room(2L << 30) && !Benchmark.DriveFile.Room((2L << 30) - 1) && !Benchmark.DriveFile.Room(0), "drive: needs 2 GB free");
        string folder = Path.Combine(dir, "drive");
        Directory.CreateDirectory(folder);
        string left = Path.Combine(folder, "benchmark-" + new string('0', 32) + ".tmp"), other = Path.Combine(folder, "settings.json");
        File.WriteAllText(left, "x");
        File.WriteAllText(other, "x");
        // A new folder of our own, so nothing else gets compressed.
        using (Process p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "compact.exe"), "/c /q \"" + folder + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); }
        bool compressed = (new DirectoryInfo(folder).Attributes & FileAttributes.Compressed) != 0;
        using (Benchmark.DriveFile one = new Benchmark.DriveFile(folder, 2, 8000))
        {
            Check(!File.Exists(left) && File.Exists(other) && Temporary(folder).Length == 1, "drive: removes what a power cut left behind, and nothing else");
            if (compressed) Check((File.GetAttributes(Temporary(folder)[0]) & FileAttributes.Compressed) == 0, "drive: not compressed in a compressed folder");
            Check(new FileInfo(Temporary(folder)[0]).Length == 2 << 20, "drive: the file has the size asked for");
            using (Benchmark.DriveFile two = new Benchmark.DriveFile(folder, 1, 8000))
                Check(Temporary(folder).Length == 2 && one.Speed(4096, 5) > 0 && one.Speed(1 << 20, 5) > 0 && two.Speed(1 << 20, 5) > 0, "drive: two at once do not disturb each other");
            one.Dispose();
        }
        Check(Temporary(folder).Length == 0, "drive: no file is left");
        // The app ended by force, as from the Task Manager. Another process, because this one still has tests to do.
        using (Process p = Process.Start(new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, "helper drive") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder, RedirectStandardOutput = true }))
        {
            bool held = p.StandardOutput.ReadLine() == "ready" && Temporary(folder).Length == 1;
            p.Kill();
            p.WaitForExit();
            for (int i = 0; i < 100 && Temporary(folder).Length > 0; i++) System.Threading.Thread.Sleep(20);
            Check(held && Temporary(folder).Length == 0, "drive: nor when the app is ended in the middle of a measurement");
        }
    }

    static void DriveCleanUp()
    {
        string folder = Path.Combine(dir, "drive-names"), mine = Path.Combine(folder, "benchmark-" + Guid.NewGuid().ToString("N") + ".tmp");
        Directory.CreateDirectory(folder);
        string[] others = { "benchmark-notes.tmp", "benchmark-" + new string('a', 32) + ".tmpx", "benchmark-" + new string('a', 33) + ".tmp", "my-benchmark-" + new string('a', 32) + ".tmp" };
        foreach (string f in others.Select(n => Path.Combine(folder, n)).Concat(new[] { mine })) File.WriteAllText(f, "x");
        Benchmark.DriveFile.CleanUp(folder);
        Check(!File.Exists(mine) && others.All(n => File.Exists(Path.Combine(folder, n))), "drive: cleaning up removes only names this app makes");
    }

    /// Finds every Windows function the app names, by the same rules as a real call, but calls none of them.
    /// The build puts unusable libraries with some of these names next to this program.
    static void Libraries()
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        int found = 0;
        foreach (System.Reflection.MethodInfo m in typeof(Benchmark).Assembly.GetTypes().Where(t => t.Namespace == "PCOptimizer").SelectMany(t => t.GetMethods(any)))
        {
            DllImportAttribute from = (DllImportAttribute)Attribute.GetCustomAttribute(m, typeof(DllImportAttribute));
            if (from == null) continue;
            if (from.Value.IndexOfAny(new[] { '\\', '/' }) >= 0 || Attribute.IsDefined(m, typeof(DefaultDllImportSearchPathsAttribute))) Check(false, "libraries: " + m.Name + " has a path or a search order of its own");
            // Not on every PC, for example a graphics card maker's.
            if (!File.Exists(Path.Combine(Environment.SystemDirectory, from.Value))) continue;
            try { Marshal.Prelink(m); found++; }
            catch (Exception e) { Check(false, "libraries: " + m.Name + " in " + from.Value + ": " + e.Message); }
        }
        string[] recent = { "d3d11.dll", "dxgi.dll", "d3dcompiler_47.dll", "iphlpapi.dll", "dnsapi.dll" };
        using (Process me = Process.GetCurrentProcess())
        {
            string[] loaded = me.Modules.Cast<ProcessModule>().Select(x => x.FileName).Where(f => recent.Contains(Path.GetFileName(f).ToLowerInvariant())).ToArray();
            Check(found > 20 && loaded.Length == recent.Length && loaded.All(f => Path.GetDirectoryName(f).Equals(Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase)), "libraries: all " + found + " Windows functions are found, and DirectX and DNS come from Windows' own folder: " + string.Join(", ", loaded));
        }
    }

    static void DriveFailures()
    {
        string folder = Path.Combine(dir, "drive-slow"), blocked = Path.Combine(dir, "drive-blocked");
        Check(FailsWith<IOException>(() => new Benchmark.DriveFile(folder, 4, 0)) && Temporary(folder).Length == 0, "drive: one that is far too slow is left out, without a file");
        Check(FailsWith<NotSupportedException>(() => new Benchmark.DriveFile(@"\\nowhere.invalid\share", 1, 8000)), "drive: a network folder is not measured");
        Check(FailsWith<NotSupportedException>(() => new Benchmark.DriveFile("PCOptimizer", 1, 8000)), "drive: never writes next to the app when Windows names no folder");
        File.WriteAllText(blocked, "x");
        using (Benchmark.Tools tools = new Benchmark.Tools { Folder = blocked })
        {
            Check(FailsWith<IOException>(() => tools.Drive(4096, 5)), "drive: a file in the way is an error, not a crash");
            File.Delete(blocked);
            Check(FailsWith<IOException>(() => tools.Drive(1 << 20, 5)) && !Directory.Exists(blocked), "drive: the second measure does not write it all again after a failure");
        }
    }
}
