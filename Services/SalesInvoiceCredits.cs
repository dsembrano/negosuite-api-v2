using System;
using System.Collections.Generic;
using System.Linq;
using negosuite_api.Models;

namespace negosuite_api.Services
{
    public static class SalesInvoiceCredits
    {
        public sealed class Calculation
        {
            public Dictionary<int, decimal> Amounts { get; } = new();
            public Dictionary<int, decimal> LegacyAmounts { get; } = new();
        }

        // Aggregate unrounded bases by sales account. Allocate only the proven monetary
        // rounding difference, keeping the customer's invoice and VAT totals unchanged.
        public static Calculation Calculate(SalesInvoice invoice, Config config,
            IDictionary<int, Item> items, IDictionary<int, TaxRate> taxes)
        {
            var result = new Calculation();
            var raw = new Dictionary<int, decimal>();
            var vatGroups = new Dictionary<int, decimal>();
            decimal total = 0, discounts = 0;
            foreach (var line in invoice.SalesInvoiceDetails.Where(e => e.Deleted != true))
            {
                if (!items.TryGetValue(line.ItemId, out var item) || !item.SalesAccountId.HasValue)
                    throw new SalesEwtValidationException("Invoice item is missing its sales account.");
                TaxRate tax = null;
                if (line.TaxRateId.HasValue && !taxes.TryGetValue(line.TaxRateId.Value, out tax))
                    throw new SalesEwtValidationException("Invoice VAT code does not belong to this company.");
                var rate = tax?.Rate ?? 0;
                if (rate < 0) throw new SalesEwtValidationException("Invalid sales VAT rate.");
                var basis = invoice.IsTaxExclusive == true ? line.Amount : line.Amount / (1 + rate / 100);
                var discount = line.DiscountAmount ?? 0;
                var exempt = line.TaxExemptAmount ?? 0;
                var vat = line.TaxAmount ?? 0;
                total += basis - discount - exempt + vat;
                discounts += discount;
                var sales = basis - exempt - (config.DiscountAccountId.HasValue ? 0 : discount);
                var legacy = (invoice.IsTaxExclusive == true ? line.Amount : SalesInvoicePrecision.Money(basis))
                    - exempt - (config.DiscountAccountId.HasValue ? 0 : discount);
                var account = item.SalesAccountId.Value;
                raw[account] = raw.GetValueOrDefault(account) + sales;
                result.LegacyAmounts[account] = result.LegacyAmounts.GetValueOrDefault(account) + legacy;
                if (line.TaxRateId.HasValue)
                    vatGroups[line.TaxRateId.Value] = vatGroups.GetValueOrDefault(line.TaxRateId.Value) + vat;
            }
            if (raw.Count == 0) return result;
            var Money = (Func<decimal, decimal>)SalesInvoicePrecision.Money;
            if (Money(total) != Money(invoice.Amount ?? 0) || Money(discounts) != Money(invoice.DiscountAmount ?? 0))
                throw new SalesEwtValidationException("Invoice total or discount differs from the invoice lines. Recalculate before saving.");
            var target = Money(invoice.Amount.Value) - vatGroups.Values.Sum(Money) +
                (config.DiscountAccountId.HasValue ? Money(discounts) : 0);
            foreach (var account in raw.Keys) result.Amounts[account] = Money(raw[account]);
            var remaining = (int)((target - result.Amounts.Values.Sum()) * 100);
            if (Math.Abs(remaining) > raw.Count + vatGroups.Count)
                throw new SalesEwtValidationException("Invoice sales and VAT do not reconcile to monetary rounding.");
            while (remaining != 0)
            {
                var sign = Math.Sign(remaining);
                var account = raw.Keys.OrderByDescending(k => sign * (raw[k] - result.Amounts[k])).ThenBy(k => k).First();
                result.Amounts[account] += sign * .01m;
                remaining -= sign;
            }
            return result;
        }

        public static void Reconcile(SalesInvoice invoice, Calculation calculation)
        {
            foreach (var expected in calculation.Amounts)
            {
                var entries = invoice.JournalEntries.Where(e => e.Deleted != true && e.AccountId == expected.Key && e.Nature == "C").ToArray();
                if (entries.Length != 1)
                    throw new SalesEwtValidationException("Invoice sales posting is missing or ambiguous.");
                var entry = entries[0];
                var current = SalesInvoicePrecision.Money(entry.Amount);
                if (current != expected.Value && current != SalesInvoicePrecision.Money(calculation.LegacyAmounts[expected.Key]))
                    throw new SalesEwtValidationException("Sales journals differ from the invoice lines.");
                var balance = SalesInvoicePrecision.Money(entry.Balance);
                if (current != expected.Value && balance != current && balance != 0)
                    throw new SalesEwtValidationException("Sales journal balance requires review before rounding.");
                entry.Amount = expected.Value;
                if (balance == current) entry.Balance = expected.Value;
            }
        }
    }
}
