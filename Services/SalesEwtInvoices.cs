using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;

namespace negosuite_api.Services
{
    public class SalesEwtValidationException : Exception
    {
        public int Status { get; }
        public SalesEwtValidationException(string message, int status = 400) : base(message) { Status = status; }
    }

    public static class SalesEwtInvoices
    {
        public static decimal Money(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);

        // Mirrors V1 line discounts and VAT; never changes the submitted sales/VAT amounts.
        public static SalesEwtPreview Calculate(SalesInvoice invoice, SalesEwtCode code, IDictionary<int, TaxRate> taxes)
        {
            var lines = invoice.SalesInvoiceDetails.Where(e => e.Deleted != true).ToArray();
            if (lines.Length == 0) throw new SalesEwtValidationException("Add invoice lines before applying EWT.");
            decimal baseTotal = 0, taxTotal = 0, legacyTotal = 0, discountTotal = 0;
            var gross = lines.Sum(e => e.Quantity * e.Rate);
            foreach (var line in lines)
            {
                if (line.Quantity <= 0 || line.Rate < 0) throw new SalesEwtValidationException("EWT requires positive quantities and non-negative prices.");
                TaxRate tax = null;
                if (line.TaxRateId.HasValue && !taxes.TryGetValue(line.TaxRateId.Value, out tax))
                    throw new SalesEwtValidationException("An invoice VAT code does not belong to this company.");
                var vatRate = tax?.Rate ?? 0m;
                if (vatRate < 0) throw new SalesEwtValidationException("Negative VAT rates cannot be used for sales EWT.");
                var exactAmount = line.Quantity * line.Rate;
                var amount = Money(exactAmount);
                // Web V1's toFixed(2) can round a half-cent product down. Accept
                // only the adjacent cent at that exact midpoint, then validate
                // discount, VAT and invoice reconciliation against that amount.
                if (amount - exactAmount == .005m && line.Amount == amount - .01m)
                    amount = line.Amount;
                var unroundedBase = invoice.IsTaxExclusive == true ? amount : amount / (1m + vatRate / 100m);
                var beforeDiscount = Money(unroundedBase);
                decimal DiscountFor(decimal basis)
                {
                if (invoice.HasItemLevelDiscount == true)
                    return line.DiscountPercent.HasValue ? Money(basis * line.DiscountPercent.Value / 100m) : Money(line.DiscountAmount ?? 0m);
                else if (invoice.DiscountPercent.HasValue)
                    return Money(basis * invoice.DiscountPercent.Value / 100m);
                else
                    return gross == 0 ? 0 : Money((line.Quantity * line.Rate) * (invoice.DiscountAmount ?? 0m) / gross);
                }
                var discount = DiscountFor(beforeDiscount);
                // V1 JavaScript toFixed can round an exact half-cent base down because
                // of binary floating point. Accept only that alternate midpoint result,
                // with matching discount AND VAT; do not introduce a general tolerance.
                if (invoice.IsTaxExclusive != true && beforeDiscount - unroundedBase == .005m)
                {
                    var legacyBase = beforeDiscount - .01m;
                    var legacyDiscount = DiscountFor(legacyBase);
                    if (Money(line.DiscountAmount ?? 0m) == legacyDiscount &&
                        Math.Abs((line.TaxAmount ?? 0m) - (legacyBase - legacyDiscount) * vatRate / 100m) <= .0001m)
                    {
                        beforeDiscount = legacyBase;
                        discount = legacyDiscount;
                    }
                }
                if (discount < 0 || discount > beforeDiscount) throw new SalesEwtValidationException("Discount exceeds the eligible sales base.");
                var vat = (beforeDiscount - discount) * vatRate / 100m;
                if (line.Amount != amount || Money(line.DiscountAmount ?? 0m) != discount ||
                    Math.Abs((line.TaxAmount ?? 0m) - vat) > 0.0001m || (line.TaxExemptAmount ?? 0m) != 0m)
                    throw new SalesEwtValidationException("Invoice line totals changed or do not match V1 discount/VAT results. Review the lines before applying EWT.");
                baseTotal += unroundedBase - discount;
                taxTotal += vat;
                discountTotal += discount;
                legacyTotal += unroundedBase - discount + vat;
            }
            if (Money(discountTotal) != Money(invoice.DiscountAmount ?? 0m) ||
                decimal.Round(invoice.Amount ?? 0m, 2) != Money(invoice.Amount ?? 0m) ||
                Money(legacyTotal) != Money(invoice.Amount ?? 0m) || Money(baseTotal + taxTotal) != Money(invoice.Amount ?? 0m))
                throw new SalesEwtValidationException("Invoice sales, discounts and VAT do not reconcile to cents. Resolve the totals before applying EWT.");
            var eligibleBase = Money(baseTotal);
            var withholding = Money(eligibleBase * code.Rate / 100m);
            return new SalesEwtPreview { Code = code.Code, Atc = code.Atc, Rate = code.Rate, CodeRevision = code.Revision,
                Base = eligibleBase, Amount = withholding, NetAmountPayable = Money(invoice.Amount ?? 0m) - withholding };
        }

        public static async Task<SalesEwtPreview> Prepare(negosuiteContext db, HttpContext http, SalesInvoice invoice,
            SalesInvoice existing = null, bool preview = false)
        {
            var selection = invoice.EwtSelection;
            if (selection == null)
            {
                if (invoice.HasEwtData || existing?.HasEwtData == true)
                    throw new SalesEwtValidationException("Use the EWT-enabled invoice form to update this invoice.", 409);
                if (existing != null) invoice.EwtRevision = existing.EwtRevision;
                return null;
            }
            var actor = await SalesEwtAccess.Authorize(db, http, invoice.UserConfigId, "4110", existing == null ? "canCreate" : "canEdit");
            if (actor == null) throw new SalesEwtValidationException("Invoice permission and a refreshed sign-in are required for EWT.", 403);
            if (existing != null && (existing.UserConfigId != invoice.UserConfigId || (existing.Status != 0 && existing.Status != 1)))
                throw new SalesEwtValidationException("This invoice cannot be edited.", 409);
            if (existing != null && selection.InvoiceRevision != existing.EwtRevision)
                throw new SalesEwtValidationException("This invoice changed. Reload before saving.", 409);
            if (invoice.Status != 0 && invoice.Status != 1) throw new SalesEwtValidationException("Invalid invoice status.");
            if (!preview) invoice.LastUpdatedByUserId = actor.Id;
            if (selection.State != "CustomerDefault" && selection.State != "ManualSelection" && selection.State != "ManualClear")
                throw new SalesEwtValidationException("Invalid EWT selection state.");
            if ((selection.State == "ManualClear" && selection.CodeId != null) ||
                (selection.State == "ManualSelection" && selection.CodeId == null))
                throw new SalesEwtValidationException("EWT selection state does not match the selected code.");
            var customer = await db.Customers.AsNoTracking().Where(e => e.Id == invoice.CustomerId && e.UserConfigId == invoice.UserConfigId)
                .Select(e => new { e.DefaultSalesEwtCodeId }).SingleOrDefaultAsync();
            if (customer == null) throw new SalesEwtValidationException("Customer does not belong to this company.");
            if (selection.State == "CustomerDefault" && (existing == null || existing.CustomerId != invoice.CustomerId || existing.SalesEwtCodeId != selection.CodeId))
            {
                var activeDefault = await db.SalesEwtCodes.AsNoTracking().Where(e => e.Id == customer.DefaultSalesEwtCodeId && e.IsActive && e.UserConfigId == invoice.UserConfigId)
                    .Select(e => (int?)e.Id).SingleOrDefaultAsync();
                if (selection.CodeId != activeDefault) throw new SalesEwtValidationException("The customer default changed. Review the EWT selection.", 409);
            }
            if (!preview && invoice.Status == 1 && selection.CodeId.HasValue &&
                selection.State != "CustomerDefault" && selection.ReviewedCustomerId != invoice.CustomerId)
                throw new SalesEwtValidationException("Review the manual EWT selection for this customer before posting.");
            if (!selection.CodeId.HasValue)
            {
                if (!preview) SetSnapshot(invoice, selection, null, null, existing);
                return null;
            }
            // Save callers hold a transaction. Lock the code against concurrent rate/deactivation changes.
            var code = preview
                ? await db.SalesEwtCodes.AsNoTracking().SingleOrDefaultAsync(e => e.Id == selection.CodeId && e.UserConfigId == invoice.UserConfigId)
                : (await db.SalesEwtCodes.FromSqlInterpolated($"SELECT * FROM salesewtcode WHERE Id={selection.CodeId.Value} AND UserConfigId={invoice.UserConfigId} FOR UPDATE")
                    .AsNoTracking().ToArrayAsync()).SingleOrDefault();
            // An unchanged posted code uses the server-stored snapshot, never the current lookup rate.
            if (existing?.Status == 1 && existing.SalesEwtCodeId == selection.CodeId && existing.EwtRate.HasValue)
                code = new SalesEwtCode { Id = existing.SalesEwtCodeId.Value, UserConfigId = existing.UserConfigId,
                    Code = existing.EwtCode, Description = existing.EwtDescription, Atc = existing.EwtAtc ?? "",
                    Rate = existing.EwtRate.Value, Revision = existing.EwtCodeRevision ?? 1, IsActive = true };
            if (code == null || !code.IsActive) throw new SalesEwtValidationException("Select an active sales EWT code or clear EWT.");
            if (!preview && selection.CodeRevision != code.Revision)
                throw new SalesEwtValidationException("The EWT code changed. Refresh and review the calculation before saving.", 409);
            if (!preview && invoice.Status == 1 && !selection.AllLinesEligible)
                throw new SalesEwtValidationException("Confirm that all lines are eligible under this EWT code. Split mixed ATCs or eligibility into separate invoices.");
            var taxIds = invoice.SalesInvoiceDetails.Where(e => e.Deleted != true && e.TaxRateId.HasValue).Select(e => e.TaxRateId.Value).Distinct().ToArray();
            var taxes = await db.TaxRates.AsNoTracking().Where(e => taxIds.Contains(e.Id) && e.UserConfigId == invoice.UserConfigId).ToDictionaryAsync(e => e.Id);
            var result = Calculate(invoice, code, taxes);
            if (!preview)
            {
                if (invoice.Status == 1) await ValidateJournals(db, invoice, taxes);
                SetSnapshot(invoice, selection, code, result, existing);
                invoice.LastUpdatedByUserId = actor.Id;
            }
            return result;
        }

        // Workflow amounts already come from validated, proportionally sliced source snapshots.
        // Their cents allocation differs from V1 line recomputation; never recalculate source VAT.
        public static async Task PrepareWorkflow(negosuiteContext db, User actor, SalesInvoice invoice, SalesEwtSelection selection)
        {
            if (actor?.ConfigId != invoice.UserConfigId || !CashDisbursementRules.Can(actor.UserRole, "4110", "canCreate"))
                throw new AdministrationException("Invoice permission is required.", 403);
            var defaultId = await db.Customers.Where(c=>c.Id==invoice.CustomerId && c.UserConfigId==invoice.UserConfigId).Select(c=>c.DefaultSalesEwtCodeId).SingleAsync();
            if(selection==null) {
                if(defaultId.HasValue && await db.SalesEwtCodes.AnyAsync(c=>c.Id==defaultId && c.IsActive))
                    throw new AdministrationException("Review the customer default EWT code before posting.",409);
                return;
            }
            if(selection.State is not ("CustomerDefault" or "ManualSelection" or "ManualClear") ||
                (selection.State=="ManualClear" && selection.CodeId!=null) || (selection.State=="ManualSelection" && selection.CodeId==null))
                throw new AdministrationException("Invalid EWT selection.",400);
            if(selection.State=="CustomerDefault") {
                var activeDefault=await db.SalesEwtCodes.Where(c=>c.Id==defaultId && c.IsActive && c.UserConfigId==invoice.UserConfigId).Select(c=>(int?)c.Id).SingleOrDefaultAsync();
                if(selection.CodeId!=activeDefault) throw new AdministrationException("Customer default changed. Refresh the EWT selection.",409);
            }
            if(selection.CodeId==null) { SetSnapshot(invoice,selection,null,null,null); return; }
            var code=(await db.SalesEwtCodes.FromSqlInterpolated($"SELECT * FROM salesewtcode WHERE Id={selection.CodeId.Value} AND UserConfigId={invoice.UserConfigId} FOR UPDATE").AsNoTracking().ToArrayAsync()).SingleOrDefault();
            if(code==null || !code.IsActive || code.Revision!=selection.CodeRevision) throw new AdministrationException("EWT code changed. Reload and review it.",409);
            if(!selection.AllLinesEligible || (selection.State!="CustomerDefault" && selection.ReviewedCustomerId!=invoice.CustomerId)) throw new AdministrationException("Review the EWT code and confirm all invoice lines are eligible.",400);
            var basis=Money((invoice.Amount??0)-invoice.SalesInvoiceDetails.Sum(l=>l.TaxAmount??0));
            if(basis<0) throw new AdministrationException("Invalid withholding base.",400);
            var amount=Money(basis*code.Rate/100m);
            SetSnapshot(invoice,selection,code,new SalesEwtPreview { Base=basis, Rate=code.Rate, Amount=amount, NetAmountPayable=Money(invoice.Amount??0)-amount },null);
        }

        private static void SetSnapshot(SalesInvoice invoice, SalesEwtSelection selection, SalesEwtCode code,
            SalesEwtPreview result, SalesInvoice existing)
        {
            invoice.SalesEwtCodeId = code?.Id;
            invoice.EwtSelectionState = code == null && selection.State == "CustomerDefault" ? null : selection.State;
            invoice.EwtCodeRevision = code?.Revision;
            invoice.EwtCode = code?.Code; invoice.EwtDescription = code?.Description; invoice.EwtAtc = code?.Atc;
            invoice.EwtRate = result?.Rate; invoice.EwtBase = result?.Base; invoice.ExpectedEwtAmount = result?.Amount;
            invoice.NetAmountPayable = result?.NetAmountPayable; invoice.EwtCalculationVersion = code == null ? null : 1;
            invoice.EwtRevision = (existing?.EwtRevision ?? 0) + 1;
            if (invoice.Status == 1) invoice.PostedDate = existing?.PostedDate ?? DateTime.UtcNow;
        }

        private static async Task ValidateJournals(negosuiteContext db, SalesInvoice invoice, IDictionary<int, TaxRate> taxes)
        {
            var config = await db.Configs.AsNoTracking().SingleAsync(e => e.Id == invoice.UserConfigId);
            var journals = invoice.JournalEntries.Where(e => e.Deleted != true).ToArray();
            var ar = journals.Where(e => e.AccountId == config.ARTradeAccountId).ToArray();
            if (ar.Length != 1 || ar[0].Nature != "D" || Money(ar[0].Amount) != Money(invoice.Amount ?? 0) ||
                decimal.Round(ar[0].Amount, 2) != Money(invoice.Amount ?? 0) ||
                decimal.Round(ar[0].Balance, 2) != Money(invoice.Amount ?? 0) ||
                Money(ar[0].Balance) != Money(invoice.Amount ?? 0) || Money(invoice.Balance ?? 0) != Money(invoice.Amount ?? 0))
                throw new SalesEwtValidationException("Charge Invoice A/R must equal the full invoice total; expected EWT does not reduce A/R.");
            if (journals.Any(e => e.UserConfigId != invoice.UserConfigId || e.CustomerId != invoice.CustomerId || e.Status != 1 || e.Amount < 0 ||
                    (e.Nature != "D" && e.Nature != "C")) ||
                journals.Sum(e => e.Nature == "D" ? decimal.Round(e.Amount, 2) : -decimal.Round(e.Amount, 2)) != 0)
                throw new SalesEwtValidationException("Invoice journals must balance and belong to the invoice company/customer.");
            if (config.CreditableWithholdingTaxReceivableAccountId.HasValue && journals.Any(e => e.AccountId == config.CreditableWithholdingTaxReceivableAccountId))
                throw new SalesEwtValidationException("Expected EWT cannot post to CWT receivable at invoice posting.");
            var itemIds = invoice.SalesInvoiceDetails.Where(e => e.Deleted != true).Select(e => e.ItemId).Distinct().ToArray();
            var items = await db.Items.AsNoTracking().Where(e => itemIds.Contains(e.Id) && e.UserConfigId == invoice.UserConfigId).ToDictionaryAsync(e => e.Id);
            var expectedCredits = new Dictionary<int, decimal>();
            void Add(int? account, decimal amount)
            {
                if (!account.HasValue) throw new SalesEwtValidationException("Missing sales or output VAT account.");
                expectedCredits[account.Value] = expectedCredits.GetValueOrDefault(account.Value) + amount;
            }
            var salesCredits = SalesInvoiceCredits.Calculate(invoice, config, items, taxes);
            foreach (var sales in salesCredits.Amounts) Add(sales.Key, sales.Value);
            foreach (var line in invoice.SalesInvoiceDetails.Where(e => e.Deleted != true))
            {
                if (!items.TryGetValue(line.ItemId, out var item)) throw new SalesEwtValidationException("Invoice item does not belong to this company.");
            }
            // The invoice UI and monetary normalizer round each VAT-code total before
            // posting. Several codes may share the same output-tax account.
            foreach (var group in invoice.SalesInvoiceDetails.Where(e => e.Deleted != true && e.TaxRateId.HasValue).GroupBy(e => e.TaxRateId.Value))
            {
                var amount = Money(group.Sum(e => e.TaxAmount ?? 0));
                if (amount != 0) Add(taxes[group.Key].TaxAccountId, amount);
            }
            foreach (var expected in expectedCredits)
                if (Money(journals.Where(e => e.AccountId == expected.Key && e.Nature == "C").Sum(e => e.Amount)) != Money(expected.Value))
                    throw new SalesEwtValidationException("Sales or output VAT journals differ from the invoice calculation.");
            if (config.DiscountAccountId.HasValue && Money(journals.Where(e => e.AccountId == config.DiscountAccountId && e.Nature == "D").Sum(e => e.Amount)) != Money(invoice.DiscountAmount ?? 0))
                throw new SalesEwtValidationException("Discount journal does not match the invoice discount.");
        }
    }
}
