
namespace DhakaRent.Web.UI.ViewModels
{
    public class PublicPropertyListItemViewModel
    {
        public decimal? Latitude { get; set; }
        public decimal? Longitude { get; set; }
        public int? CoverId { get; set; }
        public bool CanBookOnline { get; set; }
        public int Id { get; set; }

        public string Title { get; set; } = string.Empty;

        public string Area { get; set; } = string.Empty;

        public string Address { get; set; } = string.Empty;

        public string PropertyType { get; set; } = string.Empty;

        public decimal MonthlyRent { get; set; }

        public decimal SizeInSqFt { get; set; }

        public int Bedrooms { get; set; }

        public int Bathrooms { get; set; }

        public bool IsFurnished { get; set; }


        // Indicates whether the logged-in Tenant
        // has saved this property to their wishlist.
        public bool IsSavedToWishlist { get; set; } = false;

    }
}
