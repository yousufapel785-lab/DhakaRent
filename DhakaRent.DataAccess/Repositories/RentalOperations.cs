using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Enums;
using DhakaRent.Entities.Models;
using DhakaRent.Facade.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.DataAccess.Repositories;

public class RentalOperations(ApplicationDbContext db) : IRentalOperations
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(6));
    private IQueryable<LeaseAgreement> Owned(string id) => db.Leases.Where(l => l.Unit.Floor.Building.OwnerId == id);

    public Task<List<LeaseAgreement>> GetLeasesAsync(string userId, bool owner) =>
        (owner ? Owned(userId) : db.Leases.Where(l => l.TenantId == userId)).AsNoTracking().AsSplitQuery()
        .Include(l => l.Unit.Floor.Building).Include(l => l.Invoices).ThenInclude(i => i.Charges)
        .Include(l => l.Invoices).ThenInclude(i => i.Payments).Include(l => l.Tickets).Include(l => l.DepositPayments)
        .OrderByDescending(l => l.StartDate).ThenByDescending(l => l.Id).ToListAsync();

    public async Task StartAsync(string ownerId, int unitId, string tenantId, DateOnly start, decimal rent, decimal deposit, int dueDay, OfflineLeaseDetails? details = null)
    {
        Money(rent, true);
        Money(deposit);
        var obligations = details?.DepositObligations?.Trim();
        var method = details?.PaymentMethod?.Trim();
        var reference = details?.PaymentReference?.Trim();
        var received = details?.DepositReceived;
        var receivedOn = details?.ReceivedOn;
        if (details?.AgreedUntil is DateOnly until && (until < start || until == DateOnly.MaxValue))
            throw new ArgumentException("Choose an agreed end date on or after the lease start date.");
        if (obligations?.Length > 500)
            throw new ArgumentException("Enter at most 500 characters for deposit obligations.");
        if (received.HasValue)
        {
            Money(received.Value);
            if (received.Value > deposit)
                throw new ArgumentException("The deposit received cannot exceed the agreed deposit.");
        }
        if (received > 0)
        {
            if (method is not ("Cash" or "bKash" or "Nagad" or "Bank transfer" or "Other") ||
                string.IsNullOrWhiteSpace(reference) || reference.Length > 100 ||
                !receivedOn.HasValue || receivedOn.Value == default || receivedOn.Value > Today)
                throw new ArgumentException("For a received deposit, select a method, enter a receipt or transfer reference and a valid payment date up to today.");
        }
        else if (!string.IsNullOrWhiteSpace(method) || !string.IsNullOrWhiteSpace(reference) || receivedOn.HasValue)
            throw new ArgumentException("Enter a positive received deposit before adding its payment details.");
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        if (await db.UnresolvedDemoHomes.AnyAsync(b => b.UnitId == unitId) || await db.TenantHasHomeAsync(tenantId, start) ||
            await db.Leases.IgnoreQueryFilters().AnyAsync(l => l.TenantId == tenantId && l.EndDate == null))
            throw new ArgumentException("This tenant already has an approved reservation or an open lease.");
        var unit = await db.RentalUnits.SingleOrDefaultAsync(u => u.Id == unitId && u.Floor.Building.OwnerId == ownerId &&
            !u.Floor.Building.IsArchived && u.OccupancyStatus == UnitOccupancyStatus.Vacant);
        if (unit == null || start == default || start > Today || dueDay is < 1 or > 28)
            throw new ArgumentException("Choose a vacant unit, a start date up to today and a due day from 1 to 28.");
        if (await db.OccupancyLeases.AnyAsync(l => l.UnitId == unitId && (l.EndDate == null || l.EndDate >= start)))
            throw new ArgumentException("These dates overlap an existing lease.");

        var lease = new LeaseAgreement
        {
            UnitId = unitId,
            TenantId = tenantId,
            StartDate = start,
            MonthlyRent = rent,
            Deposit = deposit,
            DueDay = dueDay,
            ProrateFirstMonth = details?.ProrateFirstMonth ?? false,
            AgreedUntil = details?.AgreedUntil,
            DepositObligations = string.IsNullOrWhiteSpace(obligations) ? null : obligations,
            OfflineDepositReceived = received,
            OfflineDepositMethod = received > 0 ? method : null,
            OfflineDepositReference = received > 0 ? reference : null,
            OfflineDepositReceivedOn = received > 0 ? receivedOn : null,
            OfflineDepositRecordedUtc = received.HasValue ? DateTime.UtcNow : null
        };
        db.Leases.Add(lease);
        unit.OccupancyStatus = UnitOccupancyStatus.Occupied;
        await db.SaveChangesAsync();
        db.AuditEvents.Add(new AuditEvent { ActorId = ownerId, Action = "Offline lease recorded", Resource = $"Lease/{lease.Id}" });
        if (received.HasValue)
            db.AuditEvents.Add(new AuditEvent { ActorId = ownerId, Action = "Initial offline deposit recorded", Resource = $"Lease/{lease.Id}" });
        db.Add(new RentalNotice { UserId = tenantId, EventKey = $"lease-{lease.Id}-started", Message = $"Lease #{lease.Id} recorded for unit {unit.UnitNumber}. Review the lease record and deposit details." });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task ApplyFinalRentAsync(string ownerId, int leaseId)
    {
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var lease = await db.OccupancyLeases.SingleOrDefaultAsync(l => l.Id == leaseId && l.Unit.Floor.Building.OwnerId == ownerId);
        if (lease == null || !lease.LastMonthPrepaid || lease.EndDate.HasValue || lease.FinalRentCreditMonth.HasValue)
            throw new ArgumentException("Choose an active lease with an unused final-month advance.");
        var today = Today;
        await CreditFinalRent(lease, new DateOnly(today.Year, today.Month, 1));
        lease.TermRevision++;
        db.Add(new RentalNotice { UserId = lease.TenantId, EventKey = $"lease-{leaseId}-credit",
            Message = $"Final rent advance applied for {today:MMMM yyyy} on lease #{leaseId}." });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    private async Task CreditFinalRent(LeaseAgreement lease, DateOnly month)
    {
        var final = await db.OccupancyInvoices.Include(i => i.Charges).Include(i => i.Payments)
            .SingleOrDefaultAsync(i => i.LeaseAgreementId == lease.Id && i.Month == month);
        if (final == null)
        {
            var terms = await db.Set<RentalBooking>().SingleOrDefaultAsync(b => b.CombinedMoveIn && b.LeaseId == lease.Id);
            if (terms != null && month == LeaseBilling.MonthOf(lease.StartDate))
                throw new ArgumentException("The original move-in invoice is missing. Reconcile the booking before issuing or settling first rent.");
            final = new RentInvoice { LeaseAgreementId = lease.Id, Month = month, DueDate = LeaseBilling.DueForMonth(lease, month),
                Charges = [new InvoiceCharge { Description = "Rent", Amount = LeaseBilling.RentForMonth(lease, month) }] };
            if (terms != null) final.Charges.AddRange(terms.UtilityCharges());
            var shares = await db.Set<SharedCharge>().Where(c => c.LeaseAgreementId == lease.Id && c.Month == month).ToListAsync();
            foreach (var c in shares) final.Charges.Add(new InvoiceCharge { Description = $"Shared building expense #{c.OperatingExpenseId}", Amount = c.Amount });
            db.Invoices.Add(final);
        }
        // Rent is settled first. Money already paid against final rent is returned, not applied to utilities.
        var rentDue = Math.Max(0, final.Charges.Where(c => c.Description == "Rent").Sum(c => c.Amount) - final.Payments.Sum(p => p.Amount));
        var applied = Math.Min(lease.Deposit, rentDue);
        if (applied > 0) final.Charges.Add(new InvoiceCharge { Description = "Final rent covered by lease advance", Amount = -applied });
        lease.AdvanceRefundDue += lease.Deposit - applied;
        final.Revision = Guid.NewGuid();
        lease.FinalRentCreditMonth = month;
    }

    public async Task EndAsync(string ownerId, int leaseId, DateOnly end)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var lease = await db.OccupancyLeases.Where(l => l.Unit.Floor.Building.OwnerId == ownerId).Include(l => l.Unit).SingleOrDefaultAsync(l => l.Id == leaseId && l.EndDate == null);
        if (lease == null || end < lease.StartDate || end > Today || lease.AwaitingHandover ||
            await db.OccupancyInvoices.AnyAsync(i => i.LeaseAgreementId == leaseId && i.Month > end))
            throw new ArgumentException("Choose an active lease and a valid move-out date covering all billed months.");
        if (lease.LastMonthPrepaid && lease.NextRentInvoiceMonth <= end)
            await RecurringRent.IssueAsync(db, end, default, leaseId: lease.Id);
        if (lease.LastMonthPrepaid && !lease.FinalRentCreditMonth.HasValue)
            await CreditFinalRent(lease, new DateOnly(end.Year, end.Month, 1));
        if (lease.IsSandbox)
        {
            var booking = await db.Set<RentalBooking>().SingleAsync(b => b.LeaseId == lease.Id);
            booking.SandboxMoveOut = end;
            booking.Record(ownerId, $"Owner recorded key return on {end:yyyy-MM-dd}.");
        }
        lease.EndDate = end;
        lease.NextRentInvoiceMonth = null;
        lease.TermRevision++;
        lease.Unit.OccupancyStatus = await db.UnresolvedDemoHomes.AnyAsync(b => b.UnitId == lease.UnitId)
            ? UnitOccupancyStatus.Occupied : UnitOccupancyStatus.Vacant;
        db.Add(new RentalNotice { UserId = lease.TenantId, EventKey = $"lease-{leaseId}-ended",
            Message = $"Move-out recorded for lease #{leaseId} on {end:dd MMM yyyy}." });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task BillAsync(string ownerId, int leaseId, DateOnly month, decimal water, decimal gas, decimal power, decimal service, MeterReading? meter = null)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable) : null;
        var lease = await Owned(ownerId).SingleOrDefaultAsync(l => l.Id == leaseId);
        if (lease?.LastMonthPrepaid != true && !await db.ActiveRentAccounting(Today).AnyAsync(s => s.OwnerId == ownerId))
            throw new ArgumentException("Open Rent accounting to start your trial or renew before issuing a new invoice.");
        month = new DateOnly(month.Year, month.Month, 1);
        if (lease == null || month < new DateOnly(lease.StartDate.Year, lease.StartDate.Month, 1) || month > lease.EndDate || month > lease.ConfirmedMoveOut || month > Today)
            throw new ArgumentException("Choose a billing month within the lease, up to the current month.");
        var existing = await db.Invoices.Include(i => i.Charges).SingleOrDefaultAsync(i => i.LeaseAgreementId == leaseId && i.Month == month);
        if (existing != null && (!lease.LastMonthPrepaid || existing.UtilitiesPosted))
            throw new ArgumentException("An invoice already exists for this month.");
        var combined = await db.Set<RentalBooking>().AnyAsync(b => b.LeaseId == leaseId && b.CombinedMoveIn);
        if (combined && existing == null && month == LeaseBilling.MonthOf(lease.StartDate))
            throw new ArgumentException("The original move-in invoice is missing. Reconcile the booking before issuing first rent.");
        if (combined && existing != null)
        {
            if (await db.Payments.AnyAsync(p => p.RentInvoiceId == existing.Id) ||
                await db.Set<TenancyPayment>().AnyAsync(p => p.RentInvoiceId == existing.Id && p.Status != TenancyPaymentStatus.Closed))
                throw new ArgumentException("Utilities cannot be changed after payment or checkout has started.");
            existing.Charges.RemoveAll(c => c.Description is "Water" or "Gas" or "Electricity" or "Service fee");
        }
        var invoice = existing ?? new RentInvoice { LeaseAgreementId = leaseId, Month = month, DueDate = LeaseBilling.DueForMonth(lease, month),
            Charges = [new InvoiceCharge { Description = "Rent", Amount = LeaseBilling.RentForMonth(lease, month) }] };
        foreach (var (label, amount) in new[] { ("Water", water), ("Gas", gas), ("Electricity", power), ("Service fee", service) })
        {
            Money(amount);
            if (amount > 0) invoice.Charges.Add(new InvoiceCharge { Description = label, Amount = amount });
        }
        if (meter != null)
        {
            Money(meter.Previous);
            Money(meter.Current);
            Money(meter.Rate, true);
            if (power != 0 || meter.Current < meter.Previous)
                throw new ArgumentException("Use either a fixed electricity charge or a non-decreasing meter reading.");
            var charge = decimal.Round((meter.Current - meter.Previous) * meter.Rate, 2, MidpointRounding.AwayFromZero);
            Money(charge);
            invoice.Charges.Add(new InvoiceCharge { Description = FormattableString.Invariant($"Meter {meter.Previous:0.##} to {meter.Current:0.##} at {meter.Rate:0.##}"), Amount = charge });
        }
        if (existing == null)
        {
            var shares = await db.Set<SharedCharge>().Where(s => s.LeaseAgreementId == leaseId && s.Month == month).ToListAsync();
            foreach (var share in shares)
                invoice.Charges.Add(new InvoiceCharge { Description = $"Shared building expense #{share.OperatingExpenseId}", Amount = share.Amount });
            db.Invoices.Add(invoice);
        }
        invoice.UtilitiesPosted = true;
        invoice.Revision = Guid.NewGuid();
        await db.SaveChangesAsync();
        db.Add(new RentalNotice { UserId = lease.TenantId, EventKey = $"bill-{invoice.Id}-{invoice.Revision:N}",
            Message = $"Invoice #{invoice.Id} for {month:MMMM yyyy} is ready with its itemized charges." });
        await db.SaveChangesAsync();
        if (transaction != null) await transaction.CommitAsync();
    }

    public async Task ConfirmAsync(string ownerId, int invoiceId, decimal amount, string reference, string method, DateOnly receivedOn)
    {
        Money(amount, true);
        reference = PaymentDetails(reference, method, receivedOn);
        await using var tx = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable) : null;
        if (await Owned(ownerId).AnyAsync(l => l.Invoices.Any(i => i.Id == invoiceId)))
            await RentLateFees.AssessAsync(db, Today, default, invoice: invoiceId);
        var invoice = await db.Invoices.Include(i => i.Charges).Include(i => i.Payments)
            .SingleOrDefaultAsync(i => i.Id == invoiceId && i.Lease.Unit.Floor.Building.OwnerId == ownerId);
        if (invoice == null || amount > invoice.Balance || invoice.Payments.Any(p => p.Reference.Equals(reference, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Check the balance and use a new reference for each confirmed payment.");
        if (await OfflineReferenceUsed(invoice.LeaseAgreementId, reference))
            throw new ArgumentException("This offline receipt reference is already recorded on this lease.");
        if (await db.Set<TenancyPayment>().AnyAsync(p => p.RentInvoiceId == invoiceId &&
            (p.Status == TenancyPaymentStatus.Open || p.Status == TenancyPaymentStatus.Review)))
            throw new ArgumentException("An online checkout is unresolved. Check its status before recording offline money.");
        invoice.Payments.Add(new ManualPayment { ConfirmedBy = ownerId, Amount = amount, Reference = reference,
            OfflineMethod = method, OfflineReceivedOn = receivedOn });
        invoice.Revision = Guid.NewGuid();
        var tenantId = await db.Leases.Where(l => l.Id == invoice.LeaseAgreementId).Select(l => l.TenantId).SingleAsync();
        db.Add(new RentalNotice
        {
            UserId = tenantId,
            EventKey = $"payment-{invoice.Revision:N}",
            Message = $"Owner recorded ৳{amount:N2} for invoice #{invoice.Id}. Review and acknowledge the payment if correct."
        });
        db.AuditEvents.Add(new AuditEvent { ActorId = ownerId, Action = "Offline invoice payment recorded", Resource = $"Invoice/{invoiceId}" });
        await db.SaveChangesAsync();
        if (tx != null) await tx.CommitAsync();
    }

    public async Task RecordDepositAsync(string ownerId, int leaseId, decimal amount, string reference, string method, DateOnly receivedOn)
    {
        Money(amount, true);
        reference = PaymentDetails(reference, method, receivedOn);
        await using var tx = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable) : null;
        var lease = await Owned(ownerId).Include(l => l.DepositPayments)
            .SingleOrDefaultAsync(l => l.Id == leaseId && l.EndDate == null && !l.LastMonthPrepaid);
        if (lease == null || !lease.OfflineDepositReceived.HasValue)
            throw new ArgumentException("Choose an active offline lease with a known initial deposit.");
        if (amount > lease.Deposit - lease.OfflineDepositReceived.Value - lease.DepositPayments.Sum(p => p.Amount))
            throw new ArgumentException("The received amount exceeds the remaining agreed deposit.");
        if (await OfflineReferenceUsed(lease.Id, reference))
            throw new ArgumentException("Use a new receipt reference for each deposit payment.");
        var payment = new DepositPayment { Amount = amount, Method = method, Reference = reference,
            ReceivedOn = receivedOn, RecordedBy = ownerId };
        lease.DepositPayments.Add(payment);
        lease.TermRevision++;
        db.AuditEvents.Add(new AuditEvent { ActorId = ownerId, Action = "Additional deposit recorded", Resource = $"Lease/{leaseId}" });
        db.Add(new RentalNotice { UserId = lease.TenantId, EventKey = $"deposit-{leaseId}-{lease.TermRevision}",
            Message = $"Owner recorded additional deposit of ৳{amount:N2} on lease #{leaseId}. Review and acknowledge if correct." });
        await db.SaveChangesAsync();
        if (tx != null) await tx.CommitAsync();
    }

    public async Task AcknowledgeAsync(string tenantId, int id, string kind)
    {
        var now = DateTime.UtcNow;
        if (kind == "initial")
        {
            var lease = await db.Leases.SingleOrDefaultAsync(l => l.Id == id && l.TenantId == tenantId &&
                !l.LastMonthPrepaid && l.OfflineDepositReceived > 0);
            if (lease == null) throw new ArgumentException("Payment is unavailable.");
            if (lease.OfflineDepositAcknowledgedUtc.HasValue) return;
            lease.OfflineDepositAcknowledgedUtc = now;
            lease.TermRevision++;
        }
        else if (kind == "deposit")
        {
            var p = await db.DepositPayments.SingleOrDefaultAsync(p => p.Id == id && p.Lease.TenantId == tenantId);
            if (p == null) throw new ArgumentException("Payment is unavailable.");
            if (p.TenantAcknowledgedUtc.HasValue) return;
            p.TenantAcknowledgedUtc = now;
        }
        else if (kind == "invoice")
        {
            var p = await db.Payments.SingleOrDefaultAsync(p => p.Id == id && p.Invoice.Lease.TenantId == tenantId && p.OfflineMethod != null);
            if (p == null) throw new ArgumentException("Payment is unavailable.");
            if (p.TenantAcknowledgedUtc.HasValue) return;
            p.TenantAcknowledgedUtc = now;
        }
        else throw new ArgumentException("Unknown payment type.");
        db.AuditEvents.Add(new AuditEvent { ActorId = tenantId, Action = "Offline payment acknowledged", Resource = $"{kind}/{id}" });
        await db.SaveChangesAsync();
    }

    private async Task<bool> OfflineReferenceUsed(int leaseId, string reference)
    {
        var normalized = reference.ToUpperInvariant();
        return await db.Leases.AnyAsync(l => l.Id == leaseId && l.OfflineDepositReference != null &&
                   l.OfflineDepositReference.ToUpper() == normalized) ||
               await db.DepositPayments.AnyAsync(p => p.LeaseAgreementId == leaseId && p.Reference.ToUpper() == normalized) ||
               await db.Payments.AnyAsync(p => p.Invoice.LeaseAgreementId == leaseId &&
                   p.OfflineMethod != null && p.Reference.ToUpper() == normalized);
    }

    private static string PaymentDetails(string reference, string method, DateOnly receivedOn)
    {
        reference = reference?.Trim() ?? "";
        if (reference.Length is < 1 or > 100 ||
            method is not ("Cash" or "bKash" or "Nagad" or "Bank transfer" or "Other") ||
            receivedOn == default || receivedOn > Today)
            throw new ArgumentException("Enter a payment method, unique receipt reference (up to 100 characters), and a valid payment date up to today.");
        return reference;
    }

    public Task<ManualPayment?> ReceiptAsync(string actorId, int paymentId) =>
        db.Payments.AsNoTracking().Include(p => p.Invoice).SingleOrDefaultAsync(p => p.Id == paymentId &&
            (p.Invoice.Lease.TenantId == actorId || p.Invoice.Lease.Unit.Floor.Building.OwnerId == actorId));

    public async Task OpenTicketAsync(string tenantId, int leaseId, string description)
    {
        description = description?.Trim() ?? "";
        var lease = await db.Leases.SingleOrDefaultAsync(l => l.Id == leaseId && l.TenantId == tenantId && l.EndDate == null);
        if (lease == null || description.Length is < 1 or > 1500) throw new ArgumentException("Select your active lease and describe the issue (up to 1500 characters).");
        lease.Tickets.Add(new MaintenanceTicket { Description = description });
        await db.SaveChangesAsync();
    }

    public async Task CloseTicketAsync(string ownerId, int ticketId, decimal expense)
    {
        Money(expense);
        var ticket = await Owned(ownerId).SelectMany(l => l.Tickets).SingleOrDefaultAsync(t => t.Id == ticketId && t.CompletedAtUtc == null);
        if (ticket == null) throw new ArgumentException("This ticket is unavailable or already completed.");
        ticket.CompletedAtUtc = DateTime.UtcNow;
        ticket.Expense = expense;
        await db.SaveChangesAsync();
    }

    private static void Money(decimal value, bool positive = false)
    {
        if (value < 0 || positive && value == 0 || value > 999999999m || decimal.Round(value, 2) != value)
            throw new ArgumentException("Enter a valid BDT amount with up to two decimal places.");
    }
}
