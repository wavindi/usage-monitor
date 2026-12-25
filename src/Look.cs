// Drawing pieces shared by the widget and its settings window.
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UsageWidget
{
    public static class Look
    {
        public static readonly FontFamily Font = new FontFamily("Bahnschrift, Segoe UI");
        public static readonly Brush Text = Brushes.White, Soft = Solid("#D9FFFFFF");
        public static readonly Brush Black = Solid("#08090D"), Green = Solid("#0B8A43"), Red = Solid("#B8231A"), Gray = Solid("#4A4B57");

        public static Color Rgb(string s) { return (Color)ColorConverter.ConvertFromString(s); }
        public static Brush Solid(string s) { var b = new SolidColorBrush(Rgb(s)); b.Freeze(); return b; }

        public static LinearGradientBrush Fade(double angle, params object[] colorsAndStops)
        {
            var b = new LinearGradientBrush();
            for (int i = 0; i < colorsAndStops.Length; i += 2)
                b.GradientStops.Add(new GradientStop(Rgb((string)colorsAndStops[i]), Convert.ToDouble(colorsAndStops[i + 1])));
            double r = angle * Math.PI / 180;
            b.StartPoint = new Point(0.5 - Math.Cos(r) / 2, 0.5 - Math.Sin(r) / 2);
            b.EndPoint = new Point(0.5 + Math.Cos(r) / 2, 0.5 + Math.Sin(r) / 2);
            return b;
        }

        public static TextBlock Label(double size, FontWeight weight, Brush color)
        {
            return new TextBlock { FontSize = size, FontWeight = weight, Foreground = color, FontFamily = Font };
        }

        public static string Span(TimeSpan t)
        {
            if (t.TotalMinutes < 1) return "<1m";
            if (t.TotalHours < 1) return (int)t.TotalMinutes + "m";
            if (t.TotalDays < 1) return (int)t.TotalHours + "h " + t.Minutes + "m";
            return (int)t.TotalDays + "d " + t.Hours + "h";
        }

        // Glass surface: color, top gloss and bright rim. The caller puts content on top.
        public static Grid Glass(double radius, Brush fill)
        {
            var g = new Grid();
            var corners = new CornerRadius(radius);
            g.Children.Add(new Border { CornerRadius = corners, Background = fill });
            g.Children.Add(new Border { CornerRadius = corners, Background = Fade(90, "#40FFFFFF", 0, "#14FFFFFF", 0.42, "#00FFFFFF", 0.44, "#00FFFFFF", 0.8, "#12FFFFFF", 1) });
            g.Children.Add(new Border { CornerRadius = corners, BorderThickness = new Thickness(1), BorderBrush = Fade(60, "#99FFFFFF", 0, "#22FFFFFF", 0.45, "#18FFFFFF", 0.7, "#66FFFFFF", 1) });
            return g;
        }
    }
}
