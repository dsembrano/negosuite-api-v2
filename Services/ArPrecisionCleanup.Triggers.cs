using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace negosuite_api.Services
{
    public partial class ArPrecisionCleanup
    {
        // Reviewed bodies from V2 migrations 004 and 008. Names alone never authorize a trigger.
        static readonly Dictionary<string, string> KnownTriggers = new()
        {
            ["protect_srt_salesinvoice"] = "salesinvoice|BEFORE|UPDATE|8BB08594B46AF37C8EE35822B2A609CDEC78EF02257A3C24C92E1409255A7188",
            ["protect_srt_journalentry"] = "journalentry|BEFORE|UPDATE|B735FA077CB61B6B5D9991260AA77379304BE0675230D4B2FCAE53E8FC629C2F",
            ["protect_srt_journalentry_delete"] = "journalentry|BEFORE|DELETE|998AF5FBF5C7E9E9AD19E9CCE8C338AE34460D11052CF3CD2A84CEA0E3FEC1E2",
            ["sw_SI_header_update"] = "salesinvoice|BEFORE|UPDATE|D9AC079724D4F3CE340762DAF042A3F4FDD74B53EF0E32D391BDAC58A488DD47",
            ["sw_SI_header_delete"] = "salesinvoice|BEFORE|DELETE|625C4635D794A4E5AD08277A369D26E918A05B2276D16F6A6B51177AD209D172",
            ["sw_journal_update"] = "journalentry|BEFORE|UPDATE|B1C3E0EB183EB1C43FD1313EC6B8FC19E854835EC0A54FB68C0EBB833F96EBD8",
            ["sw_journal_insert"] = "journalentry|BEFORE|INSERT|7E49BF31D13E4C19C0CAB8CF203CECBDDDE5F2FEFF27AA9CFF28767E8F17A5B5"
        };
        class TriggerReview
        {
            public string[] Definitions { get; set; }
            public string[] Tables { get; set; }
            public string BlockReason { get; set; }
        }
        async Task<TriggerReview> ReviewTriggers()
        {
            var connection = db.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open) await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = "SELECT TRIGGER_NAME,EVENT_OBJECT_TABLE,ACTION_TIMING,EVENT_MANIPULATION,ACTION_STATEMENT FROM information_schema.triggers WHERE trigger_schema=DATABASE() AND event_object_table IN ('salesinvoice','journalentry','accounttotal') ORDER BY TRIGGER_NAME";
            var definitions = new List<string>(); var unknown = new List<string>();
            using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var name = reader.GetString(0);
                    var body = reader.IsDBNull(4) ? "" : reader.GetString(4).Replace("\r\n", "\n").Trim();
                    var signature = reader.GetString(1) + "|" + reader.GetString(2) + "|" + reader.GetString(3) + "|" +
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
                    definitions.Add(name + "|" + signature);
                    if (!KnownTriggers.TryGetValue(name, out var expected) || signature != expected) unknown.Add(name);
                }
            }
            command.CommandText = "SELECT TABLE_NAME FROM information_schema.tables WHERE table_schema=DATABASE() AND table_name IN ('salesreturn','salesworkflowinvoice','salespostingrecord') ORDER BY TABLE_NAME";
            var tables = new List<string>();
            using (var reader = await command.ExecuteReaderAsync())
                while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
            return new TriggerReview { Definitions = definitions.ToArray(), Tables = tables.ToArray(),
                BlockReason = unknown.Count == 0 ? null : "Unknown or modified database triggers require review: " + string.Join(", ", unknown) + "." };
        }
        async Task<string> InvoiceProtection(int invoiceId, int companyId, TriggerReview review)
        {
            // Check links even if the database has no protection triggers installed.
            // During Apply, Serializable also protects these reads until the correction commits.
            using var command = db.Database.GetDbConnection().CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            var id = command.CreateParameter(); id.ParameterName = "@invoice"; id.Value = invoiceId; command.Parameters.Add(id);
            var company = command.CreateParameter(); company.ParameterName = "@company"; company.Value = companyId; command.Parameters.Add(company);
            async Task<bool> Exists(string sql) { command.CommandText = sql; return Convert.ToInt32(await command.ExecuteScalarAsync()) != 0; }
            if (review.Tables.Contains("salesreturn") && await Exists("SELECT EXISTS(SELECT 1 FROM salesreturn WHERE SalesInvoiceId=@invoice AND Status=1)"))
                return "Invoice has posted Sales Returns; original financial values are protected.";
            if (review.Tables.Contains("salesworkflowinvoice") && await Exists("SELECT EXISTS(SELECT 1 FROM salesworkflowinvoice WHERE Kind='SI' AND InvoiceId=@invoice AND UserConfigId=@company)"))
                return "Invoice has a protected delivery-workflow link.";
            if (review.Tables.Contains("salespostingrecord") && await Exists("SELECT EXISTS(SELECT 1 FROM salespostingrecord p JOIN journalentry j ON j.Id=p.JournalEntryId WHERE j.SalesInvoiceId=@invoice AND j.UserConfigId=@company)"))
                return "Invoice has protected sales-workflow journal entries.";
            return null;
        }
    }
}
