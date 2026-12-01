using System.Net;
using System.Net.Http;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;
using Xunit;
namespace Negosuite.Api.CompatibilityTests;
public partial class SalesWorkflowTests
{
 [MySqlFact] public async Task Ewt_order_invoice_uses_source_base_and_keeps_full_AR()
 {
  await using var f=await SalesReturnTests.Fixture.Start();await Prepare(f,"INVOICE");
  var order=await f.Send(HttpMethod.Post,"/api/sales-workflow/SO",Order(f,3));var oid=order.GetProperty("id").GetInt32();var line=order.GetProperty("lines")[0].GetProperty("id").GetInt32();
  await f.Send(HttpMethod.Post,$"/api/sales-workflow/SO/{oid}/post",new{version=1});
  var customerId=order.GetProperty("customerId").GetInt32();
  var code=new SalesEwtCode{UserConfigId=f.Base.Company.Id,Code="WORKFLOW",Description="Workflow tax",Rate=1,IsActive=true,Revision=1,CreatedDate=DateTime.UtcNow};f.Db.SalesEwtCodes.Add(code);await f.Db.SaveChangesAsync();
  var customer=await f.Db.Customers.FindAsync(customerId);customer.DefaultSalesEwtCodeId=code.Id;await f.Db.SaveChangesAsync();
  var input=OrderInvoice(f,line,1);var url=$"/api/sales-workflow/SO/{oid}/invoices";
  await f.Reject(HttpMethod.Post,url,input,HttpStatusCode.Conflict);
  input.EwtSelection=new(){CodeId=code.Id,State="CustomerDefault",CodeRevision=1,AllLinesEligible=true};
  var result=await f.Send(HttpMethod.Post,url,input);var id=result.GetProperty("id").GetInt32();
  f.Db.ChangeTracker.Clear();var invoice=await f.Db.SalesInvoices.Include(i=>i.SalesInvoiceDetails).Include(i=>i.JournalEntries).SingleAsync(i=>i.Id==id);
  var expectedBase=decimal.Round(invoice.Amount.Value-invoice.SalesInvoiceDetails.Sum(l=>l.TaxAmount??0),2,MidpointRounding.AwayFromZero);
  Assert.Equal(expectedBase,invoice.EwtBase);Assert.Equal(decimal.Round(expectedBase*.01m,2,MidpointRounding.AwayFromZero),invoice.ExpectedEwtAmount);
  var ar=invoice.JournalEntries.Single(j=>j.AccountId==f.Base.Account.Id&&j.Nature=="D");Assert.Equal(invoice.Amount,ar.Amount);Assert.Equal(invoice.Amount,ar.Balance);
  var retry=await f.Send(HttpMethod.Post,url,input);Assert.Equal(id,retry.GetProperty("id").GetInt32());
 }
}
