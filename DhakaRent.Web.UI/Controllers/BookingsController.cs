using System.Data;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Enums;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

[Authorize(Roles = "Admin,Tenant,PropertyOwner"), AutoValidateAntiforgeryToken, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public partial class BookingsController(ApplicationDbContext db, SslCommerzGateway gateway, IConfiguration config) : Controller
{
    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    public override void OnActionExecuted(Microsoft.AspNetCore.Mvc.Filters.ActionExecutedContext context)
    {
        base.OnActionExecuted(context);
        if (!HttpMethods.IsPost(Request.Method) || context.Exception == null ||
            context.ActionDescriptor.RouteValues["action"] is not ("Apply" or "Decide" or "ConfirmLease" or "ReviewOccupancy" or "EndSandboxLease")) return;
        var error = context.Exception.GetBaseException();
        if (context.Exception is not DbUpdateConcurrencyException &&
            error is not Microsoft.Data.SqlClient.SqlException { Number: 1205 or 2601 or 2627 or 50001 }) return;
        context.ExceptionHandled = true;
        const string message = "Occupancy changed during this request. Review the current reservation before continuing.";
        if (int.TryParse(RouteData.Values["id"]?.ToString(), out var id))
            context.Result = Back(id, message);
        else
        {
            TempData["HomeConflict"] = message;
            context.Result = RedirectToAction("Dashboard", "Tenant");
        }
    }

    private bool Admin => User.IsInRole("Admin");
    private bool CheckoutEnabled(SslCommerzGateway merchant) => merchant.Enabled && (gateway.Sandbox || config.GetValue<bool>("RentalBookings:LiveCollectionsEnabled"));
    private IQueryable<RentalBooking> Bookings => db.Set<RentalBooking>().Include(b => b.Property).Include(b => b.Unit.Floor.Building);
    private IQueryable<RentalBooking> Mine => Bookings.Where(b => Admin || b.OwnerId == Actor || b.TenantId == Actor);
    private async Task<bool> PartiesActive(RentalBooking b) => await db.Users.CountAsync(u => !u.IsSuspended && (u.Id == b.OwnerId || u.Id == b.TenantId)) == 2;
    private IActionResult Back(int id, string message)
    {
        TempData["BookingMessage"] = message;
        return RedirectToAction(nameof(Details), new { id });
    }

    public async Task<IActionResult> Index(int page = 1, string? account = null)
    {
        if (page is < 1 or > 1000000) return BadRequest();
        var query = Mine.AsNoTracking();
        if (Admin && !string.IsNullOrEmpty(account)) query = query.Where(b => b.OwnerId == account || b.TenantId == account);
        else if (Admin) query = query.Where(b => b.Stage == BookingStage.Disputed || b.Stage == BookingStage.RefundDue ||
            b.Stage == BookingStage.PayoutDue || b.Payments.Any(p => p.Status == TenancyPaymentStatus.Review ||
                p.RefundDue > 0 && p.RefundReceipt == null));
        ViewBag.Page = page;
        ViewBag.Account = account;
        var list = await query.OrderByDescending(b => b.Id).Skip((page-1)*30).Take(31).ToListAsync();
        ViewBag.More = list.Count > 30;
        return View(list.Take(30).ToList());
    }

    public async Task<IActionResult> Details(int id)
    {
        var b = await Mine.AsNoTracking().AsSplitQuery().Include(x => x.Events).Include(x => x.Payments).SingleOrDefaultAsync(x => x.Id == id);
        if (b == null) return NotFound();
        var people = await db.Users.Where(u => u.Id == b.OwnerId || u.Id == b.TenantId)
            .ToDictionaryAsync(u => u.Id, u => u.FullName);
        ViewBag.People = people;
        ViewBag.OwnerVerified = await db.Users.AnyAsync(u => u.Id == b.OwnerId && u.OwnerVerifiedUtc != null);
        if (Actor == b.OwnerId && b.DirectTerms)
            ViewBag.TenantEmail = await db.Users.Where(u => u.Id == b.TenantId).Select(u => u.Email).SingleAsync();
        ViewBag.ActiveParties = await PartiesActive(b);
        ViewBag.CheckoutEnabled = CheckoutEnabled(await gateway.ForRentalAsync(b));
        ViewBag.Sandbox = gateway.Sandbox;
        ViewBag.Tenancy = b.DirectTerms && b.LeaseId.HasValue ? await db.Leases.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == b.LeaseId) : null;
        if (b.LeaseId.HasValue && b.LateFeeAgreed)
            await DhakaRent.DataAccess.Repositories.RentLateFees.AssessAsync(db, OwnerSubscription.Today, HttpContext.RequestAborted, b.TenantId);
        ViewBag.Invoices = b.DirectTerms && b.LeaseId.HasValue
            ? await db.OccupancyInvoices.AsNoTracking().Include(i => i.Charges).Include(i => i.Payments)
                .Where(i => i.LeaseAgreementId == b.LeaseId).OrderByDescending(i => i.Month).ToListAsync()
            : new List<RentInvoice>();
        return View(b);
    }

    [HttpPost, Authorize(Roles = "Tenant")]
    public async Task<IActionResult> Apply(int propertyId, DateOnly moveIn, int occupants, bool accepted)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var p = await db.Properties.Include(p => p.Unit!).ThenInclude(u => u.Floor.Building).SingleOrDefaultAsync(p => p.Id == propertyId);
        if (p?.Unit == null || !p.IsPubliclyAvailable || p.PropertyType == PropertyType.Shop || p.OwnerId == Actor ||
            p.Unit.Floor.Building.OwnerId != p.OwnerId || await db.Users.AnyAsync(u => (u.Id == p.OwnerId || u.Id == Actor) && u.IsSuspended)) return NotFound();
        if (!ModelState.IsValid || !accepted || occupants < 1 || occupants > 100 ||
            moveIn >= new DateOnly(9999, 12, 1) || moveIn < OwnerSubscription.Today || p.AvailableFrom is DateTime available && moveIn < DateOnly.FromDateTime(available))
            return BadRequest("Choose a move-in date on or after availability, enter 1–100 residents and accept the booking terms.");
        var existing = await db.Set<RentalBooking>().Where(b => b.TenantId == Actor && b.UnitId == p.UnitId &&
            (int)b.Stage <= (int)BookingStage.Disputed).FirstOrDefaultAsync();
        if (existing != null) return Back(existing.Id, "You already have an application for this unit.");
        if (await db.UnresolvedDemoHomes.AnyAsync(b => b.UnitId == p.UnitId)) return BadRequest("The owner must reconcile this unit’s existing handover before it can be booked.");
        if (await db.TenantHasHomeAsync(Actor, moveIn))
        {
            TempData["HomeConflict"] = "Your reservation or lease overlaps this move-in. Check your confirmed move-out date in Leases and billing.";
            return RedirectToAction("Dashboard", "Tenant");
        }
        var b = new RentalBooking { PropertyId = p.Id, UnitId = p.Unit.Id, TenantId = Actor, OwnerId = p.OwnerId,
            ListingTitle = p.Title, Address = p.Address, ListingVersion = p.UpdatedAt, MonthlyRent = p.MonthlyRent,
            MoveIn = moveIn, Occupants = occupants, QuotedFirstRent = RentalBooking.ProratedRent(p.MonthlyRent, moveIn), DirectTerms = true, CombinedMoveIn = true, LateFeeAgreed = true };
        b.Advance = b.MoveInTotal;
        b.Record(Actor, "Tenant applied. The owner will quote one move-in payment covering the advance, first rent and utilities.");
        db.Add(b);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Back(b.Id, "Application submitted. No payment is due yet.");
    }

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public async Task<IActionResult> ConfirmLease(int id)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var b = await Bookings.SingleOrDefaultAsync(x => x.Id == id && x.OwnerId == Actor && x.DirectTerms);
        if (b == null) return NotFound();
        if (b.LeaseConfirmedUtc.HasValue) return Back(id, "The lease has already been confirmed.");
        if (await db.UnresolvedDemoHomes.AnyAsync(x => x.UnitId == b.UnitId || x.TenantId == b.TenantId))
            return Back(id, "Resolve the earlier sandbox handover before signing a second lease.");
        if (b.Stage != BookingStage.AdvanceVerified || !b.HoldsUnit || b.Unit.OccupancyStatus != UnitOccupancyStatus.Reserved ||
            b.PaidUtc == null || b.Sandbox == null || !BookingWorkflow.Matches(b) || !await PartiesActive(b) ||
            await db.TenantHasHomeAsync(b.TenantId, b.MoveIn, id, b.LeaseId) ||
            !b.CombinedMoveIn && !await db.Set<TenancyPayment>().AnyAsync(p => p.RentalBookingId == id && p.RentInvoiceId == null &&
                p.Status == TenancyPaymentStatus.Verified && p.Amount == b.MonthlyRent && p.RefundDue == 0) ||
            await db.Leases.IgnoreQueryFilters().AnyAsync(l => l.UnitId == b.UnitId && l.EndDate == null))
            return Back(id, "Review the reservation, move-in date and verified payment before confirming.");
        var lease = new LeaseAgreement { TenantId = b.TenantId, UnitId = b.UnitId, StartDate = b.MoveIn, IsSandbox = b.Sandbox == true,
            MonthlyRent = b.MonthlyRent, Deposit = b.MonthlyRent, LastMonthPrepaid = true, DueDay = 10, AwaitingHandover = true };
        db.Leases.Add(lease);
        await db.SaveChangesAsync();
        b.LeaseId = lease.Id;
        b.LeaseConfirmedUtc = DateTime.UtcNow;
        b.Record(Actor, b.Sandbox == true ? "Owner confirmed the sandbox lease preview." : $"Owner confirmed lease #{b.LeaseId}. Awaiting key handover.");
        if (b.OwnerConfirmed && b.TenantConfirmed) await CompleteHandover(b);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Back(id, "Lease confirmed with the tenant and unit from this booking.");
    }

    [HttpPost]
    public async Task<IActionResult> Decide(int id, string command, string? note, decimal water = 0, decimal gas = 0, decimal electricity = 0, decimal service = 0)
    {
        note = note?.Trim() ?? "";
        if (note.Length > 400 || (command is "dispute" or "refund" or "cancel") && note.Length == 0)
            return BadRequest("Enter a reason or verification reference (up to 400 characters).");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var b = await Mine.SingleOrDefaultAsync(x => x.Id == id);
        if (b == null) return NotFound();
        if (command is "approve" or "keys" or "finish" && await db.UnresolvedDemoHomes.AnyAsync(x => x.UnitId == b.UnitId || x.TenantId == b.TenantId))
            return Back(id, "Resolve the earlier sandbox handover before continuing.");
        if (command == "approve")
        {
            if (Actor != b.OwnerId) return Back(id, "Only the property owner can approve this booking.");
            if (await db.TenantHasHomeAsync(b.TenantId, b.MoveIn, id, b.LeaseId))
                return Back(id, "This tenant already has an approved reservation or an open lease.");
            if (!gateway.Sandbox && b.QuotedFirstRent.HasValue &&
                !await db.Users.AnyAsync(u => u.Id == b.OwnerId && u.OwnerVerifiedUtc != null))
                return Back(id, "Your owner identity review must be completed before reserving a home for live payment.");
            if (b.CombinedMoveIn)
            {
                if (!ModelState.IsValid || new[] { water, gas, electricity, service }.Any(v => v < 0 || v > 10000000 || decimal.Round(v, 2) != v))
                    return Back(id, "Enter non-negative utility amounts up to BDT 10,000,000 with at most two decimal places.");
                b.Water = water;
                b.Gas = gas;
                b.Electricity = electricity;
                b.Service = service;
                b.Advance = b.MoveInTotal;
            }
        }
        if (command == "approve" && !CheckoutEnabled(await gateway.ForRentalAsync(b)))
            return Back(id, "Merchant checkout must be enabled before reserving the unit.");
        if (command == "approve" && await db.OccupancyLeases.AnyAsync(l => l.UnitId == b.UnitId && (l.EndDate == null || l.EndDate > b.MoveIn)))
            return Back(id, "Move-in overlaps an existing lease.");
        if (command == "finish" && !b.DirectTerms && b.OwnerConfirmed && b.TenantConfirmed &&
            (Actor == b.OwnerId || Actor == b.TenantId) && b.Stage == BookingStage.AdvanceVerified &&
            BookingWorkflow.Matches(b) && await PartiesActive(b))
        {
            await CompleteHandover(b);
            await tx.CommitAsync();
            return Back(id, "Handover completed.");
        }
        if (command is "keys" or "finish" && await db.Leases.IgnoreQueryFilters().AnyAsync(l => l.Id != b.LeaseId &&
            l.EndDate == null && (l.UnitId == b.UnitId || l.TenantId == b.TenantId && !l.AwaitingHandover)))
            return Back(id, "The previous occupant must return the keys before this handover.");
        if (command == "keys" && b.DirectTerms && !b.CombinedMoveIn && !await db.Set<TenancyPayment>().AnyAsync(p => p.RentalBookingId == id &&
            p.RentInvoiceId == null && p.Status == TenancyPaymentStatus.Verified && p.RefundDue == 0))
            return Back(id, "Pay the one-month advance rent before confirming the lease.");
        if (command == "keys" && await db.Leases.IgnoreQueryFilters().AnyAsync(l => l.TenantId == b.TenantId &&
            l.Id != b.LeaseId && !l.AwaitingHandover &&
            (l.EndDate > b.MoveIn || l.ConfirmedMoveOut != null && l.EndDate >= b.MoveIn)))
            return Back(id, "Record the previous home's actual move-out before handing over the new keys.");
        if (command == "keys" && b.DirectTerms && !b.LeaseConfirmedUtc.HasValue)
            return Back(id, "The owner must review and confirm the lease first.");
        try { BookingWorkflow.Decide(b, command, Actor, Admin, note, await PartiesActive(b)); }
        catch (InvalidOperationException e) { return Back(id, e.Message); }
        if (command == "refund" && b.DirectTerms)
        {
            var deposits = await db.Set<TenancyPayment>().Where(p => p.RentalBookingId == b.Id && p.RentInvoiceId == null &&
                p.PaidUtc != null).ToListAsync();
            foreach (var deposit in deposits) deposit.RefundDue = deposit.Amount;
            if (b.LeaseId is int signedLease)
            {
                var cancelled = await db.Leases.IgnoreQueryFilters().SingleAsync(l => l.Id == signedLease && l.AwaitingHandover);
                cancelled.EndDate = b.MoveIn;
            }
        }
        if (command == "approve")
            db.Add(new RentalNotice { UserId = b.TenantId, EventKey = $"booking-approved-{b.Id}",
                Message = $"Owner confirmed availability for {b.ListingTitle}. Open Rental bookings → #{b.Id} to pay ৳{b.Advance:N2}." });
        if (command == "keys" && b.OwnerConfirmed && b.TenantConfirmed)
            await CompleteHandover(b);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        if (command == "keys")
        {
            if (b.OwnerConfirmed && b.TenantConfirmed)
                return Back(id, "Handover complete. Open the lease below.");
            return Back(id, b.OwnerConfirmed ? "Keys marked as delivered. Waiting for the tenant to confirm receipt."
                : "Keys marked as received. Waiting for the owner to confirm delivery.");
        }
        return Back(id, "Booking updated.");
    }

    [HttpPost, Authorize(Roles = "Tenant")]
    public async Task<IActionResult> Pay(int id, string phone, string address, string city)
    {
        var b = await Bookings.SingleOrDefaultAsync(x => x.Id == id && x.TenantId == Actor);
        if (b == null) return NotFound();
        var merchant = await gateway.ForRentalAsync(b);
        if (!merchant.Sandbox && b.QuotedFirstRent.HasValue && !b.Sandbox.HasValue &&
            !await db.Users.AnyAsync(u => u.Id == b.OwnerId && u.OwnerVerifiedUtc != null))
            return Back(id, "Live payment is waiting for the owner's identity review.");
        if (!CheckoutEnabled(merchant) || !await PartiesActive(b) || !BookingWorkflow.Matches(b) || b.Stage != BookingStage.AwaitingAdvance ||
            !b.HoldsUnit || b.ExpiresUtc <= DateTime.UtcNow || b.Sandbox.HasValue && b.Sandbox != gateway.Sandbox)
            return Back(id, "Checkout unavailable. Check the hold deadline and booking status.");
        if (await db.TenantHasHomeAsync(b.TenantId, b.MoveIn, id, b.LeaseId))
            return Back(id, "Checkout blocked because this tenant has another approved reservation or lease.");
        if (b.Sandbox.HasValue)
            return gateway.IsHostedUrl(b.CheckoutUrl) ? Redirect(b.CheckoutUrl!) : Back(id, "Use Check payment status for the existing checkout.");
        if (!ModelState.IsValid || !Regex.IsMatch(phone, @"\A(?:\+?88)?01[3-9][0-9]{8}\z") ||
            string.IsNullOrWhiteSpace(address) || address.Length > 50 || string.IsNullOrWhiteSpace(city) || city.Length > 50)
            return Back(id, "Enter a Bangladesh mobile number, city and billing address.");
        var user = await db.Users.SingleAsync(u => u.Id == Actor);
        if (string.IsNullOrWhiteSpace(user.Email)) return Back(id, "An account email is required for checkout.");
        b.Sandbox = merchant.Sandbox;
        if (b.DirectTerms) b.MerchantStore = merchant.StoreId;
        b.Record(Actor, gateway.Sandbox ? "Sandbox checkout initiated." : "Live merchant checkout initiated.");
        await db.SaveChangesAsync();
        try
        {
            var url = await merchant.CheckoutAsync(b.Reference, b.Advance, true, user.FullName, user.Email, phone, address, city, b.CombinedMoveIn ? "Move-in: advance, first rent and utilities" : null);
            if (url != null)
            {
                b.CheckoutUrl = url;
                b.Revision = Guid.NewGuid();
                await db.SaveChangesAsync();
                return Redirect(url);
            }
        }
        catch (Exception e) when (Unavailable(e)) { }
        return Back(id, "Checkout could not be opened. Check the existing payment before cancelling and applying again.");
    }

    [AllowAnonymous, HttpPost, IgnoreAntiforgeryToken, RequestSizeLimit(32768)]
    public Task<IActionResult> Notify([FromForm(Name="tran_id")] string? reference, [FromForm(Name="val_id")] string? validation) =>
        Callback(reference, validation, true);

    [AllowAnonymous, HttpPost, IgnoreAntiforgeryToken, RequestSizeLimit(32768)]
    public Task<IActionResult> Return([FromForm(Name="tran_id")] string? reference, [FromForm(Name="val_id")] string? validation) =>
        Callback(reference, validation, false);

    private async Task<IActionResult> Callback(string? reference, string? validation, bool notification)
    {
        if (reference?.Length != 28 || validation?.Length > 100) return BadRequest();
        if (reference.StartsWith("RC", StringComparison.Ordinal)) return await CollectionCallback(reference, validation, notification);
        if (!reference.StartsWith("RB", StringComparison.Ordinal)) return BadRequest();
        var b = await Bookings.SingleOrDefaultAsync(x => x.Reference == reference && x.Sandbox != null);
        if (b == null) return NotFound();
        var ok = await Verify(b, validation);
        if (notification) return ok ? Ok() : StatusCode(503);
        return RedirectToAction(nameof(Details), new { b.Id });
    }

    [HttpPost]
    public async Task<IActionResult> Check(int id)
    {
        var b = await Mine.SingleOrDefaultAsync(x => x.Id == id);
        if (b == null) return NotFound();
        return await Verify(b, null) ? Back(id, "Verification recorded. See the booking history.") :
            Back(id, "Payment not yet confirmed. Keep the reference and check again before paying.");
    }

    private async Task<bool> Verify(RentalBooking b, string? validation)
    {
        if (b.PaidUtc.HasValue) return true;
        var merchant = await gateway.ForRentalAsync(b);
        if (!merchant.Enabled || b.Sandbox != merchant.Sandbox) return false;
        GatewayResult result;
        try { result = await merchant.VerifyAsync(b.Reference, b.Advance, validation); }
        catch (Exception e) when (Unavailable(e)) { return false; }
        if (result == GatewayResult.Unconfirmed) return false;
        if (result == GatewayResult.Closed)
        {
            if (b.Stage != BookingStage.AwaitingAdvance) return true;
            b.Stage = BookingStage.Cancelled;
            b.Release();
            b.Record("Gateway", "Provider confirmed checkout closed without payment.");
        }
        else
        {
            b.PaidUtc = DateTime.UtcNow;
            if (b.Stage == BookingStage.AwaitingAdvance && b.HoldsUnit && b.ExpiresUtc > b.PaidUtc &&
                BookingWorkflow.Matches(b) && await PartiesActive(b))
                b.Stage = result == GatewayResult.Review ? BookingStage.Disputed : BookingStage.AdvanceVerified;
            else
            {
                b.Stage = BookingStage.RefundDue;
                b.Release();
            }
            b.Record("Gateway", result == GatewayResult.Review ? "Gateway flagged this payment for review." : b.CombinedMoveIn && b.Stage == BookingStage.AdvanceVerified ? "Move-in payment verified. Owner can review and confirm the lease." : $"Payment recorded. {b.Stage}.");
        }
        b.CheckoutUrl = null;
        await db.SaveChangesAsync();
        return true;
    }

    private async Task CompleteHandover(RentalBooking b)
    {
        var lease = b.LeaseId.HasValue
            ? await db.Leases.IgnoreQueryFilters().SingleAsync(l => l.Id == b.LeaseId && l.AwaitingHandover && l.EndDate == null)
            : new LeaseAgreement { TenantId = b.TenantId, UnitId = b.UnitId, StartDate = b.MoveIn,
                MonthlyRent = b.MonthlyRent, IsSandbox = b.Sandbox == true, Deposit = b.DirectTerms ? b.MonthlyRent : b.Advance,
                LastMonthPrepaid = b.DirectTerms, DueDay = b.DirectTerms ? 10 : Math.Min(28, b.MoveIn.Day) };
        lease.AwaitingHandover = false;
        if (b.DirectTerms)
        {
            var month = new DateOnly(b.MoveIn.Year, b.MoveIn.Month, 1);
            var first = new RentInvoice { Month = month, DueDate = b.MoveIn.Day > 10 ? b.MoveIn : month.AddDays(9) };
            first.Charges.Add(new InvoiceCharge { Description = "Rent", Amount = b.FirstRent });
            if (b.CombinedMoveIn)
            {
                first.Charges.AddRange(b.UtilityCharges());
                first.UtilitiesPosted = true;
            }
            first.Payments.Add(new ManualPayment { Amount = b.CombinedMoveIn ? b.FirstRent + b.Utilities : Math.Min(b.Advance, lease.MonthlyRent),
                ConfirmedAtUtc = b.PaidUtc!.Value, ConfirmedBy = "SSLCOMMERZ", Reference = b.Reference });
            lease.AdvanceRefundDue = b.CombinedMoveIn ? 0 : Math.Max(0, b.Advance - lease.MonthlyRent);
            lease.Invoices.Add(first);
            lease.NextRentInvoiceMonth = month.AddMonths(1);
        }
        if (!b.LeaseId.HasValue) db.Leases.Add(lease);
        b.Unit.OccupancyStatus = UnitOccupancyStatus.Occupied;
        b.HoldsUnit = false;
        await db.SaveChangesAsync();
        b.LeaseId = lease.Id;
        if (b.Stage != BookingStage.Completed)
            b.Stage = b.DirectTerms ? BookingStage.Completed : BookingStage.PayoutDue;
        b.Record(Actor, b.Sandbox == true ? "Demo handover complete." :
            "Both parties confirmed the keys. Lease activated.");
        await db.SaveChangesAsync();

    }

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public async Task<IActionResult> ReviewOccupancy(int id, string decision)
    {
        if (decision is not ("keep" or "archive")) return BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var b = await db.UnresolvedDemoHomes.Include(x => x.Unit).SingleOrDefaultAsync(x => x.Id == id && x.OwnerId == Actor);
        if (b == null) return NotFound();
        if (decision == "keep")
        {
            var hasConflict = await db.Leases.IgnoreQueryFilters().AnyAsync(l =>
                    (l.EndDate == null || !l.AwaitingHandover && l.EndDate > b.MoveIn) &&
                    (l.UnitId == b.UnitId || l.TenantId == b.TenantId)) ||
                await db.Set<RentalBooking>().AnyAsync(x => x.HoldsUnit && (x.UnitId == b.UnitId || x.TenantId == b.TenantId)) ||
                await db.UnresolvedDemoHomes.AnyAsync(x => x.TenantId == b.TenantId && x.UnitId != b.UnitId);
            if (hasConflict) return Back(id, "Resolve the other reservation, lease or disputed occupancy before confirming this tenant.");
            var otherRecords = await db.UnresolvedDemoHomes.Where(x => x.UnitId == b.UnitId && x.OwnerId == Actor && x.Id != id).ToListAsync();
            foreach (var other in otherRecords) ArchiveDemo(other);
            await CompleteHandover(b);
        }
        else
        {
            ArchiveDemo(b);
            await db.SaveChangesAsync();
            await ReleaseReviewedUnit(b);
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Back(id, "Occupancy review saved. The original test receipts remain available.");
    }

    private void ArchiveDemo(RentalBooking booking)
    {
        booking.Stage = BookingStage.ArchivedDemo;
        booking.Record(Actor, "Owner archived the duplicate test handover during occupancy review.");
    }

    private async Task ReleaseReviewedUnit(RentalBooking b)
    {
        if (b.Unit.OccupancyStatus == UnitOccupancyStatus.Occupied &&
            !await db.UnresolvedDemoHomes.AnyAsync(x => x.UnitId == b.UnitId) &&
            !await db.Leases.IgnoreQueryFilters().AnyAsync(l => l.UnitId == b.UnitId && l.EndDate == null) &&
            !await db.Set<RentalBooking>().AnyAsync(x => x.UnitId == b.UnitId && x.HoldsUnit))
            b.Unit.OccupancyStatus = UnitOccupancyStatus.Vacant;
    }

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public async Task<IActionResult> EndSandboxLease(int id, DateOnly end)
    {
        var lease = SandboxLeaseHistory.HandedOver(db).Where(b => b.Id == id && b.OwnerId == Actor);
        var booking = await lease.AsNoTracking().SingleOrDefaultAsync();
        if (booking == null) return NotFound();
        if (!ModelState.IsValid || end < booking.MoveIn || end > OwnerSubscription.Today)
            return Back(id, "Choose a move-out date between move-in and today.");

        if (booking.SandboxMoveOut.HasValue || booking.Stage == BookingStage.ArchivedDemo) return Back(id, "This test record is already closed.");
        if (booking.LeaseId is int leaseId)
        {
            try { await new DhakaRent.DataAccess.Repositories.RentalOperations(db).EndAsync(Actor, leaseId, end); }
            catch (ArgumentException e) { return Back(id, e.Message); }
            return Back(id, "Sandbox move-out recorded. The keys have been returned.");
        }
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var old = await db.UnresolvedDemoHomes.Include(b => b.Unit).SingleOrDefaultAsync(b => b.Id == id && b.OwnerId == Actor);
        if (old == null) return Back(id, "Review the current handover record.");
        old.SandboxMoveOut = end;
        old.Record(Actor, $"Owner recorded key return on {end:yyyy-MM-dd}.");
        await db.SaveChangesAsync();
        await ReleaseReviewedUnit(old);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Back(id, "Sandbox move-out saved.");
    }

    [HttpPost, Authorize(Roles = "Admin,PropertyOwner")]
    public async Task<IActionResult> Settle(int id, string receipt)
    {
        var b = await Bookings.SingleOrDefaultAsync(x => x.Id == id && (Admin || x.DirectTerms && x.OwnerId == Actor));
        if (b == null) return NotFound();
        if (b.Stage is not (BookingStage.RefundDue or BookingStage.PayoutDue) || !b.PaidUtc.HasValue ||
            string.IsNullOrWhiteSpace(receipt) || receipt.Trim().Length > 80) return BadRequest();
        if (b.Stage == BookingStage.PayoutDue && await db.Users.AnyAsync(u => u.Id == b.OwnerId && u.IsSuspended))
            return Back(id, "Owner suspended. Keep the payout frozen and reconcile with the merchant before restoring access.");
        var reference = (b.Sandbox == true ? "TEST-" : "") + receipt.Trim().ToUpperInvariant();
        if (await db.Set<RentalBooking>().AnyAsync(x => x.SettlementReference == reference)) return Back(id, "Settlement reference already recorded.");
        b.SettlementReference = reference;
        b.Stage = b.Stage == BookingStage.RefundDue ? BookingStage.Refunded : BookingStage.Completed;
        b.Record(Actor, $"Settlement recorded: {reference}.");
        await db.SaveChangesAsync();
        return Back(id, "Settlement receipt saved.");
    }

    private static bool Unavailable(Exception e) => e is HttpRequestException or TaskCanceledException or JsonException;
}
