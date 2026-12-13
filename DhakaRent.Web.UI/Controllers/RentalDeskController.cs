using System.Globalization;
using System.Security.Claims;
using System.Text;
using DhakaRent.DataAccess.Identity;
using DhakaRent.Facade.Interfaces;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Authorize(Roles = "PropertyOwner,Tenant")]
[AutoValidateAntiforgeryToken]
public class RentalDeskController(IRentalOperations operations, ListingAssets inventory, UserManager<ApplicationUser> users, DhakaRent.DataAccess.Context.ApplicationDbContext db) : Controller
{
    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index()
    {
        var owner = User.IsInRole("PropertyOwner");
        ViewData["Notices"] = await db.Set<DhakaRent.Entities.Models.RentalNotice>().AsNoTracking()
            .Where(n => n.UserId == Actor).OrderByDescending(n => n.Id).Take(20).Select(n => n.Message).ToListAsync();
        if (owner)
        {
            ViewData["Units"] = await inventory.VacantUnitsAsync(Actor);
            ViewData["CanBill"] = await db.ActiveRentAccounting(DhakaRent.Entities.Models.OwnerSubscription.Today).AnyAsync(p => p.OwnerId == Actor);
        }
        ViewData["SandboxLeases"] = await SandboxLeaseHistory.ForAccount(db, Actor, owner, HttpContext.RequestAborted);
        ViewBag.BookingIds = await db.Set<DhakaRent.Entities.Models.RentalBooking>().Where(b => b.DirectTerms && b.LeaseId.HasValue &&
            (owner ? b.OwnerId == Actor : b.TenantId == Actor)).ToDictionaryAsync(b => b.LeaseId!.Value, b => b.Id);
        return View(await operations.GetLeasesAsync(Actor, owner));
    }

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public Task<IActionResult> Start(int unitId, string tenantEmail, DateOnly start, decimal rent, decimal deposit, int dueDay,
        DateOnly? agreedUntil = null, string? depositObligations = null, decimal? depositReceived = null,
        string? paymentMethod = null, string? paymentReference = null, DateOnly? receivedOn = null,
        string? firstMonthBilling = null) =>
        Change(async () =>
        {
            if (string.IsNullOrWhiteSpace(tenantEmail)) throw new ArgumentException("Enter the registered tenant's email.");
            var tenant = await users.FindByEmailAsync(tenantEmail.Trim());
            if (tenant == null || tenant.IsSuspended || !await users.IsInRoleAsync(tenant, "Tenant")) throw new ArgumentException("Enter an active registered tenant's email.");
            var prorateFirstMonth = firstMonthBilling switch
            {
                "Prorated" => true,
                "Full" => false,
                _ => throw new ArgumentException("Choose the agreed first-month billing policy.")
            };
            await operations.StartAsync(Actor, unitId, tenant.Id, start, rent, deposit, dueDay,
                new DhakaRent.Entities.Models.OfflineLeaseDetails(agreedUntil, depositObligations, depositReceived, paymentMethod, paymentReference, receivedOn, prorateFirstMonth));
        });

    // Participant-only read access. Includes sandbox history but never changes the live ledger.
    [HttpGet]
    public async Task<IActionResult> Agreement(int id)
    {
        var owner = User.IsInRole("PropertyOwner");
        var tenant = User.IsInRole("Tenant");
        var lease = await db.OccupancyLeases.AsNoTracking().Include(l => l.Unit.Floor.Building).Include(l => l.DepositPayments)
            .SingleOrDefaultAsync(l => l.Id == id && !l.AwaitingHandover &&
                (owner && l.Unit.Floor.Building.OwnerId == Actor || tenant && l.TenantId == Actor));
        if (lease == null) return NotFound();
        var ownerId = lease.Unit.Floor.Building.OwnerId;
        var names = await db.Users.AsNoTracking().Where(u => u.Id == ownerId || u.Id == lease.TenantId)
            .ToDictionaryAsync(u => u.Id, u => u.FullName);
        var booking = await db.Set<DhakaRent.Entities.Models.RentalBooking>().AsNoTracking()
            .Where(b => b.LeaseId == id && b.OwnerId == ownerId && b.TenantId == lease.TenantId && b.PaidUtc.HasValue &&
                b.OwnerConfirmed && b.TenantConfirmed)
            .OrderByDescending(b => b.Id).FirstOrDefaultAsync();
        return View(new DhakaRent.Web.UI.ViewModels.LeaseAgreementRecord(lease,
            names.GetValueOrDefault(ownerId, "Owner"), names.GetValueOrDefault(lease.TenantId, "Tenant"), booking));
    }

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public Task<IActionResult> ApplyFinalRent(int leaseId) => Change(() => operations.ApplyFinalRentAsync(Actor, leaseId));

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public Task<IActionResult> End(int leaseId, DateOnly end) => Change(() => operations.EndAsync(Actor, leaseId, end));

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public Task<IActionResult> Bill(int leaseId, string month, decimal water, decimal gas, decimal electricity, decimal service, decimal? previous, decimal? current, decimal? rate) =>
        Change(() =>
        {
            if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var period))
                throw new ArgumentException("Select a valid billing month.");
            DhakaRent.Entities.Models.MeterReading? meter = null;
            if (previous.HasValue || current.HasValue || rate.HasValue)
            {
                if (!previous.HasValue || !current.HasValue || !rate.HasValue)
                    throw new ArgumentException("Enter both readings and the tariff for metered electricity.");
                meter = new(previous.Value, current.Value, rate.Value);
            }
            return operations.BillAsync(Actor, leaseId, period, water, gas, electricity, service, meter);
        });

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public Task<IActionResult> Confirm(int invoiceId, decimal amount, string reference, string method, DateOnly receivedOn) =>
        Change(() => operations.ConfirmAsync(Actor, invoiceId, amount, reference, method, receivedOn));

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public Task<IActionResult> RecordDeposit(int leaseId, decimal amount, string reference, string method, DateOnly receivedOn) =>
        Change(() => operations.RecordDepositAsync(Actor, leaseId, amount, reference, method, receivedOn));

    [HttpPost, Authorize(Roles = "Tenant")]
    public Task<IActionResult> Acknowledge(int id, string kind) =>
        Change(() => operations.AcknowledgeAsync(Actor, id, kind));

    [HttpPost, Authorize(Roles = "Tenant")]
    public Task<IActionResult> RequestRepair(int leaseId, string description) =>
        Change(() => operations.OpenTicketAsync(Actor, leaseId, description));

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public Task<IActionResult> CompleteRepair(int ticketId, decimal expense) =>
        Change(() => operations.CloseTicketAsync(Actor, ticketId, expense));

    [HttpPost, Authorize(Roles = "PropertyOwner")]
    public Task<IActionResult> Terms(int leaseId, DateOnly? agreedUntil, string? depositObligations, bool automaticRent, bool stopAutomaticRent) =>
        Change(async () =>
        {
            var lease = await db.Leases.SingleOrDefaultAsync(l => l.Id == leaseId && l.Unit.Floor.Building.OwnerId == Actor);
            var canBill = await db.ActiveRentAccounting(DhakaRent.Entities.Models.OwnerSubscription.Today).AnyAsync(p => p.OwnerId == Actor);
            if (automaticRent && !canBill)
                throw new ArgumentException("Start your trial or renew Rent accounting to enable automatic invoices.");
            if (lease == null || agreedUntil < lease.StartDate || depositObligations?.Length > 500 ||
                (lease.AgreedUntil.HasValue && (!agreedUntil.HasValue || agreedUntil < lease.AgreedUntil)))
                throw new ArgumentException("Keep the existing end date or select a later one and enter up to 500 characters.");
            if ((lease.EndDate.HasValue || lease.ConfirmedMoveOut.HasValue) && agreedUntil != lease.AgreedUntil)
                throw new ArgumentException("A lease with a confirmed departure cannot be extended.");
            if (lease.AgreedUntil != agreedUntil)
            {
                db.AuditEvents.Add(new() { ActorId = Actor, Action = "Lease term recorded", Resource = $"Lease/{leaseId}/{agreedUntil:yyyy-MM-dd}" });
                db.Add(new DhakaRent.Entities.Models.RentalNotice { UserId = lease.TenantId,
                    EventKey = $"lease-{lease.Id}-term-{lease.TermRevision + 1}", Message = $"Agreement end date updated for lease #{lease.Id}." });
                lease.AgreedUntil = agreedUntil;
                lease.TermRevision++;
            }
            lease.DepositObligations = depositObligations?.Trim();
            var today = DateTime.UtcNow.AddHours(6);
            if (!lease.LastMonthPrepaid)
            {
                if (lease.EndDate.HasValue || stopAutomaticRent || (canBill && !automaticRent))
                    lease.NextRentInvoiceMonth = null;
                else if (automaticRent)
                    lease.NextRentInvoiceMonth ??= new DateOnly(today.Year, today.Month, 1);
            }
            await db.SaveChangesAsync();
        });

    [HttpPost, Authorize(Roles = "Tenant")]
    public Task<IActionResult> RequestDeparture(int leaseId, DateOnly date) => Change(async () =>
    {
        var lease = await db.OccupancyLeases.Include(l => l.Unit.Floor.Building)
            .SingleOrDefaultAsync(l => l.Id == leaseId && l.TenantId == Actor && l.EndDate == null);
        if (lease == null || lease.ConfirmedMoveOut != null || date < DhakaRent.Entities.Models.OwnerSubscription.Today ||
            date < lease.StartDate || date == DateOnly.MaxValue)
            throw new ArgumentException("Choose today or a future key-return date on your active lease.");
        if (date == lease.RequestedMoveOut) return;
        lease.RequestedMoveOut = date;
        lease.TermRevision++;
        db.Add(new DhakaRent.Entities.Models.RentalNotice { UserId = lease.Unit.Floor.Building.OwnerId,
            EventKey = $"lease-{lease.Id}-request-{lease.TermRevision}", Message = $"Tenant requests key return on {date:dd MMM yyyy}. Review lease #{lease.Id}." });
        await db.SaveChangesAsync();
    });

    [HttpPost, Authorize(Roles = "Tenant")]
    public Task<IActionResult> ConfirmDeparture(int leaseId, DateOnly date) => Change(async () =>
    {
        var lease = await db.Leases.SingleOrDefaultAsync(l => l.Id == leaseId && l.TenantId == Actor && l.EndDate == null);
        if (lease == null || lease.AwaitingHandover || date == DateOnly.MaxValue || date != lease.AgreedUntil || date < DhakaRent.Entities.Models.OwnerSubscription.Today)
            throw new ArgumentException("Choose the current agreed end date of your active lease.");
        if (lease.ConfirmedMoveOut == date) return;
        lease.ConfirmedMoveOut = date;
        lease.TermRevision++;
        db.Add(new DhakaRent.Entities.Models.RentalNotice { UserId = await db.RentalUnits.Where(u => u.Id == lease.UnitId)
            .Select(u => u.Floor.Building.OwnerId).SingleAsync(), EventKey = $"departure-{lease.Id}-{lease.TermRevision}",
            Message = $"Tenant confirmed move-out on {date:dd MMM yyyy} for lease #{lease.Id}." });
        await db.SaveChangesAsync();
    });

    [HttpGet]
    public async Task<IActionResult> Receipt(int id)
    {
        var payment = await operations.ReceiptAsync(Actor, id);
        if (payment == null) return NotFound();
        var receipt = $"DhakaRent — confirmed rent payment\nReceipt #{payment.Id}\nInvoice #{payment.RentInvoiceId} ({payment.Invoice.Month:yyyy-MM})\nAmount received: BDT {payment.Amount:N2}\nReference: {payment.Reference}\nConfirmed (UTC): {payment.ConfirmedAtUtc:u}\n";
        if (payment.OfflineMethod != null)
            receipt += $"Owner-reported offline payment\nMethod: {payment.OfflineMethod}\nReceived date: {payment.OfflineReceivedOn:yyyy-MM-dd}\nTenant acknowledgement (UTC): {payment.TenantAcknowledgedUtc?.ToString("u") ?? "Not recorded"}\n";
        return File(Encoding.UTF8.GetBytes(receipt), "text/plain; charset=utf-8", $"receipt-{payment.Id}.txt");
    }

    [HttpGet]
    public async Task<IActionResult> PaymentRecord(int id, string kind)
    {
        var owner = User.IsInRole("PropertyOwner");
        var tenant = User.IsInRole("Tenant");
        var leases = db.Leases.AsNoTracking().Include(l => l.Unit.Floor.Building)
            .Where(l => owner && l.Unit.Floor.Building.OwnerId == Actor || tenant && l.TenantId == Actor);
        DhakaRent.Entities.Models.LeaseAgreement? lease;
        string title, reference, method;
        decimal amount;
        DateOnly? receivedOn;
        DateTime? recordedUtc, acknowledgedUtc;
        if (kind == "initial")
        {
            lease = await leases.SingleOrDefaultAsync(l => l.Id == id && !l.LastMonthPrepaid && l.OfflineDepositReceived > 0);
            if (lease == null) return NotFound();
            title = $"Initial deposit / Lease #{lease.Id}";
            amount = lease.OfflineDepositReceived!.Value;
            reference = lease.OfflineDepositReference ?? "Not recorded";
            method = lease.OfflineDepositMethod ?? "Not recorded";
            receivedOn = lease.OfflineDepositReceivedOn;
            recordedUtc = lease.OfflineDepositRecordedUtc;
            acknowledgedUtc = lease.OfflineDepositAcknowledgedUtc;
        }
        else if (kind == "deposit")
        {
            var p = await db.DepositPayments.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && leases.Any(l => l.Id == p.LeaseAgreementId));
            if (p == null) return NotFound();
            lease = await leases.SingleAsync(l => l.Id == p.LeaseAgreementId);
            title = $"Additional deposit / Receipt #{p.Id}";
            amount = p.Amount;
            reference = p.Reference;
            method = p.Method;
            receivedOn = p.ReceivedOn;
            recordedUtc = p.RecordedUtc;
            acknowledgedUtc = p.TenantAcknowledgedUtc;
        }
        else if (kind == "invoice")
        {
            var p = await db.Payments.AsNoTracking().Include(p => p.Invoice)
                .SingleOrDefaultAsync(p => p.Id == id && leases.Any(l => l.Id == p.Invoice.LeaseAgreementId));
            if (p == null) return NotFound();
            lease = await leases.SingleAsync(l => l.Id == p.Invoice.LeaseAgreementId);
            title = $"Invoice #{p.RentInvoiceId} ({p.Invoice.Month:MMMM yyyy}) / Receipt #{p.Id}";
            amount = p.Amount;
            reference = p.Reference;
            method = p.OfflineMethod ?? (p.ConfirmedBy == "SSLCOMMERZ" ? "SSLCOMMERZ (see booking receipt)" : "Not recorded (legacy)");
            receivedOn = p.OfflineReceivedOn;
            recordedUtc = p.ConfirmedAtUtc;
            acknowledgedUtc = p.TenantAcknowledgedUtc;
        }
        else return NotFound();
        var ownerId = lease.Unit.Floor.Building.OwnerId;
        var people = await db.Users.AsNoTracking().Where(u => u.Id == ownerId || u.Id == lease.TenantId)
            .ToDictionaryAsync(u => u.Id, u => u.FullName);
        return View(new DhakaRent.Web.UI.ViewModels.OfflinePaymentRecord(lease.Id, title, people.GetValueOrDefault(ownerId, "Owner"),
            people.GetValueOrDefault(lease.TenantId, "Tenant"), lease.Unit.Floor.Building.Name, lease.Unit.UnitNumber.ToString(),
            amount, method, reference, receivedOn, recordedUtc, acknowledgedUtc));
    }

    [HttpGet, Authorize(Roles = "PropertyOwner")]
    public async Task<IActionResult> Export()
    {
        var leases = await operations.GetLeasesAsync(Actor, true);
        var report = new StringBuilder("Building ID,Unit ID,Lease ID,Invoice ID,Month,Billed BDT,Received BDT,Balance BDT\r\n");
        foreach (var l in leases)
            foreach (var i in l.Invoices)
                report.Append(FormattableString.Invariant($"{l.Unit.Floor.BuildingId},{l.UnitId},{l.Id},{i.Id},{i.Month:yyyy-MM},{i.Charges.Sum(c => c.Amount):F2},{i.Payments.Sum(p => p.Amount):F2},{i.Balance:F2}\r\n"));
        return File(Encoding.UTF8.GetBytes(report.ToString()), "text/csv", "rent-report.csv");
    }

    private async Task<IActionResult> Change(Func<Task> change)
    {
        if (!ModelState.IsValid) TempData["DeskError"] = "Check the required fields, dates and amounts.";
        else
        {
            try { await change(); TempData["SuccessMessage"] = "Saved."; }
            catch (ArgumentException e) { TempData["DeskError"] = e.Message; }
            catch (DbUpdateException) { TempData["DeskError"] = "This record could not be saved. Review the latest values before trying again."; }
        }
        return RedirectToAction(nameof(Index));
    }
}
