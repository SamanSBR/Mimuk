using Microsoft.EntityFrameworkCore;
using Mimuk.Web.Modules.Identity;
using Mimuk.Web.Modules.Listings;

namespace Mimuk.Web.Modules.Messaging;

public sealed class Conversation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ListingId { get; set; }
    public Listing Listing { get; set; } = null!;
    public Guid BuyerId { get; set; }
    public ApplicationUser Buyer { get; set; } = null!;
    public Guid SellerId { get; set; }
    public string Store { get; set; } = "";
    public string Title { get; set; } = "";
    public decimal Price { get; set; }
    public string Currency { get; set; } = "";
    public long BuyerRead { get; set; }
    public long SellerRead { get; set; }
    public long Latest { get; set; }
    public string Preview { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public List<ChatMessage> Messages { get; } = [];

    internal static void Configure(ModelBuilder builder)
    {
        builder.Entity<Conversation>(e =>
        {
            e.ToTable("conversations", t => t.HasCheckConstraint("different_participants", "\"BuyerId\" <> \"SellerId\""));
            e.HasIndex(x => new { x.ListingId, x.BuyerId, x.SellerId }).IsUnique();
            e.HasIndex(x => new { x.BuyerId, x.Latest });
            e.HasIndex(x => new { x.SellerId, x.Latest });
            e.HasOne(x => x.Listing).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Buyer).WithMany().OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.SellerId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ChatMessage>(e =>
        {
            e.ToTable("chat_messages");
            e.HasIndex(x => new { x.ConversationId, x.Id });
            e.HasIndex(x => new { x.SenderId, x.Attempt }).IsUnique();
            e.HasIndex(x => new { x.SenderId, x.SentUtc });
            e.Property(x => x.Body).HasMaxLength(2000);
            e.HasOne<Conversation>().WithMany(x => x.Messages).HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ChatBlock>(e =>
        {
            e.ToTable("chat_blocks");
            e.HasKey(x => new { x.UserId, x.OtherId });
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.OtherId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<ChatReport>(e =>
        {
            e.ToTable("chat_reports");
            e.HasKey(x => new { x.ConversationId, x.ReporterId });
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}

public sealed class ChatMessage
{
    public long Id { get; set; }
    public Guid ConversationId { get; set; }
    public Guid SenderId { get; set; }
    public Guid Attempt { get; set; }
    public DateTimeOffset SentUtc { get; set; }
    public string Body { get; set; } = "";
}

public sealed record ChatBlock(Guid UserId, Guid OtherId);
public sealed record ChatReport(Guid ConversationId, Guid ReporterId, DateTimeOffset CreatedUtc);
