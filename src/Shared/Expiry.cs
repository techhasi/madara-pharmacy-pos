using System;
using System.Globalization;

namespace Madara.Shared
{
    /// <summary>Expiry dates as the packs and invoices print them.</summary>
    public static class Expiry
    {
        /// <summary>
        /// Accepts MM/YY, MM/YYYY, dd/MM/yyyy and yyyy-MM-dd. A month on its own means the last day of that month
        /// (open question OQ-72).
        /// </summary>
        public static bool TryParse(string text, out DateTime date)
        {
            text = (text ?? "").Trim();
            if (DateTime.TryParseExact(text, new[] { "yyyy-MM-dd", "d/M/yyyy" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                return true;
            var parts = text.Split('/');
            if (parts.Length != 2 || (parts[1].Length != 2 && parts[1].Length != 4) ||
                !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int month) || month < 1 || month > 12 ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int year))
                return false;
            if (parts[1].Length == 2) year += 2000;
            if (year < 2000 || year > 2199) return false;
            date = new DateTime(year, month, DateTime.DaysInMonth(year, month));
            return true;
        }
    }
}
