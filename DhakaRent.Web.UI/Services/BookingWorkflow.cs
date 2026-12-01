using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Enums;
using DhakaRent.Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Services;

public static class BookingWorkflow
{
    public static async Task ExpireAsync(ApplicationDbContext db, DateTime now, CancellationToken token)
    {
        var today = DateOnly.FromDateTime(now.AddHours(6));
        var holds = await db.Set<RentalBooking>().Include(b => b.Unit).Where(b =>
            (b.Stage == BookingStage.AwaitingAdvance && b.ExpiresUtc <= now) ||
            ((b.Stage == BookingStage.Applied || b.Stage == BookingStage.Reviewed) && b.MoveIn < today) ||
            (b.Stage == BookingStage.AdvanceVerified && b.MoveIn < today.AddDays(-2) && (!b.OwnerConfirmed || !b.TenantConfirmed)))
            .OrderBy(b => b.Id).Take(200).ToListAsync(token);
        foreach (var b in holds)
        {
            if (b.Stage == BookingStage.AdvanceVerified)
            {
                b.Stage = BookingStage.Disputed;
                b.Record("System", "Handover overdue. Funds frozen for administrator review.");
            }
            else
            {
                b.Stage = BookingStage.Expired;
                b.Release();
                b.Record("System", "Unpaid request expired.");
            }
        }
        if (holds.Count > 0) await db.SaveChangesAsync(token);
    }

    public static bool Matches(RentalBooking b) =>
        b.Property.ListingStatus == ListingStatus.Approved && b.Property.UnitId == b.UnitId &&
        b.Property.OwnerId == b.OwnerId && b.Unit.Floor.Building.OwnerId == b.OwnerId &&
        !b.Unit.Floor.Building.IsArchived && b.Property.PropertyType != PropertyType.Shop &&
        b.Property.MonthlyRent == b.MonthlyRent && b.Property.Address == b.Address &&
        b.Property.UpdatedAt == b.ListingVersion && (b.Property.AvailableFrom == null ||
        DateOnly.FromDateTime(b.Property.AvailableFrom.Value) <= b.MoveIn);

    public static void Decide(RentalBooking b, string command, string actor, bool admin, string reason, bool partiesActive)
    {
        var tenant = b.TenantId == actor;
        var owner = b.OwnerId == actor;
        var today = OwnerSubscription.Today;
        var beforePayment = b.Stage is BookingStage.Applied or BookingStage.Reviewed or BookingStage.AwaitingAdvance;
        switch (command)
        {
            case "verify" when admin && b.Stage == BookingStage.Applied && partiesActive && Matches(b) && b.MoveIn >= today:
                b.Stage = BookingStage.Reviewed;
                break;
            case "approve" when owner && b.Stage == BookingStage.Reviewed && partiesActive && Matches(b) &&
                b.MoveIn >= today && b.Unit.OccupancyStatus == UnitOccupancyStatus.Vacant:
                b.Unit.OccupancyStatus = UnitOccupancyStatus.Reserved;
                b.HoldsUnit = true;
                b.ExpiresUtc = DateTime.UtcNow.AddHours(24);
                b.Stage = BookingStage.AwaitingAdvance;
                break;
            case "cancel" when (tenant || owner || admin) && beforePayment:
                b.Stage = BookingStage.Cancelled;
                b.Release();
                break;
            case "dispute" when (tenant || owner || admin) && b.Stage == BookingStage.AdvanceVerified:
                b.Stage = BookingStage.Disputed;
                break;
            case "keys" when (tenant || owner) && partiesActive && Matches(b) && b.Stage == BookingStage.AdvanceVerified &&
                b.MoveIn <= today && !(tenant ? b.TenantConfirmed : b.OwnerConfirmed):
                if (tenant) b.TenantConfirmed = true;
                else b.OwnerConfirmed = true;
                break;
            case "refund" when admin && b.PaidUtc.HasValue && b.Stage is BookingStage.Disputed or BookingStage.AdvanceVerified:
                b.Stage = BookingStage.RefundDue;
                b.Release();
                break;
            default:
                throw new InvalidOperationException("This action is unavailable. Check the parties, listing, move-in date and current booking status.");
        }
        b.Record(actor, command switch {
            "verify" => "Admin verified identity, ownership and unit evidence. " + reason,
            "approve" => "Owner approved. Unit reserved for 24 hours for payment.",
            "cancel" => "Request closed. " + reason,
            "keys" => tenant ? "Tenant confirmed receiving keys." : "Owner confirmed delivering keys.",
            "refund" => "Admin authorized return of the advance to the tenant. " + reason,
            _ => "Dispute opened. Owner payout frozen. " + reason
        });
    }
}
