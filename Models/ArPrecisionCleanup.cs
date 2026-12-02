using System;
using System.ComponentModel.DataAnnotations;

namespace negosuite_api.Models
{
    public class ArPrecisionBatch
    {
        public int Id { get; set; }
        public int UserConfigId { get; set; }
        [MaxLength(48)] public string RequestKey { get; set; }
        [MaxLength(64)] public string RequestHash { get; set; }
        public int AppliedByUserId { get; set; }
        public DateTime AppliedAt { get; set; }
        public string ResultsJson { get; set; }
    }
    public class ArPrecisionFilter
    {
        public int UserConfigId { get; set; }
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        [MaxLength(100)] public string InvoiceNo { get; set; }
        [MaxLength(200)] public string Customer { get; set; }
    }
    public class ArPrecisionSelection
    {
        public int InvoiceId { get; set; }
        [Required, MaxLength(64)] public string Fingerprint { get; set; }
    }
    public class ArPrecisionApply
    {
        public int UserConfigId { get; set; }
        [Required, MaxLength(48)] public string RequestKey { get; set; }
        [Required] public string Confirmation { get; set; }
        [Required, MinLength(1), MaxLength(100)] public ArPrecisionSelection[] Selections { get; set; }
    }
    public class ArPrecisionJournalChange
    {
        public int JournalEntryId { get; set; }
        public int AccountId { get; set; }
        public string Nature { get; set; }
        public decimal AmountBefore { get; set; }
        public decimal AmountAfter { get; set; }
        public decimal BalanceBefore { get; set; }
        public decimal BalanceAfter { get; set; }
    }
    public class ArPrecisionPreview
    {
        public int InvoiceId { get; set; }
        public string InvoiceNo { get; set; }
        public string Customer { get; set; }
        public DateTime InvoiceDate { get; set; }
        public bool Eligible { get; set; }
        public string Reason { get; set; }
        public string Fingerprint { get; set; }
        public decimal? InvoiceAmountBefore { get; set; }
        public decimal? InvoiceAmountAfter { get; set; }
        public decimal? InvoiceBalanceBefore { get; set; }
        public decimal? InvoiceBalanceAfter { get; set; }
        public string TaxesBefore { get; set; }
        public string TaxesAfter { get; set; }
        public ArPrecisionJournalChange[] Journals { get; set; } = Array.Empty<ArPrecisionJournalChange>();
    }
}
