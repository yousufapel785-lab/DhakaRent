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

        await DhakaRent.DataAccess.Repositories.RentLateFees.AssessAsync(db, today, cancellation);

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

    internal static Task IssueDueRentAsync(ApplicationDbContext db, DateOnly today, CancellationToken cancellation, string? tenantId = null) =>
        DhakaRent.DataAccess.Repositories.RecurringRent.IssueAsync(db, today, cancellation, tenantId);
}
