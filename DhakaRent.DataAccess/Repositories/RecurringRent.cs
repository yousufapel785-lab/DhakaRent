using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.DataAccess.Repositories;

public static class RecurringRent
{
    public static async Task IssueAsync(ApplicationDbContext db, DateOnly today, CancellationToken cancellation, string? tenantId = null, int? leaseId = null)
    {
        await using var transaction = db.Database.IsRelational() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellation) : null;
        var leases = await (from lease in db.OccupancyLeases
            join plan in db.ActiveRentAccounting(today) on lease.Unit.Floor.Building.OwnerId equals plan.OwnerId into plans
            from access in plans.DefaultIfEmpty()
            where (leaseId == null || lease.Id == leaseId) && (tenantId == null || lease.TenantId == tenantId) && lease.NextRentInvoiceMonth <= today && lease.EndDate == null && (lease.LastMonthPrepaid || access != null)
            orderby lease.NextRentInvoiceMonth, lease.Id
            select new { Lease = lease, AccessFrom = lease.LastMonthPrepaid ? lease.StartDate : access.AccessFrom <= today ? access.AccessFrom!.Value : access.PreviousFrom!.Value }).Take(100).ToListAsync(cancellation);
        foreach (var item in leases)
        {
            var lease = item.Lease;
            var start = item.AccessFrom;
            var firstCoveredMonth = new DateOnly(start.Year, start.Month, 1);
            var month = lease.NextRentInvoiceMonth!.Value;
            if (month < firstCoveredMonth) month = firstCoveredMonth;
            var leaseStartMonth = LeaseBilling.MonthOf(lease.StartDate);
            if (month < leaseStartMonth) month = leaseStartMonth;
            while (month <= today && (lease.ConfirmedMoveOut == null || month <= lease.ConfirmedMoveOut))
            {
                if (!await db.OccupancyInvoices.AnyAsync(i => i.LeaseAgreementId == lease.Id && i.Month == month, cancellation))
                {
                    var terms = await db.Set<RentalBooking>().AsNoTracking().SingleOrDefaultAsync(b => b.CombinedMoveIn && b.LeaseId == lease.Id, cancellation);
                    // Handover creates the paid first invoice. Never recreate it as unpaid if missing.
                    // Keep the cursor on this month for reconciliation; do not block other leases.
                    if (terms != null && month == leaseStartMonth) break;
                    var invoice = new RentInvoice
                    {
                        LeaseAgreementId = lease.Id,
                        Month = month,
                        DueDate = LeaseBilling.DueForMonth(lease, month),
                        Charges = [new InvoiceCharge { Description = "Rent", Amount = LeaseBilling.RentForMonth(lease, month) }]
                    };
                    if (terms != null) invoice.Charges.AddRange(terms.UtilityCharges());
                    var shares = await db.Set<SharedCharge>().Where(s => s.LeaseAgreementId == lease.Id && s.Month == month).ToListAsync(cancellation);
                    invoice.Charges.AddRange(shares.Select(s => new InvoiceCharge { Description = $"Shared building expense #{s.OperatingExpenseId}", Amount = s.Amount }));
                    db.Invoices.Add(invoice);
                    db.Add(new RentalNotice { UserId = lease.TenantId, EventKey = $"lease-{lease.Id}-bill-{month:yyyyMM}",
                        Message = $"Your rent invoice for {month:MMMM yyyy} is ready." });
                }
                month = month.AddMonths(1);
            }
            lease.NextRentInvoiceMonth = month > lease.ConfirmedMoveOut ? null : month;
        }
        await db.SaveChangesAsync(cancellation);

        if (transaction != null) await transaction.CommitAsync(cancellation);
    }
}
