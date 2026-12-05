using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Services;

public sealed class RentalSchedule(IServiceScopeFactory scopes, ILogger<RentalSchedule> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await RunAsync(db, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(error, "Scheduled rental processing will retry on the next interval.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal static async Task RunAsync(ApplicationDbContext db, CancellationToken cancellation)
    {
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now.AddHours(6));
        await BookingWorkflow.ExpireAsync(db, now, cancellation);
        var expired = db.Set<PrivateDocument>().Where(d => d.ExpiresUtc <= now);
        if (db.Database.IsRelational())
            await expired.ExecuteDeleteAsync(cancellation);
        else
        {
            db.RemoveRange(await expired.Include(d => d.Content).ToListAsync(cancellation));
            await db.SaveChangesAsync(cancellation);
        }

        await IssueDueRentAsync(db, today, cancellation);

        var invoices = db.Invoices.Where(i =>
            i.Charges.Sum(c => c.Amount) > (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m));
        foreach (var overdue in new[] { false, true })
        {
            var kind = overdue ? "overdue-" : "due-";
            var bills = await invoices.Where(i => (overdue ? i.DueDate < today : i.DueDate == today) &&
                !db.Set<RentalNotice>().Any(n => n.EventKey == kind + i.Id.ToString()))
                .OrderBy(i => i.Id).Take(200).Select(i => new { i.Id, i.Lease.TenantId }).ToListAsync(cancellation);
            foreach (var bill in bills)
                db.Add(new RentalNotice
                {
                    UserId = bill.TenantId,
                    EventKey = kind + bill.Id,
                    Message = $"Invoice #{bill.Id} {(overdue ? "is overdue" : "is due today")}. Check your outstanding balance."
                });
        }

        var upcoming = today.AddDays(30);
        var agreements = await db.Leases.Where(l => l.EndDate == null && l.AgreedUntil >= today && l.AgreedUntil <= upcoming &&
            !db.Set<RentalNotice>().Any(n => n.EventKey == "expiry-" + l.Id.ToString() + "-" + l.TermRevision.ToString()))
            .OrderBy(l => l.Id).Take(200).Select(l => new { l.Id, l.TenantId, l.TermRevision, l.AgreedUntil }).ToListAsync(cancellation);
        foreach (var lease in agreements)
            db.Add(new RentalNotice
            {
                UserId = lease.TenantId,
                EventKey = $"expiry-{lease.Id}-{lease.TermRevision}",
                Message = $"Lease #{lease.Id} reaches its agreed end date on {lease.AgreedUntil:yyyy-MM-dd}."
            });
        await db.SaveChangesAsync(cancellation);
    }

    internal static async Task IssueDueRentAsync(ApplicationDbContext db, DateOnly today, CancellationToken cancellation, string? tenantId = null)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellation) : null;
        var leases = await (from lease in db.Leases
            join plan in db.ActiveRentAccounting(today) on lease.Unit.Floor.Building.OwnerId equals plan.OwnerId into plans
            from access in plans.DefaultIfEmpty()
            where (tenantId == null || lease.TenantId == tenantId) && lease.NextRentInvoiceMonth <= today && lease.EndDate == null && (lease.LastMonthPrepaid || access != null)
            orderby lease.NextRentInvoiceMonth, lease.Id
            select new { Lease = lease, AccessFrom = lease.LastMonthPrepaid ? lease.StartDate : access.AccessFrom!.Value }).Take(100).ToListAsync(cancellation);
        foreach (var item in leases)
        {
            var lease = item.Lease;
            var start = item.AccessFrom;
            var firstCoveredMonth = new DateOnly(start.Year, start.Month, 1);
            var month = lease.NextRentInvoiceMonth!.Value;
            if (month < firstCoveredMonth) month = firstCoveredMonth;
            while (month <= today && (lease.ConfirmedMoveOut == null || month <= lease.ConfirmedMoveOut))
            {
                if (!await db.Invoices.AnyAsync(i => i.LeaseAgreementId == lease.Id && i.Month == month, cancellation))
                {
                    var invoice = new RentInvoice
                    {
                        LeaseAgreementId = lease.Id,
                        Month = month,
                        DueDate = month.AddDays(lease.DueDay - 1),
                        Charges = [new InvoiceCharge { Description = "Rent", Amount = lease.MonthlyRent }]
                    };
                    var terms = await db.Set<RentalBooking>().AsNoTracking().SingleOrDefaultAsync(b => b.CombinedMoveIn && b.LeaseId == lease.Id, cancellation);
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
