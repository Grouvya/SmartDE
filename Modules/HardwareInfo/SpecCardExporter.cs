using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace HardwareInfoApp
{
    public static class SpecCardExporter
    {
        public static void ExportPng(HardwareSnapshot s, BenchmarkResult bench, bool privacyMode, string outputPath)
        {
            const int w = 1200;
            const int h = 630;

            HardwareHostThemeSnapshot hostTheme = HardwareThemeHost.CurrentTheme;
            bool isLight = hostTheme != null && hostTheme.IsLightTheme;
            bool isClassic = hostTheme != null && hostTheme.IsClassicRetroMode;

            Color bgTop = isClassic
                ? (isLight ? Color.FromArgb(255, 240, 236, 224) : Color.FromArgb(255, 18, 22, 28))
                : (isLight ? Color.FromArgb(255, 244, 247, 252) : Color.FromArgb(255, 11, 18, 32));
            Color bgBot = isClassic
                ? (isLight ? Color.FromArgb(255, 228, 224, 210) : Color.FromArgb(255, 12, 16, 22))
                : (isLight ? Color.FromArgb(255, 228, 236, 248) : Color.FromArgb(255, 22, 18, 42));

            Color primaryText = isLight ? Color.FromArgb(255, 15, 23, 42) : Color.FromArgb(255, 248, 250, 252);
            Color mutedText = isLight ? Color.FromArgb(255, 71, 85, 105) : Color.FromArgb(255, 148, 163, 184);
            Color accentColor = isLight ? Color.FromArgb(255, 2, 132, 199) : Color.FromArgb(255, 96, 205, 255);
            Color greenColor = isLight ? Color.FromArgb(255, 5, 150, 105) : Color.FromArgb(255, 52, 211, 153);
            Color purpleColor = isLight ? Color.FromArgb(255, 124, 58, 237) : Color.FromArgb(255, 167, 139, 250);
            Color amberColor = isLight ? Color.FromArgb(255, 217, 119, 6) : Color.FromArgb(255, 251, 191, 36);
            Color cyanColor = isLight ? Color.FromArgb(255, 8, 145, 178) : Color.FromArgb(255, 34, 211, 238);

            if (hostTheme != null && hostTheme.AccentColor.A > 0)
            {
                System.Windows.Media.Color ac = hostTheme.AccentColor;
                accentColor = Color.FromArgb(255, ac.R, ac.G, ac.B);
            }

            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                using (LinearGradientBrush bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), bgTop, bgBot, 35f))
                {
                    g.FillRectangle(bg, 0, 0, w, h);
                }

                if (!isClassic)
                {
                    using (LinearGradientBrush sheen = new LinearGradientBrush(
                        new Rectangle(0, 0, w, 180),
                        isLight ? Color.FromArgb(80, 255, 255, 255) : Color.FromArgb(30, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255),
                        90f))
                    {
                        g.FillRectangle(sheen, 0, 0, w, 180);
                    }
                }

                using (Font fTitle = new Font("Segoe UI", 34, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fSub = new Font("Segoe UI", 16, FontStyle.Regular, GraphicsUnit.Pixel))
                using (Font fCat = new Font("Segoe UI", 13, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fVal = new Font("Segoe UI", 20, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font fDetail = new Font("Segoe UI", 14, FontStyle.Regular, GraphicsUnit.Pixel))
                using (SolidBrush brPrimary = new SolidBrush(primaryText))
                using (SolidBrush brMuted = new SolidBrush(mutedText))
                using (SolidBrush brAccent = new SolidBrush(accentColor))
                using (SolidBrush brGreen = new SolidBrush(greenColor))
                using (SolidBrush brPurple = new SolidBrush(purpleColor))
                using (SolidBrush brAmber = new SolidBrush(amberColor))
                using (SolidBrush brCyan = new SolidBrush(cyanColor))
                {
                    // Header
                    g.DrawString("Hardware Info — PC Specs", fTitle, brPrimary, 44, 34);
                    string osLine = s.Os.Caption + " " + s.Os.DisplayVersion + "  •  Build " + s.Os.BuildNumber + "  •  " + s.Os.Architecture;
                    g.DrawString(osLine, fSub, brAccent, 46, 80);

                    // 6 Spec Cards (2 columns x 3 rows)
                    string cpuMain = s.Cpu.Name;
                    string cpuSub = string.Format("{0} Cores / {1} Threads  •  Max {2}  •  {3}", s.Cpu.PhysicalCores, s.Cpu.LogicalProcessors, HardwareCollector.FormatClockMhz(s.Cpu.MaxClockMhz), s.Cpu.Socket);

                    string gpuMain = s.Gpus.Count > 0 ? s.Gpus[0].Name : "N/A";
                    string gpuSub = s.Gpus.Count > 0
                        ? string.Format("VRAM: {0}  •  Driver {1}", HardwareCollector.FormatBytes(s.Gpus[0].VramBytes), s.Gpus[0].DriverVersion)
                        : "N/A";

                    string ramMain = HardwareCollector.FormatBytes(s.Memory.TotalBytes) + " RAM";
                    string ramSub = BuildRamSummary(s.Memory);

                    ulong totalDisk = 0;
                    foreach (PhysicalDiskInfo d in s.PhysicalDisks) totalDisk += d.SizeBytes;
                    string diskMain = s.PhysicalDisks.Count + " Drive(s) — " + HardwareCollector.FormatBytes(totalDisk);
                    string diskSub = s.PhysicalDisks.Count > 0
                        ? (s.PhysicalDisks[0].Model + " [" + s.PhysicalDisks[0].DriveKind + "]")
                        : "N/A";

                    string mbMain = (s.Motherboard.BoardManufacturer + " " + s.Motherboard.BoardProduct).Trim();
                    string mbSub = "BIOS " + s.Motherboard.BiosVersion + "  •  " + s.Motherboard.FirmwareType + "  •  Secure Boot: " + s.Motherboard.SecureBoot;

                    string sixthCat = bench != null ? "QUICK BENCHMARK SCORE" : "DISPLAY & SECURITY";
                    string sixthMain = bench != null
                        ? string.Format("Single {0:N0}  •  Multi {1:N0}", bench.SingleCoreScore, bench.MultiCoreScore)
                        : (s.Displays.Count > 0 ? (s.Displays[0].Name + " (" + s.Displays[0].Resolution + ")") : "Windows 11 Ready");
                    string sixthSub = bench != null
                        ? string.Format("Memory Bandwidth: {0:0.0} GB/s  •  {1} Threads", bench.MemoryBandwidthGbSec, bench.LogicalCores)
                        : ("TPM: " + s.Health.TpmStatus + "  •  HAGS: " + s.Health.HagsStatus);

                    DrawCard(g, 44,  128, 544, 134, "PROCESSOR",   cpuMain,   cpuSub,   brAccent, fCat, fVal, fDetail, brPrimary, brMuted, isLight, isClassic);
                    DrawCard(g, 612, 128, 544, 134, "GRAPHICS",    gpuMain,   gpuSub,   brPurple, fCat, fVal, fDetail, brPrimary, brMuted, isLight, isClassic);
                    DrawCard(g, 44,  280, 544, 134, "MEMORY",      ramMain,   ramSub,   brGreen,  fCat, fVal, fDetail, brPrimary, brMuted, isLight, isClassic);
                    DrawCard(g, 612, 280, 544, 134, "STORAGE",     diskMain,  diskSub,  brAmber,  fCat, fVal, fDetail, brPrimary, brMuted, isLight, isClassic);
                    DrawCard(g, 44,  432, 544, 134, "MOTHERBOARD", mbMain,    mbSub,    brCyan,   fCat, fVal, fDetail, brPrimary, brMuted, isLight, isClassic);
                    DrawCard(g, 612, 432, 544, 134, sixthCat,      sixthMain, sixthSub, brAccent, fCat, fVal, fDetail, brPrimary, brMuted, isLight, isClassic);

                    // Footer
                    string footer = "Hardware Info — created with <3 by Grouvya!  •  " + (privacyMode ? "Privacy Mode Protected" : "Full Report") + "  •  " + DateTime.Now.ToString("yyyy-MM-dd");
                    g.DrawString(footer, fDetail, brMuted, 46, 586);
                }

                bmp.Save(outputPath, ImageFormat.Png);
            }
        }

        private static string BuildRamSummary(MemoryInfo mem)
        {
            if (mem == null || mem.Modules.Count == 0)
                return mem != null ? (mem.UsagePercent + "% used") : "N/A";

            MemoryModuleInfo first = mem.Modules[0];
            bool allSameCapacity = true;
            uint maxSpeed = first.SpeedMhz;
            string memType = first.MemoryType;

            for (int i = 1; i < mem.Modules.Count; i++)
            {
                if (mem.Modules[i].CapacityBytes != first.CapacityBytes) allSameCapacity = false;
                if (mem.Modules[i].SpeedMhz > maxSpeed) maxSpeed = mem.Modules[i].SpeedMhz;
                if (string.Equals(memType, "Unknown", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(mem.Modules[i].MemoryType))
                    memType = mem.Modules[i].MemoryType;
            }

            if (allSameCapacity)
            {
                return string.Format("{0}x {1} {2} @ {3} MHz ({4})",
                    mem.Modules.Count,
                    HardwareCollector.FormatBytes(first.CapacityBytes),
                    memType,
                    maxSpeed,
                    first.Manufacturer);
            }

            List<string> sizes = new List<string>(mem.Modules.Count);
            foreach (MemoryModuleInfo mod in mem.Modules)
            {
                sizes.Add(HardwareCollector.FormatBytes(mod.CapacityBytes));
            }
            return string.Format("{0} {1} @ {2} MHz",
                string.Join(" + ", sizes.ToArray()),
                memType,
                maxSpeed);
        }

        private static void DrawCard(Graphics g, int x, int y, int w, int h, string cat, string main, string sub,
            Brush catBrush, Font fCat, Font fVal, Font fDetail, Brush brPrimary, Brush brMuted, bool isLight, bool isClassic)
        {
            Color cardTop = isLight
                ? (isClassic ? Color.FromArgb(255, 255, 253, 247) : Color.FromArgb(235, 255, 255, 255))
                : (isClassic ? Color.FromArgb(255, 28, 34, 44) : Color.FromArgb(190, 32, 44, 64));
            Color cardBot = isLight
                ? (isClassic ? Color.FromArgb(255, 248, 245, 236) : Color.FromArgb(245, 241, 245, 249))
                : (isClassic ? Color.FromArgb(255, 22, 27, 36) : Color.FromArgb(205, 18, 24, 38));
            Color borderColor = isClassic
                ? (isLight ? Color.FromArgb(255, 24, 24, 24) : Color.FromArgb(255, 116, 185, 218))
                : (isLight ? Color.FromArgb(120, 148, 163, 184) : Color.FromArgb(80, 255, 255, 255));

            using (GraphicsPath path = RoundedRect(new Rectangle(x, y, w, h), isClassic ? 8 : 14))
            using (LinearGradientBrush fill = new LinearGradientBrush(new Rectangle(x, y, w, h), cardTop, cardBot, 90f))
            using (Pen border = new Pen(borderColor, isClassic ? 2.0f : 1.2f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }

            RectangleF mainRect = new RectangleF(x + 20, y + 44, w - 40, 34);
            RectangleF subRect = new RectangleF(x + 20, y + 84, w - 40, 32);
            using (StringFormat sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.DrawString(cat, fCat, catBrush, x + 20, y + 18);
                g.DrawString(string.IsNullOrEmpty(main) ? "N/A" : main, fVal, brPrimary, mainRect, sf);
                g.DrawString(string.IsNullOrEmpty(sub) ? "" : sub, fDetail, brMuted, subRect, sf);
            }
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
