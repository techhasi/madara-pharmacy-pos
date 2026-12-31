using System;
using System.IO;
using System.Threading.Tasks;
using Madara.Client;
using Madara.Client.Payments;
using Xunit;

namespace Madara.Tests
{
    /// <summary>A card terminal and LankaQR link that answers as the test says.</summary>
    internal sealed class FakeTerminal : IPaymentTerminal, ILankaQr
    {
        public TerminalStatus Answer = TerminalStatus.Approved;
        public bool Hangs, Throws;
        public TaskCompletionSource<bool> Gate;      // set to keep a charge waiting until the test lets it go
        public int Charges;
        public long LastCents;

        private Task<TerminalResult> Reply()
        {
            if (Throws) throw new IOException("cable out");
            if (Hangs) return new TaskCompletionSource<TerminalResult>().Task;
            return Task.FromResult(new TerminalResult
            {
                Status = Answer, ApprovalCode = Answer == TerminalStatus.Approved ? "AP1234" : null, CardLast4 = "4321", CardCompany = "Visa"
            });
        }

        public async Task<TerminalResult> Charge(long amountCents, string billRef)
        {
            Charges++;
            LastCents = amountCents;
            if (Gate != null) await Gate.Task;
            return await Reply();
        }
        public Task<QrRequest> Request(long amountCents, string billRef)
        {
            Charges++;
            LastCents = amountCents;
            return Task.FromResult(new QrRequest { Reference = "QR-" + billRef, Payload = "000201", AmountCents = amountCents });
        }
        public Task<TerminalResult> Check(QrRequest request) => Reply();
    }

    /// <summary>US-43: the counter's device choice, its fallback, and failures.</summary>
    public sealed class TerminalTests : IDisposable
    {
        private readonly string _file = Path.Combine(Path.GetTempPath(), "madara-tests", Guid.NewGuid().ToString("N") + ".txt");
        private readonly string _before = TerminalChoice.FilePath;
        private readonly TimeSpan _timeout = PaymentDevices.Timeout;
        private readonly FakeTerminal _fake = new FakeTerminal();

        public TerminalTests()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file));
            TerminalChoice.FilePath = _file;
            PaymentDevices.CardDrivers["fake"] = () => _fake;
            PaymentDevices.QrDrivers["fake"] = () => _fake;
        }

        public void Dispose()
        {
            TerminalChoice.FilePath = _before;
            PaymentDevices.Timeout = _timeout;
            PaymentDevices.CardDrivers.Remove("fake");
            PaymentDevices.QrDrivers.Remove("fake");
            File.Delete(_file);
        }

        [Fact] public async Task Manual_is_the_default_and_the_choice_is_per_counter()
        {
            Assert.IsType<ManualTerminal>(PaymentDevices.Card());
            Assert.IsType<ManualTerminal>(PaymentDevices.Qr());
            Assert.Equal(TerminalStatus.Manual, (await PaymentDevices.Card().Charge(100, "SL1")).Status);
            TerminalChoice.Save("fake", "manual");
            Assert.Same(_fake, PaymentDevices.Card());
            Assert.IsType<ManualTerminal>(PaymentDevices.Qr());
            TerminalChoice.Save("a driver that is not there", "fake");
            Assert.IsType<ManualTerminal>(PaymentDevices.Card());
            Assert.Same(_fake, PaymentDevices.Qr());
        }

        [Theory]
        [InlineData(TerminalStatus.Approved)] [InlineData(TerminalStatus.Declined)] [InlineData(TerminalStatus.TimedOut)]
        public async Task The_devices_answer_is_passed_on(TerminalStatus answer)
        {
            _fake.Answer = answer;
            Assert.Equal(answer, (await PaymentDevices.Guard(() => _fake.Charge(100, "SL1"))).Status);
        }

        [Fact] public async Task A_device_that_hangs_or_breaks_never_counts_as_paid()
        {
            PaymentDevices.Timeout = TimeSpan.FromMilliseconds(100);
            _fake.Hangs = true;
            Assert.Equal(TerminalStatus.TimedOut, (await PaymentDevices.Guard(() => _fake.Charge(100, "SL1"))).Status);
            _fake.Hangs = false;
            _fake.Throws = true;
            Assert.Equal(TerminalStatus.Failed, (await PaymentDevices.Guard(() => _fake.Charge(100, "SL1"))).Status);
        }
    }
}
