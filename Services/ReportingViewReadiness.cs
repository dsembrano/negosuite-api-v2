using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using negosuite_api.Models;
using static negosuite_api.Services.AdministrationSupport;

namespace negosuite_api.Services;

internal static class ReportingViewReadiness
{
    // Later migrations wrap the active view around a preserved earlier definition.
    // Follow actual dependencies: merely finding an installed backup view is insufficient.
    private static async Task<ILookup<string, string>> DependenciesAsync(negosuiteContext db, CancellationToken ct)
    {
        var rows = await db.Database.SqlQueryRaw<ViewDependency>(
            "SELECT VIEW_NAME AS ViewName, TABLE_NAME AS TableName FROM information_schema.VIEW_TABLE_USAGE " +
            "WHERE VIEW_SCHEMA=DATABASE() AND TABLE_SCHEMA=DATABASE()").ToListAsync(ct);
        return rows.ToLookup(row => row.ViewName, row => row.TableName, StringComparer.OrdinalIgnoreCase);
    }

    private static bool Includes(ILookup<string, string> dependencies, string root, params string[] required)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current)) continue;
            foreach (var next in dependencies[current]) pending.Push(next);
        }
        return required.All(visited.Contains);
    }

    public static async Task RequireSalesWorkflowAsync(negosuiteContext db, CancellationToken ct)
    {
        var dependencies = await DependenciesAsync(db, ct);
        Require(Includes(dependencies, "inventorytransaction", "inventorytransaction_before_salesworkflow", "salesworkflowdocument", "salesworkflowline"),
            "Install the sales workflow stock view migration before posting.", 409);
    }

    public static async Task RequireSalesReturnsAsync(negosuiteContext db, CancellationToken ct)
    {
        var dependencies = await DependenciesAsync(db, ct);
        Require(Includes(dependencies, "inventorytransaction", "salesreturn", "salesreturndetail") &&
            Includes(dependencies, "salestransaction", "salesreturn", "salesreturndetail"),
            "Sales Return reporting migrations must be installed before posting or voiding.", 409);
    }

    private sealed class ViewDependency
    {
        public string ViewName { get; set; }
        public string TableName { get; set; }
    }
}
