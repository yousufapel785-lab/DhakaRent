using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Services;

public record SandboxLease(int BookingId, string Building, string Address, int Floor, string Unit,
    string Tenant, string Owner, DateOnly MoveIn, DateOnly? MoveOut, decimal MonthlyRent, int? LeaseId, DateOnly? RequestedMoveOut, bool LastMonthPrepaid, DateOnly? CreditMonth, bool Archived)
{
    public bool NeedsReview => !Archived && MoveOut == null && LeaseId == null;
}

public static class SandboxLeaseHistory
{
    // The verified booking preserves the signed terms without posting simulation payments to the live ledger.
    public static IQueryable<RentalBooking> HandedOver(ApplicationDbContext db) =>
        db.Set<RentalBooking>().Where(b => b.Sandbox == true && b.PaidUtc.HasValue &&
            b.OwnerConfirmed && b.TenantConfirmed &&
            (b.Stage == BookingStage.ArchivedDemo || b.Stage == BookingStage.Completed || !b.DirectTerms && b.Stage == BookingStage.PayoutDue));

    public static Task<List<SandboxLease>> ForAccount(ApplicationDbContext db, string actor, bool owner, CancellationToken token) =>
        (from b in HandedOver(db).AsNoTracking()
         where owner ? b.OwnerId == actor : b.TenantId == actor
         join t in db.Users on b.TenantId equals t.Id
         join o in db.Users on b.OwnerId equals o.Id
         join lease in db.OccupancyLeases on b.LeaseId equals (int?)lease.Id into agreements
         from l in agreements.DefaultIfEmpty()
         orderby b.MoveIn descending, b.Id descending
         select new SandboxLease(b.Id, b.Unit.Floor.Building.Name, b.Address, b.Unit.Floor.FloorNumber,
             b.Unit.UnitNumber, t.FullName, o.FullName, b.MoveIn, b.SandboxMoveOut, b.MonthlyRent, b.LeaseId,
             l == null ? null : l.RequestedMoveOut, l != null && l.LastMonthPrepaid, l == null ? null : l.FinalRentCreditMonth,
             b.Stage == BookingStage.ArchivedDemo)).ToListAsync(token);
}
