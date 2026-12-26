using Mimuk.Web.Modules.Messaging;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Cms;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Orders;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Payments;
using Mimuk.Web.Modules.Sellers;
using Mimuk.Web.Modules.Media;

namespace Mimuk.Web.Infrastructure;

public sealed class MimukDbContext(DbContextOptions<MimukDbContext> options)
    : IdentityDbContext<ApplicationUser, Microsoft.AspNetCore.Identity.IdentityRole<Guid>, Guid>(options)
{
    // Checkout owns its change tracker, including after a failed transaction.
    internal MimukDbContext CreateUnitOfWork() => new(options);

    public DbSet<CatalogCategory> Categories => Set<CatalogCategory>();
    public DbSet<SellerProfile> Sellers => Set<SellerProfile>();
    public DbSet<Listing> Listings => Set<Listing>();
    public DbSet<MarketplaceOrder> Orders => Set<MarketplaceOrder>();
    public DbSet<PaymentRecord> Payments => Set<PaymentRecord>();
    public DbSet<PaymentReconciliationAudit> PaymentReconciliationAudits => Set<PaymentReconciliationAudit>();
    public DbSet<OrderDispute> OrderDisputes => Set<OrderDispute>();
    public DbSet<OrderDisputeMessage> OrderDisputeMessages => Set<OrderDisputeMessage>();
    public DbSet<RefundOperation> RefundOperations => Set<RefundOperation>();
    public DbSet<RefundReconciliationAudit> RefundReconciliationAudits => Set<RefundReconciliationAudit>();
    public DbSet<FinancialEvent> FinancialEvents => Set<FinancialEvent>();
    public DbSet<MediaAsset> MediaAssets => Set<MediaAsset>();
    public DbSet<ListingMedia> ListingMedia => Set<ListingMedia>();
    public DbSet<MediaAudit> MediaAudit => Set<MediaAudit>();
    public DbSet<CmsBanner> CmsBanners => Set<CmsBanner>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<ApplicationUser>(e => e.Property(x => x.UiPreferencesJson).HasMaxLength(512));
        Conversation.Configure(builder);
        Modules.Community.Community.Configure(builder);
        builder.HasDbFunction(typeof(Modules.Discovery.DiscoveryText).GetMethod(nameof(Modules.Discovery.DiscoveryText.NormalizeIndexed))!)
            .HasName("mimuk_discovery_normalize");
        builder.Entity<CatalogCategory>(e =>
        {
            e.ToTable("catalog_categories");
            e.HasIndex(x => x.Slug).IsUnique();
            e.Property(x => x.Name).HasMaxLength(120).IsRequired();
            e.Property(x => x.Slug).HasMaxLength(140).IsRequired();
            e.HasOne(x => x.Parent).WithMany(x => x.Children).HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<SellerProfile>(e =>
        {
            e.ToTable("seller_profiles");
            e.HasIndex(x => x.UserId).IsUnique();
            e.Property(x => x.StoreName).HasMaxLength(120).IsRequired();
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<Listing>(e =>
        {
            e.ToTable("listings");
            e.Property(x => x.Title).HasMaxLength(180).IsRequired();
            e.Property(x => x.Price).HasPrecision(18, 2);
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.HasOne(x => x.Seller).WithMany().HasForeignKey(x => x.SellerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<MarketplaceOrder>(e =>
        {
            e.ToTable("marketplace_orders", table => table.HasCheckConstraint("CK_marketplace_orders_refund_state",
                $"\"Status\" <> {(int)OrderStatus.Refunded} OR (\"PaymentStatus\" = {(int)PaymentStatus.Refunded} AND \"PayoutStatus\" = {(int)SellerPayoutStatus.NotEligible})"));
            e.Property(x => x.Total).HasPrecision(18, 2);
            e.HasOne(x => x.Listing).WithMany().HasForeignKey(x => x.ListingId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Buyer).WithMany().HasForeignKey(x => x.BuyerId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Disputes).WithOne(x => x.Order).HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<PaymentRecord>(e =>
        {
            e.ToTable("payment_records");
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => x.OrderId).IsUnique();
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.ProviderAmount).HasPrecision(18, 2);
            e.Property(x => x.ProviderCurrency).HasMaxLength(3);
            e.Property(x => x.ProviderIdempotencyKey).HasMaxLength(140).IsRequired();
            e.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<PaymentReconciliationAudit>(e =>
        {
            e.ToTable("payment_reconciliation_audits");
            e.HasIndex(x => new { x.PaymentId, x.AttemptedAtUtc });
            e.Property(x => x.ProviderStatus).HasMaxLength(40).IsRequired();
            e.Property(x => x.Outcome).HasMaxLength(40).IsRequired();
            e.Property(x => x.Detail).HasMaxLength(500).IsRequired();
        });
        builder.Entity<FinancialEvent>(e =>
        {
            e.ToTable("financial_events");
            e.HasIndex(x => new { x.OrderId, x.EventType }).IsUnique()
                .HasFilter($"\"EventType\" IN ('{FinancialEvent.PaymentConfirmed}', '{FinancialEvent.PayoutEligible}', '{FinancialEvent.RefundIssued}')");
            e.HasIndex(x => x.OrderId).IsUnique().HasFilter($"\"EventType\" IN ('{FinancialEvent.PayoutEligible}', '{FinancialEvent.RefundIssued}')")
                .HasDatabaseName("IX_financial_events_single_settlement_outcome");
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.EventType).HasMaxLength(80).IsRequired();
        });
        builder.Entity<OrderDispute>(e =>
        {
            e.ToTable("order_disputes");
            e.HasIndex(x => x.OrderId).IsUnique()
                .HasFilter($"\"Status\" IN ({(int)OrderDisputeStatus.Open}, {(int)OrderDisputeStatus.RefundPending}, {(int)OrderDisputeStatus.NeedsReview})")
                .HasDatabaseName("IX_order_disputes_one_active_per_order");
            e.HasIndex(x => new { x.BuyerId, x.OpenedAtUtc });
            e.Property(x => x.ResolutionReason).HasMaxLength(2000);
        });
        builder.Entity<OrderDisputeMessage>(e =>
        {
            e.ToTable("order_dispute_messages");
            e.HasIndex(x => new { x.DisputeId, x.CreatedAtUtc });
            e.Property(x => x.Explanation).HasMaxLength(2000).IsRequired();
            e.HasOne(x => x.Dispute).WithMany(x => x.Messages).HasForeignKey(x => x.DisputeId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<RefundOperation>(e =>
        {
            e.ToTable("refund_operations");
            e.HasIndex(x => x.OrderId).IsUnique();
            e.HasIndex(x => x.ProviderIdempotencyKey).IsUnique();
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.ProviderIdempotencyKey).HasMaxLength(140).IsRequired();
            e.Property(x => x.ProviderReference).HasMaxLength(180).IsRequired();
            e.HasOne<MarketplaceOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OrderDispute>().WithMany().HasForeignKey(x => x.DisputeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PaymentRecord>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<RefundReconciliationAudit>(e =>
        {
            e.ToTable("refund_reconciliation_audits");
            e.HasIndex(x => new { x.RefundOperationId, x.AttemptedAtUtc });
            e.Property(x => x.ProviderStatus).HasMaxLength(40).IsRequired();
            e.Property(x => x.Outcome).HasMaxLength(40).IsRequired();
            e.Property(x => x.Detail).HasMaxLength(500).IsRequired();
            e.HasOne<RefundOperation>().WithMany().HasForeignKey(x => x.RefundOperationId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<MediaAsset>(e =>
        {
            e.ToTable("media_assets");
            e.HasIndex(x => x.StorageKey).IsUnique();
            e.HasIndex(x => new { x.OwnerId, x.ClientUploadId }).IsUnique();
            e.HasIndex(x => new { x.OwnerId, x.Status });
            e.Property(x => x.StorageKey).HasMaxLength(80);
            e.Property(x => x.ContentType).HasMaxLength(40);
            e.Property(x => x.RejectionReason).HasMaxLength(500);
        });
        builder.Entity<ListingMedia>(e =>
        {
            e.ToTable("listing_media");
            e.HasKey(x => new { x.ListingId, x.AssetId });
            e.HasIndex(x => new { x.ListingId, x.Position }).IsUnique();
            e.HasIndex(x => x.ListingId).IsUnique().HasFilter("\"IsRequestedCover\"").HasDatabaseName("IX_listing_media_requested_cover");
            e.HasIndex(x => x.ListingId).IsUnique().HasFilter("\"IsCover\"").HasDatabaseName("IX_listing_media_cover");
            e.HasOne<Listing>().WithMany().HasForeignKey(x => x.ListingId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Asset).WithMany(x => x.Listings).HasForeignKey(x => x.AssetId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<MediaAudit>(e =>
        {
            e.ToTable("media_audit");
            e.HasIndex(x => new { x.AssetId, x.OccurredAtUtc });
            e.Property(x => x.Action).HasMaxLength(40);
            e.Property(x => x.Reason).HasMaxLength(500);
        });
        builder.Entity<CmsBanner>(e =>
        {
            e.ToTable("cms_banners");
            e.Property(x => x.Locale).HasMaxLength(12).IsRequired();
            e.Property(x => x.Title).HasMaxLength(180).IsRequired();
        });
    }
}
