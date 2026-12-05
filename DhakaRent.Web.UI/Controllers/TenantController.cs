using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.Web.UI.ViewModels;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

[Authorize(Roles = "Tenant")]
public class TenantController(ApplicationDbContext db) : Controller
{
    [HttpGet]
    public IActionResult Dashboard() => View();

    [HttpGet, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> RentalHistory(CancellationToken cancellationToken)
    {
        var tenantId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var stays = await (from lease in db.Leases.AsNoTracking()
                           let floor = lease.Unit.Floor
                           let building = floor.Building
                           join person in db.Users on building.OwnerId equals person.Id into owners
                           from owner in owners.DefaultIfEmpty()
                           where lease.TenantId == tenantId
                           orderby lease.StartDate descending, lease.Id descending
                           select new TenantRentalStay(lease.Id, building.Name, building.Address, building.Area,
                               floor.FloorNumber, floor.Label, lease.Unit.UnitNumber,
                               owner == null ? null : owner.FullName, lease.StartDate, lease.EndDate,
                               lease.AgreedUntil, lease.MonthlyRent)).ToListAsync(cancellationToken);
        ViewData["SandboxLeases"] = await SandboxLeaseHistory.ForAccount(db, tenantId!, false, cancellationToken);
        return View(stays);
    }
}
