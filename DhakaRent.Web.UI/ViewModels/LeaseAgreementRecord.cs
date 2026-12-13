using DhakaRent.Entities.Models;

namespace DhakaRent.Web.UI.ViewModels;

public record LeaseAgreementRecord(LeaseAgreement Lease, string OwnerName, string TenantName, RentalBooking? Booking);
