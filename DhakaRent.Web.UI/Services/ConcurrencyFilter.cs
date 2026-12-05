using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.Web.UI.Services;

public class ConcurrencyFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        var isBookingDecision = context.RouteData.Values["controller"] as string is "Applications" or "Bookings" or "AccountReview" or "RentalDesk";
        var conflict = context.Exception.GetBaseException() is SqlException { Number: 1205 or 2601 or 2627 };
        if (context.Exception is DbUpdateConcurrencyException || (isBookingDecision && conflict))
        {
            context.Result = new ConflictObjectResult("This record changed while you were editing it. Reload the page and check its current values.");
            context.ExceptionHandled = true;
        }
    }
}
