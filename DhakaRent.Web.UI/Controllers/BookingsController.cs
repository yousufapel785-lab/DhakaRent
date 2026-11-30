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
public class BookingsController(ApplicationDbContext db, SslCommerzGateway gateway, IConfiguration config) : Controller
{
    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private bool Admin => User.IsInRole("Admin");
    private bool CheckoutEnabled => gateway.Enabled && (gateway.Sandbox || config.GetValue<bool>("RentalBookings:LiveCollectionsEnabled"));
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
        ViewBag.Page = page;
        ViewBag.Account = account;
        var list = await query.OrderByDescending(b => b.Id).Skip((page-1)*30).Take(31).ToListAsync();
        ViewBag.More = list.Count > 30;
        return View(list.Take(30).ToList());
    }

    public async Task<IActionResult> Details(int id)
    {
        var b = await Mine.AsNoTracking().Include(x => x.Events).SingleOrDefaultAsync(x => x.Id == id);
        if (b == null) return NotFound();
        var people = await db.Users.Where(u => u.Id == b.OwnerId || u.Id == b.TenantId)
            .ToDictionaryAsync(u => u.Id, u => u.FullName);
        ViewBag.People = people;
        ViewBag.ActiveParties = await PartiesActive(b);
        ViewBag.CheckoutEnabled = CheckoutEnabled;
        ViewBag.Sandbox = gateway.Sandbox;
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
            moveIn < OwnerSubscription.Today || p.AvailableFrom is DateTime available && moveIn < DateOnly.FromDateTime(available))
            return BadRequest("Choose a move-in date on or after availability, enter 1–100 residents and accept the booking terms.");
        var existing = await db.Set<RentalBooking>().Where(b => b.TenantId == Actor && b.UnitId == p.UnitId &&
            (int)b.Stage <= (int)BookingStage.Disputed).FirstOrDefaultAsync();
        if (existing != null) return Back(existing.Id, "You already have an application for this unit.");
        var b = new RentalBooking { PropertyId = p.Id, UnitId = p.Unit.Id, TenantId = Actor, OwnerId = p.OwnerId,
            ListingTitle = p.Title, Address = p.Address, ListingVersion = p.UpdatedAt, MonthlyRent = p.MonthlyRent,
            MoveIn = moveIn, Occupants = occupants, Advance = RentalBooking.AdvanceFor(p.MonthlyRent) };
        b.Record(Actor, "Tenant applied and accepted the refundable security deposit and handover terms.");
        db.Add(b);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Back(b.Id, "Application submitted. No payment is due yet.");
    }

    [HttpPost]
    public async Task<IActionResult> Decide(int id, string command, string? note, bool evidenceChecked = false)
    {
        note = note?.Trim() ?? "";
        if (command == "verify" && !evidenceChecked) return BadRequest("Confirm the listing and beneficiary evidence first.");
        if (note.Length > 400 || (command is "verify" or "dispute" or "refund" or "cancel") && note.Length == 0)
            return BadRequest("Enter a reason or verification reference (up to 400 characters).");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var b = await Mine.SingleOrDefaultAsync(x => x.Id == id);
        if (b == null) return NotFound();
        if (command == "approve" && !CheckoutEnabled)
            return Back(id, "Merchant checkout must be enabled before reserving the unit.");
        if (command == "approve" && await db.Leases.AnyAsync(l => l.UnitId == b.UnitId && (l.EndDate == null || l.EndDate >= b.MoveIn)))
            return Back(id, "Move-in overlaps an existing lease.");
        try { BookingWorkflow.Decide(b, command, Actor, Admin, note, await PartiesActive(b)); }
        catch (InvalidOperationException e) { return Back(id, e.Message); }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Back(id, "Booking updated.");
    }

    [HttpPost, Authorize(Roles = "Tenant")]
    public async Task<IActionResult> Pay(int id, string phone, string address, string city)
    {
        var b = await Bookings.SingleOrDefaultAsync(x => x.Id == id && x.TenantId == Actor);
        if (b == null) return NotFound();
        if (!CheckoutEnabled || !await PartiesActive(b) || !BookingWorkflow.Matches(b) || b.Stage != BookingStage.AwaitingAdvance ||
            !b.HoldsUnit || b.ExpiresUtc <= DateTime.UtcNow || b.Sandbox.HasValue && b.Sandbox != gateway.Sandbox)
            return Back(id, "Checkout unavailable. Check the hold deadline and booking status.");
        if (b.Sandbox.HasValue)
            return gateway.IsHostedUrl(b.CheckoutUrl) ? Redirect(b.CheckoutUrl!) : Back(id, "Use Check payment status for the existing checkout.");
        if (!ModelState.IsValid || !Regex.IsMatch(phone, @"\A(?:\+?88)?01[3-9][0-9]{8}\z") ||
            string.IsNullOrWhiteSpace(address) || address.Length > 50 || string.IsNullOrWhiteSpace(city) || city.Length > 50)
            return Back(id, "Enter a Bangladesh mobile number, city and billing address.");
        var user = await db.Users.SingleAsync(u => u.Id == Actor);
        if (string.IsNullOrWhiteSpace(user.Email)) return Back(id, "An account email is required for checkout.");
        b.Sandbox = gateway.Sandbox;
        b.Record(Actor, gateway.Sandbox ? "Sandbox checkout initiated." : "Live merchant checkout initiated.");
        await db.SaveChangesAsync();
        try
        {
            var url = await gateway.CheckoutAsync(b.Reference, b.Advance, true, user.FullName, user.Email, phone, address, city);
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
        if (reference?.Length != 28 || !reference.StartsWith("RB") || validation?.Length > 100) return BadRequest();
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
        if (!gateway.Enabled || b.Sandbox != gateway.Sandbox) return false;
        GatewayResult result;
        try { result = await gateway.VerifyAsync(b.Reference, b.Advance, validation); }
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
            b.Record("Gateway", result == GatewayResult.Review ? "Authenticated advance flagged for risk review. Owner payout frozen." : $"Advance verified. {b.Stage}.");
        }
        b.CheckoutUrl = null;
        await db.SaveChangesAsync();
        return true;
    }

    [HttpPost, Authorize(Roles = "Admin")]
    public async Task<IActionResult> AuthorizePayout(int id)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var b = await Bookings.SingleOrDefaultAsync(x => x.Id == id);
        if (b == null) return NotFound();
        if (!b.PaidUtc.HasValue || !b.HoldsUnit || !b.TenantConfirmed || !b.OwnerConfirmed ||
            b.Stage != BookingStage.AdvanceVerified || !BookingWorkflow.Matches(b) || !await PartiesActive(b) ||
            b.Unit.OccupancyStatus != UnitOccupancyStatus.Reserved)
            return Back(id, "Both parties must confirm handover and the booking must be free of disputes.");
        if (b.Sandbox == true) b.Release();
        else
        {
            var lease = new LeaseAgreement { TenantId = b.TenantId, UnitId = b.UnitId, StartDate = b.MoveIn,
                MonthlyRent = b.MonthlyRent, Deposit = b.Advance, DueDay = Math.Min(28, b.MoveIn.Day) };
            db.Leases.Add(lease);
            b.Unit.OccupancyStatus = UnitOccupancyStatus.Occupied;
            b.HoldsUnit = false;
            await db.SaveChangesAsync();
            b.LeaseId = lease.Id;
        }
        b.Stage = BookingStage.PayoutDue;
        b.Record(Actor, b.Sandbox == true ? "Demo handover accepted. Simulated payout due." :
            "Lease created. Owner payout authorized after both parties confirmed keys.");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Back(id, "Handover recorded.");
    }

    [HttpPost, Authorize(Roles = "Admin")]
    public async Task<IActionResult> Settle(int id, string receipt)
    {
        var b = await Bookings.SingleOrDefaultAsync(x => x.Id == id);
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
