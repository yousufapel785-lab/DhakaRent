using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace DhakaRent.Entities.Models;

public class OwnerSubscription
{
    [Key, MaxLength(450)] public string OwnerId { get; set; } = "";
    [MaxLength(100)] public string Plan { get; set; } = "";
    public int BuildingLimit { get; set; }
    public int UnitLimit { get; set; }
    public DateOnly? AccessFrom { get; set; }
    public DateOnly? AccessThrough { get; set; }
    // Preserve the current entitlement when next month's purchase starts after a gap.
    public DateOnly? PreviousFrom { get; set; }
    public DateOnly? PreviousThrough { get; set; }
    public DateOnly? TrialThrough { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal MonthlyFee { get; set; }
    [ConcurrencyCheck] public Guid Revision { get; set; } = Guid.NewGuid();
    public const int Price = 199;
    public const int Days = 30;
    public const int RenewalLeadDays = 3;
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(6));
    //public static DateOnly Today => new DateOnly(2026, 12, 29);

    public DateOnly Extend(DateOnly today)
    {
        var start = AccessThrough >= today 
            ? AccessThrough.Value.AddDays(1) 
            : today;
        if (AccessThrough == null || 
            AccessThrough < today.AddDays(-1)) 
            AccessFrom = today;
        
        AccessThrough = start.AddDays(Days - 1);
        Revision = Guid.NewGuid();
        return start;
    }


    public void GrantPayment(AccountingPayment payment, DateOnly today)
    {
        // New expiry-based 30-day subscription
        if (payment.IsRollingRenewal)
        {
            payment.PeriodStart = Extend(today);
            payment.PeriodEnd = AccessThrough;
            return;
        }

        // Preserve old 30-day payments
        if (payment.RenewalMonth is not DateOnly start)
        {
            payment.PeriodStart = Extend(today);
            payment.PeriodEnd = AccessThrough;
            return;
        }

        // Preserve old calendar-month payments
        var end = start.AddMonths(1).AddDays(-1);

        payment.PeriodStart = start;
        payment.PeriodEnd = end;

        if (AccessThrough >= end)
            return;

        if (AccessThrough == null ||
            AccessThrough < start.AddDays(-1))
        {
            PreviousFrom = AccessFrom;
            PreviousThrough = AccessThrough;
            AccessFrom = start;
        }

        AccessThrough = end;
        Revision = Guid.NewGuid();
    }


    public List<SubscriptionMonth> Months { get; set; } = [];
}

public class SubscriptionMonth
{
    public int Id { get; set; }
    [MaxLength(450)] public string OwnerId { get; set; } = "";
    [MaxLength(100)] public string Plan { get; set; } = "";
    public DateOnly Month { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Fee { get; set; }
    public DateTime? ConfirmedUtc { get; set; }
    [MaxLength(100)] public string? Reference { get; set; }
}

public enum PaymentReview { Pending = 0, Approved = 1, Rejected = 2, Checkout = 3, SandboxVerified = 4, Closed = 5, OnHold = 6, Reconciliation = 7 }

// Each submission keeps the recipient that was displayed when the owner paid.
public class BillingRecipient
{
    public int Id { get; set; }
    [MaxLength(11)] public string Number { get; set; } = "";
    [MaxLength(450)] public string SetBy { get; set; } = "";
    public DateTime SetUtc { get; set; }
}

public class AccountingPayment
{
    public int Id { get; set; }
    [MaxLength(450)] public string OwnerId { get; set; } = "";
    public int? RecipientId { get; set; }
    public BillingRecipient? Recipient { get; set; }
    // Null identifies the existing manual bKash workflow.
    public bool? GatewaySandbox { get; set; }
    [MaxLength(2048)] public string? CheckoutUrl { get; set; }
    [MaxLength(30)] public string TransactionId { get; set; } = "";
    public int Amount { get; set; } = OwnerSubscription.Price;
    public DateTime SubmittedUtc { get; set; }
    [ConcurrencyCheck] public PaymentReview Status { get; set; }
    [MaxLength(450)] public string? ReviewedBy { get; set; }
    public DateTime? ReviewedUtc { get; set; }
    [MaxLength(200)] public string? Reason { get; set; }
    public bool IsRollingRenewal { get; set; }

    public DateOnly? RenewalMonth { get; set; }
    public DateOnly? PeriodStart { get; set; }
    public DateOnly? PeriodEnd { get; set; }
}
