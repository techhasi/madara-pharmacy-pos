using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Madara.Client.Payments
{
    public enum TerminalStatus
    {
        Approved, Declined, TimedOut, Failed,
        /// <summary>There is no device: the cashier enters what the terminal or bank shows.</summary>
        Manual
    }

    public class TerminalResult
    {
        public TerminalStatus Status;
        public string ApprovalCode, CardLast4, CardCompany;
    }

    public class QrRequest { public string Reference, Payload; public long AmountCents; }

    /// <summary>A card terminal (US-43). No vendor SDK is built in yet (OQ-125).</summary>
    public interface IPaymentTerminal
    {
        Task<TerminalResult> Charge(long amountCents, string billRef);
    }

    /// <summary>A LankaQR link to a bank (US-43, OQ-126).</summary>
    public interface ILankaQr
    {
        Task<QrRequest> Request(long amountCents, string billRef);
        Task<TerminalResult> Check(QrRequest request);
    }

    public sealed class ManualTerminal : IPaymentTerminal, ILankaQr
    {
        private static Task<TerminalResult> Manual => Task.FromResult(new TerminalResult { Status = TerminalStatus.Manual });
        public Task<TerminalResult> Charge(long amountCents, string billRef) => Manual;
        public Task<QrRequest> Request(long amountCents, string billRef)
            => Task.FromResult(new QrRequest { Reference = billRef, AmountCents = amountCents });
        public Task<TerminalResult> Check(QrRequest request) => Manual;
    }

    /// <summary>
    /// The devices a counter can be set to (<see cref="TerminalChoice"/>). A driver is added to these lists by name;
    /// an unknown name means Manual. A device that fails or does not answer in time never counts as paid.
    /// </summary>
    public static class PaymentDevices
    {
        public static readonly Dictionary<string, Func<IPaymentTerminal>> CardDrivers = new Dictionary<string, Func<IPaymentTerminal>>();
        public static readonly Dictionary<string, Func<ILankaQr>> QrDrivers = new Dictionary<string, Func<ILankaQr>>();

        public static TimeSpan Timeout = TimeSpan.FromSeconds(90);

        public static IPaymentTerminal Card()
            => CardDrivers.TryGetValue(TerminalChoice.Load().Card, out var make) ? make() : new ManualTerminal();

        public static ILankaQr Qr()
            => QrDrivers.TryGetValue(TerminalChoice.Load().Qr, out var make) ? make() : new ManualTerminal();

        public static async Task<TerminalResult> Guard(Func<Task<TerminalResult>> call)
        {
            try
            {
                var work = call();
                if (await Task.WhenAny(work, Task.Delay(Timeout)) != work) return new TerminalResult { Status = TerminalStatus.TimedOut };
                return await work ?? new TerminalResult { Status = TerminalStatus.Failed };
            }
            // whatever a driver throws, nothing is paid and the cashier can carry on by hand
            catch (Exception) { return new TerminalResult { Status = TerminalStatus.Failed }; }
        }
    }
}
