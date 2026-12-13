namespace DhakaRent.Entities.Models;

// Initial agreement and optional owner-reported deposit receipt.
public record OfflineLeaseDetails(DateOnly? AgreedUntil, string? DepositObligations,
    decimal? DepositReceived, string? PaymentMethod, string? PaymentReference, DateOnly? ReceivedOn, bool ProrateFirstMonth = false);
