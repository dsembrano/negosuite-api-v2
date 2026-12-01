using System;
using System.ComponentModel.DataAnnotations;
namespace negosuite_api.Models
{
    public class EwtSettlementRequest
    {
        public int UserConfigId { get; set; }
        [Required, MaxLength(48)] public string RequestKey { get; set; }
        public int SalesInvoiceId { get; set; }
        public int InvoiceRevision { get; set; }
        public int AllocationRevision { get; set; }
        public string Notes { get; set; }
        public string ResponsibilityCenterEntry { get; set; }
        public EwtReceiptLine[] Lines { get; set; }
        public int? CustomerId { get; set; }
        public int? WithholdingAccountId { get; set; }
        [Required, MaxLength(50)] public string ReferenceNo { get; set; }
        public DateTime ReferenceDate { get; set; }
        public int? DepositToAccountId { get; set; }
        public int? PaymentModeId { get; set; }
        public decimal CashAmount { get; set; }
        public decimal EwtAmount { get; set; }
        [MaxLength(2000)] public string ConfirmationEvidence { get; set; }
    }
    public class EwtReceiptLine
    {
        public int JournalEntryId { get; set; }
        public int InvoiceRevision { get; set; }
        public decimal CashAmount { get; set; }
        public decimal AdjustmentAmount { get; set; }
        public string AdjustmentNature { get; set; } = "D";
        public int? AdjustmentAccountId { get; set; }
        public bool IsEwt { get; set; }
        [MaxLength(2000)] public string ConfirmationEvidence { get; set; }
    }
    public class EwtReversalRequest
    {
        public int UserConfigId { get; set; }
        public int Revision { get; set; }
        [Required, MaxLength(48)] public string RequestKey { get; set; }
        [Required, MaxLength(50)] public string ReferenceNo { get; set; }
        public DateTime ReferenceDate { get; set; }
        [Required, MaxLength(2000)] public string Reason { get; set; }
    }
    public class EwtCertificateRequest
    {
        public int UserConfigId { get; set; }
        public int CustomerId { get; set; }
        [Required, MaxLength(64)] public string RequestKey { get; set; }
        public int Revision { get; set; }
        [MaxLength(100)] public string ReferenceNo { get; set; }
        public DateTime PeriodStart { get; set; }
        public DateTime PeriodEnd { get; set; }
        public decimal? Amount { get; set; }
        [Required] public string Status { get; set; } = "Pending";
        [MaxLength(2048)] public string DocumentLink { get; set; }
    }
    public class EwtCertificateLinkRequest
    {
        public int UserConfigId { get; set; }
        public int AllocationId { get; set; }
        public decimal Amount { get; set; }
        [MaxLength(20)] public string Atc { get; set; }
    }
    public class EwtAccountRequest
    {
        public int UserConfigId { get; set; }
        public int? AccountId { get; set; }
    }
}
