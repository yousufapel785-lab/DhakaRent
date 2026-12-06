using DhakaRent.Entities.Models;

namespace DhakaRent.Web.UI.ViewModels;

public record SubscriptionReport(string FromMonth, string ToMonth, string? Search, List<SubscriptionReportRow> Rows)
{
    public List<OwnerCoverage> Owners { get; init; } = [];
}

public record OwnerCoverage(string Name, string? Email, DateOnly? From, DateOnly? Through)
{
    public static string Describe(DateOnly? from, DateOnly? through, DateOnly today)
    {
        if (from == null || through == null) return "No accounting coverage recorded.";
        if (through < today) return $"Expired on {through:dd MMM yyyy}. Check Accounting plan for your next renewal window.";
        if (from > today) return $"Coverage starts {from:dd MMM yyyy} and runs through {through:dd MMM yyyy}.";
        var remaining = through.Value.DayNumber - today.DayNumber + 1;
        return $"Active through {through:dd MMM yyyy} · {remaining} {(remaining == 1 ? "day" : "days")} left including today.";
    }
}

public record SubscriptionReportRow(string Owner, string? Email, string Reference, string Method,
    string Status, decimal Amount, bool Confirmed, DateTime? SubmittedUtc, DateTime? ReviewedUtc,
    DateOnly? PeriodStart, DateOnly? PeriodEnd, bool Sandbox = false)
{
    public static SubscriptionReportRow FromPayment(PaymentHistoryItem item)
    {
        var p = item.Payment;
        var method = p.GatewaySandbox switch { true => "SSLCOMMERZ sandbox", false => "SSLCOMMERZ live", null => "bKash merchant" };
        var status = p.Status switch
        {
            PaymentReview.Approved => "Confirmed",
            PaymentReview.Pending => "Awaiting admin review",
            PaymentReview.Checkout => p.GatewaySandbox.HasValue ? "Awaiting gateway confirmation" : "Awaiting bKash reference",
            PaymentReview.SandboxVerified => "Test payment verified",
            PaymentReview.Reconciliation => "Merchant reconciliation required",
            PaymentReview.OnHold => "On hold",
            PaymentReview.Closed => "Checkout closed",
            PaymentReview.Rejected => "Returned for correction",
            _ => "Unknown"
        };
        return new(item.Name, item.Email, p.TransactionId, method, status, p.Amount,
            p.Status == PaymentReview.Approved && p.GatewaySandbox != true, p.SubmittedUtc, p.ReviewedUtc, p.PeriodStart, p.PeriodEnd, p.GatewaySandbox == true);
    }

    public string PaidCoverage => Sandbox ? "Sandbox test · 0 paid days" :
        PeriodStart is DateOnly start && PeriodEnd is DateOnly end
            ? $"{start:dd MMM yyyy} – {end:dd MMM yyyy} ({end.DayNumber - start.DayNumber + 1} days)"
            : Confirmed ? "Coverage dates unavailable" : "No paid coverage granted";

    public DateTime ActivityDhaka => (ReviewedUtc ?? SubmittedUtc)!.Value.AddHours(6);
}
