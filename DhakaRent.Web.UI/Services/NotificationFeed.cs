using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Enums;
using DhakaRent.Entities.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Services;

public sealed class ActivityNotice
{
    public string Kind { get; init; } = "";
    public long Id { get; init; }
    public int Target { get; init; }
    public DateTime At { get; init; }
    public string Text { get; init; } = "";
    public int Status { get; init; }

    public string Label => Kind switch
    {
        "document" => $"Document #{Id} · {Text} · {(DocumentReview)Status}",
        "message" => $"New message in conversation #{Target}",
        "inquiry" => $"Inquiry about {Text} · {(InquiryStatus)Status}",
        "viewing" => $"Viewing request for {Text} · {(ViewingRequestStatus)Status}",
        "listing" => $"{Text} · {(ListingStatus)Status}",
        "report" => $"Listing report #{Id} · {(ReportStatus)Status}",
        "subscription" => $"Subscription payment {Text} · {(PaymentReview)Status}",
        "maintenance" => $"Maintenance request #{Id} · {Text}",
        "booking" or "review" or "collection" => $"Booking #{Target} · {Text}",
        "billing" => Text[(Text.IndexOf('|') + 1)..],
        _ => Text
    };

    public string? Link(IUrlHelper url, bool owner, bool admin) => Kind switch
    {
        "booking" or "review" or "collection" => url.Action("Details", "Bookings", new { id = Target }),
        "document" => url.Action("Index", "Documents") + $"#document-{Id}",
        "message" => url.Action("Details", "Messaging", new { id = Target }),
        "inquiry" => url.Action("Index", owner ? "OwnerInquiry" : "PropertyInquiry") + $"#inquiry-{Id}",
        "viewing" => url.Action("Index", owner ? "OwnerViewingRequest" : "ViewingRequest") + $"#viewing-{Id}",
        "listing" => admin ? url.Action("ReviewProperty", "Admin", new { id = Target }) :
            url.Action("Dashboard", "PropertyOwner") + $"#listing-{Target}",
        "report" => url.Action("Index", "ListingReports", new { id = Target }),
        "subscription" => url.Action("Index", "Subscriptions", new { search = Text }) + $"#payment-{Id}",
        "billing" when owner && Text.StartsWith("owner-review-") => url.Action("Index", "RentalMerchant"),
        "maintenance" => url.Action("Index", "RentalDesk") + $"#ticket-{Id}",
        "receipt" => url.Action("Index", "RentalDesk") + $"#bill-{Target}",
        _ => url.Action("Index", "RentalDesk") + BillingAnchor()
    };
    private string BillingAnchor()
    {
        var parts = Text.Split('|', 2)[0].Split('-');
        if (parts.Length < 2 || !int.TryParse(parts[1], out var id)) return "";
        return parts[0] is "due" or "overdue" or "bill" ? $"#bill-{id}" : $"#lease-{id}";
    }
}

public sealed record NoticePage(List<ActivityNotice> Items, DateTime? ReadThrough, bool More, int Page);

public class NotificationFeed(ApplicationDbContext db)
{
    public async Task<NoticePage> GetAsync(ClaimsPrincipal viewer, int page, int size, CancellationToken cancel)
    {
        var user = viewer.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var admin = viewer.IsInRole("Admin");
        var owner = viewer.IsInRole("PropertyOwner");
        var read = await db.Users.Where(u => u.Id == user).Select(u => u.NotificationsReadThroughUtc).SingleAsync(cancel);

        var events = from e in db.Set<BookingEvent>() join b in db.Set<RentalBooking>() on e.RentalBookingId equals b.Id
            where admin ? b.Stage == BookingStage.Disputed && e.Id == b.Events.Max(x => x.Id)
                        : (b.TenantId == user || b.OwnerId == user)
            select new ActivityNotice { Kind = admin ? "review" : "booking", Id = e.Id, Target = b.Id, At = e.OccurredUtc,
                Text = admin ? "Dispute needs review" : e.Detail.StartsWith("Admin verified") ? "Property verification completed." : e.Detail, Status = 0 };
        var documents = db.Set<PrivateDocument>().Where(d => d.ExpiresUtc > DateTime.UtcNow &&
            (d.TenantId == user || admin && d.Purpose == DocumentPurpose.TenantProfile ||
             owner && d.Purpose == DocumentPurpose.LeaseAgreement && d.Lease!.Unit.Floor.Building.OwnerId == user));
        events = events.Concat(documents.Select(d => new ActivityNotice {
            Kind = "document", Id = d.Id, Target = d.Id,
            At = db.AuditEvents.Where(a => a.Resource == "Document/" + d.Id && a.Action.StartsWith("Internal review"))
                .Max(a => (DateTime?)a.OccurredAtUtc) ?? d.SubmittedUtc,
            Text = d.Purpose == DocumentPurpose.TenantProfile ? "Tenant profile" : "Lease agreement", Status = (int)d.Review }));
        if (!admin)
        {
            events = events.Concat(db.Set<TenancyPayment>().Where(p => p.PaidUtc.HasValue &&
                (p.Booking.OwnerId == user || p.Booking.TenantId == user)).Select(p => new ActivityNotice {
                    Kind = "collection", Id = p.Id, Target = p.RentalBookingId, At = p.PaidUtc!.Value,
                    Text = p.Status == TenancyPaymentStatus.Review ? "Payment flagged for review." :
                        p.RefundDue > 0 ? "Payment has a refund record." : p.RentInvoiceId.HasValue ? "Monthly payment verified." :
                        !p.Booking.LeaseConfirmedUtc.HasValue && p.Booking.Stage == BookingStage.AdvanceVerified
                            ? "Agreement advance verified. Owner can review and confirm the lease." : "Agreement advance verified.", Status = 0 }));
            events = events.Concat(from m in db.Messages join c in db.Conversations on m.ConversationId equals c.Id
                where m.SenderId != user && (c.TenantId == user || c.OwnerId == user)
                select new ActivityNotice { Kind = "message", Id = m.Id, Target = c.Id, At = m.SentAt, Text = "", Status = 0 });
            events = events.Concat(from i in db.PropertyInquiries join p in db.Properties on i.PropertyId equals p.Id
                where owner ? p.OwnerId == user : i.TenantId == user && i.UpdatedAt.HasValue
                select new ActivityNotice { Kind = "inquiry", Id = i.Id, Target = i.Id, At = i.UpdatedAt ?? i.CreatedAt, Text = p.Title, Status = (int)i.Status });
            events = events.Concat(from v in db.ViewingRequests join p in db.Properties on v.PropertyId equals p.Id
                where owner ? p.OwnerId == user : v.TenantId == user && v.UpdatedAt.HasValue
                select new ActivityNotice { Kind = "viewing", Id = v.Id, Target = v.Id, At = v.UpdatedAt ?? v.CreatedAt, Text = p.Title, Status = (int)v.Status });
            events = events.Concat(from t in db.Set<MaintenanceTicket>() join l in db.Leases on t.LeaseAgreementId equals l.Id
                where owner ? l.Unit.Floor.Building.OwnerId == user : l.TenantId == user && (t.StartedUtc.HasValue || t.CompletedAtUtc.HasValue)
                select new ActivityNotice { Kind = "maintenance", Id = t.Id, Target = t.Id, At = t.CompletedAtUtc ?? t.StartedUtc ?? t.OpenedAtUtc,
                    Text = t.CompletedAtUtc.HasValue ? "Completed" : t.StartedUtc.HasValue ? "In progress" : "Open", Status = 0 });
            events = events.Concat(db.Set<RentalNotice>().Where(n => n.UserId == user && !n.EventKey.StartsWith("booking-approved-") &&
                !n.EventKey.StartsWith("payment-")).Select(n => new ActivityNotice {
                    Kind = "billing", Id = n.Id, Target = n.Id, At = n.CreatedUtc, Text = n.EventKey + "|" + n.Message, Status = 0 }));
            events = events.Concat(db.Payments.Where(p => p.Invoice.Lease.TenantId == user && p.ConfirmedBy != "SSLCOMMERZ")
                .Select(p => new ActivityNotice { Kind = "receipt", Id = p.Id, Target = p.RentInvoiceId, At = p.ConfirmedAtUtc,
                    Text = "Rent payment recorded · " + p.Reference, Status = 0 }));
        }
        if (admin || owner)
        {
            events = events.Concat(db.Properties.Where(p => admin ? p.ListingStatus == ListingStatus.Pending : p.OwnerId == user)
                .Select(p => new ActivityNotice { Kind = "listing", Id = p.Id, Target = p.Id, At = p.UpdatedAt ?? p.CreatedAt, Text = p.Title, Status = (int)p.ListingStatus }));
            events = events.Concat(db.Set<AccountingPayment>().Where(p => admin || p.OwnerId == user)
                .Select(p => new ActivityNotice { Kind = "subscription", Id = p.Id, Target = p.Id, At = p.ReviewedUtc ?? p.SubmittedUtc, Text = p.TransactionId, Status = (int)p.Status }));
        }
        if (admin)
            events = events.Concat(db.PropertyReports.Where(r => r.Status == ReportStatus.Pending)
                .Select(r => new ActivityNotice { Kind = "report", Id = r.Id, Target = r.Id, At = r.CreatedAt, Text = "", Status = (int)r.Status }));
        var items = await events.OrderByDescending(n => n.At).ThenBy(n => n.Kind).ThenByDescending(n => n.Id)
            .Skip((page - 1) * size).Take(size + 1).ToListAsync(cancel);
        return new(items.Take(size).ToList(), read, items.Count > size, page);
    }
}
