using Mimuk.Web.Modules.Listings;
using Mimuk.Web.Modules.Marketplace;
using Mimuk.Web.Modules.Orders;

namespace Mimuk.Tests;

public sealed class MarketplaceDomainTests
{
    private static Listing DraftListing() => new()
    {
        Title = "Ceramic mug",
        Description = "Hand-thrown stoneware.",
        Price = 24.50m,
        Currency = "EUR",
        SellingMethod = SellingMethod.FixedPrice
    };

    [Fact]
    public void Listing_requires_positive_price_before_review()
    {
        var listing = DraftListing();
        listing.Price = 0;
        Assert.Throws<DomainRuleException>(listing.SubmitForReview);
        Assert.Equal(ListingStatus.Draft, listing.Status);
    }

    [Fact]
    public void Auction_is_not_accepted_in_phase_one()
    {
        var listing = DraftListing();
        listing.SellingMethod = SellingMethod.Auction;
        Assert.Throws<DomainRuleException>(listing.SubmitForReview);
    }

    [Fact]
    public void Rejection_requires_reason_and_approved_listing_can_be_purchased()
    {
        var listing = DraftListing();
        listing.SubmitForReview();
        Assert.Throws<DomainRuleException>(() => listing.Reject(" "));
        listing.Approve();
        Assert.Equal(ListingStatus.Published, listing.Status);
    }

    [Fact]
    public void Listing_lifecycle_allows_only_the_defined_transitions()
    {
        var listing = DraftListing();
        listing.SubmitForReview();
        Assert.Throws<DomainRuleException>(listing.Reserve);
        listing.Reject("Add clearer condition details");
        Assert.Equal("Add clearer condition details", listing.ModerationReason);
        listing.UpdateDetails("Ceramic mug", "Hand-thrown stoneware.", "New", 25m, Guid.NewGuid());
        listing.SubmitForReview();
        listing.Approve();
        listing.Reserve();
        Assert.Throws<DomainRuleException>(listing.SubmitForReview);
        listing.ReleaseReservation();
        listing.Reserve();
        listing.MarkSold();
        Assert.Throws<DomainRuleException>(listing.ReleaseReservation);
        Assert.Throws<DomainRuleException>(listing.Archive);
        Assert.Equal(ListingStatus.Sold, listing.Status);

        var archived = DraftListing();
        archived.SubmitForReview();
        archived.Archive();
        Assert.Equal(ListingStatus.Archived, archived.Status);
        Assert.Throws<DomainRuleException>(archived.SubmitForReview);
        Assert.Throws<DomainRuleException>(archived.MarkSold);

        var draftArchive = DraftListing();
        draftArchive.Archive();
        Assert.Equal(ListingStatus.Archived, draftArchive.Status);
        var rejectedArchive = DraftListing();
        rejectedArchive.SubmitForReview();
        rejectedArchive.Reject("Needs changes");
        rejectedArchive.Archive();
        Assert.Equal(ListingStatus.Archived, rejectedArchive.Status);

        var publishedEdit = DraftListing();
        publishedEdit.SubmitForReview();
        publishedEdit.Approve();
        publishedEdit.UpdateDetails("Edited object", "Updated details", "Used", 19m, Guid.NewGuid());
        Assert.Equal(ListingStatus.PendingReview, publishedEdit.Status);

        var publishedSale = DraftListing();
        publishedSale.SubmitForReview();
        publishedSale.Approve();
        publishedSale.MarkSold();
        Assert.Equal(ListingStatus.Sold, publishedSale.Status);

        var legacy = new Listing { Status = ListingStatus.Unpublished };
        Assert.Throws<DomainRuleException>(legacy.SubmitForReview);
        Assert.Throws<DomainRuleException>(legacy.Archive);
    }

    [Fact]
    public void Payment_confirmation_is_idempotent_and_does_not_make_payout_eligible()
    {
        var order = NewOrder();
        order.ConfirmPayment();
        order.ConfirmPayment();
        Assert.Equal(OrderStatus.AwaitingDelivery, order.Status);
        Assert.Equal(PaymentStatus.Confirmed, order.PaymentStatus);
        Assert.Equal(DeliveryStatus.AwaitingSeller, order.DeliveryStatus);
        Assert.Equal(SellerPayoutStatus.NotEligible, order.PayoutStatus);
    }

    [Fact]
    public void Payout_becomes_eligible_only_after_delivery_acceptance()
    {
        var order = NewOrder();
        Assert.Throws<DomainRuleException>(() => order.MarkDelivered(Guid.NewGuid(), DateTimeOffset.UtcNow));
        order.ConfirmPayment();
        order.MarkDelivered(Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.Equal(SellerPayoutStatus.NotEligible, order.PayoutStatus);
        order.AcceptDelivery(order.BuyerId, DateTimeOffset.UtcNow);
        Assert.Equal(OrderStatus.Completed, order.Status);
        Assert.Equal(SellerPayoutStatus.Eligible, order.PayoutStatus);
    }

    [Fact]
    public void Cancelled_orders_and_disputed_deliveries_cannot_advance()
    {
        var order = NewOrder();
        order.Status = OrderStatus.Cancelled;
        Assert.Throws<DomainRuleException>(order.ConfirmPayment);
        Assert.Equal(PaymentStatus.Pending, order.PaymentStatus);
        var delivered = NewOrder();
        delivered.ConfirmPayment();
        delivered.MarkDelivered(Guid.NewGuid(), DateTimeOffset.UtcNow);
        delivered.DisputeStatus = DisputeStatus.Open;
        Assert.Throws<DomainRuleException>(() => delivered.AcceptDelivery(delivered.BuyerId, DateTimeOffset.UtcNow));
        Assert.Equal(SellerPayoutStatus.NotEligible, delivered.PayoutStatus);
        Assert.Equal(OrderStatus.Delivered, delivered.Status);
    }

    private static MarketplaceOrder NewOrder() => new()
    {
        BuyerId = Guid.NewGuid(),
        SellerId = Guid.NewGuid(),
        ListingId = Guid.NewGuid(),
        Total = 24.50m,
        Currency = "EUR"
    };
}
