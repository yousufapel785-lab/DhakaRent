using System.Data;
using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Enums;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

[Authorize(Roles = "Admin"), AutoValidateAntiforgeryToken, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AccountReviewController(ApplicationDbContext db) : Controller
{
    private IQueryable<AccountReviewRow> Accounts =>
        from u in db.Users
        join ur in db.UserRoles on u.Id equals ur.UserId
        join role in db.Roles on ur.RoleId equals role.Id
        where (role.Name == "Tenant" || role.Name == "PropertyOwner") &&
            !(from ar in db.UserRoles join r in db.Roles on ar.RoleId equals r.Id where ar.UserId == u.Id && r.Name == "Admin" select ar).Any()
        select new AccountReviewRow { Id = u.Id, Name = u.FullName, Email = u.Email, Role = role.Name, Blocked = u.IsSuspended,
            Bookings = db.Set<RentalBooking>().Count(b => b.OwnerId == u.Id || b.TenantId == u.Id),
            Leases = db.Leases.Count(l => l.TenantId == u.Id || l.Unit.Floor.Building.OwnerId == u.Id),
            ListingReports = db.PropertyReports.Count(p => db.Properties.Any(l => l.Id == p.PropertyId && l.OwnerId == u.Id)) };

    public async Task<IActionResult> Index(string? search, int page = 1, bool unverifiedOwners = false)
    {
        if (page is < 1 or > 1000000 || search?.Length > 256) return BadRequest();
        var query = Accounts;
        if (unverifiedOwners)
            query = query.Where(a => a.Role == "PropertyOwner" && !a.Blocked && db.Users.Any(u => u.Id == a.Id && u.OwnerVerifiedUtc == null));
        ViewBag.Unverified = unverifiedOwners;
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(a => a.Name.Contains(search) || (a.Email != null && a.Email.Contains(search)));
        ViewBag.Search = search;
        ViewBag.Page = page;
        var rows = await query.OrderBy(a => a.Name).ThenBy(a => a.Id).Skip((page-1)*30).Take(31).ToListAsync();
        ViewBag.More = rows.Count > 30;
        return View(rows.Take(30).ToList());
    }

    public async Task<IActionResult> Details(string id)
    {
        var account = await Accounts.FirstOrDefaultAsync(a => a.Id == id);
        if (account == null) return NotFound();
        var history = await db.Set<AccountModeration>().AsNoTracking().Where(m => m.UserId == id).OrderByDescending(m => m.Id).ToListAsync();
        var leases = await db.Leases.AsNoTracking().Where(l => l.TenantId == id || l.Unit.Floor.Building.OwnerId == id)
            .OrderByDescending(l => l.StartDate).Select(l => new AccountLease(l.Unit.Floor.Building.Name, l.Unit.UnitNumber,
                l.StartDate, l.EndDate)).ToListAsync();
        var reports = await db.PropertyReports.AsNoTracking().Where(r => r.ReporterId == id ||
            db.Properties.Any(p => p.Id == r.PropertyId && p.OwnerId == id)).OrderByDescending(r => r.Id).ToListAsync();
        ViewBag.Verified = await db.Users.Where(u => u.Id == id).Select(u => u.OwnerVerifiedUtc).SingleAsync();
        return View(new AccountReviewDetails(account, history, leases, reports));
    }

    [HttpPost]
    public async Task<IActionResult> OwnerReview(string id, bool verified, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 45) return BadRequest("Enter a review note up to 45 characters.");
        if (!await Accounts.AnyAsync(a => a.Id == id && a.Role == "PropertyOwner" && !a.Blocked)) return NotFound();
        var owner = await db.Users.SingleAsync(u => u.Id == id);
        if (owner.OwnerVerifiedUtc.HasValue != verified)
        {
            owner.OwnerVerifiedUtc = verified ? DateTime.UtcNow : null;
            owner.ConcurrencyStamp = Guid.NewGuid().ToString();
            db.Add(new RentalNotice { UserId = id, EventKey = $"owner-review-{owner.ConcurrencyStamp}",
                Message = verified ? "Owner identity review complete. You can request a live rental payment when your merchant account is ready." : "Owner identity verification was withdrawn." });
            db.AuditEvents.Add(new() { ActorId = User.FindFirstValue(ClaimTypes.NameIdentifier)!,
                Action = (verified ? "Owner identity reviewed: " : "Owner review withdrawn: ") + reason.Trim(), Resource = $"Owner/{id}" });
            await db.SaveChangesAsync();
        }
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> Moderate(string id, bool suspend, string reason)
    {
        if (!ModelState.IsValid || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 400) return BadRequest("Give a reason (up to 400 characters).");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        if (!await Accounts.AnyAsync(a => a.Id == id)) return NotFound();
        var user = await db.Users.SingleAsync(u => u.Id == id);
        if (user.IsSuspended != suspend)
        {
            user.IsSuspended = suspend;
            user.SecurityStamp = Guid.NewGuid().ToString();
            user.ConcurrencyStamp = Guid.NewGuid().ToString();
            const string moderationHold = "Suspended for account review.";
            if (suspend)
            {
                user.OwnerVerifiedUtc = null;
                var listings = await db.Properties.Where(p => p.OwnerId == id && (p.ListingStatus == ListingStatus.Approved || p.ListingStatus == ListingStatus.Pending)).ToListAsync();
                foreach (var p in listings) { p.ListingStatus = ListingStatus.Suspended; p.RejectionReason = moderationHold; p.UpdatedAt = DateTime.UtcNow; }
                var bookings = await db.Set<RentalBooking>().Include(b => b.Unit).Where(b => (b.TenantId == id || b.OwnerId == id) &&
                    (int)b.Stage <= (int)BookingStage.AdvanceVerified).ToListAsync();
                foreach (var b in bookings)
                {
                    if (b.PaidUtc.HasValue) b.Stage = BookingStage.Disputed;
                    else { b.Stage = BookingStage.Cancelled; b.Release(); }
                    b.Record("Administrator", "Account suspended. " + (b.PaidUtc.HasValue ? "Booking paused for review." : "Unpaid booking closed."));
                }
            }
            else
            {
                var listings = await db.Properties.Where(p => p.OwnerId == id && p.ListingStatus == ListingStatus.Suspended &&
                    p.RejectionReason == moderationHold).ToListAsync();
                foreach (var p in listings) { p.ListingStatus = ListingStatus.Pending; p.RejectionReason = null; p.UpdatedAt = DateTime.UtcNow; }
            }
            db.Add(new AccountModeration { UserId = id, AdminId = User.FindFirstValue(ClaimTypes.NameIdentifier)!,
                Blocked = suspend, Reason = reason.Trim() });
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return RedirectToAction(nameof(Details), new { id });
    }
}
