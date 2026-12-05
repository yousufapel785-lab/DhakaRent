
using System.Security.Claims;
using DhakaRent.Entities.Enums;
using Microsoft.EntityFrameworkCore;
using DhakaRent.Facade.Interfaces;
using DhakaRent.Web.UI.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DhakaRent.Web.UI.Controllers
{
    [Authorize(Roles = "PropertyOwner")]
    public class RentalUnitController : Controller
    {
        private readonly IRentalUnitFacade _unitFacade;
        private readonly IFloorFacade _floorFacade;
        private readonly IBuildingFacade _buildingFacade;

        private readonly DhakaRent.DataAccess.Context.ApplicationDbContext _db;
        public RentalUnitController(DhakaRent.DataAccess.Context.ApplicationDbContext db,
            IRentalUnitFacade unitFacade,
            IFloorFacade floorFacade,
            IBuildingFacade buildingFacade)
        {
            _unitFacade = unitFacade;
            _db = db;
            _floorFacade = floorFacade;
            _buildingFacade = buildingFacade;
        }

        // GET: /RentalUnit?floorId=1
        [HttpGet]
        public async Task<IActionResult> Index(int floorId)
        {
            string? ownerId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrWhiteSpace(ownerId))
                return Unauthorized();

            var floor = await _floorFacade
                .GetMineByIdAsync(floorId, ownerId);

            if (floor == null)
                return NotFound();

            var building = await _buildingFacade
                .GetMineByIdAsync(floor.BuildingId, ownerId);

            if (building == null)
                return NotFound();

            ViewBag.FloorId = floor.Id;
            ViewBag.FloorNumber = floor.FloorNumber;
            ViewBag.FloorLabel = floor.Label;
            ViewBag.BuildingId = building.Id;
            ViewBag.BuildingName = building.Name;
            ViewBag.IsArchived = building.IsArchived;

            var units = await _unitFacade
                .GetByFloorAsync(floorId, ownerId);

            ViewBag.Listings = await _db.Properties.Where(p => p.OwnerId == ownerId && p.UnitId != null &&
                p.Unit!.FloorId == floorId && p.ListingStatus != ListingStatus.Inactive && p.ListingStatus != ListingStatus.Rented)
                .ToDictionaryAsync(p => p.UnitId!.Value, p => p.Id);
            return View(units);
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Maintenance(int id, bool enable)
        {
            var ownerId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            var unit = await _db.RentalUnits.SingleOrDefaultAsync(u => u.Id == id && u.Floor.Building.OwnerId == ownerId && !u.Floor.Building.IsArchived);
            if (unit == null) return NotFound();
            var required = enable ? UnitOccupancyStatus.Vacant : UnitOccupancyStatus.Maintenance;
            if (unit.OccupancyStatus != required) return Conflict("The unit status has changed.");
            unit.OccupancyStatus = enable ? UnitOccupancyStatus.Maintenance : UnitOccupancyStatus.Vacant;
            await _db.SaveChangesAsync();
            return RedirectToAction(nameof(Index), new { floorId = unit.FloorId });
        }

        // GET: /RentalUnit/Create?floorId=1
        [HttpGet]
        public async Task<IActionResult> Create(int floorId)
        {
            string? ownerId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrWhiteSpace(ownerId))
                return Unauthorized();

            var floor = await _floorFacade
                .GetMineByIdAsync(floorId, ownerId);

            if (floor == null)
                return NotFound();

            var building = await _buildingFacade
                .GetMineByIdAsync(floor.BuildingId, ownerId);

            if (building == null || building.IsArchived)
                return NotFound();

            ViewBag.FloorId = floor.Id;
            ViewBag.FloorLabel = floor.Label;
            ViewBag.BuildingId = building.Id;
            ViewBag.BuildingName = building.Name;

            return View(new RentalUnitFormViewModel());
        }

        // POST: /RentalUnit/Create?floorId=1
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(
            int floorId,
            RentalUnitFormViewModel model)
        {
            string? ownerId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrWhiteSpace(ownerId))
                return Unauthorized();

            var floor = await _floorFacade
                .GetMineByIdAsync(floorId, ownerId);

            if (floor == null)
                return NotFound();

            var building = await _buildingFacade
                .GetMineByIdAsync(floor.BuildingId, ownerId);

            if (building == null || building.IsArchived)
                return NotFound();

            ViewBag.FloorId = floor.Id;
            ViewBag.FloorLabel = floor.Label;
            ViewBag.BuildingId = building.Id;
            ViewBag.BuildingName = building.Name;

            if (!ModelState.IsValid)
                return View(model);

            try
            {
                var input = new RentalUnitInput(
                    model.UnitNumber ?? string.Empty,
                    model.SizeInSqFt,
                    model.StandardMonthlyRent,
                    model.Bedrooms,
                    model.Bathrooms
                );

                await _unitFacade.CreateAsync(floorId, ownerId, input);

                TempData["SuccessMessage"] =
                    "Rental unit created successfully.";

                return RedirectToAction(
                    nameof(Index),
                    new { floorId });
            }
            catch (ArgumentException ex)
            {
                ModelState.AddModelError(
                    string.Empty,
                    ex.Message);

                return View(model);
            }
        }

        // GET: /RentalUnit/Edit/1
        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            string? ownerId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrWhiteSpace(ownerId))
                return Unauthorized();

            var unit = await _unitFacade
                .GetMineByIdAsync(id, ownerId);

            if (unit == null)
                return NotFound();

            var floor = await _floorFacade
                .GetMineByIdAsync(unit.FloorId, ownerId);

            if (floor == null)
                return NotFound();

            var building = await _buildingFacade
                .GetMineByIdAsync(floor.BuildingId, ownerId);

            if (building == null || building.IsArchived)
                return NotFound();

            ViewBag.UnitId = unit.Id;
            ViewBag.FloorId = floor.Id;
            ViewBag.FloorLabel = floor.Label;
            ViewBag.BuildingId = building.Id;
            ViewBag.BuildingName = building.Name;

            var model = new RentalUnitFormViewModel
            {
                UnitNumber = unit.UnitNumber,
                SizeInSqFt = unit.SizeInSqFt,
                StandardMonthlyRent =
                    unit.StandardMonthlyRent,
                Bedrooms = unit.Bedrooms,
                Bathrooms = unit.Bathrooms
            };

            return View(model);
        }

        // POST: /RentalUnit/Edit/1
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(
            int id,
            RentalUnitFormViewModel model)
        {
            string? ownerId = User.FindFirstValue(
                ClaimTypes.NameIdentifier);

            if (string.IsNullOrWhiteSpace(ownerId))
                return Unauthorized();

            var unit = await _unitFacade
                .GetMineByIdAsync(id, ownerId);

            if (unit == null)
                return NotFound();

            var floor = await _floorFacade
                .GetMineByIdAsync(unit.FloorId, ownerId);

            if (floor == null)
                return NotFound();

            var building = await _buildingFacade
                .GetMineByIdAsync(floor.BuildingId, ownerId);

            if (building == null || building.IsArchived)
                return NotFound();

            ViewBag.UnitId = unit.Id;
            ViewBag.FloorId = floor.Id;
            ViewBag.FloorLabel = floor.Label;
            ViewBag.BuildingId = building.Id;
            ViewBag.BuildingName = building.Name;

            if (!ModelState.IsValid)
                return View(model);

            try
            {
                var input = new RentalUnitInput(
                    model.UnitNumber ?? string.Empty,
                    model.SizeInSqFt,
                    model.StandardMonthlyRent,
                    model.Bedrooms,
                    model.Bathrooms
                );

                bool updated = await _unitFacade.UpdateAsync(
                    id,
                    ownerId,
                    input);

                if (!updated)
                    return NotFound();

                TempData["SuccessMessage"] =
                    "Rental unit updated successfully.";

                return RedirectToAction(
                    nameof(Index),
                    new { floorId = floor.Id });
            }
            catch (ArgumentException ex)
            {
                ModelState.AddModelError(
                    string.Empty,
                    ex.Message);

                return View(model);
            }
        }
    }
}
