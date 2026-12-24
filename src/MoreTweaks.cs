// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace PCOptimizer
{
    /// Adds a power plan of our own and switches to it: Windows' High performance, plus the options below.
    public class PowerTweak : Tweak
    {
        [DllImport("powrprof.dll")] static extern uint PowerDuplicateScheme(IntPtr root, ref Guid from, ref IntPtr id);
        [DllImport("powrprof.dll")] static extern uint PowerDeleteScheme(IntPtr root, ref Guid plan);
        [DllImport("powrprof.dll", CharSet = CharSet.Unicode)] static extern uint PowerWriteFriendlyName(IntPtr root, ref Guid plan, IntPtr sub, IntPtr setting, string name, uint size);

        public static readonly Guid Ours = new Guid("6f1d9a52-3c7e-4b8a-9e21-0c5a7d42b916"), High = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        public static readonly Guid Balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        static readonly Guid Saver = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");
        const string Name = "PC Optimizer";

        static readonly Guid Disk = new Guid("0012ee47-9041-4b5d-9b77-535fba8b1442"), Sleep = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20"), Screen = new Guid("7516b95f-f776-4464-8c53-06167f40cc99");
        /// What the plan changes compared with High performance, while plugged in.
        public static readonly PowerSettingTweak[] Options =
        {
            new PowerSettingTweak { Sub = Disk, Setting = new Guid("6738e2c4-e8a5-4a42-b16a-e040e769756e"), Target = 0 }, // drives never sleep
            new PowerSettingTweak { Sub = Sleep, Setting = new Guid("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d"), Target = 0 } // no timer wakes the PC
        };
        /// When the screen and the PC go to sleep is a personal choice, so it is copied from the plan in use.
        public static readonly PowerSettingTweak[] Kept =
        {
            new PowerSettingTweak { Sub = Screen, Setting = new Guid("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e") },
            new PowerSettingTweak { Sub = Sleep, Setting = new Guid("29f6c1db-86da-48c5-9fdb-f2b67b1f44da") }
        };

        /// Tests use another plan id and pretend to switch.
        public Guid Plan = Ours;
        public Func<Guid> InUse = Native.GetPowerPlan;
        public Action<Guid> Use = Native.SetPowerPlan;

        static void Check(uint r) { if (r != 0) throw new Win32Exception((int)r); }

        public override string Blocked()
        {
            if (Native.HasBattery()) return Txt.T("Laptop: this would drain the battery and add heat.", "Portatile: consumerebbe la batteria e scalderebbe di più.");
            if (Hardware.Cpu.Contains("X3D")) return Txt.T("Ryzen X3D processors work best on the Balanced plan.", "I Ryzen X3D rendono meglio con il piano Bilanciato.");
            Guid g = InUse();
            if (!IsOn() && g != Balanced && g != Saver && g != High) return Txt.T("This PC uses another plan, so it is left alone: ", "Questo PC usa un altro piano, che non viene toccato: ") + Show(g.ToString());
            return PowerSettingTweak.Plans().Contains(High) ? null : Txt.T("This PC has no High performance plan.", "Questo PC non ha il piano Prestazioni elevate.");
        }
        /// What kind of plan it is: 1 = made for performance. A balanced plan from a PC maker is none.
        static readonly PowerSettingTweak Kind = new PowerSettingTweak { Sub = new Guid("fea3413e-7e05-4911-9a71-700331f1c294"), Setting = new Guid("245d8541-3943-4422-b025-13a784f679b7") };
        /// Windows' Balanced plan, or one made from it.
        public static bool IsBalanced(Guid plan) { uint kind; return plan == Balanced || Kind.TryRead(plan, out kind) && kind == 2; }
        // Any other plan (Ultimate, or one made by the user) is a deliberate choice: never replace it.
        public override bool IsOn() { Guid g = InUse(); uint kind; return g == Plan || g != Balanced && g != Saver && g != High && Kind.TryRead(g, out kind) && kind == 1; }
        public override string Current() { return Txt.T("Plan in use: ", "Piano in uso: ") + Show(InUse().ToString()); }
        public override Dictionary<string, string> Capture() { return new Dictionary<string, string> { { "plan", InUse().ToString() } }; }
        protected override string Label(string key) { return Txt.T("Power plan", "Piano"); }
        // Ours has no name in Windows any more once it is deleted.
        protected override string Show(string value) { Guid g = new Guid(value); return g == Plan ? Name : Native.PowerPlanName(g); }

        public override void Apply()
        {
            if (IsOn()) return;
            Guid before = InUse();
            Delete(); // an old copy may have been changed since
            try { Create(before); Use(Plan); }
            catch { try { Delete(); } catch (Exception) { } throw; }
        }

        void Create(Guid before)
        {
            Guid from = High;
            IntPtr id = Marshal.AllocHGlobal(16);
            try { Marshal.Copy(Plan.ToByteArray(), 0, id, 16); Check(PowerDuplicateScheme(IntPtr.Zero, ref from, ref id)); }
            finally { Marshal.FreeHGlobal(id); }
            Check(PowerWriteFriendlyName(IntPtr.Zero, ref Plan, IntPtr.Zero, IntPtr.Zero, Name, (uint)(Name.Length + 1) * 2));
            uint v;
            // An option this PC does not have is skipped.
            foreach (PowerSettingTweak o in Options) if (o.TryRead(Plan, out v)) o.Write(Plan, o.Target);
            foreach (PowerSettingTweak o in Kept) if (o.TryRead(before, out v)) o.Write(Plan, v);
        }

        public override bool Restored(Dictionary<string, string> saved, Dictionary<string, string> now) { return now["plan"] != Plan.ToString() && !PowerSettingTweak.Plans().Contains(Plan); }

        void Delete() { if (PowerSettingTweak.Plans().Contains(Plan)) Check(PowerDeleteScheme(IntPtr.Zero, ref Plan)); }

        public override void Restore(Dictionary<string, string> saved)
        {
            // The user has chosen another plan since: keep that one.
            if (InUse() != Plan) { Delete(); return; }
            Guid old = new Guid(saved["plan"]);
            if (!PowerSettingTweak.Plans().Contains(old)) old = Balanced;
            if (!PowerSettingTweak.Plans().Contains(old)) throw new InvalidDataException(Txt.T("The earlier power plan is no longer on this PC. Choose one in Windows.", "Il piano precedente non è più su questo PC. Scegline uno in Windows."));
            Use(old);
            if (old != Plan) Delete();
        }
    }

    /// A power plan option while plugged in. Written to every plan, so switching plans keeps it; battery values are never touched.
    public class PowerSettingTweak : Tweak
    {
        [DllImport("powrprof.dll")] static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr sub, uint access, uint index, byte[] buffer, ref uint size);
        [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);

        public Guid Sub, Setting;
        public uint Target;
        public Func<string> BlockedBy;

        public static List<Guid> Plans()
        {
            List<Guid> list = new List<Guid>();
            for (uint i = 0; ; i++)
            {
                byte[] b = new byte[16];
                uint size = 16;
                if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16, i, b, ref size) != 0) return list;
                list.Add(new Guid(b));
            }
        }

        public bool TryRead(Guid plan, out uint value) { return PowerReadACValueIndex(IntPtr.Zero, ref plan, ref Sub, ref Setting, out value) == 0; }

        public void Write(Guid plan, uint value)
        {
            uint r = PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref Sub, ref Setting, value);
            if (r != 0) throw new Win32Exception((int)r);
        }

        public override string Blocked()
        {
            string s = BlockedBy == null ? null : BlockedBy();
            uint v;
            return s ?? (TryRead(Native.GetPowerPlan(), out v) ? null : Txt.T("This PC does not have this option.", "Questo PC non ha questa opzione."));
        }
        public override bool IsOn() { uint v; return TryRead(Native.GetPowerPlan(), out v) && v == Target; }
        public override string Current() { return IsOn() ? Txt.T("Already off", "Già disattivato") : Txt.T("Power saving is on", "Risparmio energetico attivo"); }
        public override Dictionary<string, string> Capture()
        {
            Dictionary<string, string> d = new Dictionary<string, string>();
            foreach (Guid p in Plans()) { uint v; if (TryRead(p, out v)) d[p.ToString()] = v.ToString(); }
            return d;
        }
        public override string Proof(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            // The plan in use is the one that matters; the others are switched the same way.
            string plan = Native.GetPowerPlan().ToString();
            // Our own plan may have been made in the same run.
            if (!before.ContainsKey(plan)) plan = before.Keys.FirstOrDefault(k => after.ContainsKey(k) && before[k] != after[k]) ?? plan;
            return before.ContainsKey(plan) && after.ContainsKey(plan) && before[plan] != after[plan] ? Txt.T("Power saving: ", "Risparmio energetico: ") + Mode(before[plan]) + " → " + Mode(after[plan]) : "";
        }
        /// A plan that was deleted since needs nothing back.
        public override string Gone(Dictionary<string, string> saved, Dictionary<string, string> now) { return ""; }
        static string Mode(string v) { return v == "0" ? Txt.T("off", "disattivato") : Txt.T("on", "attivo"); }
        public override void Apply() { foreach (Guid p in Plans()) { uint v; if (TryRead(p, out v) && v != Target) Write(p, Target); } Native.SetPowerPlan(Native.GetPowerPlan()); }
        public override void Restore(Dictionary<string, string> saved)
        {
            foreach (Guid p in Plans())
            {
                string s;
                // Our own plan may be newer than the saved values: it was copied from High performance, so it follows that one back.
                if (saved.TryGetValue(p.ToString(), out s) || p == PowerTweak.Ours && saved.TryGetValue(PowerTweak.High.ToString(), out s)) { Write(p, uint.Parse(s)); continue; }
                // So may a plan the user made meanwhile, which copied our value.
                uint now;
                if (TryRead(p, out now) && now == Target && saved.TryGetValue(PowerTweak.Balanced.ToString(), out s)) Write(p, uint.Parse(s));
            }
            Native.SetPowerPlan(Native.GetPowerPlan()); // makes Windows reread the plan in use
        }
    }

    /// The popups from pressing Shift five times, holding Shift, or holding Num Lock. Only the shortcut is switched, not the feature.
    public class ShortcutPopupTweak : Tweak
    {
        const int Hotkey = 4;
        class Feature { public string Name; public uint Get, Set; public int Ints; }
        static readonly Feature[] All = { new Feature { Name = "sticky", Get = 0x3A, Set = 0x3B, Ints = 2 }, new Feature { Name = "filter", Get = 0x32, Set = 0x33, Ints = 6 }, new Feature { Name = "toggle", Get = 0x34, Set = 0x35, Ints = 2 } };

        static int[] Read(Feature f)
        {
            int[] d = new int[f.Ints];
            d[0] = f.Ints * 4;
            Native.Parameters(f.Get, (uint)d[0], d, 0);
            return d;
        }
        static void Switch(Feature f, bool on)
        {
            int[] d = Read(f);
            int flags = on ? d[1] | Hotkey : d[1] & ~Hotkey;
            if (flags == d[1]) return;
            d[1] = flags;
            Native.Parameters(f.Set, (uint)d[0], d, 3);
        }
        public override bool IsOn() { return All.All(f => (Read(f)[1] & Hotkey) == 0); }
        public override string Current() { return IsOn() ? Txt.T("Already off", "Già disattivati") : Txt.T("The shortcuts are on", "Le scorciatoie sono attive"); }
        public override Dictionary<string, string> Capture() { return All.ToDictionary(f => f.Name, f => (Read(f)[1] & Hotkey) != 0 ? "on" : "off"); }
        public override void Apply() { foreach (Feature f in All) Switch(f, false); }
        public override void Restore(Dictionary<string, string> saved) { foreach (Feature f in All) Switch(f, saved[f.Name] == "on"); }
    }

    public class AnimationTweak : Tweak
    {
        static int[] Now()
        {
            int[] area = new int[1], window = { 8, 0 };
            Native.Parameters(0x1042, 0, area, 0);
            Native.Parameters(0x48, 8, window, 0);
            return new[] { area[0] != 0 ? 1 : 0, window[1] != 0 ? 1 : 0 };
        }
        static void Set(int area, int window)
        {
            Native.ParameterValue(0x1043, area, 3);
            Native.Parameters(0x49, 8, new[] { 8, window }, 3);
        }
        public override bool IsOn() { return Now().Sum() == 0; }
        public override string Current() { return IsOn() ? Txt.T("Already off", "Già disattivate") : Txt.T("Animations are on", "Animazioni attive"); }
        public override Dictionary<string, string> Capture() { int[] n = Now(); return new Dictionary<string, string> { { "area", n[0].ToString() }, { "window", n[1].ToString() } }; }
        public override void Apply() { Set(0, 0); }
        public override void Restore(Dictionary<string, string> saved) { Set(saved["area"] == "1" ? 1 : 0, saved["window"] == "1" ? 1 : 0); }
    }

    /// NVIDIA's own settings store (NVAPI "DRS"). Ids and functions are from github.com/NVIDIA/nvapi.
    public static class Nvidia
    {
        const int NotFound = -160, Size = 12320, AtId = 4100, AtType = 4104, AtLocation = 4108, AtPredefined = 4112, AtValue = 8220;

        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr Query(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int F0();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int F1(IntPtr a);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FOut(out IntPtr a);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int F1Out(IntPtr a, out IntPtr b);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FGet(IntPtr s, IntPtr p, uint id, IntPtr setting);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FSet(IntPtr s, IntPtr p, IntPtr setting);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int FId(IntPtr s, IntPtr p, uint id);

        static T Fn<T>(uint id) where T : class
        {
            IntPtr p = Query(id);
            if (p == IntPtr.Zero) throw new NotSupportedException("NVAPI " + id.ToString("X8"));
            return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }
        static void Ok(int status) { if (status != 0) throw new InvalidOperationException("NVAPI " + status); }

        [ThreadStatic] static IntPtr openSession, openProfile;

        /// Opening NVIDIA's settings is slow (over 0.1 s), so everything read inside shares one opening.
        public static T ReadTogether<T>(Func<T> work)
        {
            T result = default(T);
            bool ran = false;
            try
            {
                Session((s, p) =>
                {
                    openSession = s; openProfile = p;
                    ran = true;
                    try { result = work(); } finally { openSession = openProfile = IntPtr.Zero; }
                }, false);
            }
            catch (Exception) { if (ran) throw; } // no NVIDIA card or driver
            return ran ? result : work();
        }

        static void Session(Action<IntPtr, IntPtr> work, bool save)
        {
            if (!save && openSession != IntPtr.Zero) { work(openSession, openProfile); return; }
            Ok(Fn<F0>(0x0150e828)());
            IntPtr s, p;
            Ok(Fn<FOut>(0x0694d52e)(out s));
            try
            {
                Ok(Fn<F1>(0x375dbd6b)(s));
                Ok(Fn<F1Out>(0x617bff9f)(s, out p));
                work(s, p);
                if (save) Ok(Fn<F1>(0xfcbc7e14)(s));
            }
            finally { Fn<F1>(0xdad9cff8)(s); }
        }

        public static bool Available()
        {
            try { Session((s, p) => { }, false); return true; } catch (Exception) { return false; }
        }

        /// The value in force, and whether the user (not NVIDIA's defaults) set it in the global profile.
        public static uint? Read(uint id, out bool own)
        {
            uint? value = null;
            bool mine = false;
            Session((s, p) =>
            {
                IntPtr b = Block();
                try
                {
                    int r = Fn<FGet>(0x73bf8338)(s, p, id, b);
                    if (r == NotFound) return;
                    Ok(r);
                    value = (uint)Marshal.ReadInt32(b, AtValue);
                    mine = Marshal.ReadInt32(b, AtLocation) == 0 && Marshal.ReadInt32(b, AtPredefined) == 0;
                }
                finally { Marshal.FreeHGlobal(b); }
            }, false);
            own = mine;
            return value;
        }

        static IntPtr Block()
        {
            IntPtr b = Marshal.AllocHGlobal(Size);
            Marshal.Copy(new byte[Size], 0, b, Size);
            Marshal.WriteInt32(b, Size | (1 << 16));
            return b;
        }

        public static void Write(uint id, uint value)
        {
            Session((s, p) =>
            {
                IntPtr b = Block();
                try
                {
                    Marshal.WriteInt32(b, AtId, unchecked((int)id));
                    Marshal.WriteInt32(b, AtType, 0); // DWORD
                    Marshal.WriteInt32(b, AtValue, unchecked((int)value));
                    Ok(Fn<FSet>(0x577dd202)(s, p, b));
                }
                finally { Marshal.FreeHGlobal(b); }
            }, true);
        }

        public static void Reset(uint id)
        {
            Session((s, p) =>
            {
                if (Fn<FId>(0x53f0381e)(s, p, id) == 0) return; // back to NVIDIA's default
                int r = Fn<FId>(0xe4a26362)(s, p, id);
                if (r != NotFound) Ok(r);
            }, true);
        }
    }

    public class NvidiaTweak : Tweak
    {
        public uint Setting, Target;
        public Func<string> BlockedBy;
        public override string Blocked() { return BlockedBy == null ? null : BlockedBy(); }
        public override bool IsOn() { bool own; return Nvidia.Read(Setting, out own) == Target; }
        public override string Current() { bool own; Nvidia.Read(Setting, out own); return IsOn() ? Txt.T("Already set", "Già impostato") : own ? Txt.T("Set to something else", "Impostato diversamente") : Txt.T("NVIDIA default", "Predefinito NVIDIA"); }
        public override Dictionary<string, string> Capture()
        {
            bool own;
            uint? v = Nvidia.Read(Setting, out own);
            return new Dictionary<string, string> { { "value", own ? v.ToString() : RegValue.Missing } };
        }
        protected override string Label(string key) { return Txt.T("NVIDIA driver", "Driver NVIDIA"); }
        protected override string Show(string value) { return value == RegValue.Missing ? Txt.T("default", "predefinito") : value; }
        public override void Apply() { Nvidia.Write(Setting, Target); }
        public override void Restore(Dictionary<string, string> saved)
        {
            if (saved["value"] == RegValue.Missing) Nvidia.Reset(Setting); else Nvidia.Write(Setting, uint.Parse(saved["value"]));
        }
    }
}
