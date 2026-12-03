namespace DhakaRent.Web.UI.ViewModels;

public record RentalReceipt(int BookingId, string Listing, string Address, string Tenant, string Owner,
    string Reference, string Purpose, decimal Amount, DateTime DhakaTime, bool Sandbox, string Status);
