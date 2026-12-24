// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace PCOptimizer
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    public static class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE info, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int ChangeDisplaySettingsEx(string device, ref DEVMODE dm, IntPtr hwnd, uint flags, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsExW")]
        static extern int ResetDisplaySettings(string device, IntPtr dm, IntPtr hwnd, uint flags, IntPtr param);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint param, int[] data, uint flags);
        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
        [DllImport("powrprof.dll")]
        static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")]
        static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("powrprof.dll", CharSet = CharSet.Unicode)]
        static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, ref uint size);
        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr p);

        static DEVMODE NewMode()
        {
            DEVMODE dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            return dm;
        }

        public static List<string> Displays()
        {
            List<string> list = new List<string>();
            for (uint i = 0; ; i++)
            {
                DISPLAY_DEVICE d = new DISPLAY_DEVICE();
                d.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                if (!EnumDisplayDevices(null, i, ref d, 0)) break;
                if ((d.StateFlags & 1) != 0) list.Add(d.DeviceName);
            }
            return list;
        }

        /// Which monitor is plugged in there, or "" when Windows does not say.
        public static string MonitorAt(string device)
        {
            DISPLAY_DEVICE d = new DISPLAY_DEVICE();
            d.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
            return EnumDisplayDevices(device, 0, ref d, 0) ? d.DeviceID : "";
        }

        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] path, ref uint modes, byte[] mode, IntPtr topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] request);

        /// Displays whose rate Windows changes by itself ("Dynamic" in Settings, on some laptops).
        public static List<string> DynamicDisplays()
        {
            const uint active = 2 | 0x10 | 0x40; // active paths, aware of virtual modes and virtual refresh rates
            const int size = 72, source = 84;
            List<string> list = new List<string>();
            uint paths, modes;
            if (GetDisplayConfigBufferSizes(active, out paths, out modes) != 0) return list;
            byte[] p = new byte[paths * size], m = new byte[modes * 64];
            if (QueryDisplayConfig(active, ref paths, p, ref modes, m, IntPtr.Zero) != 0) return list;
            for (int i = 0; i < paths; i++)
            {
                if ((BitConverter.ToUInt32(p, i * size + 68) & 0x10) == 0) continue;
                byte[] name = new byte[source];
                BitConverter.GetBytes(1).CopyTo(name, 0); // which Windows name this output has
                BitConverter.GetBytes(source).CopyTo(name, 4);
                Array.Copy(p, i * size, name, 8, 12);
                if (DisplayConfigGetDeviceInfo(name) == 0) list.Add(Encoding.Unicode.GetString(name, 20, 64).TrimEnd('\0'));
            }
            return list;
        }

        // ----- hardware-accelerated GPU scheduling -----

        [StructLayout(LayoutKind.Sequential)] struct Adapters { public uint Count; public IntPtr List; }
        [StructLayout(LayoutKind.Sequential)] struct Query { public uint Adapter, Type; public IntPtr Data; public uint Size; }
        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref Adapters a);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref Query q);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint adapter);

        /// One number per graphics card, or an empty list when Windows does not say. Bit 0: supported, bit 1: on now, bit 2: on by default.
        public static List<uint> GpuScheduling()
        {
            const int size = 20;
            List<uint> list = new List<uint>();
            Adapters a = new Adapters();
            if (D3DKMTEnumAdapters2(ref a) != 0 || a.Count == 0) return list;
            a.List = Marshal.AllocHGlobal((int)a.Count * size);
            IntPtr value = Marshal.AllocHGlobal(4);
            try
            {
                if (D3DKMTEnumAdapters2(ref a) != 0) return list;
                for (int i = 0; i < a.Count; i++)
                {
                    uint adapter = (uint)Marshal.ReadInt32(a.List, i * size);
                    Query q = new Query { Adapter = adapter, Type = 70, Data = value, Size = 4 };
                    Marshal.WriteInt32(value, 0);
                    if (D3DKMTQueryAdapterInfo(ref q) == 0) list.Add((uint)Marshal.ReadInt32(value));
                    D3DKMTCloseAdapter(ref adapter);
                }
            }
            finally { Marshal.FreeHGlobal(value); Marshal.FreeHGlobal(a.List); }
            return list;
        }

        public static DEVMODE CurrentMode(string device)
        {
            DEVMODE dm = NewMode();
            if (!EnumDisplaySettings(device, -1, ref dm)) throw new InvalidOperationException("EnumDisplaySettings " + device);
            return dm;
        }

        /// Modes that differ from the current one only in refresh rate (progressive only).
        public static List<DEVMODE> SameResolutionModes(string device)
        {
            DEVMODE now = CurrentMode(device);
            List<DEVMODE> list = new List<DEVMODE>();
            for (int i = 0; ; i++)
            {
                DEVMODE dm = NewMode();
                if (!EnumDisplaySettings(device, i, ref dm)) break;
                if (dm.dmPelsWidth == now.dmPelsWidth && dm.dmPelsHeight == now.dmPelsHeight
                    && dm.dmBitsPerPel == now.dmBitsPerPel && (dm.dmDisplayFlags & 2) == 0) list.Add(dm);
            }
            return list;
        }

        /// save=false changes the mode for this session only, so a restart brings the old one back.
        public static void SetRefresh(string device, int hz, bool save)
        {
            foreach (DEVMODE m in SameResolutionModes(device))
            {
                if (m.dmDisplayFrequency != hz) continue;
                DEVMODE dm = m;
                dm.dmFields = 0x40000 | 0x80000 | 0x100000 | 0x400000;
                int r = ChangeDisplaySettingsEx(device, ref dm, IntPtr.Zero, save ? 1u : 0u, IntPtr.Zero);
                if (r != 0) throw new InvalidOperationException("ChangeDisplaySettingsEx: " + r);
                return;
            }
            throw new InvalidOperationException(device + ": " + hz + " Hz?");
        }

        public static void ResetDisplay(string device)
        {
            ResetDisplaySettings(device, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        }

        [DllImport("user32.dll", SetLastError = true, EntryPoint = "SystemParametersInfoW")]
        static extern bool SystemParametersInfoValue(uint action, uint param, IntPtr value, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);

        public static void Parameters(uint action, uint param, int[] data, uint flags)
        {
            if (!SystemParametersInfo(action, param, data, flags)) throw new Win32Exception();
        }

        public static void ParameterValue(uint action, int value, uint flags)
        {
            if (!SystemParametersInfoValue(action, 0, new IntPtr(value), flags)) throw new Win32Exception();
        }

        /// Tells open windows that a colour or theme setting changed.
        public static void ThemeChanged()
        {
            IntPtr r;
            SendMessageTimeout(new IntPtr(0xffff), 0x1A, IntPtr.Zero, "ImmersiveColorSet", 2, 200, out r);
        }

        public static int[] GetMouse()
        {
            int[] m = new int[3];
            if (!SystemParametersInfo(3, 0, m, 0)) throw new Win32Exception();
            return m;
        }

        public static void SetMouse(int[] m)
        {
            if (!SystemParametersInfo(4, 0, m, 3)) throw new Win32Exception();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr names, ref uint length, IntPtr buffer);

        /// Whether this account has the Windows component. Unknown counts as yes, so that a setting is never hidden by mistake.
        public static bool HasPackage(string family)
        {
            uint count = 0, length = 0;
            try { return GetPackagesByPackageFamily(family, ref count, IntPtr.Zero, ref length, IntPtr.Zero) != 0 || count > 0; }
            catch (EntryPointNotFoundException) { return true; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetPackagesByPackageFamily")]
        static extern int ReadPackagesByFamily(string family, ref uint count, [Out] IntPtr[] names, ref uint length, IntPtr buffer);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetPackagePathByFullName(string name, ref uint length, StringBuilder path);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string source, StringBuilder text, uint size, IntPtr reserved);

        /// The full name of an installed Store app, or null when this account does not have it.
        public static string PackageName(string family)
        {
            uint count = 0, length = 0;
            GetPackagesByPackageFamily(family, ref count, IntPtr.Zero, ref length, IntPtr.Zero);
            if (count == 0 || length == 0) return null;
            IntPtr buffer = Marshal.AllocHGlobal((int)length * 2);
            try
            {
                IntPtr[] names = new IntPtr[count];
                return ReadPackagesByFamily(family, ref count, names, ref length, buffer) == 0 && count > 0 ? Marshal.PtrToStringUni(names[0]) : null;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        public static string PackageFolder(string name)
        {
            uint length = 1024;
            StringBuilder path = new StringBuilder((int)length);
            return GetPackagePathByFullName(name, ref length, path) == 0 ? path.ToString() : null;
        }

        /// A text kept inside a Store app ("ms-resource:AppName"), or null.
        public static string PackageText(string package, string resource)
        {
            string key = resource.Substring("ms-resource:".Length).TrimStart('/');
            StringBuilder text = new StringBuilder(512);
            foreach (string at in new[] { "Resources/" + key, key })
                if (SHLoadIndirectString("@{" + package + "?ms-resource://" + package.Split('_')[0] + "/" + at + "}", text, 512, IntPtr.Zero) == 0 && text.Length > 0) return text.ToString();
            return null;
        }

        [DllImport("powrprof.dll")]
        static extern uint CallNtPowerInformation(int level, IntPtr input, int inputSize, byte[] output, int outputSize);

        /// SYSTEM_POWER_CAPABILITIES: SystemBatteriesPresent and BatteriesAreShortTerm.
        public static bool ShortBatteries(byte[] capabilities) { return capabilities[30] != 0 && capabilities[31] != 0; }

        [DllImport("kernel32.dll")] static extern bool GetPhysicallyInstalledSystemMemory(out long kilobytes);
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] static extern int NetGetJoinInformation(string server, out IntPtr name, out int status);
        [DllImport("netapi32.dll")] static extern int NetApiBufferFree(IntPtr p);
        [DllImport("mdmregistration.dll")] static extern int IsDeviceRegisteredWithManagement(out bool registered, uint length, IntPtr upn);

        public static double InstalledGb() { long kb; return GetPhysicallyInstalledSystemMemory(out kb) ? kb / 1048576.0 : 0; }

        /// Member of a company's or school's domain.
        public static bool InDomain()
        {
            IntPtr name;
            int status, r = NetGetJoinInformation(null, out name, out status);
            if (r != 0) throw new Win32Exception(r);
            NetApiBufferFree(name);
            return status == 3;
        }

        /// Managed from afar by a company or school, without being a member of its domain.
        public static bool RemotelyManaged() { bool yes; return IsDeviceRegisteredWithManagement(out yes, 0, IntPtr.Zero) == 0 && yes; }

        public static bool HasBattery()
        {
            SYSTEM_POWER_STATUS s;
            if (!GetSystemPowerStatus(out s)) return false;
            if (s.BatteryFlag == 255 || (s.BatteryFlag & 128) != 0) return false;
            // An emergency power supply (UPS) on a USB cable also counts as a battery, but it does not make a laptop.
            byte[] c = new byte[76];
            return CallNtPowerInformation(4, IntPtr.Zero, 0, c, c.Length) != 0 || !ShortBatteries(c);
        }

        public static Guid GetPowerPlan()
        {
            IntPtr p;
            uint r = PowerGetActiveScheme(IntPtr.Zero, out p);
            if (r != 0) throw new Win32Exception((int)r);
            try { return (Guid)Marshal.PtrToStructure(p, typeof(Guid)); }
            finally { LocalFree(p); }
        }

        public static void SetPowerPlan(Guid g)
        {
            uint r = PowerSetActiveScheme(IntPtr.Zero, ref g);
            if (r != 0) throw new Win32Exception((int)r);
        }

        public static string PowerPlanName(Guid g)
        {
            uint size = 1024;
            byte[] b = new byte[size];
            if (PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, b, ref size) != 0 || size < 2) return g.ToString();
            return System.Text.Encoding.Unicode.GetString(b, 0, (int)size).TrimEnd('\0');
        }
    }
}
