
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Services;

public sealed record MonthlyRenewal(
    DateOnly Today,
    DateOnly Month,
    DateOnly Opens,
    bool CanPay,
    string Message)
{
    public static async Task<MonthlyRenewal> ForAsync(
        ApplicationDbContext db,
        string owner,
        DateOnly today)
    {
        // Step 1: Find the owner's subscription
        var subscription = await db.Set<OwnerSubscription>()
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.OwnerId == owner);

        var expiry = subscription?.AccessThrough;

        // Stable identifier for the next renewal cycle
        var target = expiry.HasValue
            ? expiry.Value.AddDays(1)
            : today;

        // Renewal opens 3 calendar days before expiry
        var opens = expiry.HasValue
            ? expiry.Value.AddDays(-OwnerSubscription.RenewalLeadDays)
            : today;

        var payments = db.Set<AccountingPayment>()
            .AsNoTracking()
            .Where(p => p.OwnerId == owner);

        // Step 2: Prevent multiple unresolved payments
        if (await payments.AnyAsync(p =>
            p.Status == PaymentReview.Pending ||
            p.Status == PaymentReview.Checkout ||
            p.Status == PaymentReview.OnHold ||
            p.Status == PaymentReview.Reconciliation))
        {
            return new(today, target, opens, false,
                "You have an open payment. Check Payment history before making another payment.");
        }

        // Step 3: First-time owners must activate the trial
        if (!expiry.HasValue)
        {
            return new(today, target, opens, false,
                "Start your 30-day free trial first.");
        }

        // Step 4: Check for an existing verified payment
        if (await payments.AnyAsync(p =>
            p.RenewalMonth == target &&
            (p.Status == PaymentReview.Approved ||
             p.Status == PaymentReview.SandboxVerified)))
        {
            return new(today, target, opens, false,
                "A payment has already been recorded for this renewal cycle. Check Payment history.");
        }

        // Step 5: Do not open payment too early
        if (today < opens)
        {
            return new(today, target, opens, false,
                $"Renewal payment opens on {opens:dd MMM yyyy}.");
        }

        // Step 6: Calculate the expected paid period
        var start = target > today ? target : today;

        var end = start.AddDays(
            OwnerSubscription.Days - 1);

        // Step 7: Allow renewal payment
        return new(today, target, opens, true,
            $"Renew for 30 days at BDT {OwnerSubscription.Price}. " +
            $"Expected coverage if verified today: " +
            $"{start:dd MMM yyyy} through {end:dd MMM yyyy}.");
    }
}
