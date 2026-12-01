using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using DhakaRent.DataAccess.Context;
using DhakaRent.DataAccess.Identity;
using DhakaRent.DataAccess.Repositories;
using DhakaRent.Entities.Enums;
using DhakaRent.Entities.Models;
using DhakaRent.Web.UI.Controllers;
using DhakaRent.Web.UI.Services;
using DhakaRent.Web.UI.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

using var connection = new SqliteConnection("Data Source=:memory:");
connection.Open();
var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
using var db = new ApplicationDbContext(options);
await db.Database.EnsureCreatedAsync();
var roles = new[] { "Tenant", "PropertyOwner", "Admin" };
foreach (var name in roles) db.Roles.Add(new IdentityRole { Id = name, Name = name, NormalizedName = name.ToUpperInvariant() });
foreach (var (id, role) in new[] { ("one", "Tenant"), ("two", "Tenant"), ("owner", "PropertyOwner"), ("admin", "Admin") })
{
    db.Users.Add(new ApplicationUser { Id = id, FullName = id, Email = id + "@example.test" });
    db.UserRoles.Add(new IdentityUserRole<string> { UserId = id, RoleId = role });
}
var unit = new RentalUnit { UnitNumber = "101", Floor = new Floor { Building = new Building { OwnerId = "owner", Name = "Test building" } } };
var listing = new Property { Unit = unit, OwnerId = "owner", Title = "Apartment", Address = "Test address", MonthlyRent = 17500, ListingStatus = ListingStatus.Approved };
db.Add(listing);
await db.SaveChangesAsync();
var today = OwnerSubscription.Today;
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
    ["SslCommerz:Enabled"]="true", ["SslCommerz:Mode"]="Live", ["SslCommerz:PublicBaseUrl"]="https://local.example",
    ["SslCommerz:StoreId"]="fixture", ["SslCommerz:StorePassword"]="fixture", ["RentalBookings:LiveCollectionsEnabled"]="true"
}).Build();
var provider = new FakeGateway();
using var http = new HttpClient(provider);
var gateway = new SslCommerzGateway(http, config);
T As<T>(T controller, string id, string role) where T : Controller
{
    db.ChangeTracker.Clear();
    var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([
        new Claim(ClaimTypes.NameIdentifier,id), new Claim(ClaimTypes.Role,role)],"test")) };
    controller.ControllerContext = new ControllerContext { HttpContext = context };
    controller.TempData = new TempDataDictionary(context, new Messages());
    return controller;
}
BookingsController Booking(string id, string role) => As(new BookingsController(db,gateway,config),id,role);
Task<RentalBooking> Row(int id) => db.Set<RentalBooking>().AsNoTracking().Include(b => b.Unit).SingleAsync(b => b.Id == id);
async Task Apply(string tenant) => await Booking(tenant,"Tenant").Apply(listing.Id,today,2,true);
async Task Decide(int id,string actor,string role,string command) =>
    await Booking(actor,role).Decide(id,command,"fixture verification or reason", command == "verify");
async Task Approve(int id)
{
    await Decide(id,"admin","Admin","verify");
    await Decide(id,"owner","PropertyOwner","approve");
}
void Expect(bool ok,string message) { if (!ok) throw new Exception(message); }
await Apply("one");
await Apply("one");
await Apply("two");
Expect(await db.Set<RentalBooking>().CountAsync() == 2,"Duplicate tenant application.");
await Decide(1,"owner","PropertyOwner","approve");
Expect((await Row(1)).Stage == BookingStage.Applied,"Owner bypassed verification.");
await Decide(2,"admin","Admin","verify");
await Approve(1);
await Decide(2,"owner","PropertyOwner","approve");
Expect((await Row(2)).Stage == BookingStage.Reviewed && (await Row(1)).Unit.OccupancyStatus == UnitOccupancyStatus.Reserved,"Multiple winners.");
Expect(await Booking("two","Tenant").Details(1) is NotFoundResult,"Other tenant accessed booking.");
try { await new RentalOperations(db).StartAsync("owner",unit.Id,"two",today,1000,0,1); throw new Exception("Manual lease replaced hold."); }
catch (ArgumentException) { }
async Task Pay(int id,string who)
{
    var action = await Booking(who,"Tenant").Pay(id,"01700000000","Test road","Dhaka");
    Expect(action is RedirectResult,"Checkout failed.");
}
await Pay(1,"one");
var original = await Row(1);
provider.Reference = original.Reference;
provider.Amount = "199";
await Booking("","").Notify(original.Reference,"receipt");
Expect((await Row(1)).PaidUtc == null,"Wrong amount accepted.");
provider.Amount = "1000.00";
await Decide(1,"one","Tenant","cancel");
await Decide(2,"owner","PropertyOwner","approve");
await Booking("","").Notify(original.Reference,"receipt");
Expect((await Row(1)).Stage == BookingStage.RefundDue && (await Row(2)).HoldsUnit &&
    (await Row(2)).Unit.OccupancyStatus == UnitOccupancyStatus.Reserved,"Late payment took another tenant's reservation.");
await Booking("admin","Admin").Settle(1,"Refund123");
Expect((await Row(1)).Stage == BookingStage.Refunded,"Refund missing.");
await Pay(2,"two");
var second = await Row(2);
provider.Reference = second.Reference;
await Booking("","").Notify(second.Reference,"receipt");
await Booking("","").Notify(second.Reference,"receipt");
await Booking("admin","Admin").AuthorizePayout(2);
Expect((await Row(2)).Stage == BookingStage.AdvanceVerified,"Advance released before keys.");
await Decide(2,"owner","PropertyOwner","keys");
await Decide(2,"two","Tenant","keys");
await Booking("admin","Admin").AuthorizePayout(2);
await Booking("admin","Admin").AuthorizePayout(2);
await Booking("admin","Admin").Settle(2,"payout123");
var lease = await db.Leases.AsNoTracking().SingleAsync();
Expect(lease.TenantId=="two" && lease.Deposit==1000 && lease.MonthlyRent==17500 && (await Row(2)).Stage==BookingStage.Completed,"Lease or settlement mismatch.");
var admin = As(new AccountReviewController(db),"admin","Admin");
var directory = (List<AccountReviewRow>)((ViewResult)await admin.Index("owner")).Model!;
Expect(directory.Count==1 && directory[0].Bookings==2,"Directory did not filter.");
await admin.Moderate("owner",true,"Verified report.");
Expect((await db.Users.AsNoTracking().SingleAsync(u=>u.Id=="owner")).IsSuspended && (await db.Properties.AsNoTracking().SingleAsync()).ListingStatus==ListingStatus.Suspended,"Ban ineffective.");
await admin.Moderate("owner",false,"Identity reviewed.");
Expect(await db.Set<AccountModeration>().CountAsync()==2, "Moderation audit missing.");
Expect(await admin.Moderate("admin",true,"test") is NotFoundResult,"Admin moderation bypass.");
// A second unit runs the demo and timeout paths without changing the live lease.
unit = new RentalUnit { UnitNumber = "102", FloorId = (await db.Floors.AsNoTracking().SingleAsync()).Id };
listing = new Property { Unit = unit, OwnerId = "owner", Title = "Second apartment", Address = "Test road",
    MonthlyRent = 15000, ListingStatus = ListingStatus.Approved };
db.Add(listing);
await db.SaveChangesAsync();
await Apply("one");
await Approve(3);
var expired = await db.Set<RentalBooking>().SingleAsync(b => b.Id == 3);
expired.ExpiresUtc = DateTime.UtcNow.AddMinutes(-1);
await db.SaveChangesAsync();
await BookingWorkflow.ExpireAsync(db, DateTime.UtcNow, default);
Expect((await Row(3)).Stage == BookingStage.Expired && (await Row(3)).Unit.OccupancyStatus == UnitOccupancyStatus.Vacant,
    "Unpaid hold did not reopen the unit.");
await Apply("one");
await Approve(4);
config["RentalBookings:LiveCollectionsEnabled"] = "false";
Expect(await Booking("one","Tenant").Pay(4,"01700000000","Test","Dhaka") is RedirectToActionResult &&
    (await Row(4)).Sandbox == null, "Unapproved live checkout opened.");
config["SslCommerz:Mode"] = "Sandbox";
gateway = new SslCommerzGateway(http,config);
await Pay(4,"one");
provider.Reference = (await Row(4)).Reference;
await Booking("","").Notify(provider.Reference,"receipt");
await Decide(4,"one","Tenant","keys");
await Decide(4,"owner","PropertyOwner","keys");
await Booking("admin","Admin").AuthorizePayout(4);
await Booking("admin","Admin").Settle(4,"demo");
Expect((await Row(4)).Stage == BookingStage.Completed && (await Row(4)).Unit.OccupancyStatus == UnitOccupancyStatus.Vacant &&
    await db.Leases.CountAsync() == 1, "Sandbox affected the tenancy ledger.");
await Apply("two");
await Approve(5);
await Pay(5,"two");
provider.Reference = (await Row(5)).Reference;
provider.Risk = "1";
await Booking("","").Notify(provider.Reference,"receipt");
Expect((await Row(5)).Stage == BookingStage.Disputed, "Gateway risk allowed handover.");
await Decide(5,"admin","Admin","refund");
await Booking("admin","Admin").Settle(5,"demo-refund");
Expect((await Row(5)).Stage == BookingStage.Refunded && !(await Row(5)).HoldsUnit, "Dispute refund did not reopen inventory.");
Console.WriteLine("Booking applications, ownership, protected inventory, verified and late payments, handover, settlement, moderation and audit passed.");

sealed class FakeGateway : HttpMessageHandler
{
    public string Reference = "";
    public string Amount = "1000.00";
    public string Risk = "0";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        var uri=request.RequestUri!;
        object payload;
        if (request.Method==HttpMethod.Post)
        {
            var form=QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(token));
            if (form["ipn_url"]!="https://local.example/Bookings/Notify" || !decimal.TryParse(form["total_amount"],out var amount) || amount!=1000)
                throw new Exception("Incorrect gateway charge.");
            payload=new {status="SUCCESS",GatewayPageURL=$"https://{uri.Host}/checkout"};
        }
        else payload=new {status="VALIDATED",tran_id=Reference,val_id="receipt",currency="BDT",amount=Amount,risk_level=Risk};
        return new(HttpStatusCode.OK){Content=JsonContent.Create(payload, options:new System.Text.Json.JsonSerializerOptions())};
    }
}
sealed class Messages : ITempDataProvider
{
    public IDictionary<string,object> LoadTempData(HttpContext context) => new Dictionary<string,object>();
    public void SaveTempData(HttpContext context,IDictionary<string,object> values) { }
}
