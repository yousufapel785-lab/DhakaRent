using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Mvc;

namespace DhakaRent.Web.UI.ViewComponents;

public class DashboardNotificationsViewComponent(NotificationFeed feed) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync() =>
        View(await feed.GetAsync(HttpContext.User, 1, 3, HttpContext.RequestAborted));
}
