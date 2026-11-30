using DhakaRent.Entities.Models;

namespace DhakaRent.Web.UI.ViewModels;

public record SubscriptionReport(string FromMonth, string ToMonth, string? Search, List<SubscriptionReportRow> Rows);

public record SubscriptionReportRow(string Owner, string? Email, string Reference, string Method,
    string Status, decimal Amount, bool Confirmed, DateTime? SubmittedUtc, DateTime? ReviewedUtc,
    DateOnly? PeriodStart, DateOnly? PeriodEnd)
{
    public static SubscriptionReportRow FromPayment(PaymentHistoryItem item)
    {
        var p = item.Payment;
        var method = p.GatewaySandbox switch { true => "SSLCOMMERZ sandbox", false => "SSLCOMMERZ live", null => "bKash merchant" };
        var status = p.Status switch
        {
            PaymentReview.Approved => "Confirmed",
            PaymentReview.Pending => "Awaiting admin review",
            PaymentReview.Checkout => "Awaiting gateway confirmation",
            PaymentReview.SandboxVerified => "Test payment verified",
            PaymentReview.OnHold => "On hold",
            PaymentReview.Closed => "Checkout closed",
            PaymentReview.Rejected => "Returned for correction",
            _ => "Unknown"
        };
        return new(item.Name, item.Email, p.TransactionId, method, status, p.Amount,
            p.Status == PaymentReview.Approved && p.GatewaySandbox != true, p.SubmittedUtc, p.ReviewedUtc, p.PeriodStart, p.PeriodEnd);
    }

    public DateTime ActivityDhaka => (ReviewedUtc ?? SubmittedUtc)!.Value.AddHours(6);
}
