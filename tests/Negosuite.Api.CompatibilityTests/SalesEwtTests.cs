using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;
using negosuite_api.Services;
using Xunit;
namespace Negosuite.Api.CompatibilityTests;
public class SalesEwtTests
{
 [Fact] public void Legacy_017895_midpoint_is_accepted_but_changed_VAT_is_rejected()
 {
  var invoice=new SalesInvoice {Amount=36936,DiscountAmount=0,DiscountPercent=0,IsTaxExclusive=false,HasItemLevelDiscount=false};
  var rates=new[]{2821.5m,8669.7m,14004.9m,1385.1m};var quantities=new[]{1,2,1,2};var vat=new[]{302.304m,1857.7932m,1500.5244m,296.8068m};
  for(var i=0;i<4;i++)invoice.SalesInvoiceDetails.Add(new(){Quantity=quantities[i],Rate=rates[i],Amount=quantities[i]*rates[i],TaxRateId=7,TaxAmount=vat[i],DiscountAmount=0});
  var taxes=new Dictionary<int,TaxRate>{{7,new(){Id=7,Rate=12}}};var code=new SalesEwtCode{Rate=1};
  var result=SalesEwtInvoices.Calculate(invoice,code,taxes);Assert.Equal(32978.57m,result.Base);Assert.Equal(329.79m,result.Amount);Assert.Equal(36606.21m,result.NetAmountPayable);
  invoice.SalesInvoiceDetails.First().TaxAmount+=.01m;Assert.Throws<SalesEwtValidationException>(()=>SalesEwtInvoices.Calculate(invoice,code,taxes));
 }
 [MySqlFact] public async Task Shared_schema_invoice_snapshot_receipt_replay_edit_and_delete()
 {
  await using var f=await BillPaymentTests.Fixture.Start();var db=f.Db;var client=f.Host.Client;var company=f.Company.Id;
  f.Account.Category.Type="Asset";
  Account Account(string name,string type)=>new(){UserConfigId=company,Name=name,Code=name,Category=new(){UserConfigId=company,Name=name,Type=type}};
  var sales=Account("Sales","Income");var vat=Account("VAT","Liability");var cash=Account("Bank","Asset");var cwt=Account("CWT","Asset");db.Accounts.AddRange(sales,vat,cash,cwt);
  var buyer=new Customer{UserConfigId=company,Name="EWT buyer",Status=true};db.Customers.Add(buyer);await db.SaveChangesAsync();
  f.Company.ARTradeAccountId=f.Account.Id;f.Company.CreditableWithholdingTaxReceivableAccountId=cwt.Id;f.Item.SalesAccountId=sales.Id;f.Item.TrackInventory=false;
  var tax=new TaxRate{UserConfigId=company,Name="VAT",Rate=12,TaxAccountId=vat.Id};db.TaxRates.Add(tax);await db.SaveChangesAsync();
  async Task<JsonElement> Json(HttpResponseMessage response){var text=await response.Content.ReadAsStringAsync();Assert.True(response.IsSuccessStatusCode,$"{response.StatusCode}: {text}");return JsonDocument.Parse(text).RootElement.Clone();}
  var code=await Json(await client.PostAsJsonAsync("/api/sales-ewt-codes",new{userConfigId=company,code="EWT01",description="Sales withholding",rate=1,isActive=true}));var codeId=code.GetProperty("id").GetInt32();
  object Selection(string state="ManualSelection",int? id=null)=>new{codeId=id??codeId,state,codeRevision=1,invoiceRevision=0,reviewedCustomerId=buyer.Id,allLinesEligible=true};
  object Journal(int account,string nature,decimal amount)=>new{userConfigId=company,customerId=buyer.Id,accountId=account,nature,amount,balance=amount,status=1,source="SI",journalDate="2026-12-01",responsibilityCenterEntry="[]"};
  var invoice=new{userConfigId=company,customerId=buyer.Id,invoiceNo="EWT-test",invoiceDate="2026-12-01",dueDate="2026-12-31",paymentTermId=f.Term.Id,status=1,isTaxExclusive=true,hasItemLevelDiscount=false,discountPercent=0,discountAmount=0,amount=112000,balance=112000,responsibilityCenterEntry="[]",ewtSelection=Selection(),salesInvoiceDetails=new[]{new{itemId=f.Item.Id,quantity=1,rate=100000,amount=100000,taxRateId=tax.Id,taxAmount=12000,discountAmount=0,status=1}},journalEntries=new[]{Journal(f.Account.Id,"D",112000),Journal(sales.Id,"C",100000),Journal(vat.Id,"C",12000)}};
  var preview=await Json(await client.PostAsJsonAsync("/api/sales-invoices/ewt-preview",invoice));Assert.Equal(1000,preview.GetProperty("amount").GetDecimal());
  var posted=await Json(await client.PostAsJsonAsync("/api/sales-invoices",invoice));var invoiceId=posted.GetProperty("id").GetInt32();
  var saved=await Json(await client.GetAsync($"/api/sales-invoices/{invoiceId}"));Assert.Equal(112000,saved.GetProperty("balance").GetDecimal());Assert.Equal(1000,saved.GetProperty("expectedEwtAmount").GetDecimal());
  var arId=saved.GetProperty("journalEntries").EnumerateArray().Single(j=>j.GetProperty("accountId").GetInt32()==f.Account.Id).GetProperty("id").GetInt32();
  // Multiple VAT codes sharing an output account must round per code, not once per account.
  var reducedTax=new TaxRate{UserConfigId=company,Name="Other VAT",Rate=1,TaxAccountId=vat.Id};db.TaxRates.Add(reducedTax);await db.SaveChangesAsync();
  var mixed=await Json(await client.PostAsJsonAsync("/api/sales-invoices",new{userConfigId=company,customerId=buyer.Id,invoiceNo="EWT-mixed-VAT",invoiceDate="2026-12-01",dueDate="2026-12-31",status=1,isTaxExclusive=true,discountPercent=0,discountAmount=0,amount=213.54m,balance=213.54m,responsibilityCenterEntry="[]",ewtSelection=Selection(),salesInvoiceDetails=new[]{new{itemId=f.Item.Id,quantity=1,rate=100.04m,amount=100.04m,taxRateId=tax.Id,taxAmount=12.0048m,discountAmount=0,status=1},new{itemId=f.Item.Id,quantity=1,rate=100.49m,amount=100.49m,taxRateId=reducedTax.Id,taxAmount=1.0049m,discountAmount=0,status=1}},journalEntries=new[]{Journal(f.Account.Id,"D",213.54m),Journal(sales.Id,"C",200.54m),Journal(vat.Id,"C",13)}}));
  Assert.Equal(2.01m,mixed.GetProperty("expectedEwtAmount").GetDecimal());
  await Json(await client.PutAsJsonAsync($"/api/sales-ewt-codes/{codeId}",new{userConfigId=company,code="EWT01",description="New rate",rate=2,isActive=false,revision=1}));
  saved=await Json(await client.GetAsync($"/api/sales-invoices/{invoiceId}"));Assert.Equal(1,saved.GetProperty("ewtRate").GetDecimal());Assert.Equal(111000,saved.GetProperty("netAmountPayable").GetDecimal());
  async Task<JsonElement> Unpaid(decimal expected, int revision)
  {
   var criteria=Uri.EscapeDataString(JsonSerializer.Serialize(new{userConfigId=company,accountId=f.Account.Id,customerId=buyer.Id}));
   JsonElement row=default;
   foreach(var paging in new[]{"","&pageNumber=1&pageSize=200"})
   {
    var response=await Json(await client.GetAsync("/api/journal-entries/unpaid-invoices?criteria="+criteria+paging));
    var rows=paging==""?response:response.GetProperty("items");
    row=rows.EnumerateArray().Single(r=>r.GetProperty("salesInvoiceId").GetInt32()==invoiceId);
    Assert.True(row.GetProperty("hasEwt").GetBoolean());
    Assert.Equal(revision,row.GetProperty("ewtRevision").GetInt32());
    Assert.Equal(revision,row.GetProperty("ewtInvoiceRevision").GetInt32());
    Assert.Equal(expected,row.GetProperty("remainingEwt").GetDecimal());
    Assert.Equal(expected,row.GetProperty("remainingExpectedEwt").GetDecimal());
   }
   return row;
  }
  var unpaid=await Unpaid(1000,saved.GetProperty("ewtRevision").GetInt32());
  var receipt=new{userConfigId=company,requestKey="ewt-test-key",salesInvoiceId=invoiceId,invoiceRevision=unpaid.GetProperty("ewtRevision").GetInt32(),customerId=buyer.Id,referenceNo="PR-EWT",referenceDate="2026-12-01",depositToAccountId=cash.Id,paymentModeId=f.Mode.Id,cashAmount=111000,ewtAmount=unpaid.GetProperty("remainingEwt").GetDecimal(),withholdingAccountId=cwt.Id,responsibilityCenterEntry="[]"};
  var paid=await Json(await client.PostAsJsonAsync("/api/sales-invoice-payments/ewt",receipt));var receiptId=paid.GetProperty("id").GetInt32();Assert.Equal(1000,paid.GetProperty("confirmedEwtAmount").GetDecimal());
  Assert.Equal(receiptId,(await Json(await client.PostAsJsonAsync("/api/sales-invoice-payments/ewt",receipt))).GetProperty("id").GetInt32());
  db.ChangeTracker.Clear();Assert.Equal(0,(await db.SalesInvoices.FindAsync(invoiceId)).Balance);Assert.Equal(0,(await db.JournalEntries.FindAsync(arId)).Balance);Assert.Single(await db.SalesEwtAllocations.ToArrayAsync());Assert.Equal("Pending",Assert.Single(await db.SalesEwtCertificates.ToArrayAsync()).Status);
  var allocation=paid.GetProperty("ewtAllocations")[0];var state=paid.GetProperty("ewtInvoiceStates")[0];
  var edited=await Json(await client.PutAsJsonAsync($"/api/sales-invoice-payments/{receiptId}/ewt",new{userConfigId=company,requestKey="edit-key",allocationRevision=allocation.GetProperty("revision").GetInt32(),customerId=buyer.Id,referenceNo="PR-EWT",referenceDate="2026-12-01",depositToAccountId=cash.Id,paymentModeId=f.Mode.Id,cashAmount=50000,responsibilityCenterEntry="[]",lines=new[]{new{journalEntryId=arId,invoiceRevision=state.GetProperty("invoiceRevision").GetInt32(),cashAmount=50000,adjustmentAmount=500,adjustmentNature="D",adjustmentAccountId=cwt.Id,isEwt=true}}}));
  db.ChangeTracker.Clear();Assert.Equal(61500,(await db.SalesInvoices.FindAsync(invoiceId)).Balance);Assert.Equal(500,edited.GetProperty("confirmedEwtAmount").GetDecimal());
  var latest=await Json(await client.GetAsync($"/api/sales-invoices/{invoiceId}"));
  await Unpaid(500,latest.GetProperty("ewtRevision").GetInt32());
  var excess=await client.PostAsJsonAsync("/api/sales-invoice-payments/ewt",new{userConfigId=company,requestKey="excess",salesInvoiceId=invoiceId,invoiceRevision=latest.GetProperty("ewtRevision").GetInt32(),customerId=buyer.Id,referenceNo="PR-EXCESS",referenceDate="2026-12-01",cashAmount=0,ewtAmount=501,withholdingAccountId=cwt.Id});
  Assert.Equal(HttpStatusCode.BadRequest,excess.StatusCode);Assert.Contains("remaining",await excess.Content.ReadAsStringAsync());
  var rev=edited.GetProperty("ewtAllocations")[0].GetProperty("revision").GetInt32();var deleted=await client.DeleteAsync($"/api/sales-invoice-payments/{receiptId}/ewt?userConfigId={company}&revision={rev}");Assert.True(deleted.IsSuccessStatusCode,await deleted.Content.ReadAsStringAsync());
  db.ChangeTracker.Clear();Assert.Equal(112000,(await db.SalesInvoices.FindAsync(invoiceId)).Balance);Assert.Equal(112000,(await db.JournalEntries.FindAsync(arId)).Balance);
  Assert.Equal(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync("/api/sales-ewt-codes",new{userConfigId=f.Other.Id,code="OTHER",description="Denied",rate=1,isActive=true})).StatusCode);
 }
}
