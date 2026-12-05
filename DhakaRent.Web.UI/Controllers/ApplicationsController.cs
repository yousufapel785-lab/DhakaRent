using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

[Authorize(Roles = "Tenant,PropertyOwner"), AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ApplicationsController(ApplicationDbContext db) : Controller
{
    private bool Owner => User.IsInRole("PropertyOwner");
    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    private IQueryable<ApplicationActivity> Activity()
    {
        var inquiries = from i in db.PropertyInquiries
            join p in db.Properties on i.PropertyId equals p.Id
            select new ApplicationActivity { PropertyId = p.Id, Tenant = i.TenantId, Owner = p.OwnerId,
                Kind = ActivityKind.Inquiry, Id = i.Id, Time = i.UpdatedAt ?? i.CreatedAt, State = (int)i.Status,
                Preview = i.InitialMessage.Substring(0, 160), VisitUtc = null, MoveIn = null, Amount = null };
        var visits = from v in db.ViewingRequests
            join p in db.Properties on v.PropertyId equals p.Id
            select new ApplicationActivity { PropertyId = p.Id, Tenant = v.TenantId, Owner = p.OwnerId,
                Kind = ActivityKind.Viewing, Id = v.Id, Time = v.UpdatedAt ?? v.CreatedAt, State = (int)v.Status,
                Preview = null, VisitUtc = v.ProposedDateTime ?? v.RequestedDateTime, MoveIn = null, Amount = null };
        var chats = from c in db.Conversations
            join i in db.PropertyInquiries on c.PropertyInquiryId equals i.Id
            select new ApplicationActivity { PropertyId = i.PropertyId, Tenant = c.TenantId, Owner = c.OwnerId,
                Kind = ActivityKind.Conversation, Id = c.Id, Time = c.LastMessageAt ?? c.CreatedAt, State = c.IsActive ? 1 : 0,
                Preview = db.Messages.Where(m => m.ConversationId == c.Id).OrderByDescending(m => m.SentAt).ThenByDescending(m => m.Id)
                    .Select(m => m.Content.Substring(0, 160)).FirstOrDefault(), VisitUtc = null, MoveIn = null, Amount = null };
        var bookings = db.Set<RentalBooking>().Select(b => new ApplicationActivity { PropertyId = b.PropertyId,
            Tenant = b.TenantId, Owner = b.OwnerId, Kind = ActivityKind.Booking, Id = b.Id,
            Time = b.Events.Max(e => (DateTime?)e.OccurredUtc) ?? b.CreatedUtc, State = (int)b.Stage,
            Preview = null, VisitUtc = null, MoveIn = b.MoveIn, Amount = b.Advance });
        return inquiries.Concat(visits).Concat(chats).Concat(bookings)
            .Where(r => Owner ? r.Owner == Actor : r.Tenant == Actor);
    }

    public async Task<IActionResult> Index(int page = 1)
    {
        if (page is < 1 or > 1000000) return BadRequest();
        var groups = Activity().GroupBy(r => new { r.PropertyId, Contact = Owner ? r.Tenant : r.Owner })
            .Select(g => new { g.Key.PropertyId, g.Key.Contact, Latest = g.Max(r => r.Time) });
        var rows = await (from g in groups
            join p in db.Properties on g.PropertyId equals p.Id
            join u in db.Users on g.Contact equals u.Id
            orderby g.Latest descending, p.Id, u.Id
            select new ApplicationHome(p.Id, p.Title, u.Id, u.FullName, g.Latest))
            .Skip((page - 1) * 25).Take(26).ToListAsync();
        ViewBag.Page = page;
        ViewBag.More = rows.Count > 25;
        return View(rows.Take(25).ToList());
    }

    [HttpPost, Authorize(Roles = "Tenant")]
    public async Task<IActionResult> AskOwner(int bookingId, string message)
    {
        if (string.IsNullOrWhiteSpace(message) || message.Trim().Length > 2000) return BadRequest("Enter a question up to 2,000 characters.");
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var booking = await db.Set<RentalBooking>().SingleOrDefaultAsync(b => b.Id == bookingId && b.TenantId == Actor &&
            b.Property.OwnerId == b.OwnerId && (int)b.Stage <= (int)BookingStage.AdvanceVerified);
        if (booking == null) return NotFound();
        var thread = await (from c in db.Conversations join i in db.PropertyInquiries on c.PropertyInquiryId equals i.Id
            where c.TenantId == Actor && c.OwnerId == booking.OwnerId && i.PropertyId == booking.PropertyId && c.IsActive
            select c.Id).FirstOrDefaultAsync();
        if (thread != 0) return RedirectToAction("Details", "Messaging", new { id = thread });
        if (!await db.PropertyInquiries.AnyAsync(i => i.PropertyId == booking.PropertyId && i.TenantId == Actor &&
            i.Status == DhakaRent.Entities.Enums.InquiryStatus.Pending))
        {
            db.PropertyInquiries.Add(new PropertyInquiry { PropertyId = booking.PropertyId, TenantId = Actor, InitialMessage = message.Trim() });
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        return RedirectToAction(nameof(Details), new { id = booking.PropertyId, contact = booking.OwnerId });
    }

    public async Task<IActionResult> Details(int id, string contact)
    {
        var rows = await Activity().Where(r => r.PropertyId == id && (Owner ? r.Tenant == contact : r.Owner == contact))
            .OrderByDescending(r => r.Time).ThenBy(r => r.Kind).ThenByDescending(r => r.Id).ToListAsync();
        if (rows.Count == 0) return NotFound();
        ViewBag.TitleOfHome = await db.Properties.Where(p => p.Id == id).Select(p => p.Title).SingleAsync();
        ViewBag.Contact = await db.Users.Where(u => u.Id == contact).Select(u => u.FullName).SingleAsync();
        return View(rows);
    }
}
