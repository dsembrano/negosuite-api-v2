using System;
using System.Linq;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;
using static negosuite_api.Services.AdministrationSupport;
namespace negosuite_api.Services;
public static class SalesEwtGuards
{
 public static async Task LegacyWrite(negosuiteContext db, string controller, int company, int id, object input, CancellationToken ct)
 {
  if(controller=="SalesInvoicesController" && id>0)
   Require(!await db.SalesEwtAllocations.AnyAsync(a=>a.UserConfigId==company&&a.SalesInvoiceId==id,ct), "This invoice has EWT settlement history. Correct the receipt before changing the invoice.",409);
  if(controller=="SalesInvoicePaymentsController" && id>0)
   Require(!await db.SalesEwtAllocations.AnyAsync(a=>a.UserConfigId==company&&a.SalesInvoicePaymentId==id,ct), SalesEwtFoundation.NotEnabled,409);
  if(controller is not ("SalesInvoicePaymentsController" or "GeneralJournalsController")) return;
  var rows=input?.GetType().GetProperty("JournalEntries")?.GetValue(input) as IEnumerable;
  if(rows==null)return;
  foreach(var row in rows) {
   var target=row?.GetType().GetProperty("PaymentToJournalEntryId")?.GetValue(row) as int?;
   if(!target.HasValue)continue;
   var invoice=await db.JournalEntries.Where(j=>j.UserConfigId==company&&j.Id==target).Select(j=>j.SalesInvoiceId).SingleOrDefaultAsync(ct);
   if(invoice.HasValue) Require(!await SalesEwtFoundation.ReceiptProtected(db,invoice.Value),SalesEwtFoundation.NotEnabled,409);
  }
 }
}
