using DhakaRent.Entities.Models;
namespace DhakaRent.Web.UI.ViewModels;

public class AccountReviewRow
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string? Email { get; init; }
    public string? Role { get; init; }
    public bool Blocked { get; init; }
    public int Bookings { get; init; }
    public int Leases { get; init; }
    public int ListingReports { get; init; }
}
public record AccountLease(string Building, string Unit, DateOnly Start, DateOnly? End);
public record AccountReviewDetails(AccountReviewRow Account, List<AccountModeration> History, List<AccountLease> Leases,
    List<PropertyReport> Reports);
