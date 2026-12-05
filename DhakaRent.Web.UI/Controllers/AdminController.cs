
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using DhakaRent.Entities.Enums;
using DhakaRent.DataAccess.Identity;
using DhakaRent.Facade.Interfaces;
using DhakaRent.Web.UI.ViewModels;
using Microsoft.AspNetCore.Identity;
using System.Linq;
namespace DhakaRent.Web.UI.Controllers
{
    [Authorize(Roles = "Admin")]
    public class AdminController : Controller
    {

        [HttpGet]
        public async Task<IActionResult> Dashboard()
        {
            // Step 1: Get all properties from database
            var properties = (await _propertyFacade
                .GetAllPropertiesAsync())
                .ToList();

            // Step 2: Prepare dynamic dashboard data
            var model = new AdminDashboardViewModel
            {
                TotalProperties = properties.Count,

                PendingProperties = properties.Count(
                    p => p.ListingStatus == ListingStatus.Pending),

                ApprovedProperties = properties.Count(
                    p => p.ListingStatus == ListingStatus.Approved),

                RejectedProperties = properties.Count(
                    p => p.ListingStatus == ListingStatus.Rejected),

                // Step 3: Get latest 5 pending properties
                RecentPendingProperties = properties
                    .Where(p => p.ListingStatus == ListingStatus.Pending)
                    .OrderByDescending(p => p.CreatedAt)
                    .ThenByDescending(p => p.Id)
                    .Take(5)
                    .Select(p => new AdminRecentPendingPropertyViewModel
                    {
                        Id = p.Id,
                        Title = p.Title,
                        Area = p.Area,
                        MonthlyRent = p.MonthlyRent,
                        CreatedAt = p.CreatedAt
                    })
                    .ToList()
            };

            // Step 4: Send data to Dashboard View
            return View(model);
        }

        private readonly DhakaRent.DataAccess.Context.ApplicationDbContext _db;
        private readonly IPropertyFacade _propertyFacade;
        private readonly UserManager<ApplicationUser> _userManager;

        public AdminController(
    IPropertyFacade propertyFacade,
    UserManager<ApplicationUser> userManager, DhakaRent.DataAccess.Context.ApplicationDbContext db)
        {
            _db = db;
            _propertyFacade = propertyFacade;
            _userManager = userManager;
        }

        [HttpGet]
        
        public async Task<IActionResult> PendingProperties()
        {
            // Retrieve only pending properties
            var properties = await _propertyFacade
                .GetPropertiesByStatusAsync(ListingStatus.Pending);

            var model = new List<AdminPendingPropertyViewModel>();

            foreach (var property in properties)
            {
                // Retrieve property owner's Identity account
                var owner = await _userManager
                    .FindByIdAsync(property.OwnerId);

                // Convert database entity into ViewModel
                model.Add(new AdminPendingPropertyViewModel
                {
                    Id = property.Id,
                    Title = property.Title,
                    PropertyType = property.PropertyType.ToString(),
                    OwnerName = owner?.FullName ?? "Unknown Owner",
                    Area = property.Area,
                    Address = property.Address,
                    MonthlyRent = property.MonthlyRent,
                    SizeInSqFt = property.SizeInSqFt,
                    Bedrooms = property.Bedrooms,
                    Bathrooms = property.Bathrooms,
                    CreatedAt = property.CreatedAt
                });
            }

            return View(model);
        }
        [HttpGet]
        public async Task<IActionResult> ReviewProperty(int id)
        {
            // Retrieve property using its ID
            var property = await _propertyFacade
                .GetPropertyByIdAsync(id);

            // Check whether property exists
            if (property == null)
            {
                return NotFound();
            }

            // Retrieve property owner's account
            var owner = await _userManager
                .FindByIdAsync(property.OwnerId);

            ViewData["OwnerId"] = property.OwnerId;
            // Map database entity to ViewModel
            var model = new AdminPropertyReviewViewModel
            {
                Gallery = new(property.Latitude, property.Longitude, property.Media),
                Id = property.Id,
                Title = property.Title,
                PropertyType = property.PropertyType.ToString(),
                Description = property.Description,

                Area = property.Area,
                Address = property.Address,

                SizeInSqFt = property.SizeInSqFt,
                Bedrooms = property.Bedrooms,
                Bathrooms = property.Bathrooms,
                IsFurnished = property.IsFurnished,

                MonthlyRent = property.MonthlyRent,
                AvailableFrom = property.AvailableFrom,

                OwnerName = owner?.FullName ?? "Unknown Owner",
                OwnerEmail = owner?.Email ?? "Not Available",

                ListingStatus = property.ListingStatus.ToString(),
                CreatedAt = property.CreatedAt,
                RejectionReason = property.RejectionReason
            };

            return View(model);
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApproveProperty(int id)
        {
            _db.AuditEvents.Add(new() { ActorId = _userManager.GetUserId(User)!, Action = "Listing approved", Resource = $"Property/{id}" });
            var result = await _propertyFacade.ApprovePropertyAsync(id);

            if (!result)
            {
                TempData["ErrorMessage"] =
                    "Unable to approve this property. It may no longer be pending.";
            }
            else
            {
                TempData["SuccessMessage"] =
                    "Property approved successfully.";
            }

            return RedirectToAction(nameof(PendingProperties));
        }
        [HttpGet]
        public async Task<IActionResult> RejectProperty(int id)
        {
            var property = await _propertyFacade.GetPropertyByIdAsync(id);

            if (property == null ||
                property.ListingStatus != ListingStatus.Pending)
            {
                return NotFound();
            }

            var model = new RejectPropertyViewModel
            {
                PropertyId = property.Id
            };

            return View(model);
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RejectProperty(
    RejectPropertyViewModel model)
        {
            if (!ModelState.IsValid)
            {
                return View(model);
            }

            _db.AuditEvents.Add(new() { ActorId = _userManager.GetUserId(User)!, Action = "Listing rejected", Resource = $"Property/{model.PropertyId}" });
            var result = await _propertyFacade.RejectPropertyAsync(
                model.PropertyId,
                model.Reason);

            if (!result)
            {
                TempData["ErrorMessage"] =
                    "Unable to reject this property. It may no longer be pending.";
            }
            else
            {
                TempData["SuccessMessage"] =
                    "Property rejected successfully.";
            }

            return RedirectToAction(nameof(PendingProperties));
        }
    }

}
