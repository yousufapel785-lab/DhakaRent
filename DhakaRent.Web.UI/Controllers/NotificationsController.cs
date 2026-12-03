using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

[Authorize(Roles = "Tenant,PropertyOwner,Admin"), AutoValidateAntiforgeryToken, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class NotificationsController(NotificationFeed feed, ApplicationDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(int page = 1, CancellationToken cancel = default) =>
        page is < 1 or > 1000000 ? BadRequest() : View(await feed.GetAsync(User, page, 25, cancel));

    [HttpPost]
    public async Task<IActionResult> MarkRead(DateTime through)
    {
        var user = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var cutoff = through > DateTime.UtcNow ? DateTime.UtcNow : through;
        await db.Users.Where(u => u.Id == user && (u.NotificationsReadThroughUtc == null || u.NotificationsReadThroughUtc < cutoff))
            .ExecuteUpdateAsync(up => up.SetProperty(u => u.NotificationsReadThroughUtc, cutoff));
        return RedirectToAction(nameof(Index));
    }
}
