using System;
using System.Windows;
using System.Windows.Media;

namespace AIRoom.Shell.Controls
{
    /// <summary>
    /// Programmatic cover art for rooms and projects. Real preview.png files are
    /// drawn as-is; everything else becomes a small deterministic room vignette
    /// (window light, floor, furniture silhouette) instead of a letter on a
    /// gradient. The same seed always produces the same scene, so covers do not
    /// change between launches.
    /// </summary>
    public sealed class CoverArt : FrameworkElement
    {
        public static readonly DependencyProperty SeedProperty = DependencyProperty.Register(
            nameof(Seed), typeof(int), typeof(CoverArt),
            new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ImageSourceProperty = DependencyProperty.Register(
            nameof(ImageSource), typeof(ImageSource), typeof(CoverArt),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
            nameof(CornerRadius), typeof(CornerRadius), typeof(CoverArt),
            new FrameworkPropertyMetadata(new CornerRadius(6), FrameworkPropertyMetadataOptions.AffectsRender));

        public int Seed
        {
            get { return (int)GetValue(SeedProperty); }
            set { SetValue(SeedProperty, value); }
        }

        public ImageSource ImageSource
        {
            get { return (ImageSource)GetValue(ImageSourceProperty); }
            set { SetValue(ImageSourceProperty, value); }
        }

        public CornerRadius CornerRadius
        {
            get { return (CornerRadius)GetValue(CornerRadiusProperty); }
            set { SetValue(CornerRadiusProperty, value); }
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w < 4 || h < 4) return;

            dc.PushClip(RoundedRectangle(new Rect(0, 0, w, h), CornerRadius));

            var image = ImageSource;
            if (image != null)
            {
                dc.DrawRectangle(new ImageBrush(image) { Stretch = Stretch.UniformToFill }, null, new Rect(0, 0, w, h));
                dc.Pop();
                return;
            }

            int seed = Seed == 0 ? 1 : Seed;
            var palette = Palette.At(seed);
            int variant = (int)((uint)(seed >> 3) % 3u);

            DrawBackdrop(dc, w, h, palette);

            var window = WindowRect(w, h, variant);
            DrawWindow(dc, window, w, h, palette, variant);
            double floorY = h * (variant == 2 ? 0.73 : 0.70);
            DrawFloor(dc, w, h, floorY, palette);
            DrawBeam(dc, window, w, floorY, palette);

            if (variant == 0) DrawStudio(dc, w, h, floorY, palette);
            else if (variant == 1) DrawLounge(dc, w, h, floorY, palette);
            else DrawBedroom(dc, w, h, floorY, palette);

            DrawDust(dc, w, h, seed, palette);
            DrawVignette(dc, w, h);
            dc.Pop();
        }

        private static Rect WindowRect(double w, double h, int variant)
        {
            if (variant == 0) return new Rect(w * 0.57, h * 0.10, w * 0.31, h * 0.44);
            if (variant == 1) return new Rect(w * 0.10, h * 0.10, w * 0.26, h * 0.42);
            return new Rect(w * 0.58, h * 0.12, w * 0.27, h * 0.38);
        }

        private static void DrawBackdrop(DrawingContext dc, double w, double h, Palette p)
        {
            var background = new LinearGradientBrush(p.Top, p.Bottom, new Point(0, 0), new Point(0, 1));
            dc.DrawRectangle(background, null, new Rect(0, 0, w, h));

            var glow = new RadialGradientBrush
            {
                Center = new Point(0.66, 0.30),
                GradientOrigin = new Point(0.66, 0.30),
                RadiusX = 0.62,
                RadiusY = 0.72
            };
            glow.GradientStops.Add(new GradientStop(Alpha(p.Glow, 90), 0));
            glow.GradientStops.Add(new GradientStop(Alpha(p.Glow, 26), 0.55));
            glow.GradientStops.Add(new GradientStop(Alpha(p.Glow, 0), 1));
            dc.DrawRectangle(glow, null, new Rect(0, 0, w, h));
        }

        private static void DrawWindow(DrawingContext dc, Rect r, double w, double h, Palette p, int variant)
        {
            var light = new LinearGradientBrush(
                Alpha(p.Glow, 150), Alpha(p.Glow, 36), new Point(0, 0), new Point(0, 1));
            if (variant == 2)
            {
                var arch = new RectangleGeometry(r, r.Width / 2, r.Width / 2);
                dc.DrawGeometry(light, null, arch);
                var archPen = new Pen(WithAlpha(p.Ink, 190), Math.Max(1, w * 0.005));
                dc.DrawGeometry(null, archPen, arch);
                dc.DrawLine(new Pen(WithAlpha(p.Ink, 120), Math.Max(1, w * 0.004)),
                    new Point(r.Left + r.Width / 2, r.Top), new Point(r.Left + r.Width / 2, r.Bottom));
            }
            else
            {
                dc.DrawRectangle(light, null, r);
                var frame = new Pen(WithAlpha(p.Ink, 200), Math.Max(1, w * 0.006));
                dc.DrawRectangle(null, frame, r);
                dc.DrawLine(frame, new Point(r.Left + r.Width * 0.5, r.Top),
                    new Point(r.Left + r.Width * 0.5, r.Bottom));
                dc.DrawLine(frame, new Point(r.Left, r.Top + r.Height * 0.46),
                    new Point(r.Right, r.Top + r.Height * 0.46));
            }

            var sill = new Pen(WithAlpha(p.Ink, 150), Math.Max(1, w * 0.008));
            dc.DrawLine(sill, new Point(r.Left - w * 0.01, r.Bottom), new Point(r.Right + w * 0.01, r.Bottom));
        }

        private static void DrawFloor(DrawingContext dc, double w, double h, double floorY, Palette p)
        {
            var floor = new LinearGradientBrush(
                Alpha(p.Floor, 235), Alpha(p.Bottom, 255), new Point(0, 0), new Point(0, 1));
            dc.DrawRectangle(floor, null, new Rect(0, floorY, w, h - floorY));
            dc.DrawLine(new Pen(WithAlpha(p.Glow, 40), 1),
                new Point(0, floorY), new Point(w, floorY));
        }

        private static void DrawBeam(DrawingContext dc, Rect window, double w, double floorY, Palette p)
        {
            var beam = new StreamGeometry();
            using (var ctx = beam.Open())
            {
                ctx.BeginFigure(new Point(window.Left, window.Bottom), true, true);
                ctx.LineTo(new Point(window.Right, window.Bottom), true, false);
                ctx.LineTo(new Point(window.Right + w * 0.18, floorY), true, false);
                ctx.LineTo(new Point(window.Left - w * 0.06, floorY), true, false);
            }
            beam.Freeze();
            dc.DrawGeometry(WithAlpha(p.Glow, 18), null, beam);
        }

        private static void DrawStudio(DrawingContext dc, double w, double h, double floorY, Palette p)
        {
            var ink = WithAlpha(p.Ink, 210);
            var soft = WithAlpha(p.Ink, 150);
            var pen = new Pen(ink, Math.Max(1, w * 0.005));

            // Desk and its legs.
            double deskY = floorY - h * 0.09;
            var desk = new Rect(w * 0.11, deskY, w * 0.36, h * 0.028);
            dc.DrawRoundedRectangle(soft, null, desk, h * 0.01, h * 0.01);
            dc.DrawLine(pen, new Point(desk.Left + w * 0.03, desk.Bottom),
                new Point(desk.Left + w * 0.03, floorY));
            dc.DrawLine(pen, new Point(desk.Right - w * 0.04, desk.Bottom),
                new Point(desk.Right - w * 0.04, floorY));

            // Monitor on the desk.
            var screen = new Rect(w * 0.16, deskY - h * 0.13, w * 0.14, h * 0.10);
            dc.DrawRoundedRectangle(ink, null, screen, h * 0.008, h * 0.008);
            dc.DrawRectangle(WithAlpha(p.Glow, 70), null,
                new Rect(screen.Left + w * 0.008, screen.Top + h * 0.008,
                    screen.Width - w * 0.016, screen.Height - h * 0.016));
            dc.DrawLine(pen, new Point(screen.Left + screen.Width / 2, screen.Bottom),
                new Point(screen.Left + screen.Width / 2, deskY));

            // Task lamp.
            double lampX = w * 0.40;
            dc.DrawLine(pen, new Point(lampX, deskY), new Point(lampX, deskY - h * 0.10));
            dc.DrawLine(pen, new Point(lampX, deskY - h * 0.10), new Point(lampX - w * 0.035, deskY - h * 0.12));
            var shade = new StreamGeometry();
            using (var ctx = shade.Open())
            {
                ctx.BeginFigure(new Point(lampX - w * 0.055, deskY - h * 0.12), true, true);
                ctx.LineTo(new Point(lampX - w * 0.012, deskY - h * 0.12), true, false);
                ctx.LineTo(new Point(lampX - w * 0.028, deskY - h * 0.15), true, false);
                ctx.LineTo(new Point(lampX - w * 0.042, deskY - h * 0.15), true, false);
            }
            shade.Freeze();
            dc.DrawGeometry(ink, null, shade);
            var lampGlow = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5
            };
            lampGlow.GradientStops.Add(new GradientStop(Alpha(p.Glow, 95), 0));
            lampGlow.GradientStops.Add(new GradientStop(Alpha(p.Glow, 0), 1));
            dc.DrawEllipse(lampGlow, null,
                new Point(lampX - w * 0.034, deskY - h * 0.05), w * 0.075, h * 0.055);

            DrawPlant(dc, w * 0.045, floorY, h * 0.19, p);
        }

        private static void DrawLounge(DrawingContext dc, double w, double h, double floorY, Palette p)
        {
            var ink = WithAlpha(p.Ink, 205);
            var soft = WithAlpha(p.Ink, 145);
            var pen = new Pen(ink, Math.Max(1, w * 0.005));

            // Low sofa.
            var seat = new Rect(w * 0.14, floorY - h * 0.075, w * 0.35, h * 0.05);
            var back = new Rect(w * 0.14, floorY - h * 0.155, w * 0.35, h * 0.085);
            dc.DrawRoundedRectangle(soft, null, back, h * 0.025, h * 0.025);
            dc.DrawRoundedRectangle(ink, null, seat, h * 0.02, h * 0.02);
            dc.DrawLine(pen, new Point(seat.Left + w * 0.03, seat.Bottom),
                new Point(seat.Left + w * 0.03, floorY));
            dc.DrawLine(pen, new Point(seat.Right - w * 0.03, seat.Bottom),
                new Point(seat.Right - w * 0.03, floorY));

            // Floor lamp behind the sofa.
            double lampX = w * 0.09;
            dc.DrawLine(pen, new Point(lampX, floorY), new Point(lampX, floorY - h * 0.24));
            var shade = new Rect(lampX - w * 0.035, floorY - h * 0.29, w * 0.07, h * 0.05);
            dc.DrawRoundedRectangle(WithAlpha(p.Glow, 55), null, shade, h * 0.01, h * 0.01);
            dc.DrawRoundedRectangle(null, pen, shade, h * 0.01, h * 0.01);

            // Shelf on the right wall.
            double shelfX = w * 0.63;
            double shelfY = floorY - h * 0.26;
            double shelfW = w * 0.22;
            dc.DrawLine(pen, new Point(shelfX, shelfY), new Point(shelfX + shelfW, shelfY));
            dc.DrawLine(pen, new Point(shelfX, shelfY + h * 0.09), new Point(shelfX + shelfW, shelfY + h * 0.09));
            dc.DrawLine(pen, new Point(shelfX, shelfY + h * 0.18), new Point(shelfX + shelfW, shelfY + h * 0.18));
            for (int i = 0; i < 5; i++)
            {
                double bx = shelfX + w * 0.015 + i * w * 0.032;
                double bh = h * (0.035 + (i % 3) * 0.012);
                dc.DrawRectangle(WithAlpha(p.Glow, (byte)(45 + i * 8)), null,
                    new Rect(bx, shelfY - bh, w * 0.018, bh));
            }

            DrawPlant(dc, w * 0.56, floorY, h * 0.21, p);
        }

        private static void DrawBedroom(DrawingContext dc, double w, double h, double floorY, Palette p)
        {
            var ink = WithAlpha(p.Ink, 205);
            var soft = WithAlpha(p.Ink, 145);
            var pen = new Pen(ink, Math.Max(1, w * 0.005));

            // Bed.
            var mattress = new Rect(w * 0.10, floorY - h * 0.075, w * 0.40, h * 0.055);
            var headboard = new Rect(w * 0.10, floorY - h * 0.20, w * 0.055, h * 0.14);
            dc.DrawRoundedRectangle(soft, null, headboard, h * 0.015, h * 0.015);
            dc.DrawRoundedRectangle(ink, null, mattress, h * 0.02, h * 0.02);
            dc.DrawRoundedRectangle(WithAlpha(p.Glow, 36), null,
                new Rect(mattress.Left + w * 0.03, mattress.Top + h * 0.012,
                    w * 0.10, h * 0.030), h * 0.012, h * 0.012);

            // Side table and a small lamp.
            double tableX = w * 0.53;
            dc.DrawRectangle(soft, null, new Rect(tableX, floorY - h * 0.115, w * 0.11, h * 0.025));
            dc.DrawLine(pen, new Point(tableX + w * 0.012, floorY - h * 0.09),
                new Point(tableX + w * 0.012, floorY));
            dc.DrawLine(pen, new Point(tableX + w * 0.098, floorY - h * 0.09),
                new Point(tableX + w * 0.098, floorY));
            double lampX = tableX + w * 0.055;
            dc.DrawLine(pen, new Point(lampX, floorY - h * 0.115), new Point(lampX, floorY - h * 0.19));
            dc.DrawEllipse(WithAlpha(p.Glow, 70), null,
                new Point(lampX, floorY - h * 0.195), w * 0.028, h * 0.045);

            // A rug under the bed.
            dc.DrawEllipse(WithAlpha(p.Glow, 16), null,
                new Point(w * 0.33, floorY + h * 0.04), w * 0.23, h * 0.04);

            DrawPlant(dc, w * 0.88, floorY, h * 0.18, p);
        }

        private static void DrawPlant(DrawingContext dc, double x, double floorY, double size, Palette p)
        {
            var ink = WithAlpha(p.Ink, 215);
            var pot = new Rect(x, floorY - size * 0.36, size * 0.42, size * 0.36);
            var potGeometry = new StreamGeometry();
            using (var ctx = potGeometry.Open())
            {
                ctx.BeginFigure(new Point(pot.Left, pot.Top), true, true);
                ctx.LineTo(new Point(pot.Right, pot.Top), true, false);
                ctx.LineTo(new Point(pot.Right - size * 0.06, pot.Bottom), true, false);
                ctx.LineTo(new Point(pot.Left + size * 0.06, pot.Bottom), true, false);
            }
            potGeometry.Freeze();
            dc.DrawGeometry(ink, null, potGeometry);

            var stem = new Pen(ink, Math.Max(1, size * 0.03));
            var center = new Point(x + size * 0.21, pot.Top);
            dc.DrawLine(stem, center, new Point(center.X, center.Y - size * 0.40));
            DrawLeaf(dc, center.X - size * 0.02, center.Y - size * 0.28, -34, size * 0.17, size * 0.075, ink);
            DrawLeaf(dc, center.X + size * 0.02, center.Y - size * 0.34, 28, size * 0.19, size * 0.08, ink);
            DrawLeaf(dc, center.X - size * 0.03, center.Y - size * 0.42, -8, size * 0.14, size * 0.065, ink);
        }

        private static void DrawLeaf(DrawingContext dc, double x, double y, double angle,
            double rx, double ry, Brush ink)
        {
            dc.PushTransform(new RotateTransform(angle, x, y));
            dc.DrawEllipse(ink, null, new Point(x, y), rx, ry);
            dc.Pop();
        }

        private static void DrawDust(DrawingContext dc, double w, double h, int seed, Palette p)
        {
            uint state = (uint)seed * 2654435761u + 1013904223u;
            var brush = WithAlpha(p.Glow, 70);
            for (int i = 0; i < 16; i++)
            {
                state = state * 1664525u + 1013904223u;
                double x = (state >> 8) % 1000 / 1000.0 * w;
                state = state * 1664525u + 1013904223u;
                double y = (state >> 8) % 1000 / 1000.0 * h;
                double r = 0.5 + (state >> 20) % 100 / 100.0 * 1.1;
                dc.DrawEllipse(brush, null, new Point(x, y), r, r);
            }
        }

        private static void DrawVignette(DrawingContext dc, double w, double h)
        {
            var brush = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.46),
                GradientOrigin = new Point(0.5, 0.46),
                RadiusX = 0.78,
                RadiusY = 0.92
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.45));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(120, 0, 0, 0), 1));
            dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
        }

        private static Geometry RoundedRectangle(Rect r, CornerRadius corner)
        {
            double tl = Math.Max(0, corner.TopLeft);
            double tr = Math.Max(0, corner.TopRight);
            double br = Math.Max(0, corner.BottomRight);
            double bl = Math.Max(0, corner.BottomLeft);
            double max = Math.Min(r.Width, r.Height) / 2;
            tl = Math.Min(tl, max);
            tr = Math.Min(tr, max);
            br = Math.Min(br, max);
            bl = Math.Min(bl, max);

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(r.Left + tl, r.Top), true, true);
                ctx.LineTo(new Point(r.Right - tr, r.Top), true, false);
                if (tr > 0) ctx.ArcTo(new Point(r.Right, r.Top + tr), new Size(tr, tr), 0, false,
                    SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(r.Right, r.Bottom - br), true, false);
                if (br > 0) ctx.ArcTo(new Point(r.Right - br, r.Bottom), new Size(br, br), 0, false,
                    SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(r.Left + bl, r.Bottom), true, false);
                if (bl > 0) ctx.ArcTo(new Point(r.Left, r.Bottom - bl), new Size(bl, bl), 0, false,
                    SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(r.Left, r.Top + tl), true, false);
                if (tl > 0) ctx.ArcTo(new Point(r.Left + tl, r.Top), new Size(tl, tl), 0, false,
                    SweepDirection.Clockwise, true, false);
            }
            geometry.Freeze();
            return geometry;
        }

        private static Color Alpha(Color color, byte alpha)
        {
            return Color.FromArgb(alpha, color.R, color.G, color.B);
        }

        private static Brush WithAlpha(Color color, byte alpha)
        {
            var brush = new SolidColorBrush(Alpha(color, alpha));
            brush.Freeze();
            return brush;
        }

        private struct Palette
        {
            public Color Top;
            public Color Bottom;
            public Color Glow;
            public Color Floor;
            public Color Ink;

            public static Palette At(int seed)
            {
                switch ((int)((uint)seed % 6u))
                {
                    case 0: return Make("#2C211E", "#130E0C", "#D99476", "#0B0807", "#060404"); // terracotta dusk
                    case 1: return Make("#1B2431", "#0C0F14", "#7FA7D9", "#080A0D", "#040507"); // blue night
                    case 2: return Make("#182A2A", "#0A1010", "#7FC6B8", "#070C0C", "#030606"); // teal
                    case 3: return Make("#251C2E", "#0E0A12", "#B08BD8", "#0A070D", "#050308"); // violet
                    case 4: return Make("#1D261C", "#0B0F0A", "#9BC08A", "#080B07", "#040603"); // forest
                    default: return Make("#24242A", "#0E0E11", "#C9C4BA", "#0A0A0C", "#050506"); // neutral
                }
            }

            private static Palette Make(string top, string bottom, string glow, string floor, string ink)
            {
                return new Palette
                {
                    Top = Parse(top),
                    Bottom = Parse(bottom),
                    Glow = Parse(glow),
                    Floor = Parse(floor),
                    Ink = Parse(ink)
                };
            }

            private static Color Parse(string hex)
            {
                return (Color)ColorConverter.ConvertFromString(hex);
            }
        }
    }
}
