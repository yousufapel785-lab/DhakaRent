using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.ViewComponents;

public record MonthlyPayment(int BookingId, string Home, RentInvoice Bill, bool CheckoutEnabled, bool Sandbox);

public class MonthlyPaymentsViewComponent(ApplicationDbContext db, SslCommerzGateway gateway, IConfiguration config) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var tenant = HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var today = OwnerSubscription.Today;
        //var today = new DateOnly(2026, 12, 29);
        var token = HttpContext.RequestAborted;
        if (tenant == null) return View(new List<MonthlyPayment>());
        if (await db.OccupancyLeases.AnyAsync(l => l.TenantId == tenant && l.LastMonthPrepaid && l.EndDate == null && l.NextRentInvoiceMonth <= today, token))
            await RentalSchedule.IssueDueRentAsync(db, today, token, tenant);

        await DhakaRent.DataAccess.Repositories.RentLateFees.AssessAsync(db, today, token, tenant);

        var openBills = await (from i in db.OccupancyInvoices.AsNoTracking().Include(i => i.Charges).Include(i => i.Payments)
            join b in db.Set<RentalBooking>() on (int?)i.LeaseAgreementId equals b.LeaseId
            where b.DirectTerms && b.TenantId == tenant && i.Month <= today &&
                i.Charges.Sum(c => c.Amount) > (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0)
            orderby i.Month, i.Id
            select new { Booking = b, Bill = i }).AsSplitQuery().ToListAsync(token);
        var rows = new List<MonthlyPayment>();
        foreach (var group in openBills.GroupBy(row => row.Booking.Id))
        {
            var b = group.First().Booking;
            var merchant = await gateway.ForRentalAsync(b);
            var enabled = merchant.Enabled && merchant.Sandbox == b.Sandbox && (merchant.Sandbox || config.GetValue<bool>("RentalBookings:LiveCollectionsEnabled"));
            rows.AddRange(group.Select(row => new MonthlyPayment(b.Id, b.ListingTitle, row.Bill, enabled, b.Sandbox == true)));
        }
        return View(rows);
    }
}
