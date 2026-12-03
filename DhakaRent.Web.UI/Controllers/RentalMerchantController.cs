using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

[Authorize(Roles = "PropertyOwner"), AutoValidateAntiforgeryToken, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class RentalMerchantController(ApplicationDbContext db, IDataProtectionProvider protection, SslCommerzGateway gateway) : Controller
{
    private string Owner => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        ViewBag.Sandbox = gateway.Sandbox;
        ViewBag.StoreId = await db.Set<OwnerGatewayStore>().Where(s => s.OwnerId == Owner)
            .OrderByDescending(s => s.UpdatedUtc).ThenByDescending(s => s.Id).Select(s => s.StoreId).FirstOrDefaultAsync();
        return View();
    }

    [HttpPost]
    public async Task<IActionResult> Save(string storeId, string password)
    {
        storeId = storeId?.Trim() ?? "";
        if (gateway.Sandbox || storeId.Length is < 1 or > 100 || string.IsNullOrWhiteSpace(password) || password.Length > 256)
            return BadRequest("Enter the credentials from your live rental merchant account.");
        var store = await db.Set<OwnerGatewayStore>().SingleOrDefaultAsync(s => s.OwnerId == Owner && s.StoreId == storeId);
        if (store == null)
        {
            store = new OwnerGatewayStore { OwnerId = Owner, StoreId = storeId };
            db.Add(store);
        }
        store.ProtectedPassword = protection.CreateProtector(SslCommerzGateway.RentalStorePurpose, Owner, storeId).Protect(password);
        store.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
        TempData["SuccessMessage"] = "Merchant settings saved. New rental checkouts use this store.";
        return RedirectToAction(nameof(Index));
    }
}
