using System;
using negosuite_api.Contracts.Transactions;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using negosuite_api.Contracts.Customers;
using negosuite_api.Contracts.SalesInvoicePayments;
using negosuite_api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;
using Newtonsoft.Json;

namespace negosuite_api.Controllers
{
    [Authorize]
    [TypeFilter(typeof(ConfigUuidFilter))]
    [TypeFilter(typeof(TransactionIntegrityFilter), Order = 100)]
    [TypeFilter(typeof(AdministrationExceptionFilter))]
    [Route("api/sales-invoice-payments")]
    [ApiController]
    public class SalesInvoicePaymentsController : ControllerBase
    {
        private readonly negosuiteContext _context;
        private readonly SalesInvoicePaymentService service;

        [ActivatorUtilitiesConstructor]
        public SalesInvoicePaymentsController(negosuiteContext context, SalesInvoicePaymentService service)
        {
            _context = context;
            this.service = service;
        }
        public SalesInvoicePaymentsController(negosuiteContext context) : this(context, new SalesInvoicePaymentService(context)) { }
        private int? CompanyId => HttpContext?.Items[ConfigUuidFilter.CompanyIdKey] as int?;

        [HttpGet]
        public async Task<ActionResult> GetSalesInvoicePayments(string criteria, [FromQuery] int? pageNumber = null,
            [FromQuery] int? pageSize = null, CancellationToken cancellationToken = default,
            [FromQuery] string search = null, [FromQuery] string sortBy = null, [FromQuery] string sortDirection = null,
            [FromQuery] short? status = null)
        {
            if (!CompanyId.HasValue) return Unauthorized();
            if (!CustomerPagination.IsValid(pageNumber, pageSize)) return BadRequest("Supply both pageNumber (1 or greater) and pageSize (1 to 200), within the supported offset range.");
            if (!SalesInvoicePaymentQuery.IsValidSort(sortBy, sortDirection)) return BadRequest("Unsupported sortBy or sortDirection. Use a supported column and asc or desc.");
            if (status.HasValue && status is not (-1 or 0 or 1)) return BadRequest("status must be -1 (deleted), 0 (draft) or 1 (posted).");
            SalesInvoicePaymentListCriteria filter;
            try { filter = string.IsNullOrWhiteSpace(criteria) ? null : JsonConvert.DeserializeObject<SalesInvoicePaymentListCriteria>(criteria); }
            catch (JsonException) { return BadRequest("Invalid criteria JSON."); }
            if (filter?.UserConfigId == null) return BadRequest("criteria.userConfigId is required.");
            if (filter.UserConfigId != CompanyId) return Forbid();
            if (!SalesInvoiceQuery.TryParseCenters(filter.ArrayString, out var centers)) return BadRequest("criteria.arrayString must contain comma-separated positive responsibility center IDs.");
            return Ok(await service.ListAsync(CompanyId.Value, filter, centers, pageNumber, pageSize, search, sortBy, sortDirection, status, cancellationToken));
        }

        [HttpGet("{id}")]
        public async Task<ActionResult<SalesInvoicePaymentDetailDto>> GetSalesInvoicePayment(int id, CancellationToken cancellationToken = default)
        {
            if (!CompanyId.HasValue) return Unauthorized();
            var result = await service.GetAsync(CompanyId.Value, id, cancellationToken);
            if (result == null) return NotFound();
            var salesInvoicePayment = result;
            salesInvoicePayment.EwtAllocations = await _context.SalesEwtAllocations.AsNoTracking()
                .Where(e => e.SalesInvoicePaymentId == id && e.UserConfigId == salesInvoicePayment.UserConfigId).OrderBy(e => e.Id).ToArrayAsync();
            salesInvoicePayment.ConfirmedEwtAmount = salesInvoicePayment.EwtAllocations
                .Sum(e => e.Status == "Confirmed" || e.Status == "Reversed" ? e.Amount : e.Status == "Reversal" ? -e.Amount : 0);
            if (salesInvoicePayment.EwtAllocations.Length > 0)
            {
                var allocation = salesInvoicePayment.EwtAllocations[0];
                var invoice = await _context.SalesInvoices.AsNoTracking().SingleAsync(e => e.Id == allocation.SalesInvoiceId);
                salesInvoicePayment.EwtInvoiceRevision = invoice.EwtRevision;
                salesInvoicePayment.EwtAvailableAmount = (invoice.ExpectedEwtAmount ?? 0) - await _context.SalesEwtAllocations.Where(e => e.SalesInvoiceId == invoice.Id && e.Status == "Confirmed" && e.SalesInvoicePaymentId != id).SumAsync(e => e.Amount);
                var allocationIds = salesInvoicePayment.EwtAllocations.Select(e => e.Id).ToArray();
                salesInvoicePayment.EwtEditProtected = salesInvoicePayment.EwtAllocations.Any(e => e.Status != "Confirmed") || await (
                    from link in _context.SalesEwtCertificateAllocations
                    join cert in _context.SalesEwtCertificates on link.SalesEwtCertificateId equals cert.Id
                    where allocationIds.Contains(link.SalesEwtAllocationId) && link.VoidedDate == null && cert.Status == "Verified"
                    select link.Id).AnyAsync();
                if (salesInvoicePayment.Status != -1) salesInvoicePayment.JournalEntries = salesInvoicePayment.JournalEntries.Where(e => e.Status == 1).ToList();
                var invoiceIds = salesInvoicePayment.JournalEntries.Where(e => e.PaymentToJournalEntry?.SalesInvoiceId != null)
                    .Select(e => e.PaymentToJournalEntry.SalesInvoiceId.Value).Distinct().ToArray();
                salesInvoicePayment.EwtInvoiceStates = await _context.SalesInvoices.AsNoTracking().Where(e => invoiceIds.Contains(e.Id)).Select(e => new EwtReceiptInvoiceState {
                    SalesInvoiceId = e.Id, HasEwt = e.SalesEwtCodeId != null, InvoiceRevision = e.EwtRevision,
                    AvailableEwt = (e.ExpectedEwtAmount ?? 0) - (_context.SalesEwtAllocations.Where(a => a.SalesInvoiceId == e.Id && a.Status == "Confirmed" && a.SalesInvoicePaymentId != id).Sum(a => (decimal?)a.Amount) ?? 0)
                }).ToArrayAsync();
            }
            return new TransactionResponseMapping().Map(result);
        }
        // Item Level Adjustment EWT: retain the ordinary receipt response contract.
        [HttpPut("{id}/ewt")]
        public async Task<ActionResult<SalesInvoicePaymentDetailDto>> PutEwtReceipt(int id, EwtSettlementRequest request)
        {
            try
            {
                var service = new Services.SalesEwtSettlements(_context, HttpContext);
                if (request.Lines != null) await service.ReallocateReceipt(id, request);
                else await service.Post(request, id);
                return await GetSalesInvoicePayment(id);
            }
            catch (Services.SalesEwtValidationException ex) { return StatusCode(ex.Status, ex.Message); }
            catch (DbUpdateException) { return Conflict("Receipt changed or could not be saved. Reload before retrying."); }
        }
        [HttpDelete("{id}/ewt")]
        public async Task<IActionResult> DeleteEwtReceipt(int id, int userConfigId, int revision)
        {
            try { await new Services.SalesEwtSettlements(_context, HttpContext).DeleteReceipt(id, userConfigId, revision); return NoContent(); }
            catch (Services.SalesEwtValidationException ex) { return StatusCode(ex.Status, ex.Message); }
            catch (DbUpdateException) { return Conflict("Receipt changed. Reload before deleting."); }
        }
        [HttpPost("ewt")]
        public async Task<ActionResult<SalesInvoicePaymentDetailDto>> PostEwtReceipt(EwtSettlementRequest request)
        {
            try
            {
                var allocation = await new Services.SalesEwtSettlements(_context, HttpContext).Post(request);
                return await GetSalesInvoicePayment(allocation.SalesInvoicePaymentId);
            }
            catch (Services.SalesEwtValidationException ex) { return StatusCode(ex.Status, ex.Message); }
            catch (DbUpdateConcurrencyException) { return Conflict("Receipt or invoice changed. Reload before posting."); }
            catch (DbUpdateException) { return Conflict("Receipt could not be saved. Retry with the same receipt number and request key."); }
        }

        [HttpPut("{id}")]
        public async Task<IActionResult> PutSalesInvoicePayment(int id, SalesInvoicePaymentUpdateRequest request)
        {
            var salesInvoicePayment = TransactionWriteMapping.Map(request);
            if (!CompanyId.HasValue) return Unauthorized();
            if (salesInvoicePayment.UserConfigId != CompanyId) return Forbid();

            if (id != salesInvoicePayment.Id)
            {
                return BadRequest();
            }

            if (!await _context.SalesInvoicePayments.AnyAsync(e => e.Id == id && e.UserConfigId == CompanyId.Value)) return NotFound();
            var validationError = await service.ValidateWriteAsync(CompanyId.Value, id, salesInvoicePayment, HttpContext.RequestAborted);
            if (validationError != null) return BadRequest(validationError);
            var s = await _context.SalesInvoicePayments.FirstOrDefaultAsync(s => s.ReferenceNo == salesInvoicePayment.ReferenceNo && s.UserConfigId == salesInvoicePayment.UserConfigId && s.Id != id);
            if (s != null)
            {
                return Conflict($"Payment Receipt No {salesInvoicePayment.ReferenceNo} already exist.");
            }

            var config = await _context.Configs.FirstOrDefaultAsync(c => c.Id == salesInvoicePayment.UserConfigId);
            if (config == null)
            {
                return BadRequest();
            }

            JournalEntriesController.SanitizeEntries(salesInvoicePayment.JournalEntries);
            salesInvoicePayment.LastUpdatedDate = DateTime.Now;

            var changed = salesInvoicePayment.JournalEntries.ToList();
            foreach (var e in changed)
            {
                e.SalesInvoicePaymentId = id; e.JournalDate = salesInvoicePayment.ReferenceDate;
                if (e.Id == 0) { e.CreatedDate = DateTime.Now; _context.JournalEntries.Add(e); }
                else if (e.Deleted == true) _context.Entry(e).State = EntityState.Deleted;
                else { e.LastUpdatedDate = DateTime.Now; _context.Entry(e).State = EntityState.Modified; }
            }

            _context.Entry(salesInvoicePayment).State = EntityState.Modified;

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!SalesInvoicePaymentExists(id))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }


            return NoContent();
        }

        // POST: api/SalesInvoicePayments
        // To protect from overposting attacks, see https://go.microsoft.com/fwlink/?linkid=2123754
        [HttpPost]
        public async Task<ActionResult<SalesInvoicePaymentDetailDto>> PostSalesInvoicePayment(SalesInvoicePaymentCreateRequest request)
        {
            var salesInvoicePayment = TransactionWriteMapping.Map(request);
            if (!CompanyId.HasValue) return Unauthorized();
            if (salesInvoicePayment.UserConfigId != CompanyId) return Forbid();

            if (salesInvoicePayment.Id != 0) return BadRequest("New transaction ID must be zero or omitted.");
            var validationError = await service.ValidateWriteAsync(CompanyId.Value, null, salesInvoicePayment, HttpContext.RequestAborted);
            if (validationError != null) return BadRequest(validationError);
            var s = await _context.SalesInvoicePayments.FirstOrDefaultAsync(s => s.ReferenceNo == salesInvoicePayment.ReferenceNo && s.UserConfigId == salesInvoicePayment.UserConfigId);
            if (s != null)
            {
                return Conflict($"Payment Receipt No {salesInvoicePayment.ReferenceNo} already exist.");
            }

            var config = await _context.Configs.FirstOrDefaultAsync(c => c.Id == salesInvoicePayment.UserConfigId);
            if (config == null)
            {
                return BadRequest("Missing configuration for Accounts Receivable Trade.");
            }

            JournalEntriesController.SanitizeEntries(salesInvoicePayment.JournalEntries);
            salesInvoicePayment.CreatedDate = DateTime.Now;

            _context.SalesInvoicePayments.Add(salesInvoicePayment);

            foreach (var e in salesInvoicePayment.JournalEntries) { e.JournalDate = salesInvoicePayment.ReferenceDate; e.CreatedDate = DateTime.Now; }

            await _context.SaveChangesAsync();


            return CreatedAtAction("GetSalesInvoicePayment", new { id = salesInvoicePayment.Id }, new TransactionResponseMapping().Map(salesInvoicePayment));
        }

        // DELETE: api/SalesInvoicePayments/5
        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteSalesInvoicePayment(int id)
        {
            if (!CompanyId.HasValue) return Unauthorized();
            var salesInvoicePayment = await _context.SalesInvoicePayments.Where(e => e.Id == id && e.UserConfigId == CompanyId.Value)
                .Include(e => e.JournalEntries).SingleOrDefaultAsync();

            if (salesInvoicePayment == null)
            {
                return NotFound();
            }



            // Journal Entries
            foreach (var e in salesInvoicePayment.JournalEntries.ToList())
            {
                /*
                e.Status = GeneralJournalsController.STATUS_DELETED;
                e.LastUpdatedDate = DateTime.Now;
                _context.Entry(e).State = EntityState.Modified;*/
                _context.Entry(e).State = EntityState.Deleted;
            }

            /*
            salesInvoicePayment.Status = GeneralJournalsController.STATUS_DELETED;
            salesInvoicePayment.LastUpdatedDate = DateTime.Now;
            _context.Entry(salesInvoicePayment).State = EntityState.Modified;*/
            _context.Entry(salesInvoicePayment).State = EntityState.Deleted;

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (!SalesInvoicePaymentExists(id))
                {
                    return NotFound();
                }
                else
                {
                    throw;
                }
            }

            return NoContent();
        }

        private bool SalesInvoicePaymentExists(int id)
        {
            return _context.SalesInvoicePayments.Any(e => e.Id == id && e.UserConfigId == CompanyId.Value);
        }

    }
}
