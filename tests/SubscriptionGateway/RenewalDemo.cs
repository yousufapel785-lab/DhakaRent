using System.Net;
using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.DataAccess.Identity;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.Controllers;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class RenewalDemo
{
    private const string Address = "http://127.0.0.1:5267";
    private static readonly Dictionary<string, DateOnly> Dates = new()
    {
        ["before"] = new(2026, 12, 28), ["open"] = new(2026, 12, 29), ["next"] = new(2027, 1, 29)
    };

    public static async Task RunAsync()
    {
        var ui = typeof(SubscriptionsController).Assembly;
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "DhakaRent.Web.UI", "wwwroot")))
            root = root.Parent;
        if (root == null) throw new DirectoryNotFoundException("Run the demo from a DhakaRent source checkout.");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = ui.GetName().Name, WebRootPath = Path.Combine(root.FullName, "DhakaRent.Web.UI", "wwwroot")
        });
        builder.Configuration.Sources.Clear();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 5267));
        const string database = "Data Source=renewal-demo;Mode=Memory;Cache=Shared;Pooling=False";
        await using var keepAlive = new SqliteConnection(database);
        await keepAlive.OpenAsync();
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseSqlite(database));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<TimeProvider>(services =>
        {
            var day = services.GetRequiredService<IHttpContextAccessor>().HttpContext?.Request.Cookies["demo-day"];
            return new BillingClock { Now = new DateTimeOffset(Dates.GetValueOrDefault(day ?? "", Dates["before"])
                .ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(6)) };
        });
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SslCommerz:Enabled"] = "true", ["SslCommerz:Mode"] = "Sandbox", ["SslCommerz:StoreId"] = "demo",
            ["SslCommerz:StorePassword"] = "demo", ["SslCommerz:PublicBaseUrl"] = "https://example.test"
        }).Build();
        using var http = new HttpClient(new FixtureProvider());
        builder.Services.AddSingleton(new SslCommerzGateway(http, settings));
        builder.Services.AddAuthentication();
        builder.Services.AddAuthorization();
        builder.Services.AddControllersWithViews(options => options.Filters.Add<LocalCheckout>());

        await using var app = builder.Build();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.Users.Add(new ApplicationUser { Id = "demo-owner", Email = "owner@example.test", FullName = "Demo owner" });
            var plan = await db.AccountingPlanForAsync("demo-owner");
            plan.Extend(new DateOnly(2026, 11, 7));
            plan.TrialThrough = plan.AccessThrough;
            await db.SaveChangesAsync();
        }
        app.Use(async (context, next) =>
        {
            if (context.Request.Host.Host != "127.0.0.1")
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            await next();
        });
        app.UseStaticFiles();
        app.UseRouting();
        app.Use(async (context, next) =>
        {
            var action = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
            if (action != null && (action.ControllerName, action.ActionName) is not
                (("Subscriptions", "Index") or ("SslPayment", "Start" or "Check")))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            context.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, "demo-owner"), new Claim(ClaimTypes.Name, "Demo owner"),
                new Claim(ClaimTypes.Role, "PropertyOwner")], "Local demo"));
            await next();
        });
        app.UseAuthorization();
        app.MapGet("/", () => Results.Redirect("/demo/before"));
        app.MapGet("/demo/{step}", (HttpContext context, string step) =>
        {
            if (!Dates.TryGetValue(step, out var date)) return Results.NotFound();
            context.Response.Cookies.Append("demo-day", step, new CookieOptions { HttpOnly = true, Path = "/", SameSite = SameSiteMode.Strict });
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.ContentSecurityPolicy = "frame-src 'self'";
            return Results.Content($$"""
                <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Accounting plan demonstration</title>
                <style>body{margin:0;display:flex;flex-direction:column;height:100dvh;font:16px system-ui;color:#173730}
                header{padding:12px 20px;background:#eff8f4} nav{display:flex;gap:18px;flex-wrap:wrap} a{color:#075843}
                iframe{flex:1;border:0;width:100%}</style>
                <header><strong>Local payment simulation · Dhaka date {{date:dd MMM yyyy}}</strong>
                <span>Use sample billing details. After checkout select <b>Check payment status</b> in Payment history.</span>
                <nav aria-label="Choose demo date"><a href="/demo/before">28 Dec · before renewal</a>
                <a href="/demo/open">29 Dec · January renewal</a><a href="/demo/next">29 Jan · February renewal</a></nav></header>
                <iframe src="/Subscriptions" title="Owner accounting plan"></iframe></html>
                """, "text/html; charset=utf-8");
        });
        app.MapControllerRoute("plan", "Subscriptions/{action:regex(^(Index)$)=Index}", new { controller = "Subscriptions" });
        app.MapControllerRoute("payment", "SslPayment/{action:regex(^(Start|Check)$)}", new { controller = "SslPayment" });
        Console.WriteLine($"Open {Address} in your browser. Ctrl+C ends the demo and discards its data.");
        await app.RunAsync();
    }

    // The real Start action saves its checkout first. Keep the browser local and let the
    // owner explicitly verify the fixture's response using the production Check action.
    private sealed class LocalCheckout : IResultFilter
    {
        public void OnResultExecuting(ResultExecutingContext context)
        {
            if (context.Result is RedirectResult { Url: "https://sandbox.sslcommerz.com/checkout" })
                context.Result = new RedirectResult("/Subscriptions");
        }
        public void OnResultExecuted(ResultExecutedContext context) { }
    }
}
