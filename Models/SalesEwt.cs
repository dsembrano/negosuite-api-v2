using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace negosuite_api.Models
{
    public partial class SalesInvoicePayment
    {
        [NotMapped] public SalesEwtAllocation[] EwtAllocations { get; internal set; } = Array.Empty<SalesEwtAllocation>();
        [NotMapped] public decimal ConfirmedEwtAmount { get; internal set; }
        [NotMapped] public int? EwtInvoiceRevision { get; internal set; }
        [NotMapped] public decimal? EwtAvailableAmount { get; internal set; }
        [NotMapped] public bool EwtEditProtected { get; internal set; }
        [NotMapped] public EwtReceiptInvoiceState[] EwtInvoiceStates { get; internal set; } = Array.Empty<EwtReceiptInvoiceState>();
        [NotMapped] public decimal TotalSettlementAmount => (Amount ?? 0m) + ConfirmedEwtAmount;
    }
    public class EwtReceiptInvoiceState
    {
        public int SalesInvoiceId { get; set; }
        public bool HasEwt { get; set; }
        public int InvoiceRevision { get; set; }
        public decimal AvailableEwt { get; set; }
    }

    // Phase 1 persistence contracts. Operational writes are introduced in later phases.
    public class SalesEwtCode
    {
        public int Id { get; set; }
        public int UserConfigId { get; set; }
        [Required, MaxLength(30)] public string Code { get; set; }
        [Required, MaxLength(200)] public string Description { get; set; }
        [Required(AllowEmptyStrings = true), MaxLength(20)] public string Atc { get; set; } = string.Empty;
        [Range(typeof(decimal), "0.000001", "100")] public decimal Rate { get; set; }
        public bool IsActive { get; set; } = true;
        public int Revision { get; set; } = 1;
        public DateTime CreatedDate { get; set; }
        public DateTime? LastUpdatedDate { get; set; }
        public int? CreatedByUserId { get; set; }
        public int? LastUpdatedByUserId { get; set; }
    }

    public partial class SalesInvoice
    {
        public int? SalesEwtCodeId { get; set; }
        public string EwtSelectionState { get; set; }
        public int? EwtCodeRevision { get; set; }
        public string EwtCode { get; set; }
        public string EwtDescription { get; set; }
        public string EwtAtc { get; set; }
        public decimal? EwtRate { get; set; }
        public decimal? EwtBase { get; set; }
        public decimal? ExpectedEwtAmount { get; set; }
        public decimal? NetAmountPayable { get; set; }
        public int? EwtCalculationVersion { get; set; }

        [NotMapped, JsonIgnore]
        public bool HasEwtData => SalesEwtCodeId.HasValue || EwtSelectionState != null ||
            EwtCodeRevision.HasValue || EwtCode != null || EwtDescription != null || EwtAtc != null ||
            EwtRate.HasValue || EwtBase.HasValue || ExpectedEwtAmount.HasValue ||
            NetAmountPayable.HasValue || EwtCalculationVersion.HasValue;
    }

    public class SalesEwtAllocation
    {
        public decimal CashAmount { get; set; }
        [MaxLength(64)] public string RequestHash { get; set; }
        public int Id { get; set; }
        public int UserConfigId { get; set; }
        public int SalesInvoiceId { get; set; }
        public int SalesInvoicePaymentId { get; set; }
        public int? ReceivableJournalEntryId { get; set; }
        public int? WithholdingJournalEntryId { get; set; }
        public int? ReversalOfAllocationId { get; set; }
        [Required, MaxLength(64)] public string RequestKey { get; set; }
        [Required, MaxLength(20)] public string Status { get; set; } = "Draft";
        [Required(AllowEmptyStrings = true), MaxLength(20)] public string Atc { get; set; } = string.Empty;
        public decimal Rate { get; set; }
        public decimal Base { get; set; }
        public decimal Amount { get; set; }
        public int Revision { get; set; } = 1;
        public string ConfirmationEvidence { get; set; }
        public DateTime? ConfirmedDate { get; set; }
        public int? ConfirmedByUserId { get; set; }
        public DateTime CreatedDate { get; set; }
        public int? CreatedByUserId { get; set; }
        public DateTime? LastUpdatedDate { get; set; }
        public int? LastUpdatedByUserId { get; set; }
    }

    public class SalesEwtCertificate
    {
        public int Id { get; set; }
        public int UserConfigId { get; set; }
        public int CustomerId { get; set; }
        [Required, MaxLength(64)] public string RequestKey { get; set; }
        [MaxLength(100)] public string ReferenceNo { get; set; }
        public DateTime PeriodStart { get; set; }
        public DateTime PeriodEnd { get; set; }
        public decimal? Amount { get; set; }
        [Required, MaxLength(20)] public string Status { get; set; } = "Pending";
        [MaxLength(2048)] public string DocumentLink { get; set; }
        public int Revision { get; set; } = 1;
        public int? ReplacesCertificateId { get; set; }
        public DateTime? ReceivedDate { get; set; }
        public DateTime? VerifiedDate { get; set; }
        public int? VerifiedByUserId { get; set; }
        public DateTime CreatedDate { get; set; }
        public int? CreatedByUserId { get; set; }
        public DateTime? LastUpdatedDate { get; set; }
        public int? LastUpdatedByUserId { get; set; }
    }

    public class SalesEwtCertificateAllocation
    {
        [MaxLength(20)] public string Atc { get; set; }
        public int Id { get; set; }
        public int UserConfigId { get; set; }
        public int SalesEwtCertificateId { get; set; }
        public int SalesEwtAllocationId { get; set; }
        public decimal Amount { get; set; }
        public DateTime CreatedDate { get; set; }
        public int? CreatedByUserId { get; set; }
        public DateTime? VoidedDate { get; set; }
        public int? VoidedByUserId { get; set; }
    }
}
