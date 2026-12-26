namespace Mimuk.Web.Modules.Marketplace;

public enum SellingMethod { FixedPrice, Auction, NegotiatedOffer }
public enum ListingStatus { Draft, PendingReview, Published, Rejected, Unpublished, Sold }
public enum OrderStatus { Created, AwaitingDelivery, Delivered, Completed, Cancelled }
public enum PaymentStatus { Pending, Confirmed, Failed, Refunded }
public enum DeliveryStatus { NotStarted, AwaitingSeller, InTransit, Delivered, Accepted }
public enum DisputeStatus { None, Open, ResolvedForBuyer, ResolvedForSeller }
public enum SellerPayoutStatus { NotEligible, Eligible, Held, Settled }
public enum SellerStatus { PendingReview, Approved, Rejected, Suspended }

public sealed class DomainRuleException(string message) : InvalidOperationException(message);
