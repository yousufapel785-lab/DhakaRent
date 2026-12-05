using System.Data;
using System.Text;
using System.Text.RegularExpressions;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

public partial class BookingsController
{
    [HttpPost, Authorize(Roles = "Tenant")]
    public async Task<IActionResult> Collect(int id, int? invoiceId, string phone, string address, string city, decimal? expectedAmount = null)
    {
        var b = await Bookings.SingleOrDefaultAsync(x => x.Id == id && x.TenantId == Actor);
        if (b == null || !b.DirectTerms) return NotFound();
        if (b.CombinedMoveIn && invoiceId == null) return Back(id, "The move-in checkout includes the agreement advance.");
        var merchant = await gateway.ForRentalAsync(b);
        if (!CheckoutEnabled(merchant) || b.Sandbox != merchant.Sandbox || !await PartiesActive(b))
            return Back(id, "This booking's merchant is unavailable.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var payments = db.Set<TenancyPayment>();
        var prior = await payments.OrderByDescending(p => p.Id).FirstOrDefaultAsync(p => p.RentalBookingId == id && p.RentInvoiceId == invoiceId &&
            (p.Status == TenancyPaymentStatus.Open || p.Status == TenancyPaymentStatus.Review || (invoiceId == null && p.Status != TenancyPaymentStatus.Closed)));
        decimal amount;
        if (invoiceId == null)
        {
            if (b.Stage != BookingStage.AdvanceVerified || !BookingWorkflow.Matches(b) || !b.HoldsUnit)
                return Back(id, "The booking must be confirmed before the agreement advance is payable.");
            amount = b.MonthlyRent;
        }
        else
        {
            await DhakaRent.DataAccess.Repositories.RentLateFees.AssessAsync(db, OwnerSubscription.Today, HttpContext.RequestAborted, Actor, invoiceId);
            var bill = await db.OccupancyInvoices.Include(i => i.Payments).Include(i => i.Charges)
                .SingleOrDefaultAsync(i => i.Id == invoiceId && i.LeaseAgreementId == b.LeaseId);
            if (bill == null) return NotFound();
            amount = bill.Balance;
        }
        if (prior != null)
            return prior.Status == TenancyPaymentStatus.Open && merchant.IsHostedUrl(prior.CheckoutUrl)
                ? Redirect(prior.CheckoutUrl!) : Back(id, "Check the existing transaction in Payment history.");
        if (expectedAmount.HasValue && expectedAmount != amount)
        {
            await tx.CommitAsync();
            return Back(id, "The invoice balance has changed. Review the updated charges before paying.");
        }
        if (amount <= 0) return Back(id, "This invoice is already paid.");
        if (!ModelState.IsValid || !Regex.IsMatch(phone, @"\A(?:\+?88)?01[3-9][0-9]{8}\z") ||
            string.IsNullOrWhiteSpace(address) || address.Length > 50 || string.IsNullOrWhiteSpace(city) || city.Length > 50)
            return Back(id, "Enter your billing address, city and Bangladesh mobile number.");
        var user = await db.Users.SingleAsync(u => u.Id == Actor);
        if (string.IsNullOrWhiteSpace(user.Email)) return Back(id, "An account email is required for checkout.");
        var p = new TenancyPayment { RentalBookingId = id, RentInvoiceId = invoiceId, Amount = amount };
        db.Add(p);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        try
        {
            p.CheckoutUrl = await merchant.CheckoutAsync(p.Reference, amount, true, user.FullName, user.Email, phone, address, city,
                invoiceId == null ? "Prepaid final month rent" : "Rent and utilities");
            if (p.CheckoutUrl == null) p.Status = TenancyPaymentStatus.Closed;
            await db.SaveChangesAsync();
            if (p.CheckoutUrl != null) return Redirect(p.CheckoutUrl);
        }
        catch (Exception e) when (Unavailable(e)) { }
        return Back(id, "Checkout was interrupted. Check the existing transaction before paying again.");
    }

    [HttpPost]
    public async Task<IActionResult> CheckCollection(int id)
    {
        var p = await db.Set<TenancyPayment>().Include(x => x.Booking).SingleOrDefaultAsync(x => x.Id == id &&
            (Admin || x.Booking.TenantId == Actor || x.Booking.OwnerId == Actor));
        if (p == null) return NotFound();
        var ok = await VerifyCollection(p, null);
        return Back(p.RentalBookingId, ok ? "Payment record updated." : "Payment has not yet been verified.");
    }

    private async Task<IActionResult> CollectionCallback(string reference, string? validation, bool notification)
    {
        var p = await db.Set<TenancyPayment>().Include(x => x.Booking).SingleOrDefaultAsync(x => x.Reference == reference);
        if (p == null) return NotFound();
        var ok = await VerifyCollection(p, validation);
        if (notification) return ok ? Ok() : StatusCode(503);
        return RedirectToAction(nameof(Details), new { id = p.RentalBookingId });
    }

    private async Task<bool> VerifyCollection(TenancyPayment p, string? validation)
    {
        if (p.Status == TenancyPaymentStatus.Verified) return true;
        var merchant = await gateway.ForRentalAsync(p.Booking);
        if (!merchant.Enabled || merchant.Sandbox != p.Booking.Sandbox) return false;
        GatewayResult result;
        try { result = await merchant.VerifyAsync(p.Reference, p.Amount, validation); }
        catch (Exception e) when (Unavailable(e)) { return false; }
        if (result == GatewayResult.Unconfirmed) return false;

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await db.Entry(p).ReloadAsync();
        if (p.Status == TenancyPaymentStatus.Verified) return true;
        var b = await Bookings.SingleAsync(x => x.Id == p.RentalBookingId);
        await db.Entry(b).ReloadAsync();
        var previousStatus = p.Status;
        if (result == GatewayResult.Closed && p.PaidUtc == null) p.Status = TenancyPaymentStatus.Closed;
        else if (result == GatewayResult.Review)
        {
            p.PaidUtc ??= DateTime.UtcNow;
            p.Status = TenancyPaymentStatus.Review;
            if (b.Stage == BookingStage.AdvanceVerified) b.Stage = BookingStage.Disputed;
        }
        else if (result == GatewayResult.Paid)
        {
            p.PaidUtc ??= DateTime.UtcNow;
            p.Status = TenancyPaymentStatus.Verified;
            if (p.RentInvoiceId is int invoiceId)
            {
                var bill = await db.OccupancyInvoices.Include(i => i.Payments).Include(i => i.Charges).SingleAsync(i => i.Id == invoiceId);
                var allocated = Math.Min(p.Amount, Math.Max(0, bill.Balance));
                p.RefundDue = p.Amount - allocated;
                if (allocated > 0)
                {
                    bill.Payments.Add(new ManualPayment { Amount = allocated, ConfirmedBy = "SSLCOMMERZ", Reference = p.Reference,
                        ConfirmedAtUtc = p.PaidUtc.Value });
                    bill.Revision = Guid.NewGuid();
                }
            }
            else if (b.Stage != BookingStage.AdvanceVerified || !b.HoldsUnit ||
                !await PartiesActive(b) || !BookingWorkflow.Matches(b) ||
                await db.Set<TenancyPayment>().AnyAsync(other => other.Id != p.Id && other.RentalBookingId == b.Id &&
                    other.RentInvoiceId == null && other.Status == TenancyPaymentStatus.Verified && other.RefundDue == 0))
                p.RefundDue = p.Amount;
        }
        if (previousStatus != p.Status && p.Status is TenancyPaymentStatus.Review or TenancyPaymentStatus.Closed)
            b.Record("Gateway", $"Payment {p.Reference} · {p.Status}.");
        p.CheckoutUrl = null;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return true;
    }

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public async Task<IActionResult> RecordRefund(int id, int? paymentId, string receipt)
    {
        receipt = receipt?.Trim() ?? "";
        if (receipt.Length is < 1 or > 100) return BadRequest("Enter the completed refund transaction reference.");
        var booking = await db.Set<RentalBooking>().SingleOrDefaultAsync(b => b.Id == id && b.OwnerId == Actor && b.DirectTerms);
        if (booking == null) return NotFound();
        if (paymentId.HasValue)
        {
            var payment = await db.Set<TenancyPayment>().SingleOrDefaultAsync(p => p.RentalBookingId == id && p.Id == paymentId);
            if (payment == null || payment.RefundDue <= 0 || payment.RefundReceipt != null) return BadRequest();
            payment.RefundReceipt = receipt;
        }
        else
        {
            var lease = await db.OccupancyLeases.SingleOrDefaultAsync(l => l.Id == booking.LeaseId);
            if (lease == null || !lease.EndDate.HasValue || lease.AdvanceRefundDue <= 0 || lease.AdvanceRefundReceipt != null)
                return BadRequest();
            lease.AdvanceRefundReceipt = receipt;
        }
        booking.Record(Actor, $"Owner recorded completed refund: {receipt}.");
        await db.SaveChangesAsync();
        return Back(id, "Refund reference recorded for both parties.");
    }

    [HttpGet]
    public async Task<IActionResult> Receipt(int id, int? paymentId, bool printable = false)
    {
        var b = await Mine.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
        if (b?.PaidUtc == null) return NotFound();
        var amount = b.Advance;
        var date = b.PaidUtc.Value;
        var reference = b.Reference;
        var purpose = b.CombinedMoveIn ? $"Move-in · final month BDT {b.MonthlyRent:N2}, first rent BDT {b.FirstRent:N2}, utilities BDT {b.Utilities:N2}" : b.DirectTerms ? "Booking confirmation / first rent credit" : "Booking deposit";
        var status = b.SettlementReference == null ? b.StatusLabel : $"{b.StatusLabel} · {b.SettlementReference}";
        if (paymentId.HasValue)
        {
            var p = await db.Set<TenancyPayment>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == paymentId &&
                x.RentalBookingId == id && x.PaidUtc != null);
            if (p == null) return NotFound();
            amount = p.Amount;
            date = p.PaidUtc!.Value;
            reference = p.Reference;
            purpose = p.RentInvoiceId == null ? "Prepaid final month rent" : $"Rent and utilities / Invoice #{p.RentInvoiceId}";
            status = $"{p.Status}; refund BDT {p.RefundDue:N2}; refund receipt: {p.RefundReceipt ?? "none"}";
        }
        var people = await db.Users.Where(u => u.Id == b.OwnerId || u.Id == b.TenantId).ToDictionaryAsync(u => u.Id, u => u.FullName);
        if (printable)
            return View("Receipt", new ViewModels.RentalReceipt(id, b.ListingTitle, b.Address, people[b.TenantId], people[b.OwnerId],
                reference, purpose, amount, date.AddHours(6), b.Sandbox == true, status));
        var receipt = $"DhakaRent | {(b.Sandbox == true ? "SANDBOX TEST" : "Payment receipt")}\nInvoice / reference: {reference}\nBooking #{id}: {b.ListingTitle}, {b.Address}\nTenant: {people[b.TenantId]}\nOwner: {people[b.OwnerId]}\n{purpose}\nAmount: BDT {amount:N2}\nVerified (Dhaka): {date.AddHours(6):yyyy-MM-dd HH:mm}\nStatus: {status}\n";
        return File(Encoding.UTF8.GetBytes(receipt), "text/plain; charset=utf-8", $"DhakaRent-{reference}.txt");
    }
}
