// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace PCOptimizer
{
    /// Settings > System > Power > Power mode, while plugged in. The way to more speed on laptops, where the app never changes the power plan.
    public class PowerModeTweak : Tweak
    {
        // Microsoft documents these for Windows 11.
        [DllImport("powrprof.dll")] static extern uint PowerGetUserConfiguredACPowerMode(out Guid mode);
        [DllImport("powrprof.dll")] static extern uint PowerSetUserConfiguredACPowerMode(ref Guid mode);

        public static readonly Guid Best = new Guid("ded574b5-45a0-4f42-8737-46345c09c238"), Saving = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a"), Middle = Guid.Empty;

        /// Tests replace these, so the real mode never changes.
        public Func<Guid> Read = () => { Guid g; Check(PowerGetUserConfiguredACPowerMode(out g)); return g; };
        public Action<Guid> Write = g => Check(PowerSetUserConfiguredACPowerMode(ref g));
        /// Windows uses the mode only together with a balanced plan.
        public Func<bool> Balanced = () => PowerTweak.IsBalanced(Native.GetPowerPlan());

        static void Check(uint r) { if (r != 0) throw new Win32Exception((int)r); }
        static bool Known(Guid g) { return g == Best || g == Saving || g == Middle; }

        public override string Blocked()
        {
            if (Hardware.Cpu.Contains("X3D")) return Txt.T("Ryzen X3D processors stay on Balanced, to be safe.", "Per prudenza i Ryzen X3D restano su Bilanciato.");
            return Balanced() ? null : Txt.T("Works only with Windows' Balanced power plan, and this PC uses another one.", "Funziona solo con il piano Bilanciato di Windows, e questo PC ne usa un altro.");
        }
        public override bool IsOn() { return Balanced() && Read() == Best; }
        public override string Current() { return Label("") + ": " + Show(Read().ToString()); }
        public override Dictionary<string, string> Capture()
        {
            Guid now = Read();
            // Windows accepts only the three modes it documents, so undo could not put back any other.
            if (!Known(now)) throw new NotSupportedException(Txt.T("Unexpected value in Windows, left alone: ", "Valore imprevisto in Windows, non modificato: ") + now);
            return new Dictionary<string, string> { { "mode", now.ToString() } };
        }
        protected override string Label(string key) { return Txt.T("Power mode", "Modalità risparmio energia"); }
        protected override string Show(string value)
        {
            Guid g = new Guid(value);
            return g == Best ? Txt.T("Best performance", "Prestazioni ottimali") : g == Saving ? Txt.T("Best power efficiency", "Migliore efficienza energetica") : g == Middle ? Txt.T("Balanced", "Bilanciato") : value;
        }
        public override void Apply() { Write(Best); }
        public override void Restore(Dictionary<string, string> saved)
        {
            Guid old;
            if (!Guid.TryParse(saved["mode"], out old) || !Known(old)) throw new InvalidDataException("mode");
            Write(old);
        }
    }
}
