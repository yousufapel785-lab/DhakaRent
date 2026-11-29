using System.Globalization;
using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Enums;
using DhakaRent.Web.UI.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

[Authorize(Roles = "PropertyOwner")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class RentStatementsController(ApplicationDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RentStatementFilter filter, CancellationToken cancel)
    {
        var ownerId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(6));
        if (!Request.Query.ContainsKey(nameof(filter.Month))) filter.Month = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (!Request.Query.ContainsKey(nameof(filter.Year))) filter.Year = today.Year;
        if (!Request.Query.ContainsKey(nameof(filter.PaymentDate))) filter.PaymentDate = today;
        filter.Tenant = filter.Tenant?.Trim();

        var buildings = await db.Buildings.AsNoTracking().Where(b => b.OwnerId == ownerId)
            .OrderBy(b => b.IsArchived).ThenBy(b => b.Name).ThenBy(b => b.Id)
            .Select(b => new StatementBuilding(b.Id, b.Name, b.IsArchived)).ToListAsync(cancel);
        if (filter.BuildingId.HasValue && buildings.All(b => b.Id != filter.BuildingId)) return NotFound();

        var activeLeases = from lease in db.Leases join tenant in db.Users on lease.TenantId equals tenant.Id
                           where lease.EndDate == null && lease.Unit.Floor.Building.OwnerId == ownerId
                           select new { lease.UnitId, tenant.FullName, lease.MonthlyRent };
        var units = await (from u in db.RentalUnits.AsNoTracking()
            where u.Floor.Building.OwnerId == ownerId
            join lease in activeLeases on u.Id equals lease.UnitId into leases
            from lease in leases.DefaultIfEmpty()
            orderby u.Floor.BuildingId, u.Floor.FloorNumber, u.UnitNumber
            select new StatementUnit(u.Id, u.Floor.BuildingId, u.Floor.FloorNumber, u.UnitNumber, u.OccupancyStatus,
                db.Properties.Where(p => p.UnitId == u.Id && p.OwnerId == ownerId && p.ListingStatus == ListingStatus.Approved &&
                    !u.Floor.Building.IsArchived && u.OccupancyStatus == UnitOccupancyStatus.Vacant)
                    .Select(p => (int?)p.Id).FirstOrDefault(),
                lease.FullName, (decimal?)lease.MonthlyRent)).ToListAsync(cancel);
        if (filter.UnitId.HasValue && !units.Any(u => u.Id == filter.UnitId &&
            (!filter.BuildingId.HasValue || u.BuildingId == filter.BuildingId))) return NotFound();

        var range = filter.GetPeriod();
        if (range == null) ModelState.AddModelError("", "Choose a valid period. The ending month must be on or after the starting month.");
        if (filter.Tenant?.Length > 256) ModelState.AddModelError("", "Enter a tenant name or email of up to 256 characters.");
        var owner = await db.Users.Where(u => u.Id == ownerId).Select(u => u.FullName).SingleAsync(cancel);
        if (!ModelState.IsValid || range == null)
            return View(new RentStatementPage(filter, buildings, units, [], "", owner));

        var (first, last) = range.Value;
        var invoices = db.Invoices.AsNoTracking().Where(i => i.Lease.Unit.Floor.Building.OwnerId == ownerId);
        if (filter.BuildingId.HasValue) invoices = invoices.Where(i => i.Lease.Unit.Floor.BuildingId == filter.BuildingId);
        if (filter.UnitId.HasValue) invoices = invoices.Where(i => i.Lease.UnitId == filter.UnitId);
        string periodLabel;
        if (filter.Period == "Day")
        {
            var fromUtc = DateTime.SpecifyKind(first.ToDateTime(TimeOnly.MinValue).AddHours(-6), DateTimeKind.Utc);
            var untilUtc = fromUtc.AddDays(1);
            invoices = invoices.Where(i => i.Payments.Any(p => p.ConfirmedAtUtc >= fromUtc && p.ConfirmedAtUtc < untilUtc));
            periodLabel = $"Payments received on {first:dd MMM yyyy} (Dhaka)";
        }
        else
        {
            invoices = invoices.Where(i => i.Month >= first && i.Month <= last);
            periodLabel = filter.Period switch
            {
                "Year" => $"Billing year {first:yyyy}",
                "Month" => $"Billing month {first:MMMM yyyy}",
                _ => $"Billing months {first:MMM yyyy} – {last:MMM yyyy}"
            };
        }
        var tenants = db.Users.AsNoTracking();
        if (!string.IsNullOrEmpty(filter.Tenant))
        {
            var term = filter.Tenant.ToUpperInvariant();
            tenants = term.Contains('@')
                ? tenants.Where(u => u.NormalizedEmail == term)
                : tenants.Where(u => u.FullName.ToUpper().Contains(term));
        }
        var rows = await (from i in invoices join t in tenants on i.Lease.TenantId equals t.Id
            orderby i.Month, i.Lease.Unit.Floor.Building.Name, i.Lease.Unit.Floor.FloorNumber, i.Lease.Unit.UnitNumber, i.Id
            select new StatementInvoice(i.Id, i.Month, i.DueDate, i.Lease.Unit.Floor.Building.Name,
                i.Lease.Unit.Floor.FloorNumber, i.Lease.Unit.UnitNumber, t.FullName, t.Email,
                i.Charges.OrderBy(c => c.Id).Select(c => new StatementCharge(c.Description, c.Amount)).ToList(),
                i.Payments.OrderBy(p => p.ConfirmedAtUtc).ThenBy(p => p.Id)
                    .Select(p => new StatementReceipt(p.ConfirmedAtUtc, p.Reference, p.Amount)).ToList()))
            .AsSplitQuery().ToListAsync(cancel);
        return View(new RentStatementPage(filter, buildings, units, rows, periodLabel, owner));
    }
}
