using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;
using negosuite_api.Services;

namespace negosuite_api.Controllers
{
    [Authorize, TypeFilter(typeof(ConfigUuidFilter))]
    [TypeFilter(typeof(AdministrationExceptionFilter))]
    [ApiController, Route("api/sales-ewt-settlements")]
    public class SalesEwtSettlementsController : ControllerBase
    {
        private readonly negosuiteContext db;
        public SalesEwtSettlementsController(negosuiteContext db) { this.db = db; }
        [HttpGet]
        public async Task<IActionResult> Get(int userConfigId)
        {
            var actor = await SalesEwtAccess.Authorize(db, HttpContext, userConfigId, "4125", "canCreate");
            if (actor == null) return StatusCode(403);
            var config = await db.Configs.AsNoTracking().SingleAsync(e => e.Id == userConfigId);
            var invoices = await db.SalesInvoices.AsNoTracking().Where(e => e.UserConfigId == userConfigId && e.Status == 1 && e.SalesEwtCodeId != null && e.Balance > 0)
                .OrderBy(e => e.InvoiceDate).Select(e => new { e.Id, e.InvoiceNo, e.CustomerId, CustomerName = e.Customer.Name, e.InvoiceDate, e.Amount, e.Balance, e.EwtRevision, e.EwtAtc, e.ExpectedEwtAmount,
                    ConfirmedEwt = db.SalesEwtAllocations.Where(a => a.SalesInvoiceId == e.Id && a.Status == "Confirmed").Sum(a => (decimal?)a.Amount) ?? 0 }).ToArrayAsync();
            var allocations = await (from a in db.SalesEwtAllocations.AsNoTracking()
                join p in db.SalesInvoicePayments on a.SalesInvoicePaymentId equals p.Id
                join i in db.SalesInvoices on a.SalesInvoiceId equals i.Id
                where a.UserConfigId == userConfigId
                orderby a.Id descending
                select new { Allocation = a, p.ReferenceNo, p.ReferenceDate, i.InvoiceNo, i.CustomerId, CustomerName = i.Customer.Name }).ToArrayAsync();
            var certificates = await db.SalesEwtCertificates.AsNoTracking().Where(e => e.UserConfigId == userConfigId).OrderByDescending(e => e.Id).ToArrayAsync();
            var links = await db.SalesEwtCertificateAllocations.AsNoTracking().Where(e => e.UserConfigId == userConfigId).ToArrayAsync();
            var accounts = await db.Accounts.AsNoTracking().Where(e => e.UserConfigId == userConfigId && e.Category.Type == "Asset").OrderBy(e => e.Code).Select(e => new { e.Id, e.Code, e.Name }).ToArrayAsync();
            var paymentModes = await db.PaymentModes.AsNoTracking().Where(e => e.IsActive).Select(e => new { e.Id, e.Name }).ToArrayAsync();
            return Ok(new { invoices, allocations, certificates, links, accounts, paymentModes, config.ARTradeAccountId, config.CreditableWithholdingTaxReceivableAccountId, CanConfirm = actor.UserRole.IsAdmin });
        }
        private async Task<IActionResult> Execute(Func<Task<object>> action)
        {
            try { return Ok(await action()); }
            catch (SalesEwtValidationException ex) { return StatusCode(ex.Status, ex.Message); }
            catch (DbUpdateConcurrencyException) { return Conflict("Data changed. Reload and retry."); }
            catch (DbUpdateException) { return Conflict("Settlement could not be saved. Reload and retry with the same request key."); }
        }
        [HttpPost]
        public Task<IActionResult> Post(EwtSettlementRequest request) => Execute(async () => await new SalesEwtSettlements(db, HttpContext).Post(request));
        [HttpPost("{id:int}/reverse")]
        public Task<IActionResult> Reverse(int id, EwtReversalRequest request) => Execute(async () => await new SalesEwtSettlements(db, HttpContext).Reverse(id, request));
        [HttpPost("certificates")]
        public Task<IActionResult> CreateCertificate(EwtCertificateRequest request) => Execute(async () => await new SalesEwtSettlements(db, HttpContext).Certificate(0, request));
        [HttpPut("certificates/{id:int}")]
        public Task<IActionResult> UpdateCertificate(int id, EwtCertificateRequest request) => Execute(async () => await new SalesEwtSettlements(db, HttpContext).Certificate(id, request));
        [HttpPost("certificates/{id:int}/links")]
        public Task<IActionResult> Link(int id, EwtCertificateLinkRequest request) => Execute(async () => { await new SalesEwtSettlements(db, HttpContext).LinkCertificate(id, request); return new { saved = true }; });
        [HttpPut("account")]
        public async Task<IActionResult> Account(EwtAccountRequest request)
        {
            if (await SalesEwtAccess.Authorize(db, HttpContext, request.UserConfigId) == null) return StatusCode(403);
            using var tx = await db.Database.BeginTransactionAsync();
            var config = (await db.Configs.FromSqlInterpolated($"SELECT * FROM config WHERE Id={request.UserConfigId} FOR UPDATE").ToArrayAsync()).Single();
            if (request.AccountId.HasValue && (config.ARTradeAccountId == request.AccountId || !await db.Accounts.AnyAsync(e => e.Id == request.AccountId && e.UserConfigId == request.UserConfigId && e.Category.Type == "Asset")))
                return BadRequest("Select a company asset account distinct from Accounts Receivable.");
            config.CreditableWithholdingTaxReceivableAccountId = request.AccountId;
            await db.SaveChangesAsync(); await tx.CommitAsync(); return Ok();
        }
    }
}
