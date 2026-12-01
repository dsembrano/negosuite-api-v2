using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.Linq;
using negosuite_api.Models;
namespace negosuite_api.Services;
public static class SalesEwtAccess
{
    public static async Task<User> Authorize(negosuiteContext db, HttpContext http, int companyId, string module = null, string action = null)
    {
        var user = await new CompanyAccessService(db).CurrentAsync(http.User, http.RequestAborted);
        if (user?.ConfigId != companyId || user.UserRole == null ||
            (user.UserRole.UserConfigId.HasValue && user.UserRole.UserConfigId != companyId)) return null;
        var uuid = http.Request.Headers["configUuid"].ToString();
        var config = await db.Configs.AsNoTracking().SingleOrDefaultAsync(c => c.Id == companyId && c.Uuid == uuid);
        if (config == null || (config.Trial == true && config.TrialEndDate < DateTime.Now)) return null;
        return user.UserRole.IsAdmin || (module != null && CashDisbursementRules.Can(user.UserRole, module, action)) ? user : null;
    }
}
