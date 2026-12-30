using System.Drawing;
using System.Drawing.Drawing2D;

namespace Madara.Client
{
    /// <summary>The pharmacy logo: as drawn for the screen, and in black on white for the thermal roll.</summary>
    public static class Brand
    {
        public static Image Screen = Load();
        public static Image Print = Monochrome((Bitmap)Screen);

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
