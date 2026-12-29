using System;
using System.Collections.Generic;

namespace Madara.Shared
{
    /// <summary>
    /// Code 39 barcode (every 1D scanner reads it). Each character is 5 bars and 4 spaces:
    /// the bars come from a 2-of-5 code, and one wide space selects the group of ten.
    /// </summary>
    public static class Code39
    {
        private static readonly string[] Groups = { "UVWXYZ-. *", "1234567890", "ABCDEFGHIJ", "KLMNOPQRST" };
        private static readonly string[] Bars = { "10001", "01001", "11000", "00101", "10100", "01100", "00011", "10010", "01010", "00110" };

        /// <summary>Nine elements, bar first and alternating; true means wide.</summary>
        public static bool[] Pattern(char c)
        {
            for (int group = 0; group < Groups.Length; group++)
            {
                int i = Groups[group].IndexOf(char.ToUpperInvariant(c));
                if (i < 0) continue;
                var wide = new bool[9];
                for (int bar = 0; bar < 5; bar++) wide[bar * 2] = Bars[i][bar] == '1';
                wide[group * 2 + 1] = true;
                return wide;
            }
            throw new ArgumentException("Character cannot be printed as Code 39: " + c);
        }

        /// <summary>Runs of (is bar, width in narrow units) including start/stop characters and gaps.</summary>
        public static IEnumerable<(bool Bar, int Width)> Encode(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('*') >= 0) throw new ArgumentException("text required, without '*'");
            string framed = "*" + text + "*";
            for (int n = 0; n < framed.Length; n++)
            {
                var wide = Pattern(framed[n]);
                for (int i = 0; i < 9; i++) yield return (i % 2 == 0, wide[i] ? 3 : 1);
                if (n < framed.Length - 1) yield return (false, 1);
            }
        }
    }
}
