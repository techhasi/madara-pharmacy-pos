using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Madara.Client
{
    /// <summary>The pharmacy logo: as drawn for the screen, in black on white for printers, and as the window icon.</summary>
    public static class Brand
    {
        public static Image Screen = Load();
        public static Image Print = Monochrome((Bitmap)Screen);

        /// <summary>The heartbeat line alone, black on white, for dosage labels: the name would be unreadably small.</summary>
        public static Image Mark => _mark ?? (_mark = Monochrome(Crop(new Rectangle(85, 60, 335, 245))));

        public static Icon AppIcon
        {
            get
            {
                if (_icon != null) return _icon;
                using (var part = Crop(new Rectangle(83, 12, 340, 340)))        // the heartbeat, squared
                using (var square = Round(part, 32))
                    return _icon = Icon.FromHandle(square.GetHicon());      // one handle for the life of the program
            }
        }

        /// <summary>The logo at a given size with rounded corners, so it sits well on a white card or bar.</summary>
        public static Bitmap Rounded(int size)
        {
            // less of the black margin, centred on the drawing (x 75 to 411) with a tenth of the width free each side
            using (var part = Crop(new Rectangle(33, 38, 420, 420)))
                return Round(part, size);
        }

        private static Bitmap _mark;
        private static Icon _icon;

        /// <summary>A part of the 504 x 504 original.</summary>
        private static Bitmap Crop(Rectangle part)
        {
            var crop = new Bitmap(part.Width, part.Height);
            using (var g = Graphics.FromImage(crop))
                g.DrawImage(Screen, new Rectangle(0, 0, part.Width, part.Height), part, GraphicsUnit.Pixel);
            return crop;
        }

        private static Bitmap Round(Image image, int size)
        {
            var result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var scaled = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(scaled))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(image, 0, 0, size, size);
                }
                using (var g = Graphics.FromImage(result))
                using (var brush = new TextureBrush(scaled, WrapMode.Clamp))
                using (var path = Theme.Round(new Rectangle(0, 0, size, size), Math.Max(2, size / 6)))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.FillPath(brush, path);
                }
            }
            return result;
        }

        private static Bitmap Load()
        {
            using (var stream = typeof(Brand).Assembly.GetManifestResourceStream("Madara.Client.logo.jpg"))
            using (var source = new Bitmap(stream))
                return new Bitmap(source);      // a copy, so the stream can be closed
        }

        /// <summary>
        /// The logo is light on black: whatever is not background prints black, the rest white.
        /// The empty border is cut off and the result is 360 dots, 45 mm on a 203 dpi head.
        /// </summary>
        private static Bitmap Monochrome(Bitmap logo)
        {
            const int threshold = 70, dots = 360;
            bool Ink(Color c) => (c.R * 299 + c.G * 587 + c.B * 114) / 1000 > threshold;

            int left = logo.Width, top = logo.Height, right = 0, bottom = 0;
            for (int y = 0; y < logo.Height; y++)
                for (int x = 0; x < logo.Width; x++)
                    if (Ink(logo.GetPixel(x, y)))
                    {
                        if (x < left) left = x;
                        if (x > right) right = x;
                        if (y < top) top = y;
                        if (y > bottom) bottom = y;
                    }
            var ink = Rectangle.FromLTRB(left, top, right + 1, bottom + 1);

            var result = new Bitmap(dots, dots * ink.Height / ink.Width);
            using (var g = Graphics.FromImage(result))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(logo, new Rectangle(0, 0, result.Width, result.Height), ink, GraphicsUnit.Pixel);
            }
            for (int y = 0; y < result.Height; y++)
                for (int x = 0; x < result.Width; x++)
                    result.SetPixel(x, y, Ink(result.GetPixel(x, y)) ? Color.Black : Color.White);
            return result;
        }
    }
}
