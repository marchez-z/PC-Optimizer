// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PCOptimizer
{
    public static partial class Benchmark
    {
        /// How large the next pieces are, after one that took this many seconds. Windows restarts a graphics driver that is busy
        /// for 2 seconds: 16 pieces of a few thousandths stay far below, also on slow graphics.
        internal static int Next(int groups, double took)
        {
            return took < 0.001 ? Math.Min(60000, groups * 2) : took > 0.004 ? Math.Max(1, groups / 2) : groups;
        }

        /// Whether a DXGI_ADAPTER_DESC1 is a graphics card, and not Microsoft's stand-in that lets the processor draw.
        internal static bool Real(byte[] about)
        {
            return BitConverter.ToInt32(about, 256) != 0x1414 && (BitConverter.ToInt32(about, 280 + 3 * IntPtr.Size) & 2) == 0;
        }

        /// The graphics card games use, given pure arithmetic through DirectX 11. Shows nothing on the screen.
        class GraphicsCard : IDisposable
        {
            const int Loops = 128, Lines = 16, Group = 256, Batch = 16;
            // Eight numbers, each multiplied and added: 16 operations in every line. x -> 1.4 - x * x never settles and never leaves -1.4 to 1.4.
            static readonly string Shader = "RWStructuredBuffer<float> o : register(u0);\n[numthreads(" + Group + ",1,1)]\nvoid main(uint3 id : SV_DispatchThreadID)\n{\n"
                + "  float4 a = frac(float4(id.x, id.x + 1, id.x + 2, id.x + 3) * 0.0001), b = a * 0.5;\n  [loop] for (int i = 0; i < " + Loops + "; i++) {\n"
                + string.Concat(Enumerable.Repeat("    a = mad(a, -a, 1.4); b = mad(b, -b, 1.3);\n", Lines))
                + "  }\n  if (dot(a, b) == 12345.678) o[0] = a.x;\n}\n"; // never true, but the compiler cannot know, so it has to do the work
            const double Each = (double)Loops * Lines * 16 * Group;

            readonly List<IntPtr> held = new List<IntPtr>();
            readonly IntPtr context, clock;
            readonly IntPtr[][] stamps = { new IntPtr[Batch + 1], new IntPtr[Batch + 1] };
            readonly int[] sizes = new int[2];
            readonly double frequency;
            int groups = 64;

            public GraphicsCard()
            {
                try
                {
                    IntPtr adapter = Fastest(), device, code, errors, shader, buffer, view;
                    int level;
                    Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, new[] { 0xb000 }, 1, 7, out device, out level, out context));
                    held.Add(device);
                    held.Add(context);
                    byte[] text = Encoding.ASCII.GetBytes(Shader);
                    int bad = D3DCompile(text, new IntPtr(text.Length), null, IntPtr.Zero, IntPtr.Zero, "main", "cs_5_0", 0x8000, 0, out code, out errors);
                    if (errors != IntPtr.Zero) held.Add(errors);
                    Check(bad);
                    held.Add(code);
                    IntPtr start = Method<BlobPointer>(code, 3)(code), length = Method<BlobPointer>(code, 4)(code);
                    Check(Method<CreateShader>(device, 18)(device, start, length, IntPtr.Zero, out shader));
                    held.Add(shader);
                    int[] about = { 16, 0, 0x80, 0, 0x40, 4 }; // 16 bytes that a shader may write to
                    Check(Method<CreateThing>(device, 3)(device, about, IntPtr.Zero, out buffer));
                    held.Add(buffer);
                    Check(Method<CreateView>(device, 8)(device, buffer, IntPtr.Zero, out view));
                    held.Add(view);
                    foreach (IntPtr[] some in stamps)
                        for (int i = 0; i < some.Length; i++)
                        {
                            Check(Method<CreateQuery>(device, 24)(device, new int[] { 2, 0 }, out some[i])); // the card's own time
                            held.Add(some[i]);
                        }
                    Check(Method<CreateQuery>(device, 24)(device, new int[] { 3, 0 }, out clock)); // how fast that time runs
                    held.Add(clock);
                    Method<SetShader>(context, 69)(context, shader, IntPtr.Zero, 0);
                    Method<SetViews>(context, 68)(context, 0, 1, new[] { view }, IntPtr.Zero);
                    Method<Ask>(context, 27)(context, clock);
                    Method<Ask>(context, 28)(context, clock);
                    frequency = Read(clock, 16)[0];
                    if (frequency <= 0) throw new NotSupportedException("The graphics card has no clock.");
                }
                catch (Exception) { Dispose(); throw; }
            }

            /// Every piece is timed by the card itself. Windows tells up to 16 thousandths of a second late that one is done, depending on what else is
            /// open. The middle piece counts: a video in the background gets in between some of them, but does not make the card slower.
            /// The next request is always handed over before the last one is done, so the card never waits.
            public double Speed(int ms)
            {
                List<double> speeds = new List<double>();
                double done = 0;
                long start = Stopwatch.GetTimestamp(), warm = start + Stopwatch.Frequency / 10, now; // its clock rises while it works
                bool measuring = false;
                Method<Ask>(context, 27)(context, clock);
                Hand(0);
                for (int i = 0; ; i++)
                {
                    int size = sizes[i & 1];
                    Hand(i + 1);
                    Read(stamps[i & 1][Batch], 8);
                    now = Stopwatch.GetTimestamp();
                    long[] at = stamps[i & 1].Select(x => Read(x, 8)[0]).ToArray();
                    List<double> took = Enumerable.Range(0, Batch).Select(x => Math.Max(1, at[x + 1] - at[x]) / frequency).ToList();
                    groups = Next(groups, Middle(took) * groups / size);
                    if (measuring) { done += size; speeds.AddRange(took.Select(x => size * Each / x)); }
                    else if (now > warm) { measuring = true; start = now; }
                    if (measuring && Seconds(now - start) * 1000 >= ms) break;
                }
                Method<Ask>(context, 28)(context, clock);
                // The card's time can jump, for example when a laptop is unplugged. Then only Windows' time is left.
                return ((int)Read(clock, 16)[1] == 0 ? Middle(speeds) : done * Batch * Each / Seconds(now - start)) / 1e12;
            }

            void Hand(int number)
            {
                sizes[number & 1] = groups;
                IntPtr[] some = stamps[number & 1];
                Method<Ask>(context, 28)(context, some[0]);
                for (int i = 1; i <= Batch; i++)
                {
                    Method<Dispatch>(context, 41)(context, groups, 1, 1);
                    Method<Ask>(context, 28)(context, some[i]);
                }
                Method<Flush>(context, 111)(context);
            }

            long[] Read(IntPtr query, int size)
            {
                long[] data = new long[2];
                long start = Stopwatch.GetTimestamp();
                int result;
                while ((result = Method<GetData>(context, 29)(context, query, data, size, 0)) == 1)
                {
                    if (Seconds(Stopwatch.GetTimestamp() - start) > 5) throw new COMException("The graphics card does not answer.");
                    Thread.SpinWait(50);
                }
                Check(result);
                return data;
            }

            /// On a PC with two, the one Windows calls the fastest.
            IntPtr Fastest()
            {
                IntPtr factory, adapter;
                Guid newer = new Guid("c1b6694f-ff09-44a9-b03c-77900a0a1d17"), older = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), kind = new Guid("29038f61-3839-4626-91fd-086879011a05"); // IDXGIFactory6, IDXGIFactory1, IDXGIAdapter1
                bool sorted = CreateDXGIFactory1(ref newer, out factory) == 0; // since Windows 10 1803
                if (!sorted) Check(CreateDXGIFactory1(ref older, out factory));
                held.Add(factory);
                for (int i = 0; (sorted ? Method<ByPreference>(factory, 29)(factory, i, 2, ref kind, out adapter) : Method<ByNumber>(factory, 12)(factory, i, out adapter)) == 0; i++)
                {
                    held.Add(adapter);
                    byte[] about = new byte[512];
                    Check(Method<Describe>(adapter, 10)(adapter, about));
                    if (Real(about)) return adapter;
                }
                throw new NotSupportedException("No graphics card.");
            }

            static void Check(int result) { if (result < 0) throw new COMException("DirectX", result); }

            static T Method<T>(IntPtr thing, int number) where T : class
            {
                return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(thing), number * IntPtr.Size), typeof(T));
            }

            public void Dispose()
            {
                for (int i = held.Count - 1; i >= 0; i--) if (held[i] != IntPtr.Zero) Marshal.Release(held[i]);
                held.Clear();
            }

            delegate IntPtr BlobPointer(IntPtr me);
            delegate int CreateShader(IntPtr me, IntPtr code, IntPtr length, IntPtr linkage, out IntPtr shader);
            delegate int CreateThing(IntPtr me, int[] about, IntPtr first, out IntPtr thing);
            delegate int CreateView(IntPtr me, IntPtr resource, IntPtr about, out IntPtr view);
            delegate int CreateQuery(IntPtr me, int[] about, out IntPtr query);
            delegate void SetShader(IntPtr me, IntPtr shader, IntPtr instances, int count);
            delegate void SetViews(IntPtr me, int first, int count, IntPtr[] views, IntPtr counts);
            delegate void Dispatch(IntPtr me, int x, int y, int z);
            delegate void Ask(IntPtr me, IntPtr query);
            delegate void Flush(IntPtr me);
            delegate int GetData(IntPtr me, IntPtr query, [Out] long[] data, int size, int flags);
            delegate int ByPreference(IntPtr me, int number, int preference, ref Guid kind, out IntPtr adapter);
            delegate int ByNumber(IntPtr me, int number, out IntPtr adapter);
            delegate int Describe(IntPtr me, [Out] byte[] about);

            [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr software, int flags, int[] levels, int count, int sdk, out IntPtr device, out int level, out IntPtr context);
            [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid kind, out IntPtr factory);
            [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)] static extern int D3DCompile(byte[] text, IntPtr length, string name, IntPtr defines, IntPtr include, string entry, string target, int flags, int more, out IntPtr code, out IntPtr errors);
        }
    }
}
