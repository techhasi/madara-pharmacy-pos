using System;
using System.IO;

namespace Madara.Client
{
    /// <summary>Which printer this counter prints receipts on. Kept on the PC, not in the shop settings.</summary>
    public static class PrinterChoice
    {
        /// <summary>Replaced in tests.</summary>
        internal static string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MadaraPOS", "printer.txt");

        /// <summary>The printer's name, or "" for the Windows default.</summary>
        public static string Load()
        {
            try { return File.ReadAllText(FilePath).Trim(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return ""; }
        }

        public static void Save(string printer)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, printer);
        }
    }

    /// <summary>Which card terminal and LankaQR link this counter has: "manual" (the default) or a driver's name.</summary>
    public static class TerminalChoice
    {
        /// <summary>Replaced in tests.</summary>
        internal static string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MadaraPOS", "devices.txt");

        public static (string Card, string Qr) Load()
        {
            try
            {
                var lines = File.ReadAllLines(FilePath);
                string At(int i) => lines.Length > i && lines[i].Trim() != "" ? lines[i].Trim() : "manual";
                return (At(0), At(1));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return ("manual", "manual"); }
        }

        public static void Save(string card, string qr)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllLines(FilePath, new[] { card, qr });
        }
    }
}
