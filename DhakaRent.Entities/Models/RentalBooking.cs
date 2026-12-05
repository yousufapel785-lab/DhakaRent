using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace DhakaRent.Entities.Models;

public enum BookingStage
{
    Applied, Reviewed, AwaitingAdvance, AdvanceVerified, Disputed, Cancelled, Expired,
    RefundDue, PayoutDue, Refunded, Completed, ArchivedDemo
}

public class RentalBooking
{
    public int Id { get; set; }
    public int PropertyId { get; set; }
    public Property Property { get; set; } = null!;
    public int UnitId { get; set; }
    public RentalUnit Unit { get; set; } = null!;
    [MaxLength(450)] public string TenantId { get; set; } = "";
    [MaxLength(450)] public string OwnerId { get; set; } = "";
    [MaxLength(150)] public string ListingTitle { get; set; } = "";
    [MaxLength(300)] public string Address { get; set; } = "";
    [Column(TypeName = "decimal(18,2)")] public decimal MonthlyRent { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Advance { get; set; }
    public bool DirectTerms { get; set; }
    [MaxLength(100)] public string? MerchantStore { get; set; }
    public List<TenancyPayment> Payments { get; set; } = [];
    public int Occupants { get; set; }
    public DateOnly MoveIn { get; set; }
    public DateTime? ListingVersion { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ExpiresUtc { get; set; }
    public BookingStage Stage { get; set; }
    public bool HoldsUnit { get; set; }
    [ConcurrencyCheck] public Guid Revision { get; set; } = Guid.NewGuid();
    [MaxLength(30)] public string Reference { get; set; } = "RB" + Guid.NewGuid().ToString("N")[..26];
    public bool? Sandbox { get; set; }
    [MaxLength(2048)] public string? CheckoutUrl { get; set; }
    public DateTime? PaidUtc { get; set; }
    public bool TenantConfirmed { get; set; }
    public bool OwnerConfirmed { get; set; }
    public DateTime? LeaseConfirmedUtc { get; set; }
    public DateOnly? SandboxMoveOut { get; set; }
    public int? LeaseId { get; set; }
    [MaxLength(100)] public string? SettlementReference { get; set; }
    public List<BookingEvent> Events { get; set; } = [];

    [NotMapped] public string StatusLabel => DescribeStage(Stage);

    public static string DescribeStage(BookingStage stage) => stage switch
    {
        BookingStage.Applied => "Awaiting owner response", BookingStage.Reviewed => "Awaiting owner approval",
        BookingStage.AwaitingAdvance => "Reserved · awaiting advance", BookingStage.AdvanceVerified => "Advance verified · awaiting handover",
        BookingStage.Disputed => "Under review · handover paused", BookingStage.PayoutDue => "Owner payout due",
        BookingStage.RefundDue => "Tenant refund due", BookingStage.ArchivedDemo => "Archived duplicate test record", _ => stage.ToString()
    };

    public bool LateFeeAgreed { get; set; }
    public bool CombinedMoveIn { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Water { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Gas { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Electricity { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Service { get; set; }
    [NotMapped] public decimal Utilities => Water + Gas + Electricity + Service;
    [Column(TypeName = "decimal(18,2)")] public decimal? QuotedFirstRent { get; set; }
    [NotMapped] public decimal FirstRent => QuotedFirstRent ?? MonthlyRent;
    [NotMapped] public decimal MoveInTotal => MonthlyRent + FirstRent + Utilities;

    public static decimal ProratedRent(decimal rent, DateOnly moveIn)
    {
        var days = DateTime.DaysInMonth(moveIn.Year, moveIn.Month);
        return decimal.Round(rent * (days - moveIn.Day + 1) / days, 2, MidpointRounding.AwayFromZero);
    }

    public IEnumerable<InvoiceCharge> UtilityCharges()
    {
        foreach (var (description, amount) in new[] { ("Water", Water), ("Gas", Gas), ("Electricity", Electricity), ("Service fee", Service) })
            if (amount > 0) yield return new InvoiceCharge { Description = description, Amount = amount };
    }

    public void Record(string actor, string detail)
    {
        Revision = Guid.NewGuid();
        Events.Add(new BookingEvent { Actor = actor, Detail = detail });
    }

    public void Release()
    {
        if (!HoldsUnit) return;
        HoldsUnit = false;
        if (Unit.OccupancyStatus == Enums.UnitOccupancyStatus.Reserved)
            Unit.OccupancyStatus = Enums.UnitOccupancyStatus.Vacant;
    }
}

public class BookingEvent
{
    public long Id { get; set; }
    public int RentalBookingId { get; set; }
    public DateTime OccurredUtc { get; set; } = DateTime.UtcNow;
    [MaxLength(450)] public string Actor { get; set; } = "";
    [MaxLength(600)] public string Detail { get; set; } = "";
}

public class AccountModeration
{
    public long Id { get; set; }
    [MaxLength(450)] public string UserId { get; set; } = "";
    [MaxLength(450)] public string AdminId { get; set; } = "";
    public bool Blocked { get; set; }
    [MaxLength(400)] public string Reason { get; set; } = "";
    public DateTime OccurredUtc { get; set; } = DateTime.UtcNow;
}
