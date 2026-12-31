using System.Globalization;
using System.Text.RegularExpressions;

namespace Madara.Shared
{
    /// <summary>Money is integer cents. Text is converted through decimal only, never float or double.</summary>
    public static class Money
    {
        private const long Max = 1_000_000_000_000;

        public static string Format(long cents) => (cents / 100m).ToString("#,##0.00", CultureInfo.InvariantCulture);

        /// <summary>Cost of one unit bought in a pack, rounded half-up to the cent. Both arguments are non-negative.</summary>
        public static long UnitCost(long packCostCents, int packSize) => (packCostCents * 2 + packSize) / (packSize * 2L);

        /// <summary>Accepts "1250", "1,250.50", ".5". Rejects negatives, more than 2 decimals and anything else.</summary>
        public static bool TryParse(string text, out long cents)
        {
            cents = 0;
            text = (text ?? "").Trim();
            // decimal.TryParse takes a comma anywhere, so "12,50" would be read as 1250
            if (text.IndexOf(',') >= 0 && !Regex.IsMatch(text, @"^[1-9][0-9]{0,2}(,[0-9]{3})+(\.[0-9]*)?$")) return false;
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands,
                                  CultureInfo.InvariantCulture, out var value)) return false;
            if (value > Max / 100 || value * 100 != decimal.Truncate(value * 100)) return false;
            cents = (long)(value * 100);
            return true;
        }
    }
}
