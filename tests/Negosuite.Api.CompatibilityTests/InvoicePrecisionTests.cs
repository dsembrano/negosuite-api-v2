using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;
using negosuite_api.Services;
using Xunit;
namespace Negosuite.Api.CompatibilityTests;
public class InvoicePrecisionTests
{
    [Fact] public void Monetary_rounding_preserves_discounts_payments_and_rejects_unrelated_errors()
    {
        int count=0;
        void Check(bool ok,string label) { if(!ok) throw new Exception(label); count++; Console.WriteLine("PASS "+label); }
        void Reject(Action action,string label) { try {action();} catch(SalesEwtValidationException) {Check(true,label);return;} throw new Exception("Expected rejection: "+label); }
        SalesInvoice Invoice(decimal total=1700.0032m,decimal sales=1517.86m,decimal vat=182.1432m) => new() {
            UserConfigId=1,CustomerId=1,InvoiceNo="PRECISION",Status=1,Amount=total,Balance=total,InvoiceDate=new DateTime(2026,11,24),
            Taxes=JsonSerializer.Serialize(new[]{new {amount=vat,taxRate=new {taxAccountId=3}}}),
            JournalEntries=new List<JournalEntry> {
                new() {UserConfigId=1,CustomerId=1,AccountId=1,Nature="D",Source="SI",Status=1,ReferenceNo="PRECISION",Amount=total,Balance=total},
                new() {UserConfigId=1,CustomerId=1,AccountId=4,Nature="C",Source="SI",Status=1,ReferenceNo="PRECISION",Amount=sales,Balance=sales},
                new() {UserConfigId=1,CustomerId=1,AccountId=3,Nature="C",Source="SI",Status=1,ReferenceNo="PRECISION",Amount=vat,Balance=vat}
            }
        };
        var invoice=Invoice();
        invoice.SalesInvoiceDetails.Add(new SalesInvoiceDetail {Quantity=3.125m,Rate=543.2109m,TaxAmount=182.1432m});
        SalesInvoicePrecision.Normalize(invoice,1);
        Check(invoice.Amount==1700 && invoice.Balance==1700,"Fractional invoice header normalized");
        Check(invoice.JournalEntries.First().Amount==1700 && invoice.JournalEntries.First().Balance==1700,"Original A/R equals full invoice");
        Check(invoice.Taxes.Contains("182.14"),"Saved VAT normalized");
        Check(invoice.SalesInvoiceDetails.First().Rate==543.2109m && invoice.SalesInvoiceDetails.First().TaxAmount==182.1432m,"Unit and intermediate precision preserved");
        invoice=Invoice(.045m,.04m,.005m); SalesInvoicePrecision.Normalize(invoice,1);
        Check(invoice.Amount==.05m && invoice.JournalEntries.Last().Amount==.01m,"Midpoints round away from zero consistently");
        invoice=Invoice(112000,100000,12000); SalesInvoicePrecision.Normalize(invoice,1);
        Check(invoice.Amount==112000,"VAT-exclusive example unchanged");
        invoice=Invoice(100800,90000,10800); invoice.DiscountAmount=10000; SalesInvoicePrecision.Normalize(invoice,1);
        Check(invoice.Amount==100800 && invoice.DiscountAmount==10000,"After-discount totals retained");
        invoice=Invoice(105800,95000,10800); SalesInvoicePrecision.Normalize(invoice,1);
        Check(invoice.Amount==105800,"Mixed taxable and zero-tax sales totals retained");
        invoice=Invoice(); invoice.Balance-=100; invoice.JournalEntries.First().Balance-=100;
        SalesInvoicePrecision.Normalize(invoice,1,100);
        Check(invoice.Balance==1600 && invoice.JournalEntries.First().Balance==1600,"Partial-payment allocation retained");
        invoice=Invoice(); invoice.Balance-=1700; invoice.JournalEntries.First().Balance-=1700;
        SalesInvoicePrecision.Normalize(invoice,1,1700);
        Check(invoice.Balance==0,"Full payment leaves no fractional residual");
        invoice=Invoice(); Reject(()=>SalesInvoicePrecision.Normalize(invoice,1,100),"Stale client balance rejected");
        invoice=Invoice(); Reject(()=>SalesInvoicePrecision.Normalize(invoice,1,1800),"Overpaid edited total rejected");
        invoice=Invoice(); invoice.JournalEntries.Last().Amount+=.01m;
        Reject(()=>SalesInvoicePrecision.Normalize(invoice,1),"Unbalanced rounded posting rejected");
        invoice=Invoice(); invoice.Taxes="[]bad";
        Reject(()=>SalesInvoicePrecision.Normalize(invoice,1),"Invalid saved VAT rejected");
        invoice=Invoice(); invoice.Taxes="[{\"amount\":182.15,\"taxRate\":{\"taxAccountId\":3}}]";
        Reject(()=>SalesInvoicePrecision.Normalize(invoice,1),"Tax snapshot and journal mismatch rejected");
        invoice=Invoice(); invoice.Status=0; invoice.JournalEntries.Clear(); SalesInvoicePrecision.Normalize(invoice,1);
        Check(invoice.Amount==1700,"Draft monetary values normalized without complete journals");

        var screenshotAmounts = new decimal[] {8900,900,1250,6500,750,1000,600};
        var screenshot = Invoice(19900,17767.85m,2132.142m); screenshot.IsTaxExclusive=false;
        screenshot.SalesInvoiceDetails=screenshotAmounts.Select(a=>new SalesInvoiceDetail {
            ItemId=1,Quantity=1,Rate=a,Amount=a,TaxRateId=1,DiscountAmount=0,
            TaxAmount=SalesInvoicePrecision.Money(a/1.12m)*.12m
        }).ToList();
        var itemMap=new Dictionary<int,Item>{{1,new Item {Id=1,SalesAccountId=4}}};
        var taxMap=new Dictionary<int,TaxRate>{{1,new TaxRate {Id=1,Rate=12,TaxAccountId=3}}};
        var cfg=new Config {ARTradeAccountId=1};
        var credits=SalesInvoiceCredits.Calculate(screenshot,cfg,itemMap,taxMap);
        SalesInvoiceCredits.Reconcile(screenshot,credits);
        SalesInvoicePrecision.Normalize(screenshot,1);
        Check(screenshot.Amount==19900 && screenshot.JournalEntries.Single(e=>e.AccountId==4).Amount==17767.86m,
            "Seven screenshot lines post sales 17767.86 without changing invoice total");
        Check(screenshot.JournalEntries.Sum(e=>e.Nature=="D"?e.Amount:-e.Amount)==0 &&
            screenshot.JournalEntries.Single(e=>e.AccountId==3).Amount==2132.14m,"Screenshot VAT retained and journal balanced");
        var ewt=SalesEwtInvoices.Calculate(screenshot,new SalesEwtCode {Code="1%",Rate=1},taxMap);
        Check(ewt.Base==17767.86m && ewt.Amount==177.68m,"Screenshot EWT uses aggregate VAT-exclusive base");
        screenshot.JournalEntries.Single(e=>e.AccountId==4).Amount=17767.80m;
        Reject(()=>SalesInvoiceCredits.Reconcile(screenshot,credits),"Unrelated sales discrepancy is not hidden by rounding correction");
        screenshot.Amount=19901;
        Reject(()=>SalesInvoiceCredits.Calculate(screenshot,cfg,itemMap,taxMap),"Header mismatch cannot be treated as rounding");
    }
    [MySqlFact]
    public async Task Non_ewt_create_and_edit_round_money_and_keep_line_precision()
    {
        await using var f=await BillPaymentTests.Fixture.Start();var db=f.Db;var client=f.Host.Client;var company=f.Company.Id;
        var sales=new Account{UserConfigId=company,Code="SALES",Name="Sales",CategoryId=f.Account.CategoryId};
        var vat=new Account{UserConfigId=company,Code="VAT",Name="VAT",CategoryId=f.Account.CategoryId};
        var buyer=new Customer{UserConfigId=company,Name="Precision buyer",Status=true};db.AddRange(sales,vat,buyer);await db.SaveChangesAsync();
        f.Company.ARTradeAccountId=f.Account.Id;f.Item.SalesAccountId=sales.Id;f.Item.TrackInventory=false;
        var tax=new TaxRate{UserConfigId=company,Name="VAT",Rate=12,TaxAccountId=vat.Id,ApplyToSalesOrPurchase="S"};db.Add(tax);await db.SaveChangesAsync();
        object Journal(int account,string nature,decimal amount)=>new{userConfigId=company,customerId=buyer.Id,accountId=account,nature,amount,balance=amount,status=1,source="SI",journalDate="2026-12-01",responsibilityCenterEntry="[]"};
        var request=new{userConfigId=company,customerId=buyer.Id,invoiceNo="PRECISION",invoiceDate="2026-12-01",dueDate="2026-12-31",status=1,isTaxExclusive=true,discountPercent=0,discountAmount=0,amount=1700.0032m,balance=1700.0032m,responsibilityCenterEntry="[]",taxes=JsonSerializer.Serialize(new[]{new{amount=182.1432m,taxRate=new{taxAccountId=vat.Id}}}),salesInvoiceDetails=new[]{new{itemId=f.Item.Id,quantity=1,rate=1517.86m,amount=1517.86m,taxRateId=tax.Id,taxAmount=182.1432m,discountAmount=0,status=1}},journalEntries=new[]{Journal(f.Account.Id,"D",1700.0032m),Journal(sales.Id,"C",1517.86m),Journal(vat.Id,"C",182.1432m)}};
        var created=await client.PostAsJsonAsync("/api/sales-invoices",request);Assert.True(created.IsSuccessStatusCode,await created.Content.ReadAsStringAsync());
        var id=(await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var saved=JsonNode.Parse(await client.GetStringAsync($"/api/sales-invoices/{id}"));
        Assert.Equal(1700m,saved["amount"].GetValue<decimal>());Assert.Equal(1700m,saved["balance"].GetValue<decimal>());
        Assert.Equal(182.1432m,saved["salesInvoiceDetails"][0]["taxAmount"].GetValue<decimal>());
        saved["notes"]="Edited without EWT";
        var edited=await client.PutAsJsonAsync($"/api/sales-invoices/{id}",saved);Assert.True(edited.IsSuccessStatusCode,await edited.Content.ReadAsStringAsync());
        db.ChangeTracker.Clear();var entries=await db.JournalEntries.Where(j=>j.SalesInvoiceId==id).ToArrayAsync();
        Assert.Equal(0,entries.Sum(j=>j.Nature=="D"?j.Amount:-j.Amount));Assert.All(entries,j=>Assert.Equal(SalesInvoicePrecision.Money(j.Amount),j.Amount));
        var preview=await client.PostAsJsonAsync("/api/ar-precision-cleanup/preview",new{userConfigId=company,from="2026-01-01",to="2026-12-31"});
        Assert.True(preview.IsSuccessStatusCode,await preview.Content.ReadAsStringAsync());Assert.Empty((await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("rows").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync("/api/ar-precision-cleanup/preview",new{userConfigId=f.Other.Id,from="2026-01-01",to="2026-12-31"})).StatusCode);
        Assert.Equal(HttpStatusCode.OK,(await client.GetAsync($"/api/ar-precision-cleanup/batches?userConfigId={company}")).StatusCode);
    }
    [Fact]
    public void Workflow_partial_slices_remain_cents_and_sum_to_source()
    {
        decimal sum=0;
        for(var used=0;used<3;used++) {var amount=SalesReturnSourceService.Portion(1700m,used,1,3);Assert.Equal(SalesInvoicePrecision.Money(amount),amount);sum+=amount;}
        Assert.Equal(1700m,sum);
    }
}