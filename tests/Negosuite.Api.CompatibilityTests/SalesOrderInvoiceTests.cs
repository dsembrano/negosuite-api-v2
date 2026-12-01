using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Contracts.Transactions;
using Xunit;

namespace Negosuite.Api.CompatibilityTests;

public partial class SalesWorkflowTests
{
    static SalesOrderInvoiceWrite OrderInvoice(SalesReturnTests.Fixture f,int line,decimal quantity,bool cash=false)=>new()
    {
        RequestKey=Guid.NewGuid().ToString(),Version=2,Kind=cash?"SR":"SI",ReferenceDate=DateTime.Today,
        DueDate=DateTime.Today,PaymentModeId=f.Base.Mode.Id,DepositToAccountId=f.Cash.Id,
        Lines=new(){new(){LineId=line,Quantity=quantity}}
    };

    [PagePreferenceTests.MySqlTheory,InlineData("DELIVERY",false),InlineData("DELIVERY",true),InlineData("INVOICE",false),InlineData("INVOICE",true)]
    public async Task Order_invoice_posts_linked_pair_once_and_preserves_partial_fulfillment(string point,bool cash)
    {
        await using var f=await SalesReturnTests.Fixture.Start();await Prepare(f,point);await InstallPurchaseViews(f);
        var order=await f.Send(HttpMethod.Post,"/api/sales-workflow/SO",Order(f,3));var oid=order.GetProperty("id").GetInt32();var line=order.GetProperty("lines")[0].GetProperty("id").GetInt32();
        await f.Send(HttpMethod.Post,$"/api/sales-workflow/SO/{oid}/post",new{version=1});
        var input=OrderInvoice(f,line,1,cash);var originalKey=input.RequestKey;var url=$"/api/sales-workflow/SO/{oid}/invoices";
        var invoice=await f.Send(HttpMethod.Post,url,input);var iid=invoice.GetProperty("id").GetInt32();var did=invoice.GetProperty("deliveryId").GetInt32();
        Assert.Equal(1,invoice.GetProperty("status").GetInt32());Assert.Equal(1,invoice.GetProperty("deliveryStatus").GetInt32());
        var retry=await f.Send(HttpMethod.Post,url,input);Assert.Equal(invoice.ToString(),retry.ToString());
        Assert.Equal(-1,await Net(f));
        Assert.Equal(80,await (from p in f.Db.SalesPostingRecords where p.Effect=="cost" join j in f.Db.JournalEntries on p.JournalEntryId equals j.Id select j.Amount).SumAsync());
        Assert.Equal(point=="DELIVERY"?80:0,await f.Db.JournalEntries.Where(j=>j.Source=="DR"&&j.Nature=="D"&&j.Status==1).SumAsync(j=>j.Amount));
        var updated=await f.Send(HttpMethod.Get,$"/api/sales-workflow/SO/{oid}");Assert.Equal("PARTIALLY_INVOICED",updated.GetProperty("statusName").GetString());Assert.Equal(2,updated.GetProperty("lines")[0].GetProperty("remainingQuantity").GetDecimal());
        var printed=await f.Send(HttpMethod.Get,$"/api/sales-workflow/DR/{did}?print=true");Assert.Equal(100,printed.GetProperty("amount").GetDecimal());
        var history=await f.Send(HttpMethod.Get,$"/api/sales-workflow/SO/{oid}/related");Assert.Equal(3,history.GetProperty("documents").GetArrayLength());
        input.Lines[0].Quantity=2;await f.Reject(HttpMethod.Post,url,input,HttpStatusCode.Conflict);input.RequestKey=Guid.NewGuid().ToString();
        await f.Send(HttpMethod.Post,url,input);Assert.Equal(-3,await Net(f));
        updated=await f.Send(HttpMethod.Get,$"/api/sales-workflow/SO/{oid}");Assert.Equal("COMPLETED",updated.GetProperty("statusName").GetString());
        await f.Reject(HttpMethod.Post,url,OrderInvoice(f,line,1,cash),HttpStatusCode.Conflict);
        await f.Reject(HttpMethod.Post,$"/api/sales-workflow/DR/{did}/cancel",new{version=2,reason="Invoice exists"},HttpStatusCode.Conflict);
        await f.Send(HttpMethod.Post,$"/api/sales-workflow/{input.Kind}/{iid}/cancel",new{version=1,reason="Undo invoice"});Assert.Equal(-3,await Net(f));
        await f.Send(HttpMethod.Post,$"/api/sales-workflow/DR/{did}/cancel",new{version=2,reason="Undo delivery"});Assert.Equal(-2,await Net(f));
        input.RequestKey=originalKey;input.Lines[0].Quantity=1;retry=await f.Send(HttpMethod.Post,url,input);
        Assert.Equal(iid,retry.GetProperty("id").GetInt32());Assert.Equal(-1,retry.GetProperty("status").GetInt32());Assert.Equal(-1,retry.GetProperty("deliveryStatus").GetInt32());Assert.Equal(-2,await Net(f));
    }

    [MySqlFact] public async Task Order_invoice_failure_after_delivery_rolls_back_documents_stock_journals_and_numbers()
    {
        await using var f=await SalesReturnTests.Fixture.Start();await Prepare(f,"DELIVERY");
        var order=await f.Send(HttpMethod.Post,"/api/sales-workflow/SO",Order(f,3));var oid=order.GetProperty("id").GetInt32();var line=order.GetProperty("lines")[0].GetProperty("id").GetInt32();
        await f.Send(HttpMethod.Post,$"/api/sales-workflow/SO/{oid}/post",new{version=1});
        var journals=await f.Db.JournalEntries.CountAsync();var numbers=await f.Db.TransactionSequences.SumAsync(s=>s.LastSequence);
        var input=OrderInvoice(f,line,1,true);input.PaymentModeId=null;
        await f.Reject(HttpMethod.Post,$"/api/sales-workflow/SO/{oid}/invoices",input,HttpStatusCode.BadRequest);
        Assert.Equal(0,await f.Db.SalesWorkflowDocuments.CountAsync(d=>d.Kind=="DR"));Assert.Equal(0,await f.Db.SalesWorkflowInvoices.CountAsync());
        Assert.Equal(0,await f.Db.DocumentRelationships.CountAsync());Assert.Equal(0,await Net(f));Assert.Equal(journals,await f.Db.JournalEntries.CountAsync());Assert.Equal(numbers,await f.Db.TransactionSequences.SumAsync(s=>s.LastSequence));
        input.PaymentModeId=f.Base.Mode.Id;await f.Send(HttpMethod.Post,$"/api/sales-workflow/SO/{oid}/invoices",input);Assert.Equal(-1,await Net(f));
    }

    [MySqlFact] public async Task Concurrent_order_invoices_allow_only_one_fulfillment_and_retry_returns_same_pair()
    {
        await using var f=await SalesReturnTests.Fixture.Start();await Prepare(f,"INVOICE");
        var order=await f.Send(HttpMethod.Post,"/api/sales-workflow/SO",Order(f,2));var oid=order.GetProperty("id").GetInt32();var line=order.GetProperty("lines")[0].GetProperty("id").GetInt32();
        await f.Send(HttpMethod.Post,$"/api/sales-workflow/SO/{oid}/post",new{version=1});var url=$"/api/sales-workflow/SO/{oid}/invoices";
        var input=OrderInvoice(f,line,1);var retries=await Task.WhenAll(f.Base.Host.Client.PostAsJsonAsync(url,input),f.Base.Host.Client.PostAsJsonAsync(url,input));
        Assert.All(retries,r=>Assert.True(r.IsSuccessStatusCode));Assert.Equal(await retries[0].Content.ReadAsStringAsync(),await retries[1].Content.ReadAsStringAsync());Assert.Equal(-1,await Net(f));
        var races=await Task.WhenAll(f.Base.Host.Client.PostAsJsonAsync(url,OrderInvoice(f,line,1)),f.Base.Host.Client.PostAsJsonAsync(url,OrderInvoice(f,line,1)));
        Assert.Single(races,r=>r.IsSuccessStatusCode);Assert.Single(races,r=>r.StatusCode==HttpStatusCode.Conflict);Assert.Equal(-2,await Net(f));Assert.Equal(2,await f.Db.SalesWorkflowDocuments.CountAsync(d=>d.Kind=="DR"));
    }

    [MySqlFact] public async Task Order_invoice_rejects_existing_delivery_quantities_invalid_sources_and_missing_permissions()
    {
        await using var f=await SalesReturnTests.Fixture.Start();await Prepare(f,"INVOICE");
        var order=await f.Send(HttpMethod.Post,"/api/sales-workflow/SO",Order(f,3));var oid=order.GetProperty("id").GetInt32();var line=order.GetProperty("lines")[0].GetProperty("id").GetInt32();var url=$"/api/sales-workflow/SO/{oid}/invoices";
        await f.Reject(HttpMethod.Post,url,OrderInvoice(f,line,1),HttpStatusCode.Conflict);
        await f.Send(HttpMethod.Post,$"/api/sales-workflow/SO/{oid}/post",new{version=1});
        var delivery=await f.Send(HttpMethod.Post,"/api/sales-workflow/DR",Delivery(f,oid,line,2));await f.Send(HttpMethod.Post,$"/api/sales-workflow/DR/{delivery.GetProperty("id")}/post",new{version=1});
        await f.Reject(HttpMethod.Post,url,OrderInvoice(f,line,2),HttpStatusCode.Conflict);
        var input=OrderInvoice(f,line,1);input.Version=1;await f.Reject(HttpMethod.Post,url,input,HttpStatusCode.Conflict);input.Version=2;input.ReferenceDate=DateTime.Today.AddDays(-1);await f.Reject(HttpMethod.Post,url,input,HttpStatusCode.BadRequest);
        input=OrderInvoice(f,int.MaxValue,1);await f.Reject(HttpMethod.Post,url,input,HttpStatusCode.BadRequest);
        input=OrderInvoice(f,line,1);input.Lines.Add(new(){LineId=line,Quantity=1});await f.Reject(HttpMethod.Post,url,input,HttpStatusCode.BadRequest);
        f.Actor.UserRole.IsAdmin=false;f.Actor.UserRole.Permission="[{\"moduleId\":\"4110\",\"canCreate\":true},{\"moduleId\":\"4102\",\"canView\":true},{\"moduleId\":\"4103\",\"canEdit\":true}]";await f.Db.SaveChangesAsync();
        await f.Reject(HttpMethod.Post,url,OrderInvoice(f,line,1),HttpStatusCode.Forbidden);
        f.Actor.UserRole.IsAdmin=true;await f.Db.SaveChangesAsync();
        var cfg=await f.Send(HttpMethod.Get,"/api/sales-workflow/configuration");await f.Send(HttpMethod.Put,"/api/sales-workflow/configuration",new{version=cfg.GetProperty("version").GetInt64(),salesProcessingMode="BOTH",enableSalesQuotation=true,cogsRecognitionPoint="INVOICE",enableInventoryCommitment=true,allowNegativeInventory=false});
        await f.Reject(HttpMethod.Post,url,OrderInvoice(f,line,1),HttpStatusCode.Conflict);Assert.Equal(1,await f.Db.SalesWorkflowDocuments.CountAsync(d=>d.Kind=="DR"));Assert.Equal(-2,await Net(f));
    }
}
