namespace DhakaRent.Web.UI.ViewModels;

public sealed record OfflinePaymentRecord(int LeaseId, string Title, string Owner, string Tenant, string Building, string Unit,
    decimal Amount, string Method, string Reference, DateOnly? ReceivedOn, DateTime? RecordedUtc, DateTime? AcknowledgedUtc);
