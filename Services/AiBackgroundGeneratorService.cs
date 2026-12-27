using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GrouvyaDesktop.Services
{
    public static class AiBackgroundGeneratorService
    {
        private static Brush? _cachedPastelBrush;
        private static double _cachedPastelOpacity = -1;
        private static Brush? _cachedAiBrush;
        private static string _cachedAiKey = "";
        private static int _generationNonce = 1;

        public static Color? LastAiBaseColor { get; private set; }
        public static readonly Color PastelEffectiveBg = Color.FromRgb(255, 224, 214);

        public static void InvalidateCache()
        {
            _cachedAiBrush = null;
            _cachedAiKey = "";
            _cachedPastelBrush = null;
            _generationNonce++;
        }

        public static Brush GetPastelStripesBrush(double opacityFactor)
        {
            if (_cachedPastelBrush != null && Math.Abs(_cachedPastelOpacity - opacityFactor) < 0.01)
                return _cachedPastelBrush;
            _cachedPastelOpacity = opacityFactor;

            var group = new DrawingGroup();
            string[] pastelHexes = { "#FFB3BA", "#FFDFBA", "#FFFFBA", "#BAFFC9", "#BAE1FF", "#E2CFEA", "#FFB3BA" };
            double stripeH = 100.0 / (pastelHexes.Length - 1);

            byte alpha = (byte)Math.Clamp(opacityFactor * 255, 40, 245);
            group.Children.Add(new GeometryDrawing(
                new SolidColorBrush(Color.FromArgb(alpha, 255, 226, 232)),
                null,
                new RectangleGeometry(new Rect(0, 0, 200, 100))));

            for (int i = 0; i < pastelHexes.Length - 1; i++)
            {
                var c1 = (Color)ColorConverter.ConvertFromString(pastelHexes[i]);
                var c2 = (Color)ColorConverter.ConvertFromString(pastelHexes[i + 1]);
                c1.A = alpha;
                c2.A = alpha;

                var grad = new LinearGradientBrush(c1, c2, new Point(0, 0), new Point(1, 0));
                double y = i * stripeH;
                var rect = new RectangleGeometry(new Rect(0, y, 200, stripeH + 2), 6, 6);
                group.Children.Add(new GeometryDrawing(grad, null, rect));
            }

            var shimmer = new LinearGradientBrush(
                Color.FromArgb(30, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255),
                new Point(0, 0), new Point(1, 1));
            group.Children.Add(new GeometryDrawing(shimmer, null, new RectangleGeometry(new Rect(0, 0, 200, 100))));

            var translate = new TranslateTransform(0, 0);
            var animX = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(14))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            Timeline.SetDesiredFrameRate(animX, GpuAccelerationService.TargetFrameRate);
            translate.BeginAnimation(TranslateTransform.XProperty, animX);

            var db = new DrawingBrush(group)
            {
                Viewport = new Rect(0, 0, 1, 1),
                ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                TileMode = TileMode.Tile,
                Stretch = Stretch.Fill,
                RelativeTransform = translate
            };
            GpuAccelerationService.ConfigureBrushCaching(db);

            _cachedPastelBrush = db;
            return db;
        }

        public static Brush GetAiAbstractBrush(string prompt, double opacityFactor)
        {
            string key = $"{prompt}|{_generationNonce}|{opacityFactor:F2}";
            if (_cachedAiBrush != null && _cachedAiKey == key)
                return _cachedAiBrush;

            var rng = new Random(HashCode.Combine(prompt ?? "abstract", _generationNonce, Environment.TickCount));
            string p = (prompt ?? "").ToLowerInvariant();
            byte alpha = (byte)Math.Clamp(opacityFactor * 255, 65, 245);

            // Prompt-guided palette generation + randomness every generation
            bool isPastel = p.Contains("pastel") || p.Contains("soft") || p.Contains("dream");
            bool isWarm = p.Contains("fire") || p.Contains("lava") || p.Contains("sunset") || p.Contains("gold") || p.Contains("red");
            bool isCool = p.Contains("ocean") || p.Contains("ice") || p.Contains("water") || p.Contains("sky") || p.Contains("blue");
            bool isNature = p.Contains("forest") || p.Contains("green") || p.Contains("matrix") || p.Contains("emerald");

            Color baseCol = isPastel
                ? Color.FromArgb(alpha, (byte)rng.Next(230, 250), (byte)rng.Next(215, 240), (byte)rng.Next(230, 250))
                : Color.FromArgb(alpha, (byte)rng.Next(10, 32), (byte)rng.Next(12, 34), (byte)rng.Next(24, 58));
            LastAiBaseColor = Color.FromRgb(baseCol.R, baseCol.G, baseCol.B);

            var palette = new Color[6];
            for (int i = 0; i < palette.Length; i++)
            {
                double hue = isWarm ? rng.Next(0, 65) :
                             isCool ? rng.Next(175, 265) :
                             isNature ? rng.Next(95, 165) :
                             (rng.NextDouble() * 360.0);
                double sat = isPastel ? 0.45 + rng.NextDouble() * 0.25 : 0.72 + rng.NextDouble() * 0.28;
                double val = isPastel ? 0.94 : 0.78 + rng.NextDouble() * 0.22;
                palette[i] = HsvToColor(hue, sat, val, (byte)Math.Clamp(alpha * 0.85, 50, 235));
            }

            var rootGroup = new DrawingGroup();
            rootGroup.Children.Add(new GeometryDrawing(new SolidColorBrush(baseCol), null, new RectangleGeometry(new Rect(0, 0, 200, 100))));

            // Layer 1: Random drifting gradient orbs
            var orbGroup = new DrawingGroup();
            int orbCount = rng.Next(3, 6);
            for (int i = 0; i < orbCount; i++)
            {
                Color c = palette[rng.Next(palette.Length)];
                var orbBrush = new RadialGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B));
                orbGroup.Children.Add(new GeometryDrawing(orbBrush, null,
                    new EllipseGeometry(new Point(rng.Next(10, 190), rng.Next(10, 90)), rng.Next(30, 75), rng.Next(18, 45))));
            }
            var orbTrans = new TranslateTransform();
            var orbAnim = new DoubleAnimation(-15, 15, TimeSpan.FromSeconds(rng.Next(7, 13)))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            Timeline.SetDesiredFrameRate(orbAnim, GpuAccelerationService.TargetFrameRate);
            orbTrans.BeginAnimation(TranslateTransform.XProperty, orbAnim);
            orbGroup.Transform = orbTrans;
            rootGroup.Children.Add(orbGroup);

            // Layer 2: Random moving geometric shapes (triangles, diamonds, hexagons, rings, pills)
            var shapeGroup = new DrawingGroup();
            int shapeCount = rng.Next(6, 13);
            for (int i = 0; i < shapeCount; i++)
            {
                Color c = palette[rng.Next(palette.Length)];
                c.A = (byte)rng.Next(70, 180);
                double cx = rng.Next(10, 190);
                double cy = rng.Next(8, 92);
                double sz = rng.Next(6, 18);
                int kind = rng.Next(4);

                Geometry geo = kind switch
                {
                    0 => CreatePolygonGeometry(cx, cy, sz, 3, rng.NextDouble() * Math.PI),  // Triangle
                    1 => CreatePolygonGeometry(cx, cy, sz, 4, Math.PI / 4),                // Diamond
                    2 => CreatePolygonGeometry(cx, cy, sz, 6, rng.NextDouble() * Math.PI),  // Hexagon
                    _ => new EllipseGeometry(new Point(cx, cy), sz, sz * 0.65)              // Oval / Ring
                };

                if (rng.Next(2) == 0)
                    shapeGroup.Children.Add(new GeometryDrawing(new SolidColorBrush(c), null, geo));
                else
                    shapeGroup.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(c), 1.4), geo));
            }
            var shapeTrans = new TranslateTransform();
            var shapeAnim = new DoubleAnimation(0, 200, TimeSpan.FromSeconds(rng.Next(10, 18)))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            Timeline.SetDesiredFrameRate(shapeAnim, GpuAccelerationService.TargetFrameRate);
            shapeTrans.BeginAnimation(TranslateTransform.XProperty, shapeAnim);
            shapeGroup.Transform = shapeTrans;
            rootGroup.Children.Add(shapeGroup);

            // Layer 3: Random glowing particles & stardust
            var particleGroup = new DrawingGroup();
            int particleCount = rng.Next(18, 34);
            for (int i = 0; i < particleCount; i++)
            {
                Color c = palette[rng.Next(palette.Length)];
                c.A = (byte)rng.Next(130, 255);
                double px = rng.NextDouble() * 200.0;
                double py = rng.NextDouble() * 100.0;
                double r = 1.0 + rng.NextDouble() * 2.8;
                particleGroup.Children.Add(new GeometryDrawing(new SolidColorBrush(c), null, new EllipseGeometry(new Point(px, py), r, r)));
            }
            var partTrans = new TranslateTransform();
            var partAnimX = new DoubleAnimation(0, -200, TimeSpan.FromSeconds(rng.Next(8, 15)))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            var partAnimY = new DoubleAnimation(-6, 6, TimeSpan.FromSeconds(rng.Next(4, 8)))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            Timeline.SetDesiredFrameRate(partAnimX, GpuAccelerationService.TargetFrameRate);
            Timeline.SetDesiredFrameRate(partAnimY, GpuAccelerationService.TargetFrameRate);
            partTrans.BeginAnimation(TranslateTransform.XProperty, partAnimX);
            partTrans.BeginAnimation(TranslateTransform.YProperty, partAnimY);
            particleGroup.Transform = partTrans;
            rootGroup.Children.Add(particleGroup);

            // Layer 4: Random moving wave ribbons / comet streaks
            var ribbonGroup = new DrawingGroup();
            int ribbonCount = rng.Next(2, 5);
            for (int w = 0; w < ribbonCount; w++)
            {
                Color cA = palette[rng.Next(palette.Length)];
                Color cB = palette[rng.Next(palette.Length)];
                var pen = new Pen(new LinearGradientBrush(cA, cB, new Point(0, 0), new Point(1, 0)), 1.5 + rng.NextDouble() * 1.5);
                double y0 = 12 + rng.NextDouble() * 76;
                double amp = rng.Next(10, 28);
                var path = Geometry.Parse($"M 0,{y0:F1} C 65,{y0 - amp:F1} 135,{y0 + amp:F1} 200,{y0:F1}");
                ribbonGroup.Children.Add(new GeometryDrawing(null, pen, path));
            }
            var ribTrans = new TranslateTransform();
            var ribAnim = new DoubleAnimation(0, 200, TimeSpan.FromSeconds(rng.Next(6, 12)))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            Timeline.SetDesiredFrameRate(ribAnim, GpuAccelerationService.TargetFrameRate);
            ribTrans.BeginAnimation(TranslateTransform.XProperty, ribAnim);
            ribbonGroup.Transform = ribTrans;
            rootGroup.Children.Add(ribbonGroup);

            var db = new DrawingBrush(rootGroup)
            {
                Viewport = new Rect(0, 0, 1, 1),
                ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                TileMode = TileMode.Tile,
                Stretch = Stretch.Fill
            };
            GpuAccelerationService.ConfigureBrushCaching(db);

            _cachedAiBrush = db;
            _cachedAiKey = key;
            return db;
        }

        private static Geometry CreatePolygonGeometry(double cx, double cy, double radius, int sides, double angleOffset)
        {
            var fig = new PathFigure { IsClosed = true };
            for (int i = 0; i < sides; i++)
            {
                double a = angleOffset + i * (2.0 * Math.PI / sides);
                var pt = new Point(cx + radius * Math.Cos(a), cy + radius * Math.Sin(a));
                if (i == 0) fig.StartPoint = pt;
                else fig.Segments.Add(new LineSegment(pt, true));
            }
            return new PathGeometry(new[] { fig });
        }

        private static Color HsvToColor(double h, double s, double v, byte a)
        {
            int hi = (int)(h / 60.0) % 6;
            double f = (h / 60.0) - Math.Floor(h / 60.0);
            double p = v * (1 - s);
            double q = v * (1 - f * s);
            double t = v * (1 - (1 - f) * s);
            (double r, double g, double b) = hi switch
            {
                0 => (v, t, p),
                1 => (q, v, p),
                2 => (p, v, t),
                3 => (p, q, v),
                4 => (t, p, v),
                _ => (v, p, q)
            };
            return Color.FromArgb(a, (byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
        }
    }
}
