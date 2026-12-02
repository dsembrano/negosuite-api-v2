using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Newtonsoft.Json.Linq;
using negosuite_api.Models;

namespace negosuite_api.Services
{
    public partial class ArPrecisionCleanup
    {
        readonly negosuiteContext db; readonly HttpContext http;
        public ArPrecisionCleanup(negosuiteContext db, HttpContext http) { this.db = db; this.http = http; }
        static decimal Round(decimal n) => decimal.Round(n, 2, MidpointRounding.AwayFromZero);
        static string Hash(object value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
        static void Require(bool ok, string message, int status = 400) { if (!ok) throw new SalesEwtValidationException(message, status); }
        public async Task<User> Authorize(int company)
        {
            var actor = await SalesEwtAccess.Authorize(db, http, company);
            Require(actor != null, "Administrator access in the active company is required.", 403); return actor;
        }
        public async Task<object> Preview(ArPrecisionFilter filter)
        {
            await Authorize(filter.UserConfigId);
            Require(filter.From != default && filter.To != default && filter.To >= filter.From && (filter.To - filter.From).TotalDays <= 3660, "Choose an invoice date range of at most ten years.");
            var config = await db.Configs.AsNoTracking().SingleAsync(e => e.Id == filter.UserConfigId);
            Require(config.ARTradeAccountId.HasValue, "Configure the company's A/R account first.");
            var end = filter.To.Date.AddDays(1);
            var query = db.SalesInvoices.AsNoTracking().Where(e => e.UserConfigId == filter.UserConfigId && e.Status == 1 && e.InvoiceDate >= filter.From.Date && e.InvoiceDate < end);
            if (!string.IsNullOrWhiteSpace(filter.InvoiceNo)) query = query.Where(e => e.InvoiceNo.Contains(filter.InvoiceNo));
            if (!string.IsNullOrWhiteSpace(filter.Customer)) query = query.Where(e => e.Customer.UserConfigId == filter.UserConfigId && e.Customer.Name.Contains(filter.Customer));
            var ids = await query.Where(e => (e.Balance != 0 && e.Balance > -.015m && e.Balance < .015m) || db.JournalEntries.Any(j => j.UserConfigId == filter.UserConfigId && j.SalesInvoiceId == e.Id && j.AccountId == config.ARTradeAccountId && j.Status == 1 && j.Nature == "D" && j.Balance != 0 && j.Balance > -.015m && j.Balance < .015m))
                .OrderBy(e => e.InvoiceDate).ThenBy(e => e.Id).Select(e => e.Id).Take(201).ToArrayAsync();
            var rows = new List<ArPrecisionPreview>(); var triggers = await ReviewTriggers();
            foreach (var id in ids.Take(200)) rows.Add(await Evaluate(id, config, triggers, false));
            return new { UserConfigId = config.Id, CompanyName = config.CompanyName, Rows = rows, Truncated = ids.Length > 200 };
        }
        async Task<ArPrecisionPreview> Evaluate(int id, Config config, TriggerReview triggers, bool locked)
        {
            var invoice = locked
                ? (await db.SalesInvoices.FromSqlInterpolated($"SELECT * FROM salesinvoice WHERE Id={id} AND UserConfigId={config.Id} FOR UPDATE").ToArrayAsync()).SingleOrDefault()
                : await db.SalesInvoices.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id && e.UserConfigId == config.Id);
            var result = new ArPrecisionPreview { InvoiceId = id, Reason = "Invoice not found in this company." };
            if (invoice == null) return result;
            result.InvoiceNo = invoice.InvoiceNo; result.InvoiceDate = invoice.InvoiceDate;
            result.Customer = await db.Customers.Where(e => e.Id == invoice.CustomerId && e.UserConfigId == config.Id).Select(e => e.Name).SingleOrDefaultAsync();
            result.InvoiceAmountBefore = invoice.Amount; result.InvoiceBalanceBefore = invoice.Balance; result.TaxesBefore = invoice.Taxes;
            var journals = locked
                ? await db.JournalEntries.FromSqlInterpolated($"SELECT * FROM journalentry WHERE SalesInvoiceId={id} AND UserConfigId={config.Id} FOR UPDATE").ToArrayAsync()
                : await db.JournalEntries.AsNoTracking().Where(e => e.SalesInvoiceId == id && e.UserConfigId == config.Id).ToArrayAsync();
            var active = journals.Where(e => e.Status == 1).OrderBy(e => e.Id).ToArray();
            var ars = active.Where(e => e.AccountId == config.ARTradeAccountId && e.Nature == "D" && e.PaymentToJournalEntryId == null).ToArray();
            ArPrecisionPreview Skip(string reason) { result.Reason = reason; return result; }
            if (invoice.Status != 1 || invoice.Amount == null || invoice.Balance == null || result.Customer == null) return Skip("Invoice is not a valid posted invoice.");
            if (ars.Length != 1) return Skip("Original A/R entry is missing or ambiguous.");
            var ar = ars[0];
            var apps = locked
                ? await db.JournalEntries.FromSqlInterpolated($"SELECT * FROM journalentry WHERE PaymentToJournalEntryId={ar.Id} AND UserConfigId={config.Id} FOR UPDATE").ToArrayAsync()
                : await db.JournalEntries.AsNoTracking().Where(e => e.PaymentToJournalEntryId == ar.Id && e.UserConfigId == config.Id).ToArrayAsync();
            var taxAccounts = await db.TaxRates.Where(e => e.UserConfigId == config.Id && (e.ApplyToSalesOrPurchase == "S" || e.ApplyToSalesOrPurchase == "SP") && e.TaxAccountId != null).Select(e => e.TaxAccountId.Value).Distinct().OrderBy(e => e).ToArrayAsync();
            var vat = active.Where(e => taxAccounts.Contains(e.AccountId) && e.Nature == "C").ToArray();
            var changed = new[] { ar }.Concat(vat).Distinct().ToArray();
            var accountIds = active.Select(e => e.AccountId).Distinct().ToArray();
            var accounts = await db.Accounts.AsNoTracking().Where(e => accountIds.Contains(e.Id) && e.UserConfigId == config.Id).OrderBy(e => e.Id).Select(e => e.Id).ToArrayAsync();
            var cached = await db.AccountTotals.AnyAsync(e => accountIds.Contains(e.AccountId));
            var ewt = invoice.HasEwtData || await db.SalesEwtAllocations.AnyAsync(e => e.SalesInvoiceId == id && e.UserConfigId == config.Id);
            var receiptIds = apps.Where(e => e.SalesInvoicePaymentId.HasValue).Select(e => e.SalesInvoicePaymentId.Value).ToArray();
            var receipts = await db.SalesInvoicePayments.AsNoTracking().Where(e => receiptIds.Contains(e.Id) && e.UserConfigId == config.Id).OrderBy(e => e.Id).Select(e => new { e.Id, e.Status, e.CustomerId, e.LastUpdatedDate }).ToArrayAsync();
            var gjIds = apps.Where(e => e.GeneralJournalId.HasValue).Select(e => e.GeneralJournalId.Value).ToArray();
            var gjs = await db.GeneralJournals.AsNoTracking().Where(e => gjIds.Contains(e.Id) && e.UserConfigId == config.Id).OrderBy(e => e.Id).Select(e => new { e.Id, e.Status, e.LastUpdatedDate }).ToArrayAsync();
            var foreignLinks = await db.JournalEntries.AnyAsync(e => e.UserConfigId != config.Id && (e.SalesInvoiceId == id || e.PaymentToJournalEntryId == ar.Id));
            var protection = await InvoiceProtection(id, config.Id, triggers);
            result.Fingerprint = Hash(new { CompanyId = config.Id, config.ARTradeAccountId, invoice.Id, invoice.InvoiceNo, invoice.InvoiceDate, invoice.Status, invoice.Amount, invoice.Balance, invoice.Taxes, invoice.LastUpdatedDate, invoice.CustomerId, foreignLinks,
                Journals = journals.OrderBy(e => e.Id).Select(e => new { e.Id, e.AccountId, e.CustomerId, e.Source, e.Nature, e.Amount, e.Balance, e.Status, e.PaymentToJournalEntryId, e.LastUpdatedDate }),
                Applications = apps.OrderBy(e => e.Id).Select(e => new { e.Id, e.AccountId, e.CustomerId, e.Nature, e.Amount, e.Balance, e.Status, e.Source, e.SalesInvoicePaymentId, e.GeneralJournalId, e.LastUpdatedDate }), taxAccounts, accounts, cached, ewt, triggers, protection, receipts, gjs });
            if (triggers.BlockReason != null) return Skip(triggers.BlockReason);
            if (protection != null) return Skip(protection);
            if (foreignLinks) return Skip("Cross-company journal links require review.");
            if (cached) return Skip("Stored account totals exist for affected accounts; reconcile the cache before cleanup.");
            if (ewt) return Skip("Invoice has EWT data or settlement history; precision cleanup is deferred for this invoice.");
            if (accounts.Length != accountIds.Length || ar.CustomerId != invoice.CustomerId || active.Any(e => e.Source != "SI" || (e.Nature != "D" && e.Nature != "C"))) return Skip("Invoice journal ownership or structure is inconsistent.");
            if (active.Sum(e => e.Nature == "D" ? e.Amount : -e.Amount) != 0) return Skip("Original invoice journals do not balance exactly.");
            foreach (var app in apps.Where(e => e.Status == 1))
            {
                if (app.AccountId != ar.AccountId || app.CustomerId != invoice.CustomerId || (app.Nature != "D" && app.Nature != "C") || app.Amount != Round(app.Amount)) return Skip("Payment applications are inconsistent or contain sub-cent amounts.");
                if (app.Source == "PR" && receipts.Any(e => e.Id == app.SalesInvoicePaymentId && e.Status == 1 && e.CustomerId == invoice.CustomerId)) continue;
                if (app.Source == "GJ" && gjs.Any(e => e.Id == app.GeneralJournalId && e.Status == 1)) continue;
                return Skip("An application has an invalid or unsupported posted parent.");
            }
            var applied = apps.Where(e => e.Status == 1).Sum(e => e.Nature == "C" ? e.Amount : -e.Amount);
            if (ar.Amount - applied != ar.Balance || Round(invoice.Balance.Value) != Round(ar.Balance)) return Skip("Stored balances do not reconcile to payment applications.");
            var newBalance = Round(ar.Amount) - applied;
            if (newBalance != 0 || Round(invoice.Balance.Value) != 0) return Skip("A genuine cent-level balance remains; no write-off is performed.");
            if (Round(invoice.Amount.Value) != Round(ar.Amount)) return Skip("Invoice and A/R amounts disagree at cents.");
            result.Journals = changed.Select(e => new ArPrecisionJournalChange { JournalEntryId = e.Id, AccountId = e.AccountId, Nature = e.Nature, AmountBefore = e.Amount, AmountAfter = Round(e.Amount), BalanceBefore = e.Balance, BalanceAfter = e.Id == ar.Id ? newBalance : Round(e.Balance) }).ToArray();
            if (active.Sum(e => { var change = result.Journals.SingleOrDefault(c => c.JournalEntryId == e.Id); var amount = change?.AmountAfter ?? e.Amount; return e.Nature == "D" ? amount : -amount; }) != 0) return Skip("Rounding A/R and output tax would leave the invoice journal unbalanced.");
            result.TaxesAfter = invoice.Taxes;
            if (vat.Length > 0)
            {
                try
                {
                    var taxes = JArray.Parse(invoice.Taxes ?? "[]");
                    foreach (var group in vat.GroupBy(e => e.AccountId))
                    {
                        var items = taxes.Where(t => (int?)t["taxRate"]?["taxAccountId"] == group.Key).ToArray();
                        if (items.Length == 0 || items.Any(t => t["amount"] == null) || items.Sum(t => (decimal)t["amount"]) != group.Sum(e => e.Amount)) return Skip("Saved tax breakdown does not match the output-tax journals.");
                        foreach (var item in items) item["amount"] = Round((decimal)item["amount"]);
                        if (items.Sum(t => (decimal)t["amount"]) != group.Sum(e => Round(e.Amount))) return Skip("Tax breakdown and journal rounding differ.");
                    }
                    result.TaxesAfter = taxes.ToString(Newtonsoft.Json.Formatting.None);
                }
                catch (Exception ex) when (ex is Newtonsoft.Json.JsonException || ex is InvalidCastException || ex is FormatException) { return Skip("Saved tax breakdown is invalid."); }
            }
            result.InvoiceAmountAfter = Round(invoice.Amount.Value); result.InvoiceBalanceAfter = newBalance;
            if (result.Journals.All(e => e.AmountBefore == e.AmountAfter && e.BalanceBefore == e.BalanceAfter) && invoice.Amount == result.InvoiceAmountAfter && invoice.Balance == newBalance) return Skip("Already at the required precision; no correction needed.");
            result.Eligible = true; result.Reason = "Eligible: balanced precision correction; payment applications fully settle the rounded A/R.";
            return result;
        }
        public async Task<ArPrecisionBatch> Apply(ArPrecisionApply request)
        {
            var actor = await Authorize(request.UserConfigId);
            Require(request.Confirmation == "APPLY SELECTED CORRECTIONS", "Confirm the selected historical corrections explicitly.");
            Require(request.Selections != null && request.Selections.Length > 0 && request.Selections.Length <= 100 && request.Selections.Select(e => e.InvoiceId).Distinct().Count() == request.Selections.Length && !string.IsNullOrWhiteSpace(request.RequestKey), "Select 1â€“100 distinct previewed invoices and supply a request key.");
            var hash = Hash(request);
            using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var config = (await db.Configs.FromSqlInterpolated($"SELECT * FROM config WHERE Id={request.UserConfigId} FOR UPDATE").ToArrayAsync()).Single();
            var prior = await db.ArPrecisionBatches.AsNoTracking().SingleOrDefaultAsync(e => e.UserConfigId == config.Id && e.RequestKey == request.RequestKey);
            if (prior != null) { Require(prior.RequestHash == hash, "This request key was used for a different selection.", 409); return prior; }
            var outcomes = new List<object>(); var triggers = await ReviewTriggers();
            foreach (var selection in request.Selections.OrderBy(e => e.InvoiceId))
            {
                var row = await Evaluate(selection.InvoiceId, config, triggers, true);
                if (!row.Eligible || row.Fingerprint != selection.Fingerprint) { outcomes.Add(new { Status = "Skipped", Reason = row.Fingerprint != selection.Fingerprint ? "Changed since preview. Preview again." : row.Reason, Preview = row }); continue; }
                var invoice = await db.SalesInvoices.FindAsync(row.InvoiceId);
                foreach (var change in row.Journals)
                {
                    var entry = await db.JournalEntries.FindAsync(change.JournalEntryId);
                    entry.Amount = change.AmountAfter; entry.Balance = change.BalanceAfter; entry.LastUpdatedDate = DateTime.UtcNow; entry.LastUpdatedByUserId = actor.Id;
                }
                invoice.Amount = row.InvoiceAmountAfter; invoice.Balance = row.InvoiceBalanceAfter; invoice.Taxes = row.TaxesAfter;
                invoice.LastUpdatedDate = DateTime.UtcNow; invoice.LastUpdatedByUserId = actor.Id;
                outcomes.Add(new { Status = "Applied", Reason = row.Reason, Preview = row });
            }
            var batch = new ArPrecisionBatch { UserConfigId = config.Id, RequestKey = request.RequestKey, RequestHash = hash, AppliedAt = DateTime.UtcNow, AppliedByUserId = actor.Id, ResultsJson = JsonSerializer.Serialize(outcomes) };
            db.ArPrecisionBatches.Add(batch); await db.SaveChangesAsync(); await tx.CommitAsync(); return batch;
        }
    }
}
