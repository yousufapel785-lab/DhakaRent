using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Services;

public sealed record MonthlyRenewal(DateOnly Today, DateOnly Month, DateOnly Opens, bool CanPay, string Message)
{
    public static async Task<MonthlyRenewal> ForAsync(ApplicationDbContext db, string owner, DateOnly today)
    {
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        var target = thisMonth.AddMonths(1);
        var opens = target.AddDays(-3);
        var end = target.AddMonths(1).AddDays(-1);
        var payments = db.Set<AccountingPayment>().AsNoTracking().Where(p => p.OwnerId == owner);
        if (await payments.AnyAsync(p => p.Status == PaymentReview.Pending || p.Status == PaymentReview.Checkout || p.Status == PaymentReview.OnHold || p.Status == PaymentReview.Reconciliation && p.RenewalMonth == target))
            return new(today, target, opens, false, "You have an open payment. Use Payment history to complete it or check its status.");
        var utcStart = thisMonth.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-6);
        var utcEnd = target.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-6);
        if (await payments.AnyAsync(p => (p.Status == PaymentReview.Approved || p.Status == PaymentReview.SandboxVerified) &&
            (p.RenewalMonth == target || p.RenewalMonth == null && p.SubmittedUtc >= utcStart && p.SubmittedUtc < utcEnd)))
            return new(today, target, opens, false, $"This month's renewal has already been recorded. The next window opens {target.AddMonths(1).AddDays(-3):dd MMM yyyy}.");
        if (await db.Set<OwnerSubscription>().AnyAsync(s => s.OwnerId == owner && s.AccessFrom <= target && s.AccessThrough >= end))
            return new(today, target, opens, false, $"Your plan already covers {target:MMMM yyyy}.");
        if (today < opens)
            return new(today, target, opens, false, $"Payment for {target:MMMM yyyy} opens on {opens:dd MMM yyyy}.");
        return new(today, target, opens, true, $"Renew for {target:dd MMM yyyy} through {end:dd MMM yyyy} by {target.AddDays(-1):dd MMM yyyy} (Dhaka time).");
    }
}
