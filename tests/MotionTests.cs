// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
// Movements in the window: they show what changed, end by themselves, and stay away when they are switched off.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using PCOptimizer;

static partial class Tests
{
    static async Task MotionTests(string shots)
    {
        string file = Path.Combine(dir, "motion.json");
        Engine e = NewEngine();
        List<Tweak> tweaks = new List<Tweak> { Reg("game-mode", "M1", 1, false), Reg("two", "M2", 1, false) };
        System.Threading.ManualResetEventSlim gate = new System.Threading.ManualResetEventSlim(true);
        Func<MainWindow> window = () =>
        {
            MainWindow n = new MainWindow(e, () => { gate.Wait(10000); return Scan.Of(tweaks, e.Journal); }, new Settings(file));
            n.AskPoint = () => false; n.Question = (t, y, no) => true;
            n.LookAtRam = () => new Ram.State { Total = 16L << 30, Free = 8L << 30 };
            Hide(n);
            n.Window.Show();
            return n;
        };
        MainWindow m = window();
        await m.Refresh();
        Func<string, FrameworkElement> named = name => (FrameworkElement)m.Window.FindName(name);
        Func<ContentControl> page = () => (ContentControl)named("Page");
        Func<ToggleButton> choice = () => (ToggleButton)named("Motion");
        // The word, the knob and the state a screen reader hears always agree.
        Func<bool, string, bool> says = (on, word) => { choice().UpdateLayout(); return (string)choice().Tag == word && All<TextBlock>(choice()).Any(t => t.Text == word) && choice().IsChecked == on && (((FrameworkElement)choice().Template.FindName("knob", choice())).HorizontalAlignment == HorizontalAlignment.Right) == on; };
        Func<bool> idle = () => ((StackPanel)named("Nav")).IsEnabled;
        Func<bool> still = () => !All<UIElement>(m.Window).Any(x => x.HasAnimatedProperties || x.RenderTransform is ScaleTransform && x.RenderTransform.HasAnimatedProperties);
        Func<CheckBox> first = () => All<CheckBox>(page()).First(c => c.IsEnabled);
        Func<CheckBox, Border> card = c => { DependencyObject o = c; while (!(o is Border && ((Border)o).CornerRadius.TopLeft == 12)) o = VisualTreeHelper.GetParent(o); return (Border)o; };

        // Colours: what is stronger is hotter, and everything stays easy to read on the brightest place it can be on.
        Func<Color, double> light = c => { Func<byte, double> v = b => { double x = b / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }; return 0.2126 * v(c.R) + 0.7152 * v(c.G) + 0.0722 * v(c.B); };
        Func<Color, Color, double> contrast = (x, y) => (Math.Max(light(x), light(y)) + 0.05) / (Math.Min(light(x), light(y)) + 0.05);
        Level[] levels = { Level.Basic, Level.Advanced, Level.Ultra, Level.Extra };
        string[] places = { "Fps", "Input", "Power", "Network", "Lighter", "Privacy", "Games", "Startup", "guides", "check", "benchmark", "dns", "ram", "cache", "history", "points", "profiles" };
        Check(levels.Select(l => Palette.Of(l)).Distinct().Count() == 4, "colour: every level has its own");
        Check(places.Select(k => Palette.Of(k)).Distinct().Count() == places.Length && Palette.Of("Fps") == Palette.Orchid && Palette.Of("profiles") == Palette.Indigo, "colour: the menu runs from orchid to indigo");
        List<Color> hues = levels.Select(l => Palette.Of(l)).Concat(places.Select(k => Palette.Of(k))).ToList();
        Color[] words = { Palette.Hex("#F2EDFB"), Palette.Hex("#A9A0BC"), Palette.Hex("#6EE7B0"), Palette.Hex("#FFC861"), Palette.Hex("#C99BFF"), Palette.Hex("#FF8FA3"), Palette.Hex("#9C92B4") };
        double worst = hues.Min(h => words.Concat(new[] { h }).Min(w => new[] { Palette.PanelHigh, Palette.PickedHigh, Palette.Mix(Palette.Deep(h), Palette.Ground, MainWindow.Glow / 255.0) }.Min(under => contrast(w, under))));
        Check(worst >= 4.5, "colour: every text reads well on every surface: " + worst.ToString("0.0"));
        worst = hues.Min(h => new[] { h, Palette.Hex("#A9A0BC") }.Min(w => contrast(w, Palette.Mix(Palette.Deep(h), Palette.PanelLow, 0.22))));
        Check(worst >= 4.5, "colour: also on the card of the chosen level: " + worst.ToString("0.0"));
        worst = new[] { "Neon", "NeonOver" }.SelectMany(k => ((LinearGradientBrush)m.Window.FindResource(k)).GradientStops).Min(g => contrast(Colors.White, g.Color));
        Check(worst >= 4.5, "colour: and white on the big button: " + worst.ToString("0.0"));
        GradientStop near = ((RadialGradientBrush)((ScrollViewer)named("Scroll")).Background).GradientStops[0];
        Func<Color> shines = () => Color.FromRgb(near.Color.R, near.Color.G, near.Color.B);
        m.Window.UpdateLayout();
        foreach (RadioButton b in All<RadioButton>(page()).ToList()) Click(b);
        Check(shines() == Palette.Deep(Palette.Lavender), "colour: the light on Home is the one of the chosen level");

        // Off in Windows: the app keeps still until the user says otherwise.
        Check(!Motion.On && says(false, "Off") && new Settings(file).Now.Motion == null, "motion: starts as Windows is set");
        Open(m, "Fps");
        Check(still(), "motion: off means no page fades in");
        Check(shines() == Palette.Deep(Palette.Orchid) && !near.HasAnimatedProperties, "colour: another page has another light, at once when motion is off");
        first().IsChecked = true;
        Check(still(), "motion: off means no tick moves");
        Click(All<Button>(page()).First(b => (string)b.Tag == "more"));
        Check(still(), "motion: off means nothing slides open");

        // A ticked setting stands out as a whole card, with or without motion.
        CheckBox a = first();
        Color picked = ((SolidColorBrush)card(a).BorderBrush).Color;
        Shot(m.Window, Path.Combine(shots, "ui-ticked.png"), 700);
        a.IsChecked = false;
        Check(((SolidColorBrush)card(a).BorderBrush).Color != picked, "look: a ticked card differs from an unticked one");

        // The switch in the menu, remembered for next time.
        choice().IsChecked = !Motion.On;
        Check(Motion.On && says(true, "On") && new Settings(file).Now.Motion == true, "motion: the switch turns it on and is remembered");
        Open(m, "home");
        Check(((UIElement)page().Content).HasAnimatedProperties, "motion: another page fades in");
        Check(near.HasAnimatedProperties, "motion: the light changes over");
        await Until(() => still() && !near.HasAnimatedProperties);
        Check(((UIElement)page().Content).Opacity == 1, "motion: and ends fully visible, with nothing left running");
        Open(m, "home");
        Check(still(), "motion: the same page does not fade again");
        Open(m, "Fps"); await Until(still); m.Window.UpdateLayout();
        first().IsChecked = true;
        Check(!still(), "motion: a tick answers");
        await Until(still);
        Button more = All<Button>(page()).First(b => (string)b.Tag == "more");
        Click(more); if (!All<TextBlock>(page()).Any(t => t.Text == "Usefulness" && t.IsVisible)) Click(more); // it was open
        Check(!still(), "motion: More slides open");
        await Until(still);
        FrameworkElement shown = All<TextBlock>(page()).Single(t => t.Text == "Usefulness" && t.IsVisible);
        Check(shown.ActualHeight > 0 && double.IsPositiveInfinity(((FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(shown))).MaxHeight), "motion: and then has its full height");

        ProgressBar steps = new ProgressBar { Maximum = 10, Value = 2 };
        Motion.Glide(steps, 6);
        Check(steps.HasAnimatedProperties && (double)steps.GetAnimationBaseValue(RangeBase.ValueProperty) == 6, "motion: a bar glides to its next step");
        Motion.Glide(steps, 1);
        await Until(() => !steps.HasAnimatedProperties);
        Check(steps.Value == 1, "motion: and is where it should be, also when it starts over");

        // Applying: the marks come one after the other.
        Open(m, "Fps"); await Until(still);
        foreach (CheckBox c in All<CheckBox>(page()).Where(c => c.IsEnabled).ToList()) c.IsChecked = true;
        Click((Button)named("Apply"));
        await Until(() => idle() && Words(page()).Contains("2 of 2 active"));
        Check(!still(), "motion: the check marks of the result appear one by one");
        await Until(still);
        Check(All<TextBlock>(page()).Where(t => t.Text == "\uE73E").All(t => t.Opacity == 1), "motion: and all of them stay");
        Click((Button)named("Rescan")); await Until(idle);
        m.Window.Close();
        // The bar that waits must not go on out of sight.
        gate.Reset();
        m = window();
        Task scan = m.Refresh();
        m.Window.UpdateLayout();
        ProgressBar bar = All<ProgressBar>(page()).Single();
        Check(bar.IsIndeterminate, "motion: a bar moves while the app scans");
        gate.Set(); await scan;
        Check(!bar.IsIndeterminate, "motion: and stops when the scan is done");
        Check(Motion.On && says(true, "On"), "motion: still on after opening the app again");
        choice().IsChecked = !Motion.On;
        Check(!Motion.On && new Settings(file).Now.Motion == false, "motion: and off again");

        // The search can be emptied with the mouse.
        TextBox search = (TextBox)named("Search");
        Check(named("SearchClear").Visibility == Visibility.Collapsed, "look: no cross in an empty search box");
        search.Text = "mode"; m.Window.UpdateLayout();
        Check(named("SearchClear").Visibility == Visibility.Visible, "look: a cross while something is typed");
        Shot(m.Window, Path.Combine(shots, "ui-search.png"), 700);
        Click((Button)named("SearchClear"));
        Check(search.Text == "" && named("SearchClear").Visibility == Visibility.Collapsed && page().Content != null, "look: the cross empties it");

        // The bottom of the menu has room for the switch in both languages.
        foreach (bool italian in new[] { false, true })
        {
            Txt.Italian = italian; await m.Refresh(); m.Window.UpdateLayout();
            foreach (bool on in new[] { true, false })
            {
                choice().IsChecked = !Motion.On; m.Window.UpdateLayout();
                FrameworkElement word = All<TextBlock>(choice()).Single(t => t.Text == (string)choice().Tag), label = All<TextBlock>(choice()).Single(t => t.Text == (string)choice().Content);
                Check(says(Motion.On, italian ? Motion.On ? "Attive" : "Spente" : Motion.On ? "On" : "Off") && label.TranslatePoint(new Point(label.DesiredSize.Width, 0), choice()).X < word.TranslatePoint(new Point(), choice()).X - 8, "look: the switch says " + choice().Tag + " and has room for it");
                Check(named("Version").DesiredSize.Width + named("Licence").DesiredSize.Width <= 219, "look: version and licence fit in one line");
                FrameworkElement knob = (FrameworkElement)choice().Template.FindName("knob", choice()), track = (FrameworkElement)choice().Template.FindName("track", choice());
                double at = knob.TranslatePoint(new Point(), track).X;
                Check(at >= 0 && at + knob.ActualWidth <= track.ActualWidth && (Motion.On || at < 8), "look: the knob stays inside, also when switched twice at once");
                if (!italian) Shot(m.Window, Path.Combine(shots, Motion.On ? "ui-switch-on.png" : "ui-switch-off.png"), 840);
            }
        }
        Shot(m.Window, Path.Combine(shots, "ui-it-home.png"), 840);
        Txt.Italian = false; Motion.On = false;
        m.Window.Close();
    }
}
