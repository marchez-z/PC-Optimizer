// Copyright (C) 2026 marchez-z
// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PCOptimizer
{
    /// Short movements that show what just changed. Each one answers a press, ends within half a second and leaves nothing running.
    public static class Motion
    {
        /// What Windows is set to, until the user chooses in the app.
        internal static Func<bool> Windows = () => SystemParameters.ClientAreaAnimation;
        public static bool On;

        /// From one value to the one the element really has. Afterwards the element is as if nothing had happened.
        static void Run(IAnimatable target, DependencyProperty what, double from, double to, int ms, int wait = 0)
        {
            DoubleAnimationUsingKeyFrames a = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            if (wait > 0) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(wait))));
            a.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(wait + ms)), new CubicEase { EasingMode = EasingMode.EaseOut }));
            // Otherwise a 280 Hz monitor would get 280 frames a second.
            Timeline.SetDesiredFrameRate(a, 60);
            // An animation that has ended still belongs to its element until it is taken away.
            a.Completed += (o, e) => target.BeginAnimation(what, null);
            target.BeginAnimation(what, a);
        }

        /// Another page came on the screen.
        public static void Fade(UIElement e) { if (On && e != null) Run(e, UIElement.OpacityProperty, 0, 1, 130); }

        /// The light behind the page takes the colour of what is on it.
        public static void Shift(GradientStop stop, Color to)
        {
            Color from = stop.Color;
            stop.Color = to;
            if (!On || from == to) return;
            ColorAnimation a = new ColorAnimation(from, to, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop };
            Timeline.SetDesiredFrameRate(a, 60);
            a.Completed += (o, e) => stop.BeginAnimation(GradientStop.ColorProperty, null);
            stop.BeginAnimation(GradientStop.ColorProperty, a);
        }

        /// A bar goes on from where it is instead of jumping.
        public static void Glide(RangeBase bar, double value)
        {
            double from = bar.Value;
            bar.Value = value;
            if (On && from < value) Run(bar, RangeBase.ValueProperty, from, value, 180);
        }

        /// Something below a button opens.
        public static void Reveal(FrameworkElement e)
        {
            if (!On) return;
            e.UpdateLayout();
            if (e.ActualHeight <= 0) return;
            e.ClipToBounds = true;
            Run(e, FrameworkElement.MaxHeightProperty, 0, e.ActualHeight, 160);
            Fade(e);
        }

        /// The check marks of a finished run, one after the other. A long list does not make anybody wait.
        public static void Stamp(IList<FrameworkElement> marks)
        {
            if (!On) return;
            for (int i = 0; i < marks.Count && i < 8; i++)
            {
                Run(marks[i], UIElement.OpacityProperty, 0, 1, 90, i * 40);
                Grow(marks[i], 0.4, true, 170, i * 40);
            }
        }

        /// A level, a menu entry, a check box or a switch was chosen.
        public static void Chosen(ToggleButton b)
        {
            if (!On || b == null || !b.IsVisible || b.Template == null) return;
            FrameworkElement tick = b.Template.FindName("tick", b) as FrameworkElement, bar = b.Template.FindName("bar", b) as FrameworkElement, glow = b.Template.FindName("glow", b) as FrameworkElement, knob = b.Template.FindName("knob", b) as FrameworkElement;
            if (tick != null) Grow(tick, 0.4, true, 130, 0);
            if (bar != null) Grow(bar, 0.2, false, 150, 0);
            if (knob != null)
            {
                TranslateTransform slide = new TranslateTransform();
                knob.RenderTransform = slide;
                Run(slide, TranslateTransform.XProperty, -18, 0, 160);
            }
            if (glow != null) Run(glow, UIElement.OpacityProperty, 0, 1, 180);
        }

        /// Switched off while the knob was still on its way: it must not go on from the other side.
        public static void Rest(ToggleButton b)
        {
            FrameworkElement knob = b.Template == null ? null : b.Template.FindName("knob", b) as FrameworkElement;
            if (knob != null) knob.RenderTransform = Transform.Identity;
        }

        static void Grow(FrameworkElement e, double from, bool wide, int ms, int wait)
        {
            ScaleTransform s = new ScaleTransform(1, 1);
            e.RenderTransformOrigin = new Point(0.5, 0.5);
            e.RenderTransform = s;
            Run(s, ScaleTransform.ScaleYProperty, from, 1, ms, wait);
            if (wide) Run(s, ScaleTransform.ScaleXProperty, from, 1, ms, wait);
        }
    }
}
