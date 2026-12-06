using DhakaRent.Entities.Models;

namespace DhakaRent.Web.UI.ViewModels;

public record PaymentHistoryItem(AccountingPayment Payment, string Name, string? Email);
public record PreviousInvoice(string? Email, DateOnly Month, string Plan, decimal Fee, DateTime? ConfirmedUtc, string? Reference);
public record RentAccountingPage(OwnerSubscription? Access, BillingRecipient? Recipient, bool Pending,
    List<PaymentHistoryItem> History, int Page, bool More, string? Search, int Waiting, long ConfirmedRevenue, long RevenueThisMonth,
    List<PreviousInvoice> Previous)
{
    public DhakaRent.Web.UI.Services.MonthlyRenewal? Renewal { get; init; }
}
