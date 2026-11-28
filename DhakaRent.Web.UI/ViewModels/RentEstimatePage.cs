using System.ComponentModel.DataAnnotations;
using DhakaRent.Web.UI.Services;

namespace DhakaRent.Web.UI.ViewModels;

public class RentEstimateInput
{
    [Required, StringLength(100)] public string? Neighborhood { get; set; }
    [Required, Display(Name = "Floor area (sq ft)")] public decimal? Area { get; set; }
    [Required] public int? Bedrooms { get; set; }
    [Required] public int? Bathrooms { get; set; }
}

public sealed record EstimateListing(int Id, string Title, string Neighborhood, decimal Area,
    int Bedrooms, int Bathrooms, decimal AskingRent);
public sealed record EstimateSnapshot(RentEstimateInput Input, int? ListingId, decimal? AskingRent);
public sealed record RentEstimatePage(RentEstimateInput Input, RentModelInfo Info,
    EstimateListing? Listing, decimal? Estimate = null, decimal? ComparedRent = null);
