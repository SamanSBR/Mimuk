using Mimuk.Web.Modules.Catalog;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Sellers;

namespace Mimuk.Web.Modules.Listings;

public sealed class Listing
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SellerId { get; set; }
    public SellerProfile? Seller { get; set; }
    public Guid CategoryId { get; set; }
    public CatalogCategory? Category { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Condition { get; set; } = "";
    public string? ImageUrl { get; set; }
    public decimal Price { get; set; }
    public string Currency { get; set; } = "EUR";
    public SellingMethod SellingMethod { get; set; } = SellingMethod.FixedPrice;
    public ListingStatus Status { get; set; } = ListingStatus.Draft;
    public string? ModerationReason { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedAtUtc { get; set; }

    public void SubmitForReview()
    {
        if (SellingMethod != SellingMethod.FixedPrice)
            throw new DomainRuleException("Only fixed-price listings are available in Phase 1.");
        if (Price <= 0) throw new DomainRuleException("Listing price must be greater than zero.");
        if (string.IsNullOrWhiteSpace(Title) || string.IsNullOrWhiteSpace(Description))
            throw new DomainRuleException("A title and description are required.");
        if (Status is not (ListingStatus.Draft or ListingStatus.Rejected))
            throw new DomainRuleException("Only draft or rejected listings can be submitted.");
        Status = ListingStatus.PendingReview;
        ModerationReason = null;
    }

    public void Approve()
    {
        if (Status != ListingStatus.PendingReview) throw new DomainRuleException("Only pending listings can be approved.");
        Status = ListingStatus.Published;
        PublishedAtUtc = DateTimeOffset.UtcNow;
        ModerationReason = null;
    }

    public void Reject(string reason)
    {
        if (Status != ListingStatus.PendingReview) throw new DomainRuleException("Only pending listings can be rejected.");
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainRuleException("A rejection reason is required.");
        Status = ListingStatus.Rejected;
        ModerationReason = reason.Trim();
    }

    public void UpdateDetails(string title, string description, string condition, decimal price, Guid categoryId)
    {
        if (Status is not (ListingStatus.Draft or ListingStatus.Rejected or ListingStatus.Published))
            throw new DomainRuleException("This listing cannot be edited in its current state.");
        if (string.IsNullOrWhiteSpace(title) || title.Length > 180 || string.IsNullOrWhiteSpace(description) || description.Length > 5000)
            throw new DomainRuleException("A title and description are required.");
        if (string.IsNullOrWhiteSpace(condition) || condition.Length > 120)
            throw new DomainRuleException("A condition is required.");
        if (price <= 0) throw new DomainRuleException("Listing price must be greater than zero.");
        Title = title.Trim();
        Description = description.Trim();
        Condition = condition.Trim();
        Price = price;
        CategoryId = categoryId;
        if (Status == ListingStatus.Published) Status = ListingStatus.PendingReview;
        ModerationReason = null;
    }

    public void Reserve()
    {
        if (Status != ListingStatus.Published) throw new DomainRuleException("Only published listings can be reserved.");
        Status = ListingStatus.Reserved;
    }

    public void ReleaseReservation()
    {
        if (Status != ListingStatus.Reserved) throw new DomainRuleException("Only reserved listings can be made available.");
        Status = ListingStatus.Published;
    }

    public void MarkSold()
    {
        if (Status is not (ListingStatus.Published or ListingStatus.Reserved))
            throw new DomainRuleException("Only an available listing can be marked sold.");
        Status = ListingStatus.Sold;
    }

    public void Archive()
    {
        if (Status is ListingStatus.Sold or ListingStatus.Archived or ListingStatus.Unpublished)
            throw new DomainRuleException("This listing is already closed.");
        Status = ListingStatus.Archived;
    }
}
