using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.ViewModels;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Authorize(Roles = "Admin,PropertyOwner"), AutoValidateAntiforgeryToken]
public class SubscriptionsController(ApplicationDbContext db, TimeProvider? clock = null) : Controller
{
    private DateTime UtcNow => (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet]
    public async Task<IActionResult> Index(string? search, int page = 1, bool legacy = false)
    {
        var admin = User.IsInRole("Admin");
        const int pageSize = 25;
        if (!ModelState.IsValid || page < 1 || page > int.MaxValue / pageSize || search?.Length > 256) return BadRequest();
        var access = admin ? null : await db.Set<OwnerSubscription>().AsNoTracking().SingleOrDefaultAsync(s => s.OwnerId == Actor);
        var recipient = await db.Set<BillingRecipient>().AsNoTracking().OrderByDescending(r => r.Id).FirstOrDefaultAsync();
        var payments = db.Set<AccountingPayment>().AsNoTracking().Where(p => admin || p.OwnerId == Actor);
        var waiting = await payments.CountAsync(p => p.Status == PaymentReview.Pending);
        var today = DateOnly.FromDateTime(UtcNow.AddHours(6));
        //var today = new DateOnly(2027, 1, 6);
        var monthUtc = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-6);
        var nextMonthUtc = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1).AddHours(-6);
        var totals = admin ? await payments.Where(p => p.Status == PaymentReview.Approved)
            .GroupBy(p => 1).Select(g => new {
                All = g.Sum(p => (long)p.Amount),
                ThisMonth = g.Sum(p => p.ReviewedUtc >= monthUtc && p.ReviewedUtc < nextMonthUtc ? (long)p.Amount : 0L)
            }).SingleOrDefaultAsync() : null;
        var history = from p in payments.Include(p => p.Recipient)
                      join u in db.Users on p.OwnerId equals u.Id
                      select new { Payment = p, u.FullName, u.Email, u.NormalizedEmail };
        search = search?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(search))
            history = history.Where(r => r.Payment.TransactionId == search || r.NormalizedEmail == search);
        var rows = await history.OrderBy(r => r.Payment.Status == PaymentReview.Pending ? 0 : 1)
            .ThenByDescending(r => r.Payment.Id).Skip((page - 1) * pageSize).Take(pageSize + 1)
            .Select(r => new PaymentHistoryItem(r.Payment, r.FullName, r.Email)).ToListAsync();
        var previous = legacy ? await (from m in db.Set<SubscriptionMonth>().AsNoTracking()
            join u in db.Users on m.OwnerId equals u.Id where admin || m.OwnerId == Actor
            orderby m.Month descending, m.Id descending
            select new PreviousInvoice(u.Email, m.Month, m.Plan, m.Fee, m.ConfirmedUtc, m.Reference)).ToListAsync() : [];
        return View(new RentAccountingPage(access, recipient, waiting > 0, rows.Take(pageSize).ToList(),
            page, rows.Count > pageSize, search, waiting, totals?.All ?? 0, totals?.ThisMonth ?? 0, previous) { Renewal = admin ? null : await MonthlyRenewal.ForAsync(db, Actor, today) });
    }

    [HttpGet]
    public async Task<IActionResult> Report(string? fromMonth, string? toMonth, string? search)
    {
        var today = DateOnly.FromDateTime(UtcNow.AddHours(6));
        fromMonth ??= today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        toMonth ??= fromMonth;
        var format = CultureInfo.InvariantCulture;
        if (!DateOnly.TryParseExact(fromMonth + "-01", "yyyy-MM-dd", format, DateTimeStyles.None, out var first) ||
            !DateOnly.TryParseExact(toMonth + "-01", "yyyy-MM-dd", format, DateTimeStyles.None, out var last) ||
            first <= DateOnly.MinValue || last >= new DateOnly(9999, 12, 1) || first > last || search?.Length > 256)
        {
            ModelState.AddModelError("", "Choose a valid month range with the end on or after the start, and use up to 256 search characters.");
            return View(new SubscriptionReport(fromMonth, toMonth, search, []));
        }
        var startUtc = first.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-6);
        var endUtc = last.AddMonths(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-6);
        var admin = User.IsInRole("Admin");
        search = search?.Trim().ToUpperInvariant();
        var payments = from p in db.Set<AccountingPayment>().AsNoTracking()
                       join u in db.Users on p.OwnerId equals u.Id
                       let activity = p.ReviewedUtc ?? p.SubmittedUtc
                       where (admin || p.OwnerId == Actor) && activity >= startUtc && activity < endUtc &&
                           (string.IsNullOrEmpty(search) || p.TransactionId == search || u.NormalizedEmail == search)
                       select new PaymentHistoryItem(p, u.FullName, u.Email);
        var items = await payments.ToListAsync();
        var rows = items.Select(SubscriptionReportRow.FromPayment).ToList();
        var legacy = await (from m in db.Set<SubscriptionMonth>().AsNoTracking()
                            join u in db.Users on m.OwnerId equals u.Id
                            where (admin || m.OwnerId == Actor) && m.ConfirmedUtc >= startUtc && m.ConfirmedUtc < endUtc &&
                                (string.IsNullOrEmpty(search) || u.NormalizedEmail == search ||
                                    (m.Reference != null && m.Reference.Trim().ToUpper() == search))
                            select new { m, u.FullName, u.Email }).ToListAsync();
        foreach (var entry in legacy)
        {
            var invoice = entry.m;
            var start = new DateOnly(invoice.Month.Year, invoice.Month.Month, 1);
            rows.Add(new(entry.FullName, entry.Email, invoice.Reference ?? $"Invoice #{invoice.Id}",
                "Previous plan · " + invoice.Plan, "Confirmed", invoice.Fee, true, null, invoice.ConfirmedUtc,
                start, new DateOnly(start.Year, start.Month, DateTime.DaysInMonth(start.Year, start.Month))));
        }
        var ownerIds = items.Select(i => i.Payment.OwnerId).Concat(legacy.Select(i => i.m.OwnerId)).Distinct().ToArray();
        var owners = await (from u in db.Users
                            where admin ? ownerIds.Contains(u.Id) : u.Id == Actor
                            join plan in db.Set<OwnerSubscription>() on u.Id equals plan.OwnerId into plans
                            from plan in plans.DefaultIfEmpty()
                            orderby u.FullName, u.Id
                            select new OwnerCoverage(u.FullName, u.Email,
                                plan.PreviousFrom <= today && plan.PreviousThrough >= today ? plan.PreviousFrom : plan.AccessFrom,
                                plan.PreviousFrom <= today && plan.PreviousThrough >= today ? plan.PreviousThrough : plan.AccessThrough)).ToListAsync();
        return View(new SubscriptionReport(fromMonth, toMonth, search,
            rows.OrderByDescending(r => r.ActivityDhaka).ThenBy(r => r.Reference).ToList()) { Owners = owners });
    }

    [HttpPost, Authorize(Roles = "Admin")]
    public async Task<IActionResult> Merchant(string number)
    {
        number = number?.Trim() ?? "";
        if (!Regex.IsMatch(number, @"\A01[3-9][0-9]{8}\z"))
            return Message("Enter the 11-digit Bangladesh mobile number of your bKash Merchant account.", true);
        var latest = await db.Set<BillingRecipient>().OrderByDescending(r => r.Id).FirstOrDefaultAsync();
        if (latest?.Number == number) return Message("This merchant number is already in use.");
        db.Add(new BillingRecipient { Number = number, SetBy = Actor, SetUtc = DateTime.UtcNow });
        return await Save("Merchant payment number saved.");
    }

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public async Task<IActionResult> Trial()
    {
        var plan = await db.AccountingPlanForAsync(Actor);
        if (plan.TrialThrough.HasValue) return Message("Your one-time trial has already been used.");
        if (plan.AccessThrough.HasValue) return Message("The free trial is available before your first paid plan.");
        plan.Extend(DateOnly.FromDateTime(UtcNow.AddHours(6)));
        plan.TrialThrough = plan.AccessThrough;
        return await Save($"Your free trial is valid through {plan.AccessThrough:dd MMM yyyy}.");
    }

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public async Task<IActionResult> StartManual(int recipientId, DateOnly renewalMonth)
    {
        var now = UtcNow;
        var offer = await MonthlyRenewal.ForAsync(db, Actor, DateOnly.FromDateTime(now.AddHours(6)));
        if (!offer.CanPay || offer.Month != renewalMonth) 
            return Message(offer.Message + " Refresh the plan to continue.", true);
        var currentRecipient = await db.Set<BillingRecipient>().OrderByDescending(r => r.Id).Select(r => (int?)r.Id).FirstOrDefaultAsync();
        if (recipientId != currentRecipient) return Message("Refresh to see the current merchant details.", true);

        db.Add(new AccountingPayment
        {
            OwnerId = Actor,
            TransactionId = "BK" + Guid.NewGuid().ToString("N")[..26],
            Status = PaymentReview.Checkout,
            RecipientId = recipientId,
            RenewalMonth = offer.Month,
            IsRollingRenewal = true,
            SubmittedUtc = now
        });
        return await Save("bKash payment opened. See the merchant instructions in Payment history.");
    }

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public async Task<IActionResult> CancelManual(int id)
    {
        var payment = await db.Set<AccountingPayment>().SingleOrDefaultAsync(p => p.Id == id && p.OwnerId == Actor &&
            p.GatewaySandbox == null && p.Status == PaymentReview.Checkout);
        if (payment == null) return Message("This payment is already closed or submitted.", true);
        payment.Status = PaymentReview.Closed;
        return await Save("Unpaid bKash request closed.");
    }

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public async Task<IActionResult> Submit(int id, string transactionId)
    {
        transactionId = transactionId?.Trim().ToUpperInvariant() ?? "";
        if (!Regex.IsMatch(transactionId, @"\A[A-Z0-9]{10}\z"))
            return Message("Enter the 10 letters and digits of the transaction ID from your bKash receipt.", true);
        var payment = await db.Set<AccountingPayment>().SingleOrDefaultAsync(p => p.Id == id && p.OwnerId == Actor &&
            p.GatewaySandbox == null && (p.Status == PaymentReview.Checkout || p.Status == PaymentReview.Rejected));
        if (payment == null) return Message("Open your bKash request in Payment history before submitting the reference.", true);
        if (await db.Set<AccountingPayment>().AnyAsync(p => p.TransactionId == transactionId && p.Status != PaymentReview.Rejected)
            || await db.Set<SubscriptionMonth>().AnyAsync(m => m.ConfirmedUtc != null && m.Reference != null &&
                m.Reference.Trim().ToUpper() == transactionId))
            return Message("This transaction ID has already been submitted. Check your receipt before trying again.", true);

        if (payment.Status == PaymentReview.Rejected &&
            payment.RenewalMonth is DateOnly month)
        {
            if (payment.IsRollingRenewal)
            {
                var plan = await db.Set<OwnerSubscription>()
                    .AsNoTracking()
                    .SingleOrDefaultAsync(s => s.OwnerId == Actor);

                if (plan?.AccessThrough is not DateOnly expiry ||
                    month != expiry.AddDays(1))
                {
                    return Message(
                        "This receipt belongs to an older renewal cycle. Contact the administrator before paying again.",
                        true);
                }
            }

            if (await db.Set<AccountingPayment>().AnyAsync(p =>
                p.OwnerId == Actor &&
                (p.Status == PaymentReview.Pending ||
                 p.Status == PaymentReview.Checkout ||
                 p.Status == PaymentReview.OnHold ||
                 p.Status == PaymentReview.Reconciliation ||
                 (p.RenewalMonth == month &&
                  p.Status != PaymentReview.Rejected &&
                  p.Status != PaymentReview.Closed))))
            {
                return Message(
                    "A payment already exists. Check Payment history.",
                    true);
            }

            db.Add(new AccountingPayment
            {
                OwnerId = Actor,
                RenewalMonth = month,
                IsRollingRenewal = payment.IsRollingRenewal,
                RecipientId = payment.RecipientId,
                SubmittedUtc = payment.SubmittedUtc,
                TransactionId = transactionId
            });
        }

        else
        {
            payment.TransactionId = transactionId;
            payment.ReviewedBy = null;
            payment.ReviewedUtc = null;
            payment.Reason = null;
            payment.Status = PaymentReview.Pending;
        }
        return await Save("Payment submitted. Keep your receipt while the administrator verifies it.");
    }

    [HttpPost, Authorize(Roles = "Admin")]
    public async Task<IActionResult> Approve(int id, bool verified)
    {
        if (!verified) return Message("Match the amount, merchant number and transaction ID with the bKash merchant record first.", true);
        var payment = await db.Set<AccountingPayment>().SingleOrDefaultAsync(p => p.Id == id);
        if (payment == null) return NotFound();
        if (payment.Status != PaymentReview.Pending) return Message("This payment has already been reviewed.");
        var plan = await db.AccountingPlanForAsync(payment.OwnerId);
        plan.GrantPayment(payment, DateOnly.FromDateTime(UtcNow.AddHours(6)));
        payment.Status = PaymentReview.Approved;
        payment.ReviewedUtc = UtcNow;
        payment.ReviewedBy = Actor;
        // EF commits the review and access extension together; both rows have concurrency tokens.
        return await Save($"Payment confirmed. Access is valid through {payment.PeriodEnd:dd MMM yyyy}.");
    }

    [HttpPost, Authorize(Roles = "Admin")]
    public async Task<IActionResult> Reject(int id, string reason)
    {
        reason = reason?.Trim() ?? "";
        if (reason.Length is < 1 or > 200) return Message("Give the owner a short reason (up to 200 characters).", true);
        var payment = await db.Set<AccountingPayment>().SingleOrDefaultAsync(p => p.Id == id);
        if (payment == null) return NotFound();
        if (payment.Status != PaymentReview.Pending) return Message("This payment has already been reviewed.");
        payment.Status = PaymentReview.Rejected;
        payment.Reason = reason;
        payment.ReviewedBy = Actor;
        payment.ReviewedUtc = UtcNow;
        return await Save("Payment returned to the owner for correction.");
    }

    private async Task<IActionResult> Save(string success)
    {
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException)
        {
            return Message("Could not save this change. Check the latest payment status before retrying. Do not send money again.", true);
        }
        return Message(success);
    }

    private IActionResult Message(string text, bool error = false)
    {
        TempData[error ? "PlanError" : "SuccessMessage"] = text;
        return RedirectToAction(nameof(Index));
    }
}
