using System;
using System.Linq;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;

namespace negosuite_api.Services
{
    public partial class SalesEwtSettlements
    {
        private readonly negosuiteContext db;
        private readonly HttpContext http;
        public SalesEwtSettlements(negosuiteContext db, HttpContext http) { this.db = db; this.http = http; }
        private static void Require(bool valid, string message, int status = 400) { if (!valid) throw new SalesEwtValidationException(message, status); }
        private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
        private static bool Money(decimal value) => value >= 0 && value == decimal.Round(value, 2);
        private async Task<User> Actor(int company, bool admin = true)
        {
            var user = await SalesEwtAccess.Authorize(db, http, company, admin ? null : "4125", admin ? null : "canCreate");
            Require(user != null, "EWT settlement requires an authorized user in this company; confirmation and reversal require administrator access.", 403);
            return user;
        }
        // Serialize settlement/certificate requests in a company, then lock invoices and A/R.
        private async Task<Config> LockCompany(int company)
        {
            var config = (await db.Configs.FromSqlInterpolated($"SELECT * FROM config WHERE Id={company} FOR UPDATE").ToArrayAsync()).SingleOrDefault();
            Require(config != null, "Company not found."); return config;
        }
        private async Task<SalesInvoice> LockInvoice(int id, int company)
        {
            var invoice = (await db.SalesInvoices.FromSqlInterpolated($"SELECT * FROM salesinvoice WHERE Id={id} FOR UPDATE").ToArrayAsync()).SingleOrDefault();
            Require(invoice != null && invoice.UserConfigId == company && invoice.Status == 1, "Select a posted invoice in this company."); return invoice;
        }
        private async Task<JournalEntry> LockAr(SalesInvoice invoice, Config config)
        {
            var actor = await Actor(invoice.UserConfigId, false);
            PostedJournalValidator.DemandScope(actor.UserRole, invoice.ResponsibilityCenterEntry);
            var entries = await db.JournalEntries.FromSqlInterpolated($"SELECT * FROM journalentry WHERE SalesInvoiceId={invoice.Id} AND AccountId={config.ARTradeAccountId} AND Nature='D' AND Status=1 FOR UPDATE").ToArrayAsync();
            Require(entries.Length == 1 && entries[0].UserConfigId == invoice.UserConfigId && entries[0].CustomerId == invoice.CustomerId, "Invoice A/R journal is missing or ambiguous.");
            // V1 invoice calculations can retain sub-cent residues. Compare using the
            // same monetary rounding as invoice posting; keep the A/R ledger authoritative.
            Require(invoice.Balance.HasValue && SalesEwtInvoices.Money(entries[0].Balance) == SalesEwtInvoices.Money(invoice.Balance.Value),
                $"Invoice {invoice.InvoiceNo}: invoice balance {(invoice.Balance.HasValue ? invoice.Balance.Value.ToString("N4", System.Globalization.CultureInfo.InvariantCulture) : "not set")} and A/R balance {entries[0].Balance.ToString("N4", System.Globalization.CultureInfo.InvariantCulture)} do not agree. No receipt was posted. Review prior payments and adjustments before retrying.");
            return entries[0];
        }
        private JournalEntry Entry(SalesInvoicePayment receipt, int account, string nature, decimal amount, User actor, int? target = null)
            => new JournalEntry { UserConfigId = receipt.UserConfigId, CustomerId = receipt.CustomerId, AccountId = account,
                ReferenceNo = receipt.ReferenceNo, JournalDate = receipt.ReferenceDate, Amount = amount, Balance = 0, Nature = nature,
                Source = "PR", Status = 1, PostedDate = DateTime.UtcNow, PostedByUserId = actor.Id, CreatedDate = DateTime.UtcNow,
                CreatedByUserId = actor.Id, PaymentToJournalEntryId = target, ResponsibilityCenterEntry = receipt.ResponsibilityCenterEntry,
                Notes = receipt.Notes };
        private async Task VoidEditableLinks(SalesEwtAllocation allocation, User actor)
        {
            var links = await db.SalesEwtCertificateAllocations.Where(e => e.SalesEwtAllocationId == allocation.Id && e.VoidedDate == null).ToArrayAsync();
            var ids = links.Select(e => e.SalesEwtCertificateId).ToArray();
            Require(!await db.SalesEwtCertificates.AnyAsync(e => ids.Contains(e.Id) && e.Status == "Verified"), "This receipt is linked to a verified Form 2307. Certificate correction is required before editing or deleting.", 409);
            foreach (var link in links) { link.VoidedDate = DateTime.UtcNow; link.VoidedByUserId = actor.Id; }
        }
        private void RetireEntries(SalesInvoicePayment receipt, object allocation, User actor)
        {
            Require(!receipt.JournalEntries.Any(e => e.Status == 1 && !e.PaymentToJournalEntryId.HasValue && e.Nature == "C" && e.Balance != e.Amount), "This receipt has consumed unapplied credit. Reverse its applications before editing or deleting.", 409);
            // Keep prior financial/evidence snapshots on the retired journal rows for audit.
            var audit = JsonSerializer.Serialize(new { receipt.ReferenceNo, receipt.ReferenceDate, receipt.Notes, receipt.ResponsibilityCenterEntry,
                Allocation = allocation, ChangedBy = actor.Id, ChangedAt = DateTime.UtcNow });
            foreach (var entry in receipt.JournalEntries.Where(e => e.Status == 1))
            { entry.Status = -1; entry.Notes = audit; entry.LastUpdatedDate = DateTime.UtcNow; }
        }
        public async Task<SalesEwtAllocation> Post(EwtSettlementRequest request, int? receiptId = null)
        {
            var actor = await Actor(request.UserConfigId, receiptId.HasValue || request.EwtAmount > 0);
            Require(!string.IsNullOrWhiteSpace(request.RequestKey) && !string.IsNullOrWhiteSpace(request.ReferenceNo), "Receipt number and request key are required.");
            Require(Money(request.CashAmount) && Money(request.EwtAmount) && request.CashAmount + request.EwtAmount > 0, "Cash and EWT must be nonnegative cent amounts with a positive settlement.");
            Require(request.ReferenceDate != default, "Receipt date is required.");
            // Evidence entry is deferred in V1; administrator confirmation is still required.
            using var tx = await db.Database.BeginTransactionAsync();
            var config = await LockCompany(request.UserConfigId);
            var cwtAccountId = request.WithholdingAccountId ?? config.CreditableWithholdingTaxReceivableAccountId;
            var hash = Hash(request);
            SalesEwtAllocation original = null;
            SalesInvoicePayment existingReceipt = null;
            if (receiptId.HasValue)
            {
                var allocations = await db.SalesEwtAllocations.Where(e => e.SalesInvoicePaymentId == receiptId && e.UserConfigId == request.UserConfigId).ToArrayAsync();
                Require(allocations.Length == 1, "Use the updated receipt form to edit all invoice allocations.");
                original = allocations[0];
                Require(original != null && original.Status == "Confirmed" && original.Revision == request.AllocationRevision, "Receipt changed or is no longer editable. Reload before saving.", 409);
                Require(original.SalesInvoiceId == request.SalesInvoiceId, "Keep the original invoice on this receipt. Delete and create a new receipt to change its invoice.");
                existingReceipt = await db.SalesInvoicePayments.Include(e => e.JournalEntries).SingleAsync(e => e.Id == receiptId);
                Require(existingReceipt.Status == 1, "Only posted active receipts can be edited.", 409);
                Require(existingReceipt.Balance == 0 && existingReceipt.Amount == original.CashAmount && !existingReceipt.JournalEntries.Any(e => e.Status == 1 && e.PaymentToJournalEntryId.HasValue && e.Id != original.ReceivableJournalEntryId), "Use the updated receipt form to edit all invoice allocations.");
                await VoidEditableLinks(original, actor);
            }
            var prior = await db.SalesEwtAllocations.AsNoTracking().SingleOrDefaultAsync(e => e.UserConfigId == request.UserConfigId && e.RequestKey == request.RequestKey);
            if (!receiptId.HasValue && prior != null) { Require(prior.RequestHash == hash && prior.Revision == 1, "This request was already posted and subsequently changed. Reload the receipt.", 409); return prior; }
            var invoice = await LockInvoice(request.SalesInvoiceId, request.UserConfigId);
            Require(!request.CustomerId.HasValue || request.CustomerId == invoice.CustomerId, "Selected invoice does not belong to the receipt customer.");
            Require(invoice.SalesEwtCodeId.HasValue && invoice.EwtRate > 0 && invoice.ExpectedEwtAmount.HasValue, "Use ordinary Payment Receipt for invoices without EWT.");
            Require(invoice.EwtRevision == request.InvoiceRevision, "The invoice changed. Reload before posting.", 409);
            var ar = await LockAr(invoice, config);
            var allocatedBase = await db.SalesEwtAllocations.Where(e => e.SalesInvoiceId == invoice.Id && e.Status == "Confirmed" && (!receiptId.HasValue || e.SalesInvoicePaymentId != receiptId)).SumAsync(e => e.Base);
            var confirmed = await db.SalesEwtAllocations.Where(e => e.SalesInvoiceId == invoice.Id && e.Status == "Confirmed" && (!receiptId.HasValue || e.SalesInvoicePaymentId != receiptId)).SumAsync(e => e.Amount);
            Require(request.EwtAmount <= invoice.ExpectedEwtAmount.Value - confirmed, "Confirmed EWT exceeds the remaining expected withholding.");
            Require(request.CashAmount + request.EwtAmount <= ar.Balance + (original?.CashAmount ?? 0) + (original?.Amount ?? 0), "Cash plus confirmed EWT exceeds the remaining receivable.");
            Require(!await db.SalesInvoicePayments.AnyAsync(e => e.UserConfigId == request.UserConfigId && e.ReferenceNo == request.ReferenceNo.Trim() && (!receiptId.HasValue || e.Id != receiptId)), "Receipt number already exists.", 409);
            if (request.CashAmount > 0)
            {
                Require(request.DepositToAccountId.HasValue && request.DepositToAccountId != config.ARTradeAccountId && request.DepositToAccountId != cwtAccountId &&
                    await db.Accounts.AnyAsync(e => e.Id == request.DepositToAccountId && e.UserConfigId == request.UserConfigId && e.Category.Type == "Asset"), "Choose a company cash/bank asset account distinct from A/R and CWT.");
                Require(request.PaymentModeId.HasValue && await db.PaymentModes.AnyAsync(e => e.Id == request.PaymentModeId && e.IsActive), "Choose an active payment mode.");
            }
            if (request.EwtAmount > 0) Require(cwtAccountId.HasValue && cwtAccountId != config.ARTradeAccountId &&
                await db.Accounts.AnyAsync(e => e.Id == cwtAccountId && e.UserConfigId == request.UserConfigId && e.Category.Type == "Asset"), "Select a CWT Receivable asset account distinct from A/R.");
            var receipt = existingReceipt ?? new SalesInvoicePayment { UserConfigId = request.UserConfigId, CustomerId = invoice.CustomerId,
                ReferenceNo = request.ReferenceNo.Trim(), ReferenceDate = request.ReferenceDate.Date, PaymentModeId = request.PaymentModeId,
                DepositToAccountId = request.CashAmount > 0 ? request.DepositToAccountId : null, Amount = request.CashAmount, Balance = 0,
                Status = 1, PostedDate = DateTime.UtcNow, CreatedDate = DateTime.UtcNow, CreatedByUserId = actor.Id,
                ResponsibilityCenterEntry = request.ResponsibilityCenterEntry ?? invoice.ResponsibilityCenterEntry, Notes = request.Notes };
            if (original != null)
            {
                RetireEntries(receipt, original, actor);
                ar.Balance += original.CashAmount + original.Amount;
                receipt.ReferenceNo = request.ReferenceNo.Trim(); receipt.ReferenceDate = request.ReferenceDate.Date;
                receipt.PaymentModeId = request.PaymentModeId; receipt.DepositToAccountId = request.CashAmount > 0 ? request.DepositToAccountId : null;
                receipt.Amount = request.CashAmount; receipt.LastUpdatedDate = DateTime.UtcNow; receipt.LastUpdatedByUserId = actor.Id;
                receipt.Notes = request.Notes; receipt.ResponsibilityCenterEntry = request.ResponsibilityCenterEntry ?? receipt.ResponsibilityCenterEntry;
            }
            if (request.CashAmount > 0) receipt.JournalEntries.Add(Entry(receipt, request.DepositToAccountId.Value, "D", request.CashAmount, actor));
            JournalEntry cwt = null;
            if (request.EwtAmount > 0) { cwt = Entry(receipt, cwtAccountId.Value, "D", request.EwtAmount, actor); receipt.JournalEntries.Add(cwt); }
            var credit = Entry(receipt, ar.AccountId, "C", request.CashAmount + request.EwtAmount, actor, ar.Id);
            if (request.EwtAmount > 0) credit.PaymentAdjustmentEntry = JsonSerializer.Serialize(new { amount = request.EwtAmount, accountId = cwtAccountId, nature = "D", isEwt = true });
            receipt.JournalEntries.Add(credit);
            await new PostedJournalValidator(db).ValidateAsync(receipt.UserConfigId, receipt, receipt.JournalEntries.Where(e=>e.Status==1).ToArray(), actor.UserRole, http.RequestAborted);
            if (original == null) db.SalesInvoicePayments.Add(receipt);
            ar.Balance -= request.CashAmount + request.EwtAmount; ar.LastUpdatedDate = DateTime.UtcNow;
            invoice.Balance = ar.Balance; invoice.EwtRevision++; invoice.LastUpdatedDate = DateTime.UtcNow;
            await db.SaveChangesAsync();
            var allocation = new SalesEwtAllocation { UserConfigId = invoice.UserConfigId, SalesInvoiceId = invoice.Id, SalesInvoicePaymentId = receipt.Id,
                ReceivableJournalEntryId = credit.Id, WithholdingJournalEntryId = cwt?.Id, RequestKey = request.RequestKey, RequestHash = hash,
                CashAmount = request.CashAmount, Amount = request.EwtAmount, Rate = invoice.EwtRate.Value, Atc = invoice.EwtAtc ?? "",
                Base = request.EwtAmount == 0 ? 0 : request.EwtAmount == invoice.ExpectedEwtAmount.Value - confirmed ? (invoice.EwtBase ?? 0) - allocatedBase : Math.Min(Math.Max(0, (invoice.EwtBase ?? 0) - allocatedBase), decimal.Round((invoice.EwtBase ?? 0) * request.EwtAmount / invoice.ExpectedEwtAmount.Value, 4, MidpointRounding.AwayFromZero)), Status = "Confirmed", ConfirmationEvidence = request.ConfirmationEvidence,
                ConfirmedDate = DateTime.UtcNow, ConfirmedByUserId = actor.Id, CreatedDate = DateTime.UtcNow, CreatedByUserId = actor.Id };
            if (original == null) db.SalesEwtAllocations.Add(allocation);
            else
            {
                original.CashAmount = allocation.CashAmount; original.Amount = allocation.Amount; original.Base = allocation.Base;
                original.ReceivableJournalEntryId = allocation.ReceivableJournalEntryId; original.WithholdingJournalEntryId = allocation.WithholdingJournalEntryId;
                if (!string.IsNullOrWhiteSpace(allocation.ConfirmationEvidence)) original.ConfirmationEvidence = allocation.ConfirmationEvidence;
                original.Revision++;
                original.LastUpdatedDate = DateTime.UtcNow; original.LastUpdatedByUserId = actor.Id;
                allocation = original;
            }
            await db.SaveChangesAsync();
            if (request.EwtAmount > 0)
            {
                var start = new DateTime(request.ReferenceDate.Year, request.ReferenceDate.Month, 1);
                var certificate = new SalesEwtCertificate { UserConfigId = invoice.UserConfigId, CustomerId = invoice.CustomerId,
                    RequestKey = original == null ? "pending:" + request.RequestKey : $"edit:{allocation.Id}:{allocation.Revision}", PeriodStart = start, PeriodEnd = start.AddMonths(1).AddDays(-1),
                    Amount = request.EwtAmount, Status = "Pending", CreatedDate = DateTime.UtcNow, CreatedByUserId = actor.Id };
                db.SalesEwtCertificates.Add(certificate); await db.SaveChangesAsync();
                db.SalesEwtCertificateAllocations.Add(new SalesEwtCertificateAllocation { UserConfigId = invoice.UserConfigId,
                    SalesEwtCertificateId = certificate.Id, SalesEwtAllocationId = allocation.Id, Amount = allocation.Amount,
                    Atc = allocation.Atc, CreatedDate = DateTime.UtcNow, CreatedByUserId = actor.Id });
                await db.SaveChangesAsync();
            }
            await tx.CommitAsync(); return allocation;
        }
        public Task DeleteReceipt(int receiptId, int company, int revision) => DeleteReallocatedReceipt(receiptId, company, revision);
        public async Task<SalesEwtAllocation> Reverse(int id, EwtReversalRequest request)
        {
            var actor = await Actor(request.UserConfigId);
            Require(!string.IsNullOrWhiteSpace(request.Reason) && !string.IsNullOrWhiteSpace(request.ReferenceNo) && !string.IsNullOrWhiteSpace(request.RequestKey) && request.ReferenceDate != default, "Reversal number, date, key and reason are required.");
            using var tx = await db.Database.BeginTransactionAsync(); var config = await LockCompany(request.UserConfigId);
            var original = await db.SalesEwtAllocations.SingleOrDefaultAsync(e => e.Id == id && e.UserConfigId == request.UserConfigId);
            Require(original != null && original.ReversalOfAllocationId == null, "Original settlement not found.", 404);
            var hash = Hash(new { id, request });
            var prior = await db.SalesEwtAllocations.SingleOrDefaultAsync(e => e.UserConfigId == request.UserConfigId && e.RequestKey == request.RequestKey);
            if (prior != null) { Require(prior.RequestHash == hash, "Request key already used for different details.", 409); return prior; }
            Require(original.Status == "Confirmed" && original.Revision == request.Revision, "Settlement already reversed or changed. Reload.", 409);
            var invoice = await LockInvoice(original.SalesInvoiceId, request.UserConfigId); var ar = await LockAr(invoice, config);
            var receipt = await db.SalesInvoicePayments.Include(e => e.JournalEntries).SingleAsync(e => e.Id == original.SalesInvoicePaymentId);
            Require(receipt.Balance == 0 && receipt.Amount == original.CashAmount && !receipt.JournalEntries.Any(e => e.Status == 1 && e.PaymentToJournalEntryId.HasValue && e.Id != original.ReceivableJournalEntryId), "Use receipt Delete to restore all applications on this receipt.");
            Require(await db.SalesEwtAllocations.CountAsync(e => e.SalesInvoicePaymentId == receipt.Id) == 1 && receipt.JournalEntries.Where(e => e.Status == 1 && e.PaymentToJournalEntryId.HasValue).Select(e => e.PaymentToJournalEntryId).Distinct().Count() == 1,
                "Use receipt Delete for a receipt reallocated across invoices; partial reversal is not supported.");
            Require(request.ReferenceDate.Date >= receipt.ReferenceDate.Date, "Reversal date cannot precede the receipt.");
            Require(!await db.SalesInvoicePayments.AnyAsync(e => e.UserConfigId == request.UserConfigId && e.ReferenceNo == request.ReferenceNo.Trim()), "Receipt number already exists.", 409);
            var reversal = new SalesInvoicePayment { UserConfigId = receipt.UserConfigId, CustomerId = receipt.CustomerId,
                ReferenceNo = request.ReferenceNo.Trim(), ReferenceDate = request.ReferenceDate.Date, PaymentModeId = receipt.PaymentModeId,
                DepositToAccountId = receipt.DepositToAccountId, Amount = -original.CashAmount, Balance = 0, Status = 1,
                CreatedDate = DateTime.UtcNow, PostedDate = DateTime.UtcNow, CreatedByUserId = actor.Id,
                ResponsibilityCenterEntry = receipt.ResponsibilityCenterEntry, Notes = "Reversal of " + receipt.ReferenceNo + ": " + request.Reason };
            foreach (var entry in receipt.JournalEntries.Where(e => e.Status == 1))
                reversal.JournalEntries.Add(Entry(reversal, entry.AccountId, entry.Nature == "D" ? "C" : "D", entry.Amount, actor, entry.PaymentToJournalEntryId));
            Require(reversal.JournalEntries.Sum(e => e.Nature == "D" ? e.Amount : -e.Amount) == 0, "Receipt journals do not balance.");
            db.SalesInvoicePayments.Add(reversal);
            ar.Balance += original.CashAmount + original.Amount; invoice.Balance = ar.Balance; invoice.EwtRevision++;
            ar.LastUpdatedDate = invoice.LastUpdatedDate = DateTime.UtcNow;
            original.Status = "Reversed"; original.Revision++; original.LastUpdatedDate = DateTime.UtcNow; original.LastUpdatedByUserId = actor.Id;
            foreach (var link in await db.SalesEwtCertificateAllocations.Where(e => e.SalesEwtAllocationId == id && e.VoidedDate == null).ToArrayAsync())
            { link.VoidedDate = DateTime.UtcNow; link.VoidedByUserId = actor.Id; }
            await db.SaveChangesAsync();
            var result = new SalesEwtAllocation { UserConfigId = request.UserConfigId, SalesInvoiceId = invoice.Id, SalesInvoicePaymentId = reversal.Id,
                ReversalOfAllocationId = id, RequestKey = request.RequestKey, RequestHash = hash, CashAmount = original.CashAmount,
                Amount = original.Amount, Rate = original.Rate, Base = original.Base, Atc = original.Atc, Status = "Reversal",
                ConfirmationEvidence = request.Reason, CreatedDate = DateTime.UtcNow, CreatedByUserId = actor.Id,
                ReceivableJournalEntryId = reversal.JournalEntries.Single(e => e.PaymentToJournalEntryId == ar.Id).Id,
                WithholdingJournalEntryId = original.WithholdingJournalEntryId.HasValue ? reversal.JournalEntries.Single(e => e.AccountId == receipt.JournalEntries.Single(j => j.Id == original.WithholdingJournalEntryId).AccountId).Id : null };
            db.SalesEwtAllocations.Add(result); await db.SaveChangesAsync(); await tx.CommitAsync(); return result;
        }
        public async Task<SalesEwtCertificate> Certificate(int id, EwtCertificateRequest request)
        {
            var actor = await Actor(request.UserConfigId); using var tx = await db.Database.BeginTransactionAsync(); await LockCompany(request.UserConfigId);
            Require(request.PeriodStart != default && request.PeriodEnd >= request.PeriodStart && (!request.Amount.HasValue || Money(request.Amount.Value)), "Invalid certificate period or amount.");
            Require(new[] { "Pending", "Received", "Verified", "Rejected" }.Contains(request.Status), "Invalid certificate status.");
            Require(await db.Customers.AnyAsync(e => e.Id == request.CustomerId && e.UserConfigId == request.UserConfigId), "Customer not found.");
            if (request.Status == "Received" || request.Status == "Verified")
                Require(!string.IsNullOrWhiteSpace(request.ReferenceNo) && request.Amount.HasValue && Uri.TryCreate(request.DocumentLink, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http"), "Received certificates require reference, amount and an HTTP(S) document link.");
            if (!string.IsNullOrWhiteSpace(request.ReferenceNo))
                Require(!await db.SalesEwtCertificates.AnyAsync(e => e.Id != id && e.UserConfigId == request.UserConfigId && e.CustomerId == request.CustomerId && e.ReferenceNo == request.ReferenceNo.Trim() && e.PeriodStart == request.PeriodStart.Date && e.PeriodEnd == request.PeriodEnd.Date && e.RequestKey != request.RequestKey), "A certificate with this reference and period already exists for the customer.", 409);
            var cert = id == 0 ? await db.SalesEwtCertificates.SingleOrDefaultAsync(e => e.UserConfigId == request.UserConfigId && e.RequestKey == request.RequestKey)
                : await db.SalesEwtCertificates.SingleOrDefaultAsync(e => e.Id == id && e.UserConfigId == request.UserConfigId);
            if (id != 0) Require(cert != null, "Certificate not found.", 404);
            if (cert != null)
            {
                Require(cert.Revision == request.Revision, "Certificate changed. Reload.", 409);
                Require(cert.Status != "Verified", "Verified certificates are immutable; reverse affected settlements and retain the certificate history.", 409);
                Require(cert.CustomerId == request.CustomerId, "Certificate customer cannot be changed.");
            }
            else { cert = new SalesEwtCertificate { UserConfigId = request.UserConfigId, CustomerId = request.CustomerId, RequestKey = request.RequestKey, CreatedDate = DateTime.UtcNow, CreatedByUserId = actor.Id }; db.SalesEwtCertificates.Add(cert); }
            var links = cert.Id == 0 ? Array.Empty<SalesEwtCertificateAllocation>() : await db.SalesEwtCertificateAllocations.Where(e => e.SalesEwtCertificateId == cert.Id && e.VoidedDate == null).ToArrayAsync();
            Require(!request.Amount.HasValue || links.Sum(e => e.Amount) <= request.Amount.Value, "Certificate amount is below linked withholding.");
            if (request.Status == "Verified") Require(links.Length > 0 && links.All(e => !string.IsNullOrWhiteSpace(e.Atc)), "Record the actual ATC for each linked allocation before verification.");
            cert.ReferenceNo = request.ReferenceNo?.Trim(); cert.PeriodStart = request.PeriodStart.Date; cert.PeriodEnd = request.PeriodEnd.Date;
            cert.Amount = request.Amount; cert.DocumentLink = request.DocumentLink?.Trim(); cert.Status = request.Status; cert.Revision++;
            cert.LastUpdatedDate = DateTime.UtcNow; cert.LastUpdatedByUserId = actor.Id;
            if (request.Status == "Received" || request.Status == "Verified") cert.ReceivedDate ??= DateTime.UtcNow;
            if (request.Status == "Verified") { cert.VerifiedDate = DateTime.UtcNow; cert.VerifiedByUserId = actor.Id; }
            await db.SaveChangesAsync(); await tx.CommitAsync(); return cert;
        }
        public async Task LinkCertificate(int certificateId, EwtCertificateLinkRequest request)
        {
            var actor = await Actor(request.UserConfigId); using var tx = await db.Database.BeginTransactionAsync(); await LockCompany(request.UserConfigId);
            var cert = await db.SalesEwtCertificates.SingleOrDefaultAsync(e => e.Id == certificateId && e.UserConfigId == request.UserConfigId);
            var allocation = await db.SalesEwtAllocations.SingleOrDefaultAsync(e => e.Id == request.AllocationId && e.UserConfigId == request.UserConfigId);
            Require(cert != null && allocation != null && allocation.Status == "Confirmed", "Certificate or confirmed allocation not found.");
            Require(cert.Status == "Pending" || cert.Status == "Received", "Only pending/received certificates can be linked.");
            var invoice = await db.SalesInvoices.SingleAsync(e => e.Id == allocation.SalesInvoiceId);
            Require(invoice.CustomerId == cert.CustomerId && Money(request.Amount) && request.Amount > 0 && request.Amount <= allocation.Amount, "Invalid customer or linked amount.");
            var link = await db.SalesEwtCertificateAllocations.SingleOrDefaultAsync(e => e.SalesEwtCertificateId == certificateId && e.SalesEwtAllocationId == allocation.Id);
            // Replace auto-created pending links when attaching an actual certificate. Never replace verified evidence.
            var others = await db.SalesEwtCertificateAllocations.Where(e => e.SalesEwtAllocationId == allocation.Id && e.SalesEwtCertificateId != certificateId && e.VoidedDate == null).ToArrayAsync();
            foreach (var other in others)
            {
                var otherCert = await db.SalesEwtCertificates.FindAsync(other.SalesEwtCertificateId);
                if (otherCert.Status == "Pending" && otherCert.RequestKey.StartsWith("pending:")) { other.VoidedDate = DateTime.UtcNow; other.VoidedByUserId = actor.Id; otherCert.Revision++; otherCert.LastUpdatedDate = DateTime.UtcNow; otherCert.LastUpdatedByUserId = actor.Id; }
            }
            var stillLinked = others.Where(e => e.VoidedDate == null).Sum(e => e.Amount);
            Require(stillLinked + request.Amount <= allocation.Amount, "This withholding is already covered by another certificate.");
            var certLinked = await db.SalesEwtCertificateAllocations.Where(e => e.SalesEwtCertificateId == certificateId && e.SalesEwtAllocationId != allocation.Id && e.VoidedDate == null).SumAsync(e => e.Amount);
            Require(!cert.Amount.HasValue || certLinked + request.Amount <= cert.Amount.Value, "Linked amounts exceed certificate total.");
            if (link == null) { link = new SalesEwtCertificateAllocation { UserConfigId = request.UserConfigId, SalesEwtCertificateId = certificateId, SalesEwtAllocationId = allocation.Id, CreatedDate = DateTime.UtcNow, CreatedByUserId = actor.Id }; db.SalesEwtCertificateAllocations.Add(link); }
            link.Amount = request.Amount; link.Atc = request.Atc?.Trim().ToUpperInvariant(); link.VoidedDate = null; link.VoidedByUserId = null;
            cert.Revision++; cert.LastUpdatedDate = DateTime.UtcNow; cert.LastUpdatedByUserId = actor.Id;
            await db.SaveChangesAsync(); await tx.CommitAsync();
        }
    }
}
