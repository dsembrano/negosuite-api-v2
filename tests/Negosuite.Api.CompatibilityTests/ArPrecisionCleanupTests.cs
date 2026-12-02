using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using negosuite_api.Models;
using negosuite_api.Services;

namespace Negosuite.Api.CompatibilityTests;
public class ArPrecisionCleanupTests
{
    [MySqlFact] public async Task Historical_cleanup_preserves_accounting_and_audit()
    {
        int checks = 0;
        void Check(bool value, string label) { if (!value) throw new Exception(label); checks++; Console.WriteLine("PASS "+label); }
        var name = "ar_cleanup_" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
        var settings = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable("NEGOSUITE_PHASE3_MYSQL"));
        Xunit.Assert.Equal("127.0.0.1", settings.Server);
        Xunit.Assert.Equal(33316u, settings.Port);
        settings.Database = "mysql";
        using var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync();
        using (var command = new MySqlCommand($"CREATE DATABASE `{name}`",connection)) await command.ExecuteNonQueryAsync();
        connection.ChangeDatabase(name);
        var cs = new MySqlConnectionStringBuilder(settings.ConnectionString) { Database=name }.ConnectionString;
        negosuiteContext Db() => new(new DbContextOptionsBuilder<negosuiteContext>().UseMySQL(cs).Options);
        HttpContext Http(int user=1, string company="1") {
            var http = new DefaultHttpContext(); http.Request.Headers["configUuid"]=company == "1" ? "cleanup" : "other";
            http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] {new Claim("negosuite_user_id",user.ToString())},"test")); return http;
        }
        async Task Reject(Func<Task> action,string label) {
            try { await action(); } catch(SalesEwtValidationException) { Check(true,label); return; }
            throw new Exception("Expected rejection: "+label);
        }
        try {
            using(var db=Db()) {
                new MySqlScript(connection,db.Database.GenerateCreateScript()).Execute();
                new MySqlScript(connection,"DROP TABLE arprecisionbatch;").Execute();
                new MySqlScript(connection,File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures/004_ar_precision_cleanup.sql"))).Execute();
                Check(true,"Actual additive audit migration executes on fixture");
                db.Configs.AddRange(new Config {Id=1,Uuid="cleanup",CompanyName="Fixture"},new Config {Id=2,Uuid="other",CompanyName="Other"});
                await db.SaveChangesAsync();
                db.UserRoles.AddRange(new UserRole {Id=1,Name="Admin",IsAdmin=true},new UserRole {Id=2,Name="Clerk",UserConfigId=1});
                db.AccountCategories.Add(new AccountCategory {Id=1,Name="Fixture",UserConfigId=1,Type="Asset"});
                await db.SaveChangesAsync();
                db.Users.AddRange(new User {Id=1,ConfigId=1,UserRoleId=1,Name="Admin",Email="admin@fixture.invalid",Password="fixture",Status=true},new User {Id=2,ConfigId=1,UserRoleId=2,Name="Clerk",Email="clerk@fixture.invalid",Password="fixture",Status=true});
                foreach(var id in new[]{1,2,3,4}) db.Accounts.Add(new Account {Id=id,UserConfigId=1,CategoryId=1,Code=id.ToString(),Name="Account"+id});
                db.Customers.Add(new Customer {Id=1,UserConfigId=1,Name="Customer",Status=true});
                await db.SaveChangesAsync();
                (await db.Configs.FindAsync(1)).ARTradeAccountId=1;
                db.TaxRates.Add(new TaxRate {Id=1,UserConfigId=1,Name="VAT",Rate=12,TaxAccountId=3,ApplyToSalesOrPurchase="S"});
                await db.SaveChangesAsync();
            }
            async Task Seed(int id,decimal residual=.0032m) {
                using var db=Db();
                db.SalesInvoices.Add(new SalesInvoice {Id=id,UserConfigId=1,CustomerId=1,InvoiceNo="INV"+id,InvoiceDate=new DateTime(2023,4,20),Status=1,Amount=1700+residual,Balance=residual,Taxes="[{\"amount\":"+ (182.14m+residual).ToString(System.Globalization.CultureInfo.InvariantCulture)+",\"taxRate\":{\"taxAccountId\":3}}]"});
                db.SalesInvoicePayments.Add(new SalesInvoicePayment {Id=id,UserConfigId=1,CustomerId=1,Status=1,Amount=1700,ReferenceNo="PR"+id});
                await db.SaveChangesAsync();
                var ar=new JournalEntry {ReferenceNo="FIX"+id,UserConfigId=1,SalesInvoiceId=id,AccountId=1,CustomerId=1,Source="SI",Nature="D",Status=1,Amount=1700+residual,Balance=residual};
                db.JournalEntries.AddRange(ar,
                    new JournalEntry {ReferenceNo="FIX"+id,UserConfigId=1,SalesInvoiceId=id,AccountId=3,CustomerId=1,Source="SI",Nature="C",Status=1,Amount=182.14m+residual,Balance=182.14m+residual},
                    new JournalEntry {ReferenceNo="FIX"+id,UserConfigId=1,SalesInvoiceId=id,AccountId=4,CustomerId=1,Source="SI",Nature="C",Status=1,Amount=1517.86m,Balance=1517.86m});
                await db.SaveChangesAsync();
                db.JournalEntries.Add(new JournalEntry {ReferenceNo="FIX"+id,UserConfigId=1,SalesInvoicePaymentId=id,PaymentToJournalEntryId=ar.Id,AccountId=1,CustomerId=1,Source="PR",Nature="C",Status=1,Amount=1700,Balance=1700});
                await db.SaveChangesAsync();
            }
            async Task<ArPrecisionPreview[]> Preview() {
                using var db=Db();
                var result=await new ArPrecisionCleanup(db,Http()).Preview(new ArPrecisionFilter {UserConfigId=1,From=new DateTime(2023,1,1),To=new DateTime(2023,12,31)});
                return JsonSerializer.Deserialize<ArPrecisionPreview[]>(JsonSerializer.SerializeToElement(result).GetProperty("Rows").GetRawText());
            }
            ArPrecisionApply Request(ArPrecisionPreview row,string key) => new() {UserConfigId=1,RequestKey=key,Confirmation="APPLY SELECTED CORRECTIONS",Selections=new[]{new ArPrecisionSelection {InvoiceId=row.InvoiceId,Fingerprint=row.Fingerprint}}};
            async Task<ArPrecisionBatch> Apply(ArPrecisionApply request) { using var db=Db(); return await new ArPrecisionCleanup(db,Http()).Apply(request); }
            await Seed(1); await Seed(2,.01m); await Seed(3);
            var rows=await Preview();
            Check(rows.Single(r=>r.InvoiceId==1).Eligible,"Sample precision residual is eligible");
            Check(!rows.Single(r=>r.InvoiceId==2).Eligible,"Genuine cent balance is not written off");
            using(var db=Db()) Check((await db.SalesInvoices.FindAsync(1)).Amount==1700.0032m && !await db.ArPrecisionBatches.AnyAsync(),"Preview is read-only");
            using(var db=Db()) {
                await Reject(()=>new ArPrecisionCleanup(db,Http(2)).Preview(new ArPrecisionFilter {UserConfigId=1}),"Clerk denied");
                await Reject(()=>new ArPrecisionCleanup(db,Http(1,"2")).Preview(new ArPrecisionFilter {UserConfigId=1}),"Signed company mismatch denied");
            }
            var invalid=Request(rows[0],"invalid"); invalid.Confirmation="";
            await Reject(()=>Apply(invalid),"Explicit confirmation required");
            var request=Request(rows.Single(r=>r.InvoiceId==1),"sample");
            var batch=await Apply(request);
            using(var db=Db()) {
                var invoice=await db.SalesInvoices.FindAsync(1);
                var entries=await db.JournalEntries.Where(e=>e.SalesInvoiceId==1).ToArrayAsync();
                Check(invoice.Amount==1700 && invoice.Balance==0,"Invoice rounded and settled");
                Check(entries.Single(e=>e.AccountId==1).Amount==1700 && entries.Single(e=>e.AccountId==1).Balance==0,"A/R amount and balance corrected");
                Check(entries.Single(e=>e.AccountId==3).Amount==182.14m && invoice.Taxes.Contains("182.14"),"Output VAT and saved tax breakdown corrected");
                Check(entries.Sum(e=>e.Nature=="D"?e.Amount:-e.Amount)==0,"Full journal remains balanced");
                Check((await db.SalesInvoicePayments.FindAsync(1)).Amount==1700,"Receipt preserved");
                Check(batch.ResultsJson.Contains("1700.0032") && batch.ResultsJson.Contains("Applied"),"Before and after audit preserved");
            }
            Check((await Apply(request)).Id==batch.Id,"Retry returns same batch");
            var changed=Request(rows.Single(r=>r.InvoiceId==3),"sample");
            await Reject(()=>Apply(changed),"Request key cannot identify different selection");
            Check(!(await Preview()).Any(r=>r.InvoiceId==1),"Corrected invoice no longer appears");
            var stale=rows.Single(r=>r.InvoiceId==3);
            using(var db=Db()) { (await db.SalesInvoices.FindAsync(3)).LastUpdatedDate=DateTime.UtcNow; await db.SaveChangesAsync(); }
            Check((await Apply(Request(stale,"stale"))).ResultsJson.Contains("Changed since preview"),"Stale preview skipped");
            using(var db=Db()) Check((await db.SalesInvoices.FindAsync(3)).Amount==1700.0032m,"Stale record remains unchanged");
            await Seed(4);
            using(var db=Db()) { (await db.SalesInvoices.FindAsync(4)).EwtSelectionState="ManualClear"; await db.SaveChangesAsync(); }
            Check(!(await Preview()).Single(r=>r.InvoiceId==4).Eligible,"EWT history skipped");
            await Seed(5);
            using(var db=Db()) {
                var j=await db.JournalEntries.SingleAsync(e=>e.SalesInvoiceId==5 && e.AccountId==4); j.Amount-=.0001m; await db.SaveChangesAsync();
            }
            Check(!(await Preview()).Single(r=>r.InvoiceId==5).Eligible,"Unbalanced source journal skipped");
            using(var db=Db()) { db.AccountTotals.Add(new AccountTotal {AccountId=1,Period="202304",Debit=1700}); await db.SaveChangesAsync(); }
            Check((await Preview()).All(r=>!r.Eligible),"Stored account totals block automatic correction");
            using(var db=Db()) { db.AccountTotals.RemoveRange(db.AccountTotals); await db.SaveChangesAsync(); }
            new MySqlScript(connection,"CREATE TRIGGER cleanup_fixture BEFORE UPDATE ON journalentry FOR EACH ROW SET NEW.Amount=NEW.Amount;").Execute();
            Check((await Preview()).All(r=>!r.Eligible),"Installed journal triggers block correction");
            new MySqlScript(connection,"DROP TRIGGER cleanup_fixture;").Execute();
            using(var db=Db()) {
                var controller=new negosuite_api.Controllers.ArPrecisionCleanupController(db) { ControllerContext=new Microsoft.AspNetCore.Mvc.ControllerContext {HttpContext=Http()} };
                Check(await controller.Batch(batch.Id,2) is Microsoft.AspNetCore.Mvc.ObjectResult denied && denied.StatusCode==403,"History enforces active company");
            }
            await Seed(6);
            using(var db=Db()) {
                var sales=await db.JournalEntries.SingleAsync(e=>e.SalesInvoiceId==6 && e.AccountId==4);
                var vat=await db.JournalEntries.SingleAsync(e=>e.SalesInvoiceId==6 && e.AccountId==3);
                sales.Amount-=.0001m; vat.Amount+=.0001m; await db.SaveChangesAsync();
            }
            Check((await Preview()).Single(r=>r.InvoiceId==6).Reason.Contains("would leave"),"Balanced source with unbalanced rounded result is skipped");
            await Seed(7);
            using(var db=Db()) { (await db.SalesInvoices.FindAsync(7)).Taxes="[]"; await db.SaveChangesAsync(); }
            Check((await Preview()).Single(r=>r.InvoiceId==7).Reason.Contains("breakdown"),"Tax snapshot mismatch skipped");
            await Seed(8);
            using(var db=Db()) {
                var original=await db.JournalEntries.SingleAsync(e=>e.SalesInvoiceId==8 && e.AccountId==1);
                db.JournalEntries.Add(new JournalEntry {ReferenceNo="FOREIGN",UserConfigId=2,AccountId=1,PaymentToJournalEntryId=original.Id,Amount=0,Balance=0,Source="PR",Nature="C",Status=1});
                await db.SaveChangesAsync();
            }
            Check((await Preview()).Single(r=>r.InvoiceId==8).Reason.Contains("Cross-company"),"Foreign company application flagged without mutation");
            var current=(await Preview()).Single(r=>r.InvoiceId==3);
            new MySqlScript(connection,"CREATE TRIGGER cleanup_audit_failure BEFORE INSERT ON arprecisionbatch FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Fixture audit failure';").Execute();
            try { await Apply(Request(current,"rollback")); throw new Exception("Expected audit failure"); }
            catch(Microsoft.EntityFrameworkCore.DbUpdateException) { Check(true,"Audit failure rejected"); }
            new MySqlScript(connection,"DROP TRIGGER cleanup_audit_failure;").Execute();
            using(var db=Db()) Check((await db.SalesInvoices.FindAsync(3)).Amount==1700.0032m && !await db.ArPrecisionBatches.AnyAsync(e=>e.RequestKey=="rollback"),"Audit failure rolls back invoice and batch together");
            // Exercise actual V2 link tables, both without and with the reviewed triggers.
            await Seed(9); await Seed(10); await Seed(11); await Seed(12);
            async Task LinkReturn(int id) {
                using var db=Db();
                db.SalesReturns.Add(new SalesReturn {UserConfigId=1,SalesInvoiceId=id,CustomerId=1,ReceivableAccountId=1,ReferenceNo="RETURN"+id,ReferenceDate=DateTime.Today,Status=1,RequestKey="return"+id,RequestHash="fixture",Reason="Fixture",SourceSnapshotJson="{}",ApplicationsJson="[]",CreatedDate=DateTime.UtcNow,CreatedByUserId=1});
                await db.SaveChangesAsync();
            }
            await LinkReturn(9);
            using(var db=Db()) {
                db.SalesWorkflowInvoices.Add(new SalesWorkflowInvoice {UserConfigId=1,Kind="SI",InvoiceId=10,RequestKey="workflow",RequestHash="fixture",ReturnSourceJson="{}",CreatedDate=DateTime.UtcNow,CreatedByUserId=1});
                db.SalesPostingRecords.Add(new SalesPostingRecord {UserConfigId=1,DocumentType="SI",DocumentId=11,JournalEntryId=await db.JournalEntries.Where(j=>j.SalesInvoiceId==11&&j.AccountId==1).Select(j=>j.Id).SingleAsync(),Effect="AR"});
                await db.SaveChangesAsync();
            }
            var guarded=await Preview();
            Check(guarded.Single(r=>r.InvoiceId==9).Reason.Contains("posted Sales Returns"),"Posted returns skipped without triggers");
            Check(guarded.Single(r=>r.InvoiceId==10).Reason.Contains("delivery-workflow"),"Workflow invoice skipped without triggers");
            Check(guarded.Single(r=>r.InvoiceId==11).Reason.Contains("journal entries"),"Registered posting skipped without triggers");
            var late=guarded.Single(r=>r.InvoiceId==12);await LinkReturn(12);
            Check((await Apply(Request(late,"late-return"))).ResultsJson.Contains("Skipped"),"Apply rechecks new protected links");
            new MySqlScript(connection,File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures/ar-cleanup-v2-triggers.sql"))).Execute();
            var reviewed=(await Preview()).Single(r=>r.InvoiceId==3);
            Check(reviewed.Eligible,"Reviewed triggers permit unrelated legacy correction");
            Check((await Apply(Request(reviewed,"reviewed-triggers"))).ResultsJson.Contains("Applied"),"Correction commits with known triggers enabled");
            new MySqlScript(connection,"DROP TRIGGER sw_journal_update; CREATE TRIGGER sw_journal_update BEFORE UPDATE ON journalentry FOR EACH ROW SET NEW.Amount=NEW.Amount;").Execute();
            Check((await Preview()).All(r=>!r.Eligible&&r.Reason.Contains("Unknown or modified")),"Modified known trigger remains blocked");
            Console.WriteLine($"Passed {checks} cleanup checks.");
        }
        finally {
            connection.ChangeDatabase("mysql");
            using var command=new MySqlCommand($"DROP DATABASE `{name}`",connection); await command.ExecuteNonQueryAsync();
        }
    }
}
