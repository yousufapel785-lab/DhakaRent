namespace DhakaRent.Entities.Models;

// Shared calculation for newly generated invoices; never rewrites an existing invoice.
public static class LeaseBilling
{
    public static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    public static decimal RentForMonth(LeaseAgreement lease, DateOnly period) =>
        lease.ProrateFirstMonth == true && MonthOf(period) == MonthOf(lease.StartDate)
            ? RentalBooking.ProratedRent(lease.MonthlyRent, lease.StartDate)
            : lease.MonthlyRent;

    public static DateOnly DueForMonth(LeaseAgreement lease, DateOnly period)
    {
        var month = MonthOf(period);
        var due = month.AddDays(lease.DueDay - 1);
        return month == MonthOf(lease.StartDate) && due < lease.StartDate ? lease.StartDate : due;
    }

    public static string FirstMonthPolicyLabel(LeaseAgreement lease) =>
        lease.LastMonthPrepaid ? "Online booking terms (first rent as quoted)" :
        lease.ProrateFirstMonth switch
        {
            true => "Prorated first calendar month",
            false => "Full first calendar month",
            null => "Legacy / not recorded (full rent for newly issued invoices)"
        };
}
