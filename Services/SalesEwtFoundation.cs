using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;

namespace negosuite_api.Services
{
    public static class SalesEwtFoundation
    {
        public const string NotEnabled = "Use Payment Receipt Item Level Adjustment for this EWT invoice. Reopen the receipt in the updated form to edit or delete it with allocation tracking.";

        public static async Task<bool> ReceiptProtected(negosuiteContext db, int id)
            => await db.SalesInvoices.AnyAsync(e => e.Id == id &&
                (e.SalesEwtCodeId != null || e.ExpectedEwtAmount != null || e.EwtAtc != null)) ||
                await db.SalesEwtAllocations.AnyAsync(e => e.SalesInvoiceId == id);

        public static async Task<bool> ValidDefault(negosuiteContext db, int companyId, int? codeId)
            => !codeId.HasValue || await db.SalesEwtCodes.AnyAsync(e =>
                e.Id == codeId && e.UserConfigId == companyId && e.IsActive);

        public static async Task<bool> InvoiceProtected(negosuiteContext db, int id)
            => await db.SalesInvoices.AsNoTracking().Where(e => e.Id == id)
                .AnyAsync(e => e.SalesEwtCodeId != null || e.EwtSelectionState != null ||
                    e.EwtCodeRevision != null || e.EwtCode != null || e.EwtDescription != null ||
                    e.EwtAtc != null || e.EwtRate != null || e.EwtBase != null ||
                    e.ExpectedEwtAmount != null || e.NetAmountPayable != null ||
                    e.EwtCalculationVersion != null) ||
                await db.SalesEwtAllocations.AnyAsync(e => e.SalesInvoiceId == id);
    }
}
