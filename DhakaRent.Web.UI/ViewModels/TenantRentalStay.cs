namespace DhakaRent.Web.UI.ViewModels;

public record TenantRentalStay(int LeaseId, string Building, string Address, string Area, int Floor, string FloorLabel,
    string Unit, string? Owner, DateOnly Start, DateOnly? MoveOut, DateOnly? AgreedUntil, decimal MonthlyRent)
{
    public int DaysOccupied(DateOnly today) => (MoveOut ?? today).DayNumber - Start.DayNumber + 1;
}
