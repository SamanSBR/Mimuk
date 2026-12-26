namespace Mimuk.Web.Modules.Marketplace;

public enum SellingMethod { FixedPrice, Auction, NegotiatedOffer }
// Keep existing numeric values stable for persisted rows. Unpublished is retained
// as a legacy value; new seller actions use Archived.
public enum ListingStatus { Draft, PendingReview, Published, Rejected, Unpublished, Sold, Reserved, Archived }
public enum OrderStatus { Created, AwaitingDelivery, Delivered, Completed, Cancelled, Expired, Invalidated, Refunded }
public enum PaymentStatus { Pending, Confirmed, Failed, Refunded, Unknown, NeedsReview }
public enum DeliveryStatus { NotStarted, AwaitingSeller, InTransit, Delivered, Accepted }
public enum DisputeStatus { None, Open, ResolvedForBuyer, ResolvedForSeller }
public enum OrderDisputeStatus { Open, RefundPending, NeedsReview, Refunded, Dismissed }
public enum DisputeReason { NotReceived, NotAsDescribed, Damaged, Other }
public enum DisputeMessageRole { Buyer, Seller, Administrator }
public enum RefundOperationStatus { Pending, Unknown, Confirmed, Failed, NeedsReview }
public enum SellerPayoutStatus { NotEligible, Eligible, Held, Settled }
public enum SellerStatus { PendingReview, Approved, Rejected, Suspended }

public sealed class DomainRuleException(string message) : InvalidOperationException(message);
