using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.DataAccess.Identity;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.Controllers;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

using var connection = new SqliteConnection("Data Source=:memory:");
connection.Open();
var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
using var db = new ApplicationDbContext(options);
await db.Database.EnsureCreatedAsync();
db.Users.Add(new ApplicationUser { Id = "owner", FullName = "Test owner", Email = "owner@example.test" });
await db.SaveChangesAsync();
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
{
    ["SslCommerz:Enabled"] = "true", ["SslCommerz:PublicBaseUrl"] = "https://example.test",
    ["SslCommerz:StoreId"] = "test", ["SslCommerz:StorePassword"] = "local-fixture"
}).Build();
var handler = new FixtureProvider();
using var http = new HttpClient(handler);
var gateway = new SslCommerzGateway(http, config);
SslPaymentController TestController() => new(db, gateway)
{
    ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "owner")], "test"))
    }}
};
var controller = TestController();
void Expect(bool ok, string detail) { if (!ok) throw new Exception(detail); }
async Task<AccountingPayment> Start()
{
    var key = Guid.NewGuid();
    var count = handler.Sessions;
    for (var i = 0; i < 2; i++)
        Expect(await controller.Start(key, "01700000000", "Test address", "Dhaka") is RedirectResult, "Hosted redirect missing.");
    Expect(handler.Sessions == count + 1, "Duplicate checkout submission opened multiple provider sessions.");
    return await db.Set<AccountingPayment>().OrderByDescending(p => p.Id).FirstAsync();
}
Expect(gateway.Enabled && gateway.Sandbox, "Sandbox must be the default.");
Expect(!gateway.IsHostedUrl("https://example.test/checkout"), "Unexpected redirect host accepted.");
var sandbox = await Start();
Expect(await controller.Notify(sandbox.TransactionId, "receipt") is OkResult, "Sandbox confirmation failed.");
Expect(sandbox.Status == PaymentReview.SandboxVerified && !await db.Set<OwnerSubscription>().AnyAsync(), "Test payment granted access.");
config["SslCommerz:Mode"] = "Live"; // Still uses the local HTTP fixture.
gateway = new SslCommerzGateway(http, config);
controller = TestController();
var live = await Start();
foreach (var invalid in new[] { "amount", "currency", "originalCurrency", "reference", "validationId", "status" })
{
    handler.Scenario = invalid;
    Expect(await controller.Notify(live.TransactionId, "receipt") is StatusCodeResult { StatusCode: 503 }, invalid);
    Expect(!await db.Set<OwnerSubscription>().AnyAsync(), "Unconfirmed payment granted access.");
}
handler.Scenario = "risk";
await controller.Notify(live.TransactionId, "receipt");
Expect(live.Status == PaymentReview.OnHold && !await db.Set<OwnerSubscription>().AnyAsync(), "Risk hold missing.");
handler.Scenario = "ok";
await controller.Check(live.Id);
await controller.Return(live.TransactionId, "receipt");
await controller.Notify(live.TransactionId, "receipt");
var plan = await db.Set<OwnerSubscription>().SingleAsync();
Expect(live.Status == PaymentReview.Approved && plan.AccessThrough == OwnerSubscription.Today.AddDays(29), "Incorrect or duplicate credit.");
var unpaid = await Start();
handler.Scenario = "cancelled";
await controller.Return(unpaid.TransactionId, null);
Expect(unpaid.Status == PaymentReview.Closed && plan.AccessThrough == live.PeriodEnd, "Cancelled checkout credited.");
Console.WriteLine("Hosted checkout, validation, reconciliation, sandbox isolation, risk holds, cancellation and replay checks passed.");

sealed class FixtureProvider : HttpMessageHandler
{
    public string Scenario { get; set; } = "ok";
    public int Sessions { get; private set; }
    private string reference = "";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri!;
        object payload;
        if (uri.AbsolutePath == "/gwprocess/v4/api.php")
        {
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(token));
            if (form["total_amount"] != "199" || form["currency"] != "BDT" || form["ipn_url"] != "https://example.test/SslPayment/Notify")
                throw new Exception("Incorrect checkout fields.");
            reference = form["tran_id"].ToString();
            Sessions++;
            payload = new { status = "SUCCESS", GatewayPageURL = $"https://{uri.Host}/checkout" };
        }
        else if (uri.AbsolutePath.EndsWith("merchantTransIDvalidationAPI.php"))
            payload = new { element = new[] { new { tran_id = reference, val_id = "receipt", status = Scenario == "cancelled" ? "CANCELLED" : "VALID" } } };
        else if (uri.AbsolutePath.EndsWith("validationserverAPI.php"))
            payload = new { status = Scenario == "status" ? "INVALID" : "VALIDATED", tran_id = Scenario == "reference" ? "other" : reference,
                currency = Scenario == "currency" ? "USD" : "BDT", currency_type = Scenario == "originalCurrency" ? "USD" : "BDT", amount = Scenario == "amount" ? "1.00" : "199.00",
                val_id = Scenario == "validationId" ? "other" : "receipt", risk_level = Scenario == "risk" ? "1" : "0" };
        else throw new Exception("Unexpected provider endpoint.");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(payload, options: new System.Text.Json.JsonSerializerOptions()) };
    }
}
