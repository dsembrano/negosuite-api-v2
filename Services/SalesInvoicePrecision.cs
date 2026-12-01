using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using negosuite_api.Models;

namespace negosuite_api.Services
{
    public static class SalesInvoicePrecision
    {
        public static decimal Money(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

        public static async Task Prepare(negosuiteContext db, SalesInvoice invoice, SalesInvoice existing = null)
        {
            var config = await db.Configs.AsNoTracking().SingleOrDefaultAsync(e => e.Id == invoice.UserConfigId);
            if (config?.ARTradeAccountId == null) throw new SalesEwtValidationException("Configure the company's A/R account before saving an invoice.");
            decimal applied = 0;
            if (existing != null)
            {
                if (existing.UserConfigId != invoice.UserConfigId)
                    throw new SalesEwtValidationException("Invoice company cannot be changed.", 409);
                var originals = (await db.JournalEntries.FromSqlInterpolated($"SELECT * FROM journalentry WHERE SalesInvoiceId={existing.Id} AND UserConfigId={existing.UserConfigId} FOR UPDATE")
                    .AsNoTracking().ToArrayAsync()).Where(e => e.AccountId == config.ARTradeAccountId && e.Nature == "D" && e.PaymentToJournalEntryId == null && e.Status == 1).ToArray();
                if (originals.Length > 1) throw new SalesEwtValidationException("Original invoice A/R is ambiguous. Review its journals before editing.");
                if (originals.Length == 1) applied = Money(originals[0].Amount - originals[0].Balance);
                else if (existing.Status == 1) throw new SalesEwtValidationException("Original posted invoice A/R is missing.");
            }
            var lines = invoice.SalesInvoiceDetails.Where(e => e.Deleted != true).ToArray();
            if (lines.Length > 0 && invoice.JournalEntries.Any(e => e.Deleted != true))
            {
                var itemIds = lines.Select(e => e.ItemId).Distinct().ToArray();
                var taxIds = lines.Where(e => e.TaxRateId.HasValue).Select(e => e.TaxRateId.Value).Distinct().ToArray();
                var items = await db.Items.AsNoTracking().Where(e => itemIds.Contains(e.Id) && e.UserConfigId == invoice.UserConfigId).ToDictionaryAsync(e => e.Id);
                var taxes = await db.TaxRates.AsNoTracking().Where(e => taxIds.Contains(e.Id) && e.UserConfigId == invoice.UserConfigId).ToDictionaryAsync(e => e.Id);
                SalesInvoiceCredits.Reconcile(invoice, SalesInvoiceCredits.Calculate(invoice, config, items, taxes));
            }
            Normalize(invoice, config.ARTradeAccountId.Value, applied);
        }

        // Normalize monetary totals only. Unit prices, quantities and line calculation precision remain unchanged.
        public static void Normalize(SalesInvoice invoice, int arAccountId, decimal applied = 0)
        {
            if (!invoice.Amount.HasValue || !invoice.Balance.HasValue)
                throw new SalesEwtValidationException("Invoice amount and balance are required.");
            var amount = Money(invoice.Amount.Value);
            var balance = amount - Money(applied);
            if (balance < 0) throw new SalesEwtValidationException("Payments already applied exceed the new invoice total.");
            if (Money(invoice.Balance.Value) != balance)
                throw new SalesEwtValidationException("Invoice payment balance changed. Reload the invoice before saving.", 409);
            invoice.Amount = amount; invoice.Balance = balance;
            if (invoice.DiscountAmount.HasValue) invoice.DiscountAmount = Money(invoice.DiscountAmount.Value);

            JArray taxes;
            try
            {
                taxes = JArray.Parse(string.IsNullOrWhiteSpace(invoice.Taxes) ? "[]" : invoice.Taxes);
                foreach (var tax in taxes)
                {
                    if (tax["amount"] == null) throw new FormatException();
                    tax["amount"] = Money((decimal)tax["amount"]);
                }
            }
            catch (Exception ex) when (ex is Newtonsoft.Json.JsonException || ex is FormatException || ex is InvalidCastException || ex is ArgumentException)
            { throw new SalesEwtValidationException("Invoice tax totals are invalid. Recalculate the invoice before saving."); }
            invoice.Taxes = taxes.ToString(Newtonsoft.Json.Formatting.None);
            var journals = invoice.JournalEntries.Where(e => e.Deleted != true).ToArray();
            foreach (var entry in journals) { entry.Amount = Money(entry.Amount); entry.Balance = Money(entry.Balance); }
            // Drafts may have incomplete posting setup, but any A/R supplied must agree.
            var ars = journals.Where(e => e.AccountId == arAccountId && e.Nature == "D").ToArray();
            if (ars.Length > 1 || (invoice.Status == 1 && ars.Length != 1))
                throw new SalesEwtValidationException("Invoice requires exactly one debit A/R entry.");
            if (ars.Length == 1 && (ars[0].Amount != amount || ars[0].Balance != balance))
                throw new SalesEwtValidationException("Invoice and A/R totals must agree after rounding. Recalculate before saving.");
            if (invoice.Status != 1) return;
            if (journals.Any(e => e.Nature != "D" && e.Nature != "C") ||
                journals.Sum(e => e.Nature == "D" ? e.Amount : -e.Amount) != 0)
                throw new SalesEwtValidationException("Invoice journals do not balance after rounding to cents. Review sales, discounts and VAT before saving.");
            foreach (var group in taxes.GroupBy(t => (int?)t["taxRate"]?["taxAccountId"]))
            {
                if (!group.Key.HasValue || journals.Where(e => e.AccountId == group.Key && e.Nature == "C").Sum(e => e.Amount) != group.Sum(t => (decimal)t["amount"]))
                    throw new SalesEwtValidationException("Saved VAT totals and output-tax journals must agree after rounding.");
            }
        }
    }
}
