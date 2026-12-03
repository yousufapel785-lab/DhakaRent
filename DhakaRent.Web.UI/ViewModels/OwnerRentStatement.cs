using System.Globalization;
using DhakaRent.Entities.Enums;
using DhakaRent.Entities.Models;

namespace DhakaRent.Web.UI.ViewModels;

public sealed class RentStatementFilter
{
    public int? BuildingId { get; set; }
    public int? UnitId { get; set; }
    public string? Tenant { get; set; }
    public string Period { get; set; } = "Month";
    public string? Month { get; set; }
    public string? EndMonth { get; set; }
    public int? Year { get; set; }
    public DateOnly? PaymentDate { get; set; }

    public (DateOnly First, DateOnly Last)? GetPeriod()
    {
        static bool ParseMonth(string? text, out DateOnly date) =>
            DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
            && date.Year is >= 2 and <= 9998;

        if (Period == "Year" && Year is >= 2 and <= 9998)
            return (new(Year.Value, 1, 1), new(Year.Value, 12, 31));
        if (Period == "Day" && PaymentDate is { Year: >= 2 and <= 9998 } day)
            return (day, day);
        if (Period is "Month" or "Range" && ParseMonth(Month, out var start))
        {
            var end = start;
            if (Period == "Range" && (!ParseMonth(EndMonth, out end) || end < start)) return null;
            return (start, end.AddMonths(1).AddDays(-1));
        }
        return null;
    }
}

public sealed record StatementBuilding(int Id, string Name, bool Archived);
public sealed record StatementUnit(int Id, int BuildingId, int Floor, string Number,
    UnitOccupancyStatus Occupancy, int? PublicListingId, string? CurrentTenant, decimal? MonthlyRent);
public sealed record StatementCharge(string Description, decimal Amount);
public sealed record StatementReceipt(DateTime ConfirmedAtUtc, string Reference, decimal Amount)
{
    public DateOnly DhakaDate => DateOnly.FromDateTime(ConfirmedAtUtc.AddHours(6));
}

public sealed record StatementInvoice(int Id, DateOnly Month, DateOnly DueDate, string Building, int Floor,
    string Unit, string Tenant, string? Email, List<StatementCharge> Charges, List<StatementReceipt> Receipts)
{
    public decimal Billed => Charges.Sum(c => c.Amount);
    public decimal Paid => Receipts.Sum(p => p.Amount);
    public decimal Balance => Billed - Paid;
}

public sealed record StatementLease(int Id, string Tenant, DateOnly Start, DateOnly? End, decimal Rent,
    decimal Deposit, bool FinalMonthPrepaid, DateOnly? CreditMonth, decimal Refund, string? RefundReceipt);

public sealed record StatementGatewayPayment(string Reference, int? InvoiceId, TenancyPaymentStatus Status,
    decimal Amount, DateTime? PaidUtc, decimal Refund, string? RefundReceipt);

public sealed record StatementBooking(int Id, string Tenant, DateTime CreatedUtc, DateOnly MoveIn,
    BookingStage Stage, bool? Sandbox, decimal Confirmation, DateTime? PaidUtc, string Reference,
    string? SettlementReference, List<StatementGatewayPayment> Payments);

public sealed record RentStatementPage(RentStatementFilter Filter, List<StatementBuilding> Buildings,
    List<StatementUnit> Units, List<StatementInvoice> Invoices, string PeriodLabel, string Owner)
{
    public List<StatementLease> Leases { get; init; } = [];
    public List<StatementBooking> Bookings { get; init; } = [];
    public bool HasHistory => Invoices.Count > 0 || Leases.Count > 0 || Bookings.Count > 0;
}
