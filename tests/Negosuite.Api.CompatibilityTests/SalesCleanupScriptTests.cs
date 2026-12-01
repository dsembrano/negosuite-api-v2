using System.Data;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using negosuite_api.Models;
using Xunit;

namespace Negosuite.Api.CompatibilityTests;

public class SalesCleanupScriptTests
{
    static readonly DateTime Cutoff=new(2026,10,1);
    static async Task<MySqlConnection> Install(SalesReturnTests.Fixture f)
    {
        var c=new MySqlConnection(f.Db.Database.GetConnectionString());await c.OpenAsync();
        var root=Directory.GetCurrentDirectory();while(!File.Exists(Path.Combine(root,"negosuite-api.csproj")))root=Directory.GetParent(root)!.FullName;
        var sql=await File.ReadAllTextAsync(Path.Combine(root,"Db","maintenance","delete_sales_after_2026_10_01.sql"));
        sql=sql[..sql.IndexOf("CALL MaintenancePurgeSalesAfter(",StringComparison.Ordinal)]+"\nDELIMITER ;\n";
        new MySqlScript(c,sql).Execute();return c;
    }
    static async Task<string> Run(MySqlConnection c,string mode,string confirmation="DELETE SALES ALL COMPANIES")
    {
        using var cmd=new MySqlCommand("CALL MaintenancePurgeSalesAfter(@db,@date,@mode,@confirmation)",c){CommandTimeout=90};
        cmd.Parameters.AddWithValue("@db",c.Database);cmd.Parameters.AddWithValue("@date",Cutoff);cmd.Parameters.AddWithValue("@mode",mode);cmd.Parameters.AddWithValue("@confirmation",confirmation);
        var output=new StringBuilder();await using var reader=await cmd.ExecuteReaderAsync();
        do{while(await reader.ReadAsync()){for(var i=0;i<reader.FieldCount;i++)output.Append(reader.GetValue(i)).Append('|');output.AppendLine();}}while(await reader.NextResultAsync());
        return output.ToString();
    }
    static async Task<(int Order,int Invoice,int Delivery)> Pair(SalesReturnTests.Fixture f,bool cash)
    {
        var customer=await f.Db.Customers.Where(c=>c.UserConfigId==f.Base.Company.Id).Select(c=>c.Id).FirstAsync();
        var order=await f.Send(HttpMethod.Post,"/api/sales-workflow/SO",new{requestKey=Guid.NewGuid().ToString(),referenceDate=new DateTime(2026,10,2),customerId=customer,inventoryLocationId=f.Location,isTaxExclusive=true,lines=new[]{new{itemId=f.Base.Item.Id,quantity=2,rate=100,inventoryLocationId=f.Location}}});
        var id=order.GetProperty("id").GetInt32();await f.Send(HttpMethod.Post,$"/api/sales-workflow/SO/{id}/post",new{version=1});
        var invoice=await f.Send(HttpMethod.Post,$"/api/sales-workflow/SO/{id}/invoices",new{requestKey=Guid.NewGuid().ToString(),version=2,kind=cash?"SR":"SI",referenceDate=new DateTime(2026,10,2),dueDate=new DateTime(2026,10,2),paymentModeId=f.Base.Mode.Id,depositToAccountId=f.Cash.Id,lines=new[]{new{lineId=order.GetProperty("lines")[0].GetProperty("id").GetInt32(),quantity=1}}});
        return(id,invoice.GetProperty("id").GetInt32(),invoice.GetProperty("deliveryId").GetInt32());
    }

    [PagePreferenceTests.MySqlTheory,InlineData(false),InlineData(true)]
    public async Task Script_preview_and_rehearsal_preserve_data_delete_removes_sales_and_keeps_cutoff_and_purchases(bool cash)
    {
        await using var f=await SalesReturnTests.Fixture.Start(cash);await SalesWorkflowTests.Prepare(f,"DELIVERY");
        var pair=await Pair(f,cash);
        // A return to the original invoice exercises the protected-return delete order.
        var returned=await f.Send(HttpMethod.Post,"/api/sales-returns",f.Write(1));await f.Send(HttpMethod.Post,$"/api/sales-returns/{returned.GetProperty("id")}/post",new{version=1});
        var old=new SalesInvoice{UserConfigId=f.Base.Company.Id,CustomerId=await f.Db.Customers.Where(c=>c.UserConfigId==f.Base.Company.Id).Select(c=>c.Id).FirstAsync(),InvoiceNo="KEEP-CUTOFF",InvoiceDate=Cutoff.AddHours(23).AddMinutes(59),Status=1,Amount=100,Balance=100};
        var other=new SalesInvoice{UserConfigId=f.Base.Other.Id,CustomerId=old.CustomerId,InvoiceNo="DELETE-OTHER-COMPANY",InvoiceDate=Cutoff.AddDays(1),Status=0,Amount=1,Balance=1};
        f.Db.SalesInvoices.AddRange(old,other);await f.Db.SaveChangesAsync();
        var journals=await f.Db.JournalEntries.CountAsync();var bills=await f.Db.Bills.CountAsync();var items=await f.Db.Items.CountAsync();var sequence=await f.Db.TransactionSequences.SumAsync(s=>s.LastSequence);
        var net=await f.Db.Database.SqlQueryRaw<decimal>("SELECT COALESCE(SUM(QuantityIn-QuantityOut),0) AS Value FROM inventorytransaction").SingleAsync();
        await using var c=await Install(f);
        Assert.Contains("PREVIEW ONLY",await Run(c,"PREVIEW"));Assert.Equal(journals,await f.Db.JournalEntries.CountAsync());
        Assert.Contains("REHEARSAL PASSED",await Run(c,"REHEARSE"));Assert.Equal(journals,await f.Db.JournalEntries.CountAsync());Assert.True(await f.Db.SalesWorkflowDocuments.AnyAsync(d=>d.Id==pair.Delivery&&d.Status==1));
        Assert.Equal(net,await f.Db.Database.SqlQueryRaw<decimal>("SELECT COALESCE(SUM(QuantityIn-QuantityOut),0) AS Value FROM inventorytransaction").SingleAsync());
        await Assert.ThrowsAsync<MySqlException>(()=>Run(c,"DELETE",""));Assert.Equal(journals,await f.Db.JournalEntries.CountAsync());
        Assert.Contains("COMMITTED",await Run(c,"DELETE"));
        Assert.True(await f.Db.SalesInvoices.AnyAsync(i=>i.Id==old.Id&&i.Status==1));Assert.False(await f.Db.SalesInvoices.AnyAsync(i=>i.Id==other.Id));
        Assert.False(await f.Db.SalesWorkflowDocuments.AnyAsync());Assert.False(await f.Db.SalesWorkflowInvoices.AnyAsync());Assert.False(await f.Db.SalesPostingRecords.AnyAsync());Assert.False(await f.Db.DocumentRelationships.AnyAsync());Assert.False(await f.Db.SalesReturns.AnyAsync());
        Assert.False(await f.Db.JournalEntries.AnyAsync(j=>j.SalesInvoiceId!=null||j.SalesReceiptId!=null||j.SalesReturnId!=null||j.Source=="DR"));
        Assert.Equal(0,await f.Db.Database.SqlQueryRaw<decimal>("SELECT COALESCE(SUM(QuantityIn-QuantityOut),0) AS Value FROM inventorytransaction").SingleAsync());
        Assert.Equal(bills,await f.Db.Bills.CountAsync());Assert.Equal(items,await f.Db.Items.CountAsync());Assert.Equal(sequence,await f.Db.TransactionSequences.SumAsync(s=>s.LastSequence));
    }

    [MySqlFact] public async Task Script_restores_retained_invoice_balance_when_deleting_later_payment()
    {
        await using var f=await SalesReturnTests.Fixture.Start();await SalesWorkflowTests.Prepare(f,"INVOICE");
        var invoice=await f.Db.SalesInvoices.FindAsync(f.SourceId);invoice.InvoiceDate=Cutoff;invoice.Balance-=100;
        var target=await f.Db.JournalEntries.FindAsync(f.Target);target.Balance-=100;
        var payment=new SalesInvoicePayment{UserConfigId=invoice.UserConfigId,CustomerId=invoice.CustomerId,ReferenceNo="REMOVE-PAYMENT",ReferenceDate=Cutoff.AddDays(1),Status=1,Amount=100,Balance=0};
        payment.JournalEntries.Add(new(){UserConfigId=invoice.UserConfigId,CustomerId=invoice.CustomerId,ReferenceNo=payment.ReferenceNo,JournalDate=payment.ReferenceDate,Status=1,Source="PR",AccountId=target.AccountId,Nature="C",Amount=100,Balance=0,PaymentToJournalEntryId=target.Id});
        payment.JournalEntries.Add(new(){UserConfigId=invoice.UserConfigId,CustomerId=invoice.CustomerId,ReferenceNo=payment.ReferenceNo,JournalDate=payment.ReferenceDate,Status=1,Source="PR",AccountId=f.Cash.Id,Nature="D",Amount=100,Balance=100});
        f.Db.SalesInvoicePayments.Add(payment);await f.Db.SaveChangesAsync();
        await using var c=await Install(f);Assert.Contains("REHEARSAL PASSED",await Run(c,"REHEARSE"));
        Assert.Equal(908,await f.TargetBalance());await Run(c,"DELETE");Assert.Equal(1008,await f.TargetBalance());
        Assert.Equal(1008,await f.Db.SalesInvoices.AsNoTracking().Where(i=>i.Id==f.SourceId).Select(i=>i.Balance).SingleAsync());Assert.False(await f.Db.SalesInvoicePayments.AnyAsync());
    }

    [MySqlFact] public async Task Script_blocks_retained_payment_links_and_rolls_back_on_unknown_foreign_key()
    {
        await using var f=await SalesReturnTests.Fixture.Start();await SalesWorkflowTests.Prepare(f,"INVOICE");
        var invoice=await f.Db.SalesInvoices.FindAsync(f.SourceId);
        var retained=new SalesInvoicePayment{UserConfigId=invoice.UserConfigId,CustomerId=invoice.CustomerId,ReferenceNo="KEEP-PAYMENT",ReferenceDate=Cutoff,Status=0,Amount=1,Balance=0};
        retained.JournalEntries.Add(new(){UserConfigId=invoice.UserConfigId,ReferenceNo=retained.ReferenceNo,JournalDate=Cutoff,Status=0,Source="PR",AccountId=f.Base.Account.Id,Nature="C",Amount=1,Balance=0,PaymentToJournalEntryId=f.Target});f.Db.SalesInvoicePayments.Add(retained);await f.Db.SaveChangesAsync();
        await using var c=await Install(f);Assert.Contains("Retained journal applies",await Run(c,"PREVIEW"));await Assert.ThrowsAsync<MySqlException>(()=>Run(c,"DELETE"));Assert.True(await f.Db.SalesInvoices.AnyAsync(i=>i.Id==f.SourceId));
        await f.Db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM journalentry WHERE SalesInvoicePaymentId={retained.Id}");
        // Simulate an unrecognized installed extension. FK protection must roll back
        // all earlier DML, rather than orphan its reference or partially delete sales.
        await f.Db.Database.ExecuteSqlRawAsync("CREATE TABLE cleanup_extension (Id INT PRIMARY KEY,SalesInvoiceId INT NOT NULL,FOREIGN KEY (SalesInvoiceId) REFERENCES salesinvoice(Id)) ENGINE=InnoDB");
        await f.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO cleanup_extension VALUES (1,{f.SourceId})");var journals=await f.Db.JournalEntries.CountAsync();
        await Assert.ThrowsAsync<MySqlException>(()=>Run(c,"DELETE"));Assert.Equal(journals,await f.Db.JournalEntries.CountAsync());Assert.True(await f.Db.SalesInvoices.AnyAsync(i=>i.Id==f.SourceId&&i.Status==1));
    }
}
