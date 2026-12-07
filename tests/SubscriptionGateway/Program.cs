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
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using DhakaRent.Web.UI.ViewModels;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

if (args.SequenceEqual(["--demo"]))
{
    await RenewalDemo.RunAsync();
    return;
}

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
var clock = new BillingClock();
DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().AddHours(6).DateTime);
DateOnly Target() => new DateOnly(Today().Year, Today().Month, 1).AddMonths(1);
SslPaymentController TestController() => new(db, gateway, clock)
{
    TempData = new TempDataDictionary(new DefaultHttpContext(), new TestMessages()),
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
        Expect(await controller.Start(key, "01700000000", "Test address", "Dhaka", Target()) is RedirectResult, "Hosted redirect missing.");
    Expect(handler.Sessions == count + 1, "Duplicate checkout submission opened multiple provider sessions.");
    return await db.Set<AccountingPayment>().OrderByDescending(p => p.Id).FirstAsync();
}
Expect(gateway.Enabled && gateway.Sandbox, "Sandbox must be the default.");
Expect(!gateway.IsHostedUrl("https://example.test/checkout"), "Unexpected redirect host accepted.");
async Task<bool> Blocked(DateOnly? month = null) =>
    await controller.Start(Guid.NewGuid(),"01700000000","Test address","Dhaka",month ?? Target()) is RedirectToActionResult;
clock.Now = new DateTimeOffset(2025,12,28,17,59,59,TimeSpan.Zero);
Expect(await Blocked(), "Opened before Dhaka midnight on December 29.");
clock.Now = clock.Now.AddSeconds(1);
Expect(await Blocked(new DateOnly(2025,12,1)), "Stale month submitted.");
var sandbox = await Start();
Expect(await Blocked(), "A second open checkout was allowed.");
Expect(await controller.Notify(sandbox.TransactionId, "receipt") is OkResult, "Sandbox confirmation failed.");
Expect(sandbox.Status == PaymentReview.SandboxVerified && !await db.Set<OwnerSubscription>().AnyAsync(), "Test payment granted access.");
config["SslCommerz:Mode"] = "Live"; // Still uses the local HTTP fixture.
gateway = new SslCommerzGateway(http, config);
controller = TestController();
Expect(await Blocked(), "Sandbox and live both opened a renewal for the same owner and month.");
clock.Now = new DateTimeOffset(2026,1,29,0,0,0,TimeSpan.Zero);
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
clock.Now = new DateTimeOffset(2026,2,1,0,0,0,TimeSpan.Zero);
await controller.Check(live.Id);
Expect(controller.TempData["SuccessMessage"] is string checkedText && checkedText.Contains(live.TransactionId) &&
    checkedText.Contains("Confirmed"), "Owner must see the checked reference and verification result.");
await controller.Return(live.TransactionId, "receipt");
await controller.Notify(live.TransactionId, "receipt");
var plan = await db.Set<OwnerSubscription>().SingleAsync();
Expect(live.Status == PaymentReview.Approved && plan.AccessFrom == new DateOnly(2026,2,1) && plan.AccessThrough == new DateOnly(2026,2,28), "Incorrect or duplicate credit.");
clock.Now = new DateTimeOffset(2026,2,25,17,59,59,TimeSpan.Zero);
Expect(await Blocked(), "Renewal opened four days before February ended.");
clock.Now = clock.Now.AddSeconds(1);
var unpaid = await Start();
handler.Scenario = "offline";
await controller.Check(unpaid.Id);
Expect(controller.TempData["PlanError"] is string outage && outage.Contains(unpaid.TransactionId) &&
    outage.Contains("Could not reach") && unpaid.Status == PaymentReview.Checkout, "Missing gateway outage feedback.");
handler.Scenario = "cancelled";
await controller.Return(unpaid.TransactionId, null);
Expect(unpaid.Status == PaymentReview.Closed && plan.AccessThrough == live.PeriodEnd, "Cancelled checkout credited.");
var renewed = await Start();
handler.Scenario = "ok";
await controller.Check(renewed.Id);
Expect(renewed.PeriodStart == live.PeriodEnd!.Value.AddDays(1) && renewed.PeriodEnd == plan.AccessThrough &&
    plan.AccessThrough == new DateOnly(2026,3,31), "A renewal must cover the target calendar month once.");
Expect(await Blocked(), "Another renewal opened after verification.");
var febStart = new DateTime(2026, 1, 31, 18, 0, 0, DateTimeKind.Utc);
db.Users.Add(new ApplicationUser { Id = "other", FullName = "Another owner", Email = "another@example.test", NormalizedEmail = "ANOTHER@EXAMPLE.TEST" });
live.ReviewedUtc = febStart;
sandbox.ReviewedUtc = febStart.AddDays(1);
renewed.ReviewedUtc = febStart.AddSeconds(-1);
unpaid.ReviewedUtc = febStart.AddMonths(1);
db.Add(new SubscriptionMonth { OwnerId = "owner", Month = new DateOnly(2026, 1, 1), Plan = "Legacy", Fee = 99,
    Reference = "ARCH-2", ConfirmedUtc = febStart.AddMinutes(5) });
db.Add(new AccountingPayment { OwnerId = "other", TransactionId = "other-ref", Status = PaymentReview.Checkout,
    GatewaySandbox = false, SubmittedUtc = febStart });
await db.SaveChangesAsync();
async Task<SubscriptionReport> Report(bool admin, string? search = null)
{
    var claims = new[] { new Claim(ClaimTypes.NameIdentifier, "owner"), new Claim(ClaimTypes.Role, admin ? "Admin" : "PropertyOwner") };
    var action = new SubscriptionsController(db) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
        { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) } } };
    return (SubscriptionReport)((ViewResult)await action.Report("2026-02", "2026-02", search)).Model!;
}
var mine = await Report(false);
Expect(mine.Rows.Count == 3 && mine.Rows.Where(r => r.Confirmed).Sum(r => r.Amount) == OwnerSubscription.Price + 99 &&
    mine.Rows.Single(r => r.Reference == live.TransactionId).PeriodEnd == live.PeriodEnd &&
    mine.Rows.Single(r => r.Reference == "ARCH-2").PeriodEnd == new DateOnly(2026, 1, 31), "Wrong owner, reporting month, coverage or confirmed amount.");
Expect(mine.Rows.Single(r => r.Reference == sandbox.TransactionId).PaidCoverage.Contains("0 paid days") &&
    mine.Rows.Single(r => r.Reference == live.TransactionId).PaidCoverage.Contains("(28 days)") &&
    mine.Owners.Single().Through == renewed.PeriodEnd, "Current plan and per-payment coverage must remain distinct.");
Expect((await Report(true, "another@example.test")).Owners.Single().Name == "Another owner" &&
    OwnerCoverage.Describe(OwnerSubscription.Today, OwnerSubscription.Today, OwnerSubscription.Today).Contains("1 day left"),
    "Owner scope or inclusive last day is incorrect.");
Expect((await Report(true)).Rows.Count == 4 && (await Report(true, "another@example.test")).Rows.Count == 1 &&
    (await Report(false, "another@example.test")).Rows.Count == 0, "Report scope failed.");
// Exercise trial, offline review, retries and lost browser tabs with the same monthly gate.
var manual = new SubscriptionsController(db,clock)
{
    TempData = controller.TempData,
    ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
    { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"manual")],"test")) } }
};
db.Users.Add(new ApplicationUser { Id = "manual", FullName = "Manual owner" });
var recipient = new BillingRecipient { Number = "01700000000", SetBy = "fixture" };
db.Add(recipient);
await db.SaveChangesAsync();
clock.Now = new DateTimeOffset(2027,1,1,0,0,0,TimeSpan.Zero);
await manual.Trial();
await manual.StartManual(recipient.Id,Target());
Expect(!await db.Set<AccountingPayment>().AnyAsync(x=>x.OwnerId=="manual"),"Manual renewal opened early.");
clock.Now = clock.Now.AddDays(28);
await manual.StartManual(recipient.Id,Target());
await manual.StartManual(recipient.Id,Target());
var pending = await db.Set<AccountingPayment>().SingleAsync(p=>p.OwnerId=="manual");
Expect(!(await MonthlyRenewal.ForAsync(db,"manual",Today())).CanPay,"Second channel opened during bKash review.");
await manual.Submit(pending.Id,"MANUAL0001");
await manual.Approve(pending.Id,true);
await manual.Approve(pending.Id,true);
Expect(pending.PeriodStart == new DateOnly(2027,2,1) && pending.PeriodEnd == new DateOnly(2027,2,28) &&
    await db.ActiveRentAccounting(new DateOnly(2027,1,30)).AnyAsync(x=>x.OwnerId=="manual") &&
    !await db.ActiveRentAccounting(new DateOnly(2027,1,31)).AnyAsync(x=>x.OwnerId=="manual") &&
    await db.ActiveRentAccounting(new DateOnly(2027,2,1)).AnyAsync(x=>x.OwnerId=="manual"),
    "Purchase lost the remaining trial or granted an unpaid gap.");
await manual.StartManual(recipient.Id,Target());
Expect(await db.Set<AccountingPayment>().CountAsync(x=>x.OwnerId=="manual")==1,"Second verified manual payment accepted.");
await using (var concurrent = new ApplicationDbContext(options))
{
    concurrent.Add(new AccountingPayment { OwnerId = "manual", TransactionId = "COLLISION", RenewalMonth = Target(), Status = PaymentReview.Checkout });
    try { await concurrent.SaveChangesAsync(); throw new Exception("Concurrent cross-channel renewal escaped the unique index."); }
    catch (DbUpdateException) { }
}
clock.Now = new DateTimeOffset(2028,2,26,18,0,0,TimeSpan.Zero);
Expect((await MonthlyRenewal.ForAsync(db,"manual",Today())).CanPay && Target()==new DateOnly(2028,3,1), "Leap-year renewal dates incorrect.");
await manual.StartManual(recipient.Id, Target());
var march = Target();
var firstAttempt = await db.Set<AccountingPayment>().SingleAsync(p => p.OwnerId == "manual" && p.RenewalMonth == march);
await manual.CancelManual(firstAttempt.Id);
Expect((await MonthlyRenewal.ForAsync(db, "manual", Today())).CanPay, "An unpaid cancellation consumed the month.");
await manual.StartManual(recipient.Id, Target());
var retry = await db.Set<AccountingPayment>().SingleAsync(p => p.OwnerId == "manual" && p.Status == PaymentReview.Checkout);
await manual.Submit(retry.Id, "MANUAL0002");
await manual.Reject(retry.Id, "Check the receipt.");
clock.Now = new DateTimeOffset(2028,3,1,0,0,0,TimeSpan.Zero);
await manual.Submit(retry.Id, "MANUAL0003");
var corrected = await db.Set<AccountingPayment>().SingleAsync(p => p.OwnerId == "manual" && p.Status == PaymentReview.Pending);
await manual.Approve(corrected.Id, true);
Expect(corrected.PeriodEnd == new DateOnly(2028,3,31) && retry.Status == PaymentReview.Rejected,
    "Receipt correction after month-end changed the purchased month or its history.");
var legacy = new AccountingPayment { OwnerId = "manual", TransactionId = "OLD0000001", Status = PaymentReview.Rejected,
    RecipientId = recipient.Id, SubmittedUtc = new DateTime(2025,1,16,0,0,0,DateTimeKind.Utc) };
db.Add(legacy);
await db.SaveChangesAsync();
await manual.Submit(legacy.Id, "OLD0000002");
await manual.Approve(legacy.Id, true);
Expect(legacy.PeriodStart == new DateOnly(2028,4,1) && legacy.PeriodEnd == new DateOnly(2028,4,30),
    "Reviewing a legacy receipt did not preserve its original 30-day extension.");
Console.WriteLine("Hosted checkout, validation, reconciliation, sandbox isolation, risk holds, cancellation, status feedback, month-end renewals, report scope and monthly totals passed.");

sealed class FixtureProvider : HttpMessageHandler
{
    public string Scenario { get; set; } = "ok";
    public int Sessions { get; private set; }
    private string reference = "";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (Scenario == "offline") return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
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


sealed class TestMessages : ITempDataProvider
{
    public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
    public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
}

sealed class BillingClock : TimeProvider
{
    public DateTimeOffset Now { get; set; }
    public override DateTimeOffset GetUtcNow() => Now;
}
