// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Windows;
using System.Windows.Media;

namespace PCOptimizer
{
    /// One line of colour, from indigo over the neon purple of the logo to a hot orchid. Where something sits on it means something:
    /// the stronger a level, the hotter; the menu runs from the settings for performance down to the tools.
    /// Green, amber and red stay apart from it: they only ever say how something went.
    public static class Palette
    {
        public static readonly Color Indigo = Hex("#8F9DFF"), Purple = Hex("#C77DFF"), Orchid = Hex("#F58AEB"), Lavender = Hex("#D3BEFF");
        /// Surfaces, darkest first.
        public static readonly Color Ground = Hex("#08060D"), PanelLow = Hex("#110D1A"), PanelHigh = Hex("#19132A"), PickedLow = Hex("#191029"), PickedHigh = Hex("#2A1A4A");

        /// The menu from top to bottom.
        static readonly string[] Order = { "Fps", "Input", "Power", "Network", "Lighter", "Privacy", "Games", "Startup", "guides", "check", "benchmark", "dns", "ram", "cache", "history", "points", "profiles" };

        public static Color Hex(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }

        public static Color Of(Level l) { return l == Level.Basic ? Indigo : l == Level.Advanced ? Purple : l == Level.Ultra ? Orchid : Lavender; }

        public static Color Of(string page)
        {
            int at = Array.IndexOf(Order, page);
            if (at < 0) return Purple;
            double way = 2.0 * at / (Order.Length - 1);
            return way <= 1 ? Mix(Purple, Orchid, way) : Mix(Indigo, Purple, way - 1);
        }

        /// So much of the first colour over the second: 0 is all of the first.
        public static Color Mix(Color second, Color first, double share)
        {
            Func<byte, byte, byte> part = (a, b) => (byte)Math.Round(a + (b - a) * share);
            return Color.FromRgb(part(first.R, second.R), part(first.G, second.G), part(first.B, second.B));
        }

        /// The same colour without the white in it. Text needs the light one; as a glow on black that one turns grey or brown.
        public static Color Deep(Color c)
        {
            int top = Math.Max(c.R, Math.Max(c.G, c.B));
            Func<byte, byte> part = x => (byte)Math.Max(0, top - 2 * (top - x));
            return Color.FromRgb(part(c.R), part(c.G), part(c.B));
        }

        public static Color Clear(Color c, byte alpha) { return Color.FromArgb(alpha, c.R, c.G, c.B); }

        public static Brush Solid(Color c) { Brush b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// From the top left to the bottom right, as if the light of the page fell on it.
        public static Brush Lit(Color high, Color low) { return Line(new Point(0, 0), new Point(0.7, 1), high, low); }

        /// From left to right: progress, and the entry chosen in the menu.
        public static Brush Across(params Color[] colours) { return Line(new Point(0, 0), new Point(1, 0), colours); }

        static Brush Line(Point from, Point to, params Color[] colours)
        {
            LinearGradientBrush b = new LinearGradientBrush { StartPoint = from, EndPoint = to };
            for (int i = 0; i < colours.Length; i++) b.GradientStops.Add(new GradientStop(colours[i], (double)i / (colours.Length - 1)));
            b.Freeze();
            return b;
        }
    }
}
