using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using negosuite_api.Models;
using negosuite_api.Services;

namespace negosuite_api.Controllers
{
    [Authorize, TypeFilter(typeof(ConfigUuidFilter)), ApiController, Route("api/ar-precision-cleanup")]
    public class ArPrecisionCleanupController : ControllerBase
    {
        readonly negosuiteContext db;
        public ArPrecisionCleanupController(negosuiteContext db) { this.db = db; }
        async Task<IActionResult> Execute(Func<ArPrecisionCleanup, Task<object>> action)
        {
            try { return Ok(await action(new ArPrecisionCleanup(db, HttpContext))); }
            catch (SalesEwtValidationException ex) { return StatusCode(ex.Status, ex.Message); }
            catch (MySqlException ex) when (ex.Number == 1146) { return StatusCode(503, "Required database tables are missing. Apply V1 004_ar_precision_cleanup.sql once to the shared database after its prerequisites; this is not V2 migration 004."); }
            catch (DbUpdateException) { return Conflict("Cleanup could not be committed. No batch changes were committed; reload history and preview before retrying."); }
            catch (MySqlException ex) when (ex.Number == 1213 || ex.Number == 1205) { return Conflict("Transactions changed during cleanup. Reload history and preview before retrying."); }
        }
        [HttpPost("preview")]
        public Task<IActionResult> Preview(ArPrecisionFilter filter) => Execute(service => service.Preview(filter));
        [HttpPost("apply")]
        public Task<IActionResult> Apply(ArPrecisionApply request) => Execute(async service => await service.Apply(request));
        [HttpGet("batches")]
        public Task<IActionResult> Batches(int userConfigId) => Execute(async service => {
            await service.Authorize(userConfigId);
            return await db.ArPrecisionBatches.AsNoTracking().Where(e => e.UserConfigId == userConfigId).OrderByDescending(e => e.Id).Take(50)
                .Select(e => new { e.Id, e.UserConfigId, e.AppliedAt, e.AppliedByUserId }).ToArrayAsync();
        });
        [HttpGet("batches/{id:int}")]
        public Task<IActionResult> Batch(int id, int userConfigId) => Execute(async service => {
            await service.Authorize(userConfigId);
            var result = await db.ArPrecisionBatches.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id && e.UserConfigId == userConfigId);
            if (result == null) throw new SalesEwtValidationException("Batch not found.", 404);
            return result;
        });
    }
}
