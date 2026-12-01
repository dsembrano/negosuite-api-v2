using System.ComponentModel.DataAnnotations.Schema;

namespace negosuite_api.Models
{
    public partial class SalesInvoice
    {
        public int EwtRevision { get; set; }
        [NotMapped, System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public SalesEwtSelection EwtSelection { get; set; }
    }
    public class SalesEwtSelection
    {
        public int? CodeId { get; set; }
        public string State { get; set; }
        public int? CodeRevision { get; set; }
        public int InvoiceRevision { get; set; }
        public int? ReviewedCustomerId { get; set; }
        public bool AllLinesEligible { get; set; }
    }
    public class SalesEwtPreview
    {
        public string Code { get; set; }
        public string Atc { get; set; }
        public decimal Rate { get; set; }
        public int CodeRevision { get; set; }
        public decimal Base { get; set; }
        public decimal Amount { get; set; }
        public decimal NetAmountPayable { get; set; }
    }
}
