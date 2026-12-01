using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;

namespace negosuite_api.Services
{
    public partial class SalesEwtSettlements
    {
        private async Task DeleteReallocatedReceipt(int id, int company, int revision)
        {
            var actor = await Actor(company);
            using var tx = await db.Database.BeginTransactionAsync(); var config = await LockCompany(company);
            var receipt = await db.SalesInvoicePayments.Include(e => e.JournalEntries).SingleOrDefaultAsync(e => e.Id == id && e.UserConfigId == company);
            Require(receipt != null, "Receipt not found.", 404);
            var allocations = await db.SalesEwtAllocations.Where(e => e.SalesInvoicePaymentId == id && e.UserConfigId == company).OrderBy(e => e.Id).ToArrayAsync();
            Require(allocations.Length > 0, "Tracked receipt not found.", 404);
            if (receipt.Status == -1) return;
            Require(allocations.All(e => e.Status == "Confirmed") && allocations[0].Revision == revision, "Receipt changed or was reversed. Reload before deleting.", 409);
            foreach (var allocation in allocations) await VoidEditableLinks(allocation, actor);
            var entries = receipt.JournalEntries.Where(e => e.Status == 1 && e.PaymentToJournalEntryId.HasValue).ToArray();
            foreach (var target in entries.Select(e => e.PaymentToJournalEntryId.Value).Distinct().OrderBy(e => e))
            {
                var ar = (await db.JournalEntries.FromSqlInterpolated($"SELECT * FROM journalentry WHERE Id={target} FOR UPDATE").ToArrayAsync()).SingleOrDefault();
                Require(ar != null && ar.UserConfigId == company && ar.CustomerId == receipt.CustomerId && ar.AccountId == config.ARTradeAccountId && ar.Nature == "D" && ar.Status == 1, "Receipt A/R target is invalid.");
                SalesInvoice invoice = null;
                if (ar.SalesInvoiceId.HasValue) { invoice = await LockInvoice(ar.SalesInvoiceId.Value, company); Require((await LockAr(invoice, config)).Id == ar.Id, "Invoice A/R target does not match."); }
                ar.Balance += entries.Where(e => e.PaymentToJournalEntryId == target).Sum(e => e.Nature == "C" ? e.Amount : -e.Amount);
                ar.LastUpdatedDate = DateTime.UtcNow;
                if (invoice != null) { invoice.Balance = ar.Balance; invoice.EwtRevision++; invoice.LastUpdatedDate = DateTime.UtcNow; }
            }
            RetireEntries(receipt, allocations, actor);
            foreach (var allocation in allocations) { allocation.Status = "Reversed"; allocation.Revision++; allocation.LastUpdatedDate = DateTime.UtcNow; allocation.LastUpdatedByUserId = actor.Id; }
            receipt.Status = -1; receipt.LastUpdatedDate = DateTime.UtcNow; receipt.LastUpdatedByUserId = actor.Id;
            await db.SaveChangesAsync(); await tx.CommitAsync();
        }
        // Edit the complete receipt, including cash applied to ordinary invoices. Do not
        // commit per invoice: removal, redistribution and withholding are one transaction.
        public async Task ReallocateReceipt(int id, EwtSettlementRequest request)
        {
            var actor = await Actor(request.UserConfigId);
            Require(request.Lines != null && request.Lines.Select(e => e.JournalEntryId).Distinct().Count() == request.Lines.Length, "Duplicate invoice allocation.");
            Require(Money(request.CashAmount) && request.ReferenceDate != default && !string.IsNullOrWhiteSpace(request.ReferenceNo), "Receipt number, date and nonnegative cash amount are required.");
            Require(request.Lines.All(e => Money(e.CashAmount) && Money(e.AdjustmentAmount)), "Payment and adjustment amounts must be nonnegative cent amounts.");
            Require(request.Lines.Sum(e => e.CashAmount) <= request.CashAmount, "Applied cash exceeds the amount received.");
            Require(request.CashAmount > 0 || request.Lines.Any(e => e.AdjustmentAmount > 0), "Use Delete to remove the entire receipt.");
            using var tx = await db.Database.BeginTransactionAsync();
            var config = await LockCompany(request.UserConfigId);
            var receipt = await db.SalesInvoicePayments.Include(e => e.JournalEntries).SingleOrDefaultAsync(e => e.Id == id && e.UserConfigId == request.UserConfigId);
            Require(receipt != null && receipt.Status == 1, "Active receipt not found.", 409);
            Require(request.CustomerId == receipt.CustomerId, "Keep the receipt customer when reallocating payments.");
            var originals = await db.SalesEwtAllocations.Where(e => e.SalesInvoicePaymentId == id).OrderBy(e => e.Id).ToArrayAsync();
            Require(originals.Length > 0 && originals.All(e => e.Status == "Confirmed") && originals[0].Revision == request.AllocationRevision, "Receipt changed or was reversed. Reload before saving.", 409);
            foreach (var original in originals) await VoidEditableLinks(original, actor);
            Require(!await db.SalesInvoicePayments.AnyAsync(e => e.UserConfigId == request.UserConfigId && e.Id != id && e.ReferenceNo == request.ReferenceNo.Trim()), "Receipt number already exists.", 409);
            if (request.CashAmount > 0)
            {
                Require(request.DepositToAccountId.HasValue && request.DepositToAccountId != config.ARTradeAccountId && await db.Accounts.AnyAsync(e => e.Id == request.DepositToAccountId && e.UserConfigId == request.UserConfigId && e.Category.Type == "Asset"), "Choose a company cash/bank asset account distinct from A/R.");
                Require(await db.PaymentModes.AnyAsync(e => e.Id == request.PaymentModeId && e.IsActive), "Choose an active payment mode.");
            }
            var oldEntries = receipt.JournalEntries.Where(e => e.Status == 1 && e.PaymentToJournalEntryId.HasValue).ToArray();
            Require(oldEntries.All(e => e.AccountId == config.ARTradeAccountId), "Receipt has an unsupported journal application.");
            var targets = oldEntries.Select(e => e.PaymentToJournalEntryId.Value).Concat(request.Lines.Select(e => e.JournalEntryId)).Distinct().OrderBy(e => e).ToArray();
            var ars = new Dictionary<int, JournalEntry>();
            var invoices = new Dictionary<int, SalesInvoice>();
            foreach (var target in targets)
            {
                var ar = (await db.JournalEntries.FromSqlInterpolated($"SELECT * FROM journalentry WHERE Id={target} FOR UPDATE").ToArrayAsync()).SingleOrDefault();
                Require(ar != null && ar.UserConfigId == request.UserConfigId && ar.CustomerId == receipt.CustomerId && ar.AccountId == config.ARTradeAccountId && ar.Nature == "D" && ar.Status == 1, "Select a posted A/R invoice for this customer and company.");
                ars.Add(target, ar);
                if (ar.SalesInvoiceId.HasValue)
                {
                    var invoice = await LockInvoice(ar.SalesInvoiceId.Value, request.UserConfigId);
                    Require((await LockAr(invoice, config)).Id == ar.Id, "Invoice A/R target does not match.");
                    invoices.Add(target, invoice);
                }
            }
            // Restore only this receipt's old application before validating the new rows.
            foreach (var entry in oldEntries) ars[entry.PaymentToJournalEntryId.Value].Balance += entry.Nature == "C" ? entry.Amount : -entry.Amount;
            var remaining = new Dictionary<int, (decimal amount, decimal basis)>();
            foreach (var line in request.Lines)
            {
                invoices.TryGetValue(line.JournalEntryId, out var invoice);
                if (invoice != null) Require(invoice.EwtRevision == line.InvoiceRevision, "An invoice changed. Reload before saving.", 409);
                bool hasEwt = invoice?.SalesEwtCodeId != null;
                Require(!line.IsEwt || hasEwt, "Confirmed EWT requires an invoice with an EWT code.");
                Require(line.AdjustmentNature == "D" || line.AdjustmentNature == "C", "Invalid adjustment direction.");
                if (hasEwt && line.AdjustmentAmount > 0) Require(line.IsEwt && line.AdjustmentNature == "D", "Use Confirmed EWT and Deduct from balance on an EWT invoice.");
                var applied = line.CashAmount + (line.AdjustmentNature == "D" ? line.AdjustmentAmount : -line.AdjustmentAmount);
                Require(applied <= ars[line.JournalEntryId].Balance, "Payment plus adjustment exceeds the invoice balance.");
                if (line.AdjustmentAmount > 0)
                {
                    Require(line.AdjustmentAccountId != config.ARTradeAccountId && line.AdjustmentAccountId != request.DepositToAccountId && await db.Accounts.AnyAsync(e => e.Id == line.AdjustmentAccountId && e.UserConfigId == request.UserConfigId && (!line.IsEwt || e.Category.Type == "Asset")), "Choose a company adjustment account distinct from A/R and cash; EWT requires an asset account.");
                }
                if (hasEwt)
                {
                    var other = db.SalesEwtAllocations.Where(e => e.SalesInvoiceId == invoice.Id && e.Status == "Confirmed" && e.SalesInvoicePaymentId != id);
                    var amount = (invoice.ExpectedEwtAmount ?? 0) - await other.SumAsync(e => e.Amount);
                    var basis = Math.Max(0, (invoice.EwtBase ?? 0) - await other.SumAsync(e => e.Base));
                    Require(line.AdjustmentAmount <= amount, "Confirmed EWT exceeds this invoice's remaining withholding.");
                    remaining.Add(invoice.Id, (amount, basis));
                }
            }
            RetireEntries(receipt, originals, actor);
            receipt.ReferenceNo = request.ReferenceNo.Trim(); receipt.ReferenceDate = request.ReferenceDate.Date;
            receipt.Amount = request.CashAmount; receipt.Balance = request.CashAmount - request.Lines.Sum(e => e.CashAmount);
            receipt.PaymentModeId = request.PaymentModeId; receipt.DepositToAccountId = request.CashAmount > 0 ? request.DepositToAccountId : null;
            receipt.Notes = request.Notes; receipt.ResponsibilityCenterEntry = request.ResponsibilityCenterEntry ?? receipt.ResponsibilityCenterEntry;
            receipt.LastUpdatedDate = DateTime.UtcNow; receipt.LastUpdatedByUserId = actor.Id;
            if (request.CashAmount > 0) receipt.JournalEntries.Add(Entry(receipt, request.DepositToAccountId.Value, "D", request.CashAmount, actor));
            if (receipt.Balance > 0) { var unapplied=Entry(receipt, config.ARTradeAccountId.Value, "C", receipt.Balance.Value, actor); unapplied.Balance=unapplied.Amount;receipt.JournalEntries.Add(unapplied); }
            // Keep removed allocations as zero-valued rows so revision/audit history is retained.
            foreach (var original in originals)
            {
                original.Amount = original.CashAmount = original.Base = 0; original.ReceivableJournalEntryId = original.WithholdingJournalEntryId = null;
                original.Revision++; original.LastUpdatedDate = DateTime.UtcNow; original.LastUpdatedByUserId = actor.Id;
            }
            var pending = new List<(SalesEwtAllocation allocation, JournalEntry credit, JournalEntry withholding)>();
            foreach (var line in request.Lines)
            {
                var applied = line.CashAmount + (line.AdjustmentNature == "D" ? line.AdjustmentAmount : -line.AdjustmentAmount);
                var credit = Entry(receipt, config.ARTradeAccountId.Value, "C", applied, actor, line.JournalEntryId);
                JournalEntry adjustment = null;
                if (line.AdjustmentAmount > 0)
                {
                    adjustment = Entry(receipt, line.AdjustmentAccountId.Value, line.AdjustmentNature, line.AdjustmentAmount, actor);
                    receipt.JournalEntries.Add(adjustment);
                    credit.PaymentAdjustmentEntry = JsonSerializer.Serialize(new { amount = line.AdjustmentAmount, accountId = line.AdjustmentAccountId, nature = line.AdjustmentNature, isEwt = line.IsEwt });
                }
                receipt.JournalEntries.Add(credit); ars[line.JournalEntryId].Balance -= applied;
                if (!invoices.TryGetValue(line.JournalEntryId, out var invoice) || !invoice.SalesEwtCodeId.HasValue) continue;
                var allocation = originals.SingleOrDefault(e => e.SalesInvoiceId == invoice.Id);
                if (allocation == null)
                {
                    allocation = new SalesEwtAllocation { UserConfigId = request.UserConfigId, SalesInvoiceId = invoice.Id, SalesInvoicePaymentId = id,
                        Status = "Confirmed", Rate = invoice.EwtRate.Value, Atc = invoice.EwtAtc ?? "", RequestKey = Guid.NewGuid().ToString("N"),
                        CreatedDate = DateTime.UtcNow, CreatedByUserId = actor.Id };
                    db.SalesEwtAllocations.Add(allocation);
                }
                allocation.CashAmount = line.CashAmount; allocation.Amount = line.AdjustmentAmount;
                allocation.Base = line.AdjustmentAmount == 0 ? 0 : line.AdjustmentAmount == remaining[invoice.Id].amount ? remaining[invoice.Id].basis : Math.Min(remaining[invoice.Id].basis, decimal.Round((invoice.EwtBase ?? 0) * line.AdjustmentAmount / invoice.ExpectedEwtAmount.Value, 4, MidpointRounding.AwayFromZero));
                if (!string.IsNullOrWhiteSpace(line.ConfirmationEvidence)) allocation.ConfirmationEvidence = line.ConfirmationEvidence;
                allocation.ConfirmedByUserId = actor.Id; allocation.ConfirmedDate = DateTime.UtcNow;
                pending.Add((allocation, credit, adjustment));
            }
            foreach (var pair in ars) { pair.Value.LastUpdatedDate = DateTime.UtcNow; if (invoices.TryGetValue(pair.Key, out var invoice)) { invoice.Balance = pair.Value.Balance; invoice.EwtRevision++; invoice.LastUpdatedDate = DateTime.UtcNow; } }
            await new PostedJournalValidator(db).ValidateAsync(receipt.UserConfigId, receipt, receipt.JournalEntries.Where(e=>e.Status==1).ToArray(), actor.UserRole, http.RequestAborted);
            Require(receipt.JournalEntries.Where(e => e.Status == 1).Sum(e => e.Nature == "D" ? e.Amount : -e.Amount) == 0, "Receipt journals do not balance.");
            await db.SaveChangesAsync();
            foreach (var item in pending)
            {
                item.allocation.ReceivableJournalEntryId = item.credit.Id; item.allocation.WithholdingJournalEntryId = item.withholding?.Id;
                if (item.allocation.Amount == 0) continue;
                var start = new DateTime(receipt.ReferenceDate.Year, receipt.ReferenceDate.Month, 1);
                var certificate = new SalesEwtCertificate { UserConfigId = request.UserConfigId, CustomerId = receipt.CustomerId, RequestKey = Guid.NewGuid().ToString("N"), PeriodStart = start, PeriodEnd = start.AddMonths(1).AddDays(-1), Amount = item.allocation.Amount, Status = "Pending", CreatedDate = DateTime.UtcNow, CreatedByUserId = actor.Id };
                db.SalesEwtCertificates.Add(certificate); await db.SaveChangesAsync();
                db.SalesEwtCertificateAllocations.Add(new SalesEwtCertificateAllocation { UserConfigId = request.UserConfigId, SalesEwtCertificateId = certificate.Id, SalesEwtAllocationId = item.allocation.Id, Amount = item.allocation.Amount, Atc = item.allocation.Atc, CreatedDate = DateTime.UtcNow, CreatedByUserId = actor.Id });
            }
            await db.SaveChangesAsync(); await tx.CommitAsync();
        }
    }
}
