using System.Security.Claims;
using System.Text.Json;
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Enums;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.Services;
using DhakaRent.Web.UI.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Controllers;

[Authorize(Roles = "Tenant"), AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class RentEstimateController(ApplicationDbContext db, DhakaRentEstimator estimator) : Controller
{
    private string TenantId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet]
    public async Task<IActionResult> Index(int? listingId, int? resultId)
    {
        if (resultId.HasValue)
        {
            var record = await db.RentPredictionHistories.AsNoTracking().SingleOrDefaultAsync(r =>
                r.Id == resultId && r.TenantId == TenantId && r.ModelVersion == estimator.Info.Version);
            if (record == null) return NotFound();
            var snapshot = JsonSerializer.Deserialize<EstimateSnapshot>(record.InputDataJson)!;
            var property = await FindListing(snapshot.ListingId);
            return View(new RentEstimatePage(snapshot.Input, estimator.Info, property, record.PredictedRent, snapshot.AskingRent));
        }
        var listing = await FindListing(listingId);
        if (listingId.HasValue && listing == null) return NotFound();
        var input = new RentEstimateInput();
        if (listing != null)
        {
            var index = estimator.LocationIndex(listing.Neighborhood);
            input.Neighborhood = index >= 0 ? estimator.Info.Categories[index] : null;
            input.Area = listing.Area;
            input.Bedrooms = listing.Bedrooms;
            input.Bathrooms = listing.Bathrooms;
        }
        return View(new RentEstimatePage(input, estimator.Info, listing));
    }

    [HttpPost]
    public async Task<IActionResult> Predict(int? listingId, [Bind(Prefix = "Input")] RentEstimateInput input)
    {
        var listing = await FindListing(listingId);
        if (listingId.HasValue && listing == null) return NotFound();
        var location = estimator.LocationIndex(input.Neighborhood);
        if (location < 0)
            ModelState.AddModelError("Input.Neighborhood", "Choose a neighborhood from the list.");
        CheckRange(nameof(input.Area), input.Area, "Area");
        CheckRange(nameof(input.Bedrooms), input.Bedrooms, "Bed");
        CheckRange(nameof(input.Bathrooms), input.Bathrooms, "Bath");
        if (!ModelState.IsValid)
            return View("Index", new RentEstimatePage(input, estimator.Info, listing));

        input.Neighborhood = estimator.Info.Categories[location];
        var estimate = estimator.Predict(location, input.Area!.Value, input.Bedrooms!.Value, input.Bathrooms!.Value);
        var record = new RentPredictionHistory
        {
            TenantId = TenantId, PredictedRent = estimate, ModelVersion = estimator.Info.Version,
            InputDataJson = JsonSerializer.Serialize(new EstimateSnapshot(input, listingId, listing?.AskingRent))
        };
        db.RentPredictionHistories.Add(record);
        await db.SaveChangesAsync();
        return RedirectToAction(nameof(Index), new { resultId = record.Id });
    }

    private void CheckRange(string field, decimal? value, string feature)
    {
        var bounds = estimator.Info.Bounds[feature];
        if (value.HasValue && (value < (decimal)bounds[0] || value > (decimal)bounds[1]))
            ModelState.AddModelError("Input." + field, $"Enter a value from {bounds[0]:0.##} to {bounds[1]:0.##}, the range seen during training.");
    }

    private async Task<EstimateListing?> FindListing(int? id)
    {
        if (!id.HasValue) return null;
        return await db.Properties.AsNoTracking().Where(p => p.Id == id && p.PropertyType != PropertyType.Shop &&
            p.ListingStatus == ListingStatus.Approved && (p.UnitId == null ||
            p.Unit!.OccupancyStatus == UnitOccupancyStatus.Vacant && !p.Unit.Floor.Building.IsArchived))
            .Select(p => new EstimateListing(p.Id, p.Title, p.Area, p.SizeInSqFt, p.Bedrooms, p.Bathrooms, p.MonthlyRent))
            .SingleOrDefaultAsync();
    }
}
