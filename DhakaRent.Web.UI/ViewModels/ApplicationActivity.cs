namespace DhakaRent.Web.UI.ViewModels;

public enum ActivityKind { Inquiry, Viewing, Conversation, Booking }
public sealed record ApplicationHome(int Id, string Title, string ContactId, string Name, DateTime Updated);
public sealed class ApplicationActivity
{
    public int PropertyId { get; init; }
    public string Tenant { get; init; } = "";
    public string Owner { get; init; } = "";
    public ActivityKind Kind { get; init; }
    public int Id { get; init; }
    public DateTime Time { get; init; }
    public int State { get; init; }
    public string? Preview { get; init; }
    public DateTime? VisitUtc { get; init; }
    public DateOnly? MoveIn { get; init; }
    public decimal? Amount { get; init; }
}
