using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace DhakaRent.Entities.Models;

public class LeaseAgreement
{
    public int Id { get; set; }
    public int UnitId { get; set; }
    public RentalUnit Unit { get; set; } = null!;
    [MaxLength(450)] public string TenantId { get; set; } = "";
    public bool IsSandbox { get; set; }
    public DateOnly? RequestedMoveOut { get; set; }
    public bool AwaitingHandover { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public DateOnly? ConfirmedMoveOut { get; set; }
    public DateOnly? AgreedUntil { get; set; }
    [ConcurrencyCheck] public int TermRevision { get; set; }
    [ConcurrencyCheck] public DateOnly? NextRentInvoiceMonth { get; set; }
    [ConcurrencyCheck, MaxLength(500)] public string? DepositObligations { get; set; }
    public DateOnly? FinalRentCreditMonth { get; set; }
    public bool LastMonthPrepaid { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal AdvanceRefundDue { get; set; }
    [ConcurrencyCheck, MaxLength(100)] public string? AdvanceRefundReceipt { get; set; }
    public int DueDay { get; set; }
    // Null preserves leases created before an explicit first-month policy was recorded.
    public bool? ProrateFirstMonth { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal MonthlyRent { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Deposit { get; set; }
    // Null means no offline receipt was recorded (including older leases).
    // Deposit is the agreed amount, not necessarily the amount received.
    [Column(TypeName = "decimal(18,2)")] public decimal? OfflineDepositReceived { get; set; }
    [MaxLength(30)] public string? OfflineDepositMethod { get; set; }
    [MaxLength(100)] public string? OfflineDepositReference { get; set; }
    public DateOnly? OfflineDepositReceivedOn { get; set; }
    public DateTime? OfflineDepositRecordedUtc { get; set; }
    public DateTime? OfflineDepositAcknowledgedUtc { get; set; }
    public List<DepositPayment> DepositPayments { get; set; } = [];
    public List<RentInvoice> Invoices { get; set; } = [];
    public List<MaintenanceTicket> Tickets { get; set; } = [];
}

public class RentInvoice
{
    public int Id { get; set; }
    public int LeaseAgreementId { get; set; }
    public LeaseAgreement Lease { get; set; } = null!;
    public DateOnly Month { get; set; }
    public bool UtilitiesPosted { get; set; }
    public DateOnly DueDate { get; set; }
    [ConcurrencyCheck] public Guid Revision { get; set; } = Guid.NewGuid();
    public List<InvoiceCharge> Charges { get; set; } = [];
    public List<ManualPayment> Payments { get; set; } = [];
    [NotMapped] public decimal Balance => Charges.Sum(c => c.Amount) - Payments.Sum(p => p.Amount);
}

public class InvoiceCharge
{
    public int Id { get; set; }
    [MaxLength(80)] public string Description { get; set; } = "";
    [Column(TypeName = "decimal(18,2)")] public decimal Amount { get; set; }
}

public class ManualPayment
{
    public int Id { get; set; }
    public int RentInvoiceId { get; set; }
    public RentInvoice Invoice { get; set; } = null!;
    [MaxLength(450)] public string ConfirmedBy { get; set; } = "";
    public DateTime ConfirmedAtUtc { get; set; } = DateTime.UtcNow;
    [MaxLength(100)] public string Reference { get; set; } = "";
    [Column(TypeName = "decimal(18,2)")] public decimal Amount { get; set; }
    [MaxLength(30)] public string? OfflineMethod { get; set; }
    public DateOnly? OfflineReceivedOn { get; set; }
    [ConcurrencyCheck] public DateTime? TenantAcknowledgedUtc { get; set; }
}

public class DepositPayment
{
    public int Id { get; set; }
    public int LeaseAgreementId { get; set; }
    public LeaseAgreement Lease { get; set; } = null!;
    [Column(TypeName = "decimal(18,2)")] public decimal Amount { get; set; }
    [MaxLength(30)] public string Method { get; set; } = "";
    [MaxLength(100)] public string Reference { get; set; } = "";
    public DateOnly ReceivedOn { get; set; }
    public DateTime RecordedUtc { get; set; } = DateTime.UtcNow;
    [MaxLength(450)] public string RecordedBy { get; set; } = "";
    [ConcurrencyCheck] public DateTime? TenantAcknowledgedUtc { get; set; }
}

public class MaintenanceTicket
{
    public int Id { get; set; }
    public int LeaseAgreementId { get; set; }
    [MaxLength(1500)] public string Description { get; set; } = "";
    public DateTime OpenedAtUtc { get; set; } = DateTime.UtcNow;
    [ConcurrencyCheck] public DateTime? StartedUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Expense { get; set; }
}

public class RentalNotice
{
    public int Id { get; set; }
    [MaxLength(450)] public string UserId { get; set; } = "";
    [MaxLength(100)] public string EventKey { get; set; } = "";
    [MaxLength(250)] public string Message { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
