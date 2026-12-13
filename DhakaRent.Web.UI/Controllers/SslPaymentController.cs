using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

[Authorize, AutoValidateAntiforgeryToken, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class SslPaymentController(ApplicationDbContext db, SslCommerzGateway gateway, TimeProvider? clock = null) : Controller
{
    private DateTime UtcNow => (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private IActionResult History(string? message = null)
    {
        if (message != null) TempData["PlanError"] = message;
        return RedirectToAction("Index", "Subscriptions");
    }

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public async Task<IActionResult> Start(Guid checkoutId, string phone, string address, string city, DateOnly? renewalMonth = null)
    {
        if (!gateway.Enabled) return History("Online checkout is unavailable.");
        if (!ModelState.IsValid || checkoutId == Guid.Empty || !Regex.IsMatch(phone, @"\A(?:\+?88)?01[3-9][0-9]{8}\z") ||
            string.IsNullOrWhiteSpace(address) || address.Length > 50 || string.IsNullOrWhiteSpace(city) || city.Length > 50)
            return History("Enter your billing address, city and Bangladesh mobile number.");
        var user = await db.Users.Where(u => u.Id == Actor).Select(u => new { u.FullName, u.Email }).SingleAsync();
        if (string.IsNullOrWhiteSpace(user.Email)) return History("Add an email address before starting checkout.");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{Actor}/{gateway.Sandbox}/{checkoutId:N}"));
        var reference = "DR" + Convert.ToHexString(hash)[..26];
        var payments = db.Set<AccountingPayment>();
        var now = UtcNow;
        var today = DateOnly.FromDateTime(now.AddHours(6));
        var existing = await payments.AsNoTracking().SingleOrDefaultAsync(p => p.TransactionId == reference);
        if (existing != null)
            return existing.Status == PaymentReview.Checkout &&
                (existing.IsRollingRenewal ||
                 existing.RenewalMonth == null ||
                 today < existing.RenewalMonth) &&
                gateway.IsHostedUrl(existing.CheckoutUrl)
                ? Redirect(existing.CheckoutUrl!)
                : History();
        var offer = await MonthlyRenewal.ForAsync(db, Actor, today);
        if (!offer.CanPay || offer.Month != renewalMonth) return History(offer.Message + " Refresh the plan before checkout.");
        var payment = new AccountingPayment
        {
            TransactionId = reference,
            OwnerId = Actor,
            GatewaySandbox = gateway.Sandbox,
            Status = PaymentReview.Checkout,
            RenewalMonth = offer.Month,
            IsRollingRenewal = true,
            SubmittedUtc = now
        };
        db.Add(payment);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException)
        {
            if (await payments.AnyAsync(p => p.TransactionId == reference ||
                (p.OwnerId == Actor && p.RenewalMonth == offer.Month && p.Status != PaymentReview.Closed && p.Status != PaymentReview.Rejected)))
                return History("A payment for this renewal cycle already exists. Open Payment history to check it.");
            throw;
        }

        try
        {
            payment.CheckoutUrl = await gateway.StartAsync(payment, user.FullName, user.Email, phone, address.Trim(), city.Trim());
            if (payment.CheckoutUrl == null)
            {
                payment.Status = PaymentReview.Closed;
                await db.SaveChangesAsync();
                return History("The provider did not open checkout. You can start a new payment.");
            }
            await db.SaveChangesAsync();
            return Redirect(payment.CheckoutUrl);
        }
        catch (DbUpdateConcurrencyException) { return History(); }
        catch (Exception e) when (ProviderUnavailable(e))
        {
            return History("Checkout could not be reached. Check the payment status before starting again.");
        }
    }

    // The gateway posts back without an Identity cookie or an MVC form token.
    // Only the authenticated provider API can determine the financial outcome.
    [HttpPost, AllowAnonymous, IgnoreAntiforgeryToken, RequestSizeLimit(32_768)]
    public Task<IActionResult> Notify([FromForm(Name = "tran_id")] string? reference, [FromForm(Name = "val_id")] string? validationId) =>
        Callback(reference, validationId, true);

    [HttpPost, AllowAnonymous, IgnoreAntiforgeryToken, RequestSizeLimit(32_768)]
    public Task<IActionResult> Return([FromForm(Name = "tran_id")] string? reference, [FromForm(Name = "val_id")] string? validationId) =>
        Callback(reference, validationId, false);

    [HttpPost, Authorize(Roles = "PropertyOwner,Admin")]
    public async Task<IActionResult> Check(int id, int page = 1, string? search = null)
    {
        var payment = await db.Set<AccountingPayment>().SingleOrDefaultAsync(p => p.Id == id && p.GatewaySandbox != null &&
            (User.IsInRole("Admin") || p.OwnerId == Actor));
        if (payment == null) return NotFound();
        var outcome = await Settle(payment, null);
        // A callback can settle the same reference while the status request is running.
        await db.Entry(payment).ReloadAsync();
        var message = payment.Status switch
        {
            PaymentReview.Approved => $"Confirmed. Paid coverage is {payment.PeriodStart:dd MMM yyyy} through {payment.PeriodEnd:dd MMM yyyy}.",
            PaymentReview.SandboxVerified => "Test payment verified. Sandbox payments do not extend paid access.",
            _ when outcome == Settlement.Unavailable => "Could not reach the payment verification service. Keep your receipt and check again.",
            _ when outcome == Settlement.Disabled => "The matching gateway store is not enabled. Ask the administrator to check the payment settings.",
            _ when outcome == Settlement.Unconfirmed => "Payment could not yet be verified. If you paid, keep your receipt and check again before paying.",
            PaymentReview.Reconciliation => "A previously closed payment needs merchant reconciliation. Retain the receipt.",
            PaymentReview.OnHold => "Payment is on hold for risk review. Contact support with this reference.",
            PaymentReview.Closed => "Checkout closed without a verified payment.",
            _ => "Verification is pending. Keep your receipt and check again."
        };
        TempData[payment.Status is PaymentReview.Approved or PaymentReview.SandboxVerified ? "SuccessMessage" : "PlanError"] =
            $"{payment.TransactionId} · {message}";
        return RedirectToAction("Index", "Subscriptions", new { page, search });
    }

    private async Task<IActionResult> Callback(string? reference, string? validationId, bool notification)
    {
        if (reference?.Length != 28 || validationId?.Length > 100) return BadRequest();
        var payment = await db.Set<AccountingPayment>().SingleOrDefaultAsync(p => p.TransactionId == reference && p.GatewaySandbox != null);
        if (payment == null) return NotFound();
        var settled = await Settle(payment, validationId);
        return notification ? (settled == Settlement.Recorded ? Ok() : StatusCode(503)) : History();
    }

    private enum Settlement { Recorded, Unconfirmed, Unavailable, Disabled }

    private async Task<Settlement> Settle(AccountingPayment payment, string? validationId)
    {
        if (payment.Status is PaymentReview.Approved or PaymentReview.SandboxVerified or PaymentReview.Reconciliation) return Settlement.Recorded;
        if (!gateway.Enabled || payment.GatewaySandbox != gateway.Sandbox) return Settlement.Disabled;
        GatewayResult result;
        try { result = await gateway.VerifyAsync(payment, validationId); }
        catch (Exception e) when (ProviderUnavailable(e)) { return Settlement.Unavailable; }
        if (result == GatewayResult.Unconfirmed) return Settlement.Unconfirmed;
        if ((result == GatewayResult.Closed && payment.Status == PaymentReview.Closed) ||
            (result == GatewayResult.Review && payment.Status == PaymentReview.OnHold)) return Settlement.Recorded;
        if (payment.RenewalMonth.HasValue && payment.Status == PaymentReview.Closed && result is GatewayResult.Paid or GatewayResult.Review)
        {
            payment.Status = PaymentReview.Reconciliation;
            payment.Reason = "Gateway reported activity after closure. Reconcile this transaction before requesting another payment.";
            payment.ReviewedUtc = UtcNow;
            await db.SaveChangesAsync();
            return Settlement.Recorded;
        }
        if (result == GatewayResult.Paid && !gateway.Sandbox)
        {
            var plan = await db.AccountingPlanForAsync(payment.OwnerId);
            plan.GrantPayment(payment, DateOnly.FromDateTime(UtcNow.AddHours(6)));
        }
        payment.Status = result switch
        {
            GatewayResult.Paid => gateway.Sandbox ? PaymentReview.SandboxVerified : PaymentReview.Approved,
            GatewayResult.Review => PaymentReview.OnHold,
            _ => PaymentReview.Closed
        };
        payment.CheckoutUrl = null;
        payment.ReviewedBy = "SSLCOMMERZ";
        payment.ReviewedUtc = UtcNow;
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException)
        {
            // A concurrent IPN, return, trial or renewal may have won the update.
            // Another callback or the status button can retry an uncommitted settlement.
            return await db.Set<AccountingPayment>().AsNoTracking().AnyAsync(p => p.Id == payment.Id &&
                (p.Status == PaymentReview.Approved || p.Status == PaymentReview.SandboxVerified)) ? Settlement.Recorded : Settlement.Unconfirmed;
        }
        return Settlement.Recorded;
    }

    private static bool ProviderUnavailable(Exception error) =>
        error is HttpRequestException or TaskCanceledException or JsonException;
}
