using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.ViewComponents;

public record UpcomingLease(int BookingId, int? LeaseId, string Home, string Unit, DateOnly MoveIn, bool Signed, bool Demo);

public class UpcomingLeasesViewComponent(ApplicationDbContext db) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var actor = HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var rows = await db.Set<RentalBooking>().AsNoTracking().Where(b => b.DirectTerms &&
            (b.TenantId == actor || b.OwnerId == actor) && b.Stage == BookingStage.AdvanceVerified &&
            (b.CombinedMoveIn && b.PaidUtc.HasValue || b.Payments.Any(p => p.RentInvoiceId == null && p.Status == TenancyPaymentStatus.Verified && p.RefundDue == 0)))
            .OrderBy(b => b.MoveIn).ThenBy(b => b.Id).Select(b => new UpcomingLease(b.Id, b.LeaseId, b.Unit.Floor.Building.Name,
                b.Unit.UnitNumber, b.MoveIn, b.LeaseConfirmedUtc.HasValue, b.Sandbox == true)).ToListAsync(HttpContext.RequestAborted);
        return View(rows);
    }
}
