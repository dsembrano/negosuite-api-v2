using Microsoft.EntityFrameworkCore;

namespace negosuite_api.Models
{
    public partial class negosuiteContext
    {
        public DbSet<SalesEwtCode> SalesEwtCodes { get; set; }
        public DbSet<ArPrecisionBatch> ArPrecisionBatches { get; set; }

        public DbSet<SalesEwtAllocation> SalesEwtAllocations { get; set; }
        public DbSet<SalesEwtCertificate> SalesEwtCertificates { get; set; }
        public DbSet<SalesEwtCertificateAllocation> SalesEwtCertificateAllocations { get; set; }

        private void ConfigureSalesEwt(ModelBuilder modelBuilder)
        {

            modelBuilder.Entity<ArPrecisionBatch>(entity => {
                entity.ToTable("arprecisionbatch");
                entity.Property(e => e.ResultsJson).HasColumnType("longtext");
                entity.HasIndex(e => new { e.UserConfigId, e.RequestKey }).IsUnique();
                entity.HasOne<Config>().WithMany().HasForeignKey(e => e.UserConfigId).OnDelete(DeleteBehavior.Restrict);
            });
            modelBuilder.Entity<SalesEwtCode>(entity =>
            {
                entity.ToTable("salesewtcode");
                entity.HasOne<Config>().WithMany().HasForeignKey(e => e.UserConfigId).OnDelete(DeleteBehavior.Restrict);
                entity.Property(e => e.Revision).IsConcurrencyToken();
                entity.HasIndex(e => new { e.UserConfigId, e.Code }).IsUnique();
                entity.Property(e => e.Rate).HasColumnType("decimal(9,6)");
            });
            modelBuilder.Entity<SalesEwtAllocation>(entity =>
            {
                entity.ToTable("salesewtallocation");
                entity.Property(e => e.CashAmount).HasColumnType("decimal(20,4)");
                entity.HasOne<Config>().WithMany().HasForeignKey(e => e.UserConfigId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<SalesInvoice>().WithMany().HasForeignKey(e => e.SalesInvoiceId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<SalesInvoicePayment>().WithMany().HasForeignKey(e => e.SalesInvoicePaymentId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<JournalEntry>().WithMany().HasForeignKey(e => e.ReceivableJournalEntryId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<JournalEntry>().WithMany().HasForeignKey(e => e.WithholdingJournalEntryId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<SalesEwtAllocation>().WithMany().HasForeignKey(e => e.ReversalOfAllocationId).OnDelete(DeleteBehavior.Restrict);
                entity.Property(e => e.Revision).IsConcurrencyToken();
                entity.HasIndex(e => new { e.UserConfigId, e.RequestKey }).IsUnique();
                entity.HasIndex(e => e.ReversalOfAllocationId).IsUnique();
                entity.Property(e => e.Rate).HasColumnType("decimal(9,6)");
                entity.Property(e => e.Base).HasColumnType("decimal(20,4)");
                entity.Property(e => e.Amount).HasColumnType("decimal(20,4)");
            });
            modelBuilder.Entity<SalesEwtCertificate>(entity =>
            {
                entity.ToTable("salesewtcertificate");
                entity.HasOne<Config>().WithMany().HasForeignKey(e => e.UserConfigId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<Customer>().WithMany().HasForeignKey(e => e.CustomerId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<SalesEwtCertificate>().WithMany().HasForeignKey(e => e.ReplacesCertificateId).OnDelete(DeleteBehavior.Restrict);
                entity.Property(e => e.Revision).IsConcurrencyToken();
                entity.HasIndex(e => new { e.UserConfigId, e.RequestKey }).IsUnique();
                entity.Property(e => e.Amount).HasColumnType("decimal(20,4)");
            });
            modelBuilder.Entity<SalesEwtCertificateAllocation>(entity =>
            {
                entity.ToTable("salesewtcertificateallocation");
                entity.HasOne<Config>().WithMany().HasForeignKey(e => e.UserConfigId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<SalesEwtCertificate>().WithMany().HasForeignKey(e => e.SalesEwtCertificateId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<SalesEwtAllocation>().WithMany().HasForeignKey(e => e.SalesEwtAllocationId).OnDelete(DeleteBehavior.Restrict);
                entity.HasIndex(e => new { e.SalesEwtCertificateId, e.SalesEwtAllocationId }).IsUnique();
                entity.Property(e => e.Amount).HasColumnType("decimal(20,4)");
            });
            modelBuilder.Entity<SalesInvoiceDetail>(entity => {
                entity.Property(e=>e.TaxAmount).HasColumnType("decimal(20,4)");
                entity.Property(e=>e.Rate).HasColumnType("decimal(20,4)");
                entity.Property(e=>e.Quantity).HasColumnType("decimal(20,4)");
            });
            modelBuilder.Entity<Customer>().HasOne<SalesEwtCode>().WithMany()
                .HasForeignKey(e => e.DefaultSalesEwtCodeId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Config>().HasOne<Account>().WithMany()
                .HasForeignKey(e => e.CreditableWithholdingTaxReceivableAccountId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<SalesInvoice>(entity =>
            {
                entity.Property(e => e.EwtRevision).IsConcurrencyToken();
                entity.HasOne<SalesEwtCode>().WithMany().HasForeignKey(e => e.SalesEwtCodeId).OnDelete(DeleteBehavior.Restrict);
                entity.Property(e => e.EwtCode).HasMaxLength(30);
                entity.Property(e => e.EwtDescription).HasMaxLength(200);
                entity.Property(e => e.EwtAtc).HasMaxLength(20);
                entity.Property(e => e.EwtSelectionState).HasMaxLength(20);
                entity.Property(e => e.EwtRate).HasColumnType("decimal(9,6)");
                entity.Property(e => e.EwtBase).HasColumnType("decimal(20,4)");
                entity.Property(e => e.ExpectedEwtAmount).HasColumnType("decimal(20,4)");
                entity.Property(e => e.NetAmountPayable).HasColumnType("decimal(20,4)");
            });
        }
    }
}
