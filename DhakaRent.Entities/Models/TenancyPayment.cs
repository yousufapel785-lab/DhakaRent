using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace DhakaRent.Entities.Models;

public enum TenancyPaymentStatus { Open, Verified, Closed, Review }

public class TenancyPayment
{
    public int Id { get; set; }
    public int RentalBookingId { get; set; }
    public RentalBooking Booking { get; set; } = null!;
    // Null identifies the one-month advance. Monthly rent and utilities share an invoice.
    public int? RentInvoiceId { get; set; }
    public RentInvoice? Invoice { get; set; }
    [MaxLength(30)] public string Reference { get; set; } = "RC" + Guid.NewGuid().ToString("N")[..26];
    [Column(TypeName = "decimal(18,2)")] public decimal Amount { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal RefundDue { get; set; }
    [ConcurrencyCheck] public TenancyPaymentStatus Status { get; set; }
    [ConcurrencyCheck, MaxLength(100)] public string? RefundReceipt { get; set; }
    public DateTime? PaidUtc { get; set; }
    [MaxLength(2048)] public string? CheckoutUrl { get; set; }
}

public class OwnerGatewayStore
{
    public int Id { get; set; }
    [MaxLength(450)] public string OwnerId { get; set; } = "";
    [MaxLength(100)] public string StoreId { get; set; } = "";
    public string ProtectedPassword { get; set; } = "";
    public DateTime UpdatedUtc { get; set; }
}
