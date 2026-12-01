using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;
using System;
using System.ComponentModel.DataAnnotations;
using negosuite_api.Services;

namespace negosuite_api.Controllers
{
    [Authorize]
    [TypeFilter(typeof(ConfigUuidFilter))]
    [ApiController]
    [Route("api/sales-ewt-codes")]
    public class SalesEwtCodesController : ControllerBase
    {
        private readonly negosuiteContext db;
        public SalesEwtCodesController(negosuiteContext db) { this.db = db; }

        // Lookups remain available to invoice/customer preparers; maintenance requires an administrator.
        [HttpGet]
        public async Task<ActionResult<SalesEwtCode[]>> Get(bool includeInactive = false)
        {
            var uuid = Request.Headers["configUuid"].ToString();
            var companyId = await db.Configs.Where(e => e.Uuid == uuid).Select(e => (int?)e.Id).SingleOrDefaultAsync();
            if (companyId == null) return Unauthorized();
            return await db.SalesEwtCodes.AsNoTracking().Where(e => e.UserConfigId == companyId && (includeInactive || e.IsActive))
                .OrderBy(e => e.Code).ToArrayAsync();
        }

        [HttpGet("{id:int}")]
        public async Task<ActionResult<SalesEwtCode>> GetById(int id)
        {
            var uuid = Request.Headers["configUuid"].ToString();
            var code = await db.SalesEwtCodes.AsNoTracking().Where(e => e.Id == id &&
                db.Configs.Any(c => c.Id == e.UserConfigId && c.Uuid == uuid)).SingleOrDefaultAsync();
            if (code == null) return NotFound();
            return code;
        }

        [HttpPost]
        public async Task<ActionResult<SalesEwtCode>> Create(SalesEwtCodeWrite request)
        {
            var user = await SalesEwtAccess.Authorize(db, HttpContext, request.UserConfigId);
            if (user == null) return StatusCode(403, "Administrator access with a refreshed sign-in is required.");
            var code = new SalesEwtCode { UserConfigId = request.UserConfigId, Revision = 1,
                CreatedDate = DateTime.UtcNow, CreatedByUserId = user.Id };
            Apply(code, request);
            if (!Valid(code)) return BadRequest("Code and description are required; ATC is optional; rate must be greater than zero and at most 100 with up to six decimals.");
            db.SalesEwtCodes.Add(code);
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException) { return Conflict("The EWT code already exists or could not be saved. Reload and retry."); }
            return CreatedAtAction(nameof(GetById), new { id = code.Id }, code);
        }

        [HttpPut("{id:int}")]
        public async Task<ActionResult<SalesEwtCode>> Update(int id, SalesEwtCodeWrite request)
        {
            var user = await SalesEwtAccess.Authorize(db, HttpContext, request.UserConfigId);
            if (user == null) return StatusCode(403, "Administrator access with a refreshed sign-in is required.");
            var code = await db.SalesEwtCodes.SingleOrDefaultAsync(e => e.Id == id && e.UserConfigId == request.UserConfigId);
            if (code == null) return NotFound();
            if (request.Revision != code.Revision) return Conflict("This EWT code changed. Reload before saving.");
            Apply(code, request);
            if (!Valid(code)) return BadRequest("Code and description are required; ATC is optional; rate must be greater than zero and at most 100 with up to six decimals.");
            code.Revision++;
            code.LastUpdatedDate = DateTime.UtcNow;
            code.LastUpdatedByUserId = user.Id;
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateConcurrencyException) { return Conflict("This EWT code changed. Reload before saving."); }
            catch (DbUpdateException) { return Conflict("The EWT code already exists or could not be saved. Reload and retry."); }
            return code;
        }

        private static void Apply(SalesEwtCode code, SalesEwtCodeWrite request)
        {
            code.Code = request.Code?.Trim();
            code.Description = request.Description?.Trim();
            code.Atc = request.Atc?.Trim().ToUpperInvariant() ?? string.Empty;
            code.Rate = request.Rate;
            code.IsActive = request.IsActive;
        }
        private static bool Valid(SalesEwtCode code) => !string.IsNullOrWhiteSpace(code.Code) &&
            !string.IsNullOrWhiteSpace(code.Description) &&
            code.Rate > 0 && code.Rate <= 100 && decimal.Round(code.Rate, 6) == code.Rate;
    }

    public class SalesEwtCodeWrite
    {
        public int UserConfigId { get; set; }
        [Required, MaxLength(30)] public string Code { get; set; }
        [Required, MaxLength(200)] public string Description { get; set; }
        [MaxLength(20)] public string Atc { get; set; }
        public decimal Rate { get; set; }
        public bool IsActive { get; set; }
        public int Revision { get; set; }
    }
}
