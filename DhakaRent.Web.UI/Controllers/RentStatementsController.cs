using System.Globalization;
using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Enums;
using DhakaRent.Entities.Models;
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
        if (filter.UnitId.HasValue && !Request.Query.ContainsKey(nameof(filter.Period))) filter.Period = "All";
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
        if (filter.Period != "All" && range == null) ModelState.AddModelError("", "Choose a valid period. The ending month must be on or after the starting month.");
        if (filter.Tenant?.Length > 256) ModelState.AddModelError("", "Enter a tenant name or email of up to 256 characters.");
        if (filter.Status is not ("All" or "Paid" or "Partial" or "Unpaid" or "Credit"))
            ModelState.AddModelError("", "Choose a valid payment status.");
        var owner = await db.Users.Where(u => u.Id == ownerId).Select(u => u.FullName).SingleAsync(cancel);
        if (!ModelState.IsValid)
            return View(new RentStatementPage(filter, buildings, units, [], "", owner));

        var invoices = db.Invoices.AsNoTracking().Where(i => i.Lease.Unit.Floor.Building.OwnerId == ownerId);
        if (filter.BuildingId.HasValue) invoices = invoices.Where(i => i.Lease.Unit.Floor.BuildingId == filter.BuildingId);
        if (filter.UnitId.HasValue) invoices = invoices.Where(i => i.Lease.UnitId == filter.UnitId);
        string periodLabel;
        if (filter.Period == "All")
            periodLabel = "All-time rent history";
        else if (range is { } receiptDates && filter.Period is ("Day" or "ReceivedMonth"))
        {
            var firstDay = receiptDates.First;
            var lastDay = receiptDates.Last;
            var fromUtc = DateTime.SpecifyKind(firstDay.ToDateTime(TimeOnly.MinValue).AddHours(-6), DateTimeKind.Utc);
            var untilUtc = DateTime.SpecifyKind(lastDay.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-6), DateTimeKind.Utc);
            invoices = invoices.Where(i => i.Payments.Any(p =>
                (p.OfflineReceivedOn >= firstDay && p.OfflineReceivedOn <= lastDay) ||
                (p.OfflineReceivedOn == null && p.ConfirmedAtUtc >= fromUtc && p.ConfirmedAtUtc < untilUtc)));
            periodLabel = filter.Period == "Day" ? $"Payments dated {firstDay:dd MMM yyyy} (Dhaka)" :
                $"Payments dated {firstDay:MMMM yyyy} (Dhaka)";
        }
        else
        {
            var (first, last) = range!.Value;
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
            select new StatementInvoice(i.Id, i.LeaseAgreementId, i.Month, i.DueDate, i.Lease.Unit.Floor.Building.Name,
                i.Lease.Unit.Floor.FloorNumber, i.Lease.Unit.UnitNumber, t.FullName, t.Email,
                i.Charges.OrderBy(c => c.Id).Select(c => new StatementCharge(c.Description, c.Amount)).ToList(),
                i.Payments.OrderBy(p => p.ConfirmedAtUtc).ThenBy(p => p.Id)
                    .Select(p => new StatementReceipt(p.ConfirmedAtUtc, p.Reference, p.Amount,
                        p.OfflineMethod, p.OfflineReceivedOn, p.ConfirmedBy, p.TenantAcknowledgedUtc)).ToList()))
            .AsSplitQuery().ToListAsync(cancel);
        // Status is calculated from the same materialized invoice totals used by the report.
        if (filter.Status != "All") rows = rows.Where(i => i.Status == filter.Status).ToList();

        // Keep the existing Handover and LiveLedger filters. Deposit receipts are
        // independent of monthly invoice status and use their own receipt date.
        var matchingLeases = from l in db.Leases.AsNoTracking()
            join t in tenants on l.TenantId equals t.Id
            where l.Unit.Floor.Building.OwnerId == ownerId
            select new { Lease = l, Tenant = t.FullName };
        if (filter.BuildingId.HasValue)
            matchingLeases = matchingLeases.Where(x => x.Lease.Unit.Floor.BuildingId == filter.BuildingId);
        if (filter.UnitId.HasValue)
            matchingLeases = matchingLeases.Where(x => x.Lease.UnitId == filter.UnitId);

        var initial = matchingLeases.Where(x => x.Lease.OfflineDepositReceived > 0m);
        var additional = from x in matchingLeases
            join p in db.Set<DepositPayment>().AsNoTracking() on x.Lease.Id equals p.LeaseAgreementId
            select new { x.Lease, x.Tenant, Payment = p };
        if (range is { } dates)
        {
            initial = initial.Where(x => x.Lease.OfflineDepositReceivedOn >= dates.First &&
                x.Lease.OfflineDepositReceivedOn <= dates.Last);
            additional = additional.Where(x => x.Payment.ReceivedOn >= dates.First && x.Payment.ReceivedOn <= dates.Last);
        }
        var deposits = await initial.Select(x => new StatementDeposit(x.Lease.Id,
            x.Lease.Unit.Floor.Building.Name, x.Lease.Unit.Floor.FloorNumber, x.Lease.Unit.UnitNumber,
            x.Tenant, "Initial", x.Lease.OfflineDepositReceived!.Value, x.Lease.OfflineDepositMethod,
            x.Lease.OfflineDepositReference, x.Lease.OfflineDepositReceivedOn,
            x.Lease.OfflineDepositAcknowledgedUtc)).ToListAsync(cancel);
        deposits.AddRange(await additional.Select(x => new StatementDeposit(x.Lease.Id,
            x.Lease.Unit.Floor.Building.Name, x.Lease.Unit.Floor.FloorNumber, x.Lease.Unit.UnitNumber,
            x.Tenant, "Additional", x.Payment.Amount, x.Payment.Method, x.Payment.Reference,
            x.Payment.ReceivedOn, x.Payment.TenantAcknowledgedUtc)).ToListAsync(cancel));
        deposits = deposits.OrderBy(d => d.ReceivedOn).ThenBy(d => d.LeaseId).ThenBy(d => d.Reference).ToList();
        var page = new RentStatementPage(filter, buildings, units, rows, periodLabel, owner)
            { Deposits = deposits };
        if (filter.Period == "All" && filter.UnitId is int unitId)
        {
            var leases = await (from l in db.Leases.AsNoTracking() join t in tenants on l.TenantId equals t.Id
                where l.UnitId == unitId && l.Unit.Floor.Building.OwnerId == ownerId
                orderby l.StartDate descending, l.Id descending
                select new StatementLease(l.Id, t.FullName, l.StartDate, l.EndDate, l.MonthlyRent,
                    l.Deposit, l.LastMonthPrepaid, l.FinalRentCreditMonth, l.AdvanceRefundDue, l.AdvanceRefundReceipt)).ToListAsync(cancel);
            var bookings = await (from b in db.Set<RentalBooking>().AsNoTracking()
                join t in tenants on b.TenantId equals t.Id
                where b.UnitId == unitId && b.OwnerId == ownerId
                orderby b.CreatedUtc descending, b.Id descending
                select new StatementBooking(b.Id, t.FullName, b.CreatedUtc, b.MoveIn, b.Stage, b.Sandbox,
                    b.Advance, b.PaidUtc, b.Reference, b.SettlementReference,
                    b.Payments.OrderBy(p => p.Id).Select(p => new StatementGatewayPayment(p.Reference, p.RentInvoiceId,
                        p.Status, p.Amount, p.PaidUtc, p.RefundDue, p.RefundReceipt)).ToList())).AsSplitQuery().ToListAsync(cancel);
            page = page with { Leases = leases, Bookings = bookings };
        }
        return View(page);
    }
}
