// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace PCOptimizer
{
    public static partial class Benchmark
    {
        /// One temporary file on the drive with the user's data, read past Windows' memory cache.
        internal class DriveFile : IDisposable
        {
            const int Block = 1 << 20;
            /// What one measurement writes, in MB.
            internal const int Megabytes = 256;
            readonly Random random = new Random(1);
            readonly int blocks;
            IntPtr file = new IntPtr(-1), buffer;
            int next;

            internal static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCOptimizer"); } }

            /// A drive that is too slow to take everything in time is measured with what fits.
            internal DriveFile(string folder, int megabytes, int ms)
            {
                if (!Path.IsPathRooted(folder) || folder.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(folder)).DriveType == DriveType.Network) throw new NotSupportedException("Not a drive of this PC.");
                Directory.CreateDirectory(folder);
                CleanUp(folder);
                long free, total, all;
                if (!GetDiskFreeSpaceEx(folder, out free, out total, out all)) throw new Win32Exception();
                if (!Room(free)) throw new IOException("Too little free space.");
                try
                {
                    // Starts at a memory page: that fits drives with sectors of 512 and of 4096 bytes.
                    buffer = VirtualAlloc(IntPtr.Zero, new IntPtr(Block), 0x3000, 4);
                    if (buffer == IntPtr.Zero) throw new Win32Exception();
                    // Windows deletes it when it is closed, even if the app is ended. Never replaces a file that is already there.
                    file = CreateFile(Path.Combine(folder, "benchmark-" + Guid.NewGuid().ToString("N") + ".tmp"), 0xC0010000, 0, IntPtr.Zero, 1, 0x20000000 | 0x04000000, IntPtr.Zero);
                    if (file == new IntPtr(-1)) throw new Win32Exception();
                    // In a compressed folder Windows would work on the data as well. Fails where nothing can be compressed.
                    short none = 0;
                    int done;
                    DeviceIoControl(file, 0x9C040, ref none, 2, IntPtr.Zero, 0, out done, IntPtr.Zero);
                    byte[] noise = new byte[Block]; // some drives shrink what repeats itself
                    Stopwatch taken = Stopwatch.StartNew();
                    while (blocks < megabytes && (blocks == 0 || taken.ElapsedMilliseconds < ms))
                    {
                        random.NextBytes(noise);
                        Marshal.Copy(noise, 0, buffer, Block);
                        Piece(true, (long)blocks * Block, Block);
                        blocks++;
                    }
                    if (blocks < Math.Min(megabytes, 32)) throw new IOException("The drive is too slow.");
                    FlushFileBuffers(file);
                }
                catch (Exception) { Dispose(); throw; }
            }

            /// The file is small, but a drive that is nearly full is left alone.
            internal static bool Room(long free) { return free >= 2L << 30; }

            /// Only a power cut leaves a file behind. One that is in use cannot be deleted.
            internal static void CleanUp(string folder)
            {
                // Windows' "*.tmp" also finds "*.tmpx", so the whole name is checked: nobody else's file may go.
                foreach (string old in Directory.GetFiles(folder, "benchmark-*.tmp").Where(f => Regex.IsMatch(Path.GetFileName(f), @"^benchmark-[0-9a-f]{32}\.tmp\z")))
                    try { File.Delete(old); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            }

            /// MB a second. Large pieces one after another, small ones anywhere.
            internal double Speed(int piece, int ms)
            {
                long steps = 0, start = Stopwatch.GetTimestamp(), until = start + Stopwatch.Frequency * ms / 1000, now;
                do
                {
                    // Goes on where the last round stopped: a hard disk still remembers the start of the file.
                    long offset = piece == Block ? (long)(next++ % blocks) * Block : (long)random.Next(blocks * (Block / piece)) * piece;
                    Piece(false, offset, piece);
                    steps++;
                    now = Stopwatch.GetTimestamp();
                } while (now < until);
                return steps * (double)piece / 1e6 / Seconds(now - start);
            }

            void Piece(bool write, long offset, int size)
            {
                NativeOverlapped at = new NativeOverlapped { OffsetLow = (int)offset, OffsetHigh = (int)(offset >> 32) };
                int done;
                if (!(write ? WriteFile(file, buffer, size, out done, ref at) : ReadFile(file, buffer, size, out done, ref at)) || done != size) throw new Win32Exception();
            }

            public void Dispose()
            {
                if (file != new IntPtr(-1)) CloseHandle(file);
                if (buffer != IntPtr.Zero) VirtualFree(buffer, IntPtr.Zero, 0x8000);
                file = new IntPtr(-1);
                buffer = IntPtr.Zero;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetDiskFreeSpaceEx(string folder, out long free, out long total, out long all);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(IntPtr file, uint what, ref short give, int size, IntPtr get, int room, out int done, IntPtr at);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(IntPtr file, IntPtr to, int size, out int done, ref NativeOverlapped at);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(IntPtr file, IntPtr from, int size, out int done, ref NativeOverlapped at);
        [DllImport("kernel32.dll")] static extern bool FlushFileBuffers(IntPtr file);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr VirtualAlloc(IntPtr at, IntPtr size, uint how, uint protect);
        [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr at, IntPtr size, uint how);
    }
}
