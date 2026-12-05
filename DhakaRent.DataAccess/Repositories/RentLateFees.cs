using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.DataAccess.Repositories;

public static class RentLateFees
{
    public const string Description = "Late fee (once per month)";
    public const string Terms = "Monthly bills are due by the 10th, Dhaka time. From the 11th, a one-time fee of 1% of unpaid base rent applies, capped at ৳300 per bill. Utilities and the advance carry no fee.";

    public static async Task AssessAsync(ApplicationDbContext db, DateOnly today, CancellationToken token,
        string? tenant = null, int? invoice = null)
    {
        await using var tx = db.Database.IsRelational() && db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token) : null;
        var bills = await db.OccupancyInvoices.Include(i => i.Charges).Include(i => i.Payments)
            .Where(i => i.DueDate < today && (invoice == null || i.Id == invoice) &&
                (tenant == null || i.Lease.TenantId == tenant) && i.Month > i.Lease.StartDate &&
                db.Set<RentalBooking>().Any(b => b.LeaseId == i.LeaseAgreementId && b.LateFeeAgreed) &&
                !i.Charges.Any(c => c.Description == Description) &&
                !db.Set<TenancyPayment>().Any(p => p.RentInvoiceId == i.Id &&
                    (p.Status == TenancyPaymentStatus.Open || p.Status == TenancyPaymentStatus.Review)) &&
                i.Charges.Where(c => c.Description == "Rent" || c.Description == "Final rent covered by lease advance").Sum(c => c.Amount)
                    > (i.Payments.Sum(p => (decimal?)p.Amount) ?? 0m))
            .OrderBy(i => i.Id).AsSplitQuery().ToListAsync(token);
        foreach (var bill in bills)
        {
            var rent = bill.Charges.Where(c => c.Description is "Rent" or "Final rent covered by lease advance").Sum(c => c.Amount);
            var unpaid = Math.Min(bill.Balance, rent - bill.Payments.Sum(p => p.Amount));
            var fee = Math.Min(300m, decimal.Round(unpaid * .01m, 2, MidpointRounding.AwayFromZero));
            if (fee <= 0) continue;
            bill.Charges.Add(new InvoiceCharge { Description = Description, Amount = fee });
            bill.Revision = Guid.NewGuid();
        }
        await db.SaveChangesAsync(token);
        if (tx != null) await tx.CommitAsync(token);
    }
}
