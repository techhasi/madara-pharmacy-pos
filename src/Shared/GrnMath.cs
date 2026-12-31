using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Madara.Shared
{
    /// <summary>What one goods received line comes to, in cents.</summary>
    public sealed class GrnAmount
    {
        public int PaidUnits;
        public long Amount, Discount, UnitCost;
        public long Net => Amount - Discount;
    }

    /// <summary>
    /// The money on a goods received note, used by the screen and by the service. Lines with the same line_no are the
    /// batches of one priced invoice line: the line is rounded once and the cents are shared out, so it matches the paper.
    /// Pack lines: packs x pack cost, loose units pro rata, half-up. Line discount: that % of the amount, half-up.
    /// Pack lines must have PackSize set.
    /// </summary>
    public static class GrnMath
    {
        public static List<GrnAmount> Lines(IReadOnlyList<GrnLineRequest> lines)
        {
            var result = lines.Select(_ => new GrnAmount()).ToList();
            foreach (var group in Enumerable.Range(0, lines.Count)
                                            .GroupBy(i => lines[i].LineNo.HasValue ? "n" + lines[i].LineNo : "i" + i))
            {
                var first = lines[group.First()];
                bool packs = first.Packs.HasValue;
                int size = packs ? Math.Max(1, first.PackSize ?? 1) : 1;
                long units = 0, amount = 0, discount = 0;
                foreach (int i in group)
                {
                    var l = lines[i];
                    var a = result[i];
                    a.PaidUnits = packs ? checked((int)((long)l.Packs.Value * size + (l.LooseQty ?? 0))) : l.ReceivedQty;
                    units += a.PaidUnits;
                    long upTo = packs ? Money.UnitCost(checked(units * (first.PackCostCents ?? 0)), size) : amount + l.ReceivedQty * l.UnitCostCents;
                    long off = (long)Math.Round(upTo * (decimal)first.DiscountBps / 10000m, 0, MidpointRounding.AwayFromZero);
                    a.Amount = upTo - amount;
                    a.Discount = off - discount;
                    amount = upTo;
                    discount = off;
                }
                long price = packs ? Money.UnitCost(first.PackCostCents ?? 0, size) : first.UnitCostCents;
                long unitCost = UnitCost(amount - discount, units, price);
                foreach (int i in group) result[i].UnitCost = unitCost;
            }
            return result;
        }

        /// <summary>
        /// Cost of one unit: the discounted line amount over the units paid for, half-up (open question OQ-70: discounts and
        /// unit cost). Free units do not divide it. A line with nothing paid for keeps the price entered. The invoice-level
        /// discount is not spread over the lines.
        /// </summary>
        public static long UnitCost(long netCents, long paidUnits, long enteredPrice)
            => paidUnits > 0 ? (netCents * 2 + paidUnits) / (paidUnits * 2) : enteredPrice;

        /// <summary>
        /// Retail of one unit from the printed price (MRP): the price itself when printed per unit, otherwise the pack
        /// price over the units in the pack, cut down to the cent as staff write it.
        /// </summary>
        public static long RetailUnit(long mrp, int packSize, bool perUnit) => perUnit ? mrp : mrp / Math.Max(1, packSize);

        /// <summary>
        /// What the customer saved, in cents: the amount under the printed price of one unit on every line that has one,
        /// plus the bill discount. A line sold at or above the printed price saves nothing and takes nothing away.
        /// </summary>
        public static long Saved(IEnumerable<(long? Mrp, long Price, int Qty)> lines, long discountCents)
            => discountCents + lines.Sum(l => l.Mrp > l.Price ? checked((l.Mrp.Value - l.Price) * l.Qty) : 0);

        /// <summary>
        /// Null when the lines agree with the invoice to the cent, otherwise what differs. A figure not given is not checked.
        /// VAT is added on top of gross less discount to make the net (OQ-79); it changes no unit cost (OQ-80).
        /// </summary>
        public static string Mismatch(IReadOnlyList<GrnAmount> lines, long extraDiscount, long? gross, long? discount, long? net,
                                      long vat = 0)
        {
            long ourGross = lines.Sum(l => l.Amount), ourDiscount = lines.Sum(l => l.Discount) + extraDiscount;
            var differences = new List<string>();
            void Check(string name, long? paper, long ours)
            {
                if (paper == null || paper == ours) return;
                differences.Add(string.Format(CultureInfo.InvariantCulture, "{0}: invoice Rs {1}, lines Rs {2}, difference Rs {3}",
                    name, Money.Format(paper.Value), Money.Format(ours), Money.Format(Math.Abs(paper.Value - ours))));
            }
            Check("Gross", gross, ourGross);
            Check("Discount", discount, ourDiscount);
            Check("Net", net, ourGross - ourDiscount + vat);
            return differences.Count == 0 ? null : string.Join(". ", differences) + ".";
        }
    }
}
