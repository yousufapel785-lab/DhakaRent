using System.Net;
using Microsoft.AspNetCore.DataProtection;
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
var protector = new EphemeralDataProtectionProvider();
var gateway = new SslCommerzGateway(http, config, db, protector);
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
// Existing checkouts retain the original two-payment terms after upgrading.
async Task ApplyLegacy(string tenant)
{
    await Booking(tenant,"Tenant").Apply(listing.Id,today,2,true);
    await db.Set<RentalBooking>().Where(b => b.TenantId == tenant && b.UnitId == unit.Id && b.Stage == BookingStage.Applied)
        .ExecuteUpdateAsync(u => u.SetProperty(b => b.QuotedFirstRent,(decimal?)null).SetProperty(b => b.CombinedMoveIn,false).SetProperty(b => b.Advance,1000m));
}
async Task Decide(int id,string actor,string role,string command) =>
    await Booking(actor,role).Decide(id,command,"fixture reason");
async Task Approve(int id)
{
    await Decide(id,"owner","PropertyOwner","approve");
}
void Expect(bool ok,string message) { if (!ok) throw new Exception(message); }
await As(new RentalMerchantController(db,protector,gateway),"owner","PropertyOwner").Save("ownerstore","ownerkey");
await ApplyLegacy("one");
await ApplyLegacy("one");
await ApplyLegacy("two");
Expect(await db.Set<RentalBooking>().CountAsync() == 2,"Duplicate tenant application.");
await Decide(1,"one","Tenant","approve");
Expect((await Row(1)).Stage == BookingStage.Applied,"Tenant approved own application.");
await Approve(1);
await Decide(2,"owner","PropertyOwner","approve");
Expect((await Row(2)).Stage == BookingStage.Applied && (await Row(1)).Unit.OccupancyStatus == UnitOccupancyStatus.Reserved,"Multiple winners.");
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
Expect(await Booking("two","Tenant").Receipt(2,null) is FileContentResult && await Booking("owner","PropertyOwner").Receipt(2,null) is FileContentResult &&
    await Booking("one","Tenant").Receipt(2,null) is NotFoundResult,"Booking receipt permissions.");
await Decide(2,"owner","PropertyOwner","keys");
Expect(!(await Row(2)).OwnerConfirmed,"Handover accepted without agreement payment.");
async Task<TenancyPayment> Collect(int id,string who,int? bill,decimal expected)
{
    provider.Expected = expected;
    Expect(await Booking(who,"Tenant").Collect(id,bill,"01700000000","Test","Dhaka") is RedirectResult,"Collection checkout failed.");
    var payment = await db.Set<TenancyPayment>().AsNoTracking().OrderByDescending(x=>x.Id).FirstAsync();
    provider.Reference = payment.Reference;
    provider.Amount = expected.ToString("F2",System.Globalization.CultureInfo.InvariantCulture);
    await Booking("","").Notify(payment.Reference,"receipt");
    await Booking("","").Notify(payment.Reference,"receipt");
    return payment;
}
await Booking("owner","PropertyOwner").ConfirmLease(2);
Expect((await Row(2)).LeaseId == null,"Unpaid advance produced a lease.");
await Collect(2,"two",null,17500);
Expect(await Booking("one","Tenant").ConfirmLease(2) is NotFoundResult,"Other user signed a lease.");
await Booking("owner","PropertyOwner").ConfirmLease(2);
var signed = (await Row(2)).LeaseId;
await Booking("owner","PropertyOwner").ConfirmLease(2);
Expect(signed != null && await db.Leases.IgnoreQueryFilters().CountAsync() == 1 &&
    !await db.Leases.AnyAsync() && !await db.Invoices.AnyAsync(),"Duplicate signature or early billing.");
await Decide(2,"owner","PropertyOwner","keys");
await Decide(2,"two","Tenant","keys");
var lease = await db.Leases.AsNoTracking().SingleAsync();
Expect(lease.Deposit==17500 && lease.DueDay==10 && lease.LastMonthPrepaid && (await Row(2)).Stage==BookingStage.Completed,"Direct handover failed.");
var ops = new RentalOperations(db);
var firstBill = await db.Invoices.AsNoTracking().Include(i=>i.Charges).Include(i=>i.Payments).SingleAsync();
Expect(firstBill.Balance==16500,"Missing first-month credit.");
await ops.BillAsync("owner",lease.Id,firstBill.Month,100,200,300,400);
var rentPayment = await Collect(2,"two",firstBill.Id,17500);
Expect(await Booking("two","Tenant").Receipt(2,rentPayment.Id) is FileContentResult,"Missing monthly receipt.");
await new RentalOperations(db).EndAsync("owner",lease.Id,today);
var ended = await db.Leases.AsNoTracking().SingleAsync();
Expect(ended.AdvanceRefundDue==17500 && await db.Payments.CountAsync()==2,"Already-paid final rent must be returned; callback replay posted a duplicate.");
provider.Expected=1000;
provider.Amount="1000.00";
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
await ApplyLegacy("one");
await Approve(3);
var expired = await db.Set<RentalBooking>().SingleAsync(b => b.Id == 3);
expired.ExpiresUtc = DateTime.UtcNow.AddMinutes(-1);
await db.SaveChangesAsync();
await BookingWorkflow.ExpireAsync(db, DateTime.UtcNow, default);
Expect((await Row(3)).Stage == BookingStage.Expired && (await Row(3)).Unit.OccupancyStatus == UnitOccupancyStatus.Vacant,
    "Unpaid hold did not reopen the unit.");
await ApplyLegacy("one");
await Approve(4);
config["RentalBookings:LiveCollectionsEnabled"] = "false";
Expect(await Booking("one","Tenant").Pay(4,"01700000000","Test","Dhaka") is RedirectToActionResult &&
    (await Row(4)).Sandbox == null, "Unapproved live checkout opened.");
config["SslCommerz:Mode"] = "Sandbox";
gateway = new SslCommerzGateway(http,config,db,protector);
await Pay(4,"one");
provider.Reference = (await Row(4)).Reference;
await Booking("","").Notify(provider.Reference,"receipt");
await Collect(4,"one",null,15000);
await Booking("owner","PropertyOwner").ConfirmLease(4);
await Decide(4,"one","Tenant","keys");
async Task<List<SandboxLease>> TenantDemos(string actor)
{
    var result = (ViewResult)await As(new TenantController(db), actor, "Tenant").RentalHistory(default);
    return (List<SandboxLease>)result.ViewData["SandboxLeases"]!;
}
async Task<ViewResult> OwnerDesk(string actor) =>
    (ViewResult)await As(new RentalDeskController(ops, new ListingAssets(db), null!, db), actor, "PropertyOwner").Index();

Expect((await TenantDemos("one")).Count == 0, "One key confirmation activated the home.");
await Decide(4,"owner","PropertyOwner","keys");
provider.Expected=1000;
provider.Amount="1000.00";
Expect((await Row(4)).Stage == BookingStage.Completed && (await Row(4)).Unit.OccupancyStatus == UnitOccupancyStatus.Occupied &&
    await db.Leases.CountAsync() == 1, "Sandbox affected the tenancy ledger.");
await Decide(4,"owner","PropertyOwner","keys");
var home = (await TenantDemos("one")).Single();
var ownerHome = ((List<SandboxLease>)(await OwnerDesk("owner")).ViewData["SandboxLeases"]!).Single();
Expect(home == ownerHome && home.BookingId == 4 && home.MoveOut == null && home.Unit == "102",
    "Completed handover missing or duplicated on one side.");
Expect((await TenantDemos("two")).Count == 0 &&
    ((List<SandboxLease>)(await OwnerDesk("other-owner")).ViewData["SandboxLeases"]!).Count == 0,
    "Sandbox history leaked to another account.");
Expect(await Booking("other-owner","PropertyOwner").EndSandboxLease(4,today) is NotFoundResult,
    "Another owner ended the sandbox lease.");
Expect(await db.TenantHasHomeAsync("one",today.AddMonths(1)), "Sandbox tenant could take a second home.");
Expect(await Booking("two","Tenant").Apply(listing.Id,today,1,true) is NotFoundResult,
    "Occupied sandbox inventory remained bookable.");
try { await ops.StartAsync("owner", unit.Id, "two", today, 10000, 0, 10); throw new Exception("Manual lease replaced sandbox occupant."); }
catch (ArgumentException) { }
var demoId = home.LeaseId!.Value;
var demoDesk = As(new RentalDeskController(ops,null!,null!,db),"one","Tenant");
await demoDesk.RequestDeparture(demoId,today);
Expect((await TenantDemos("one")).Single().RequestedMoveOut == today && await db.TenantHasHomeAsync("one",today),
    "Tenant notice ended the lease before key return.");
await Booking("owner","PropertyOwner").EndSandboxLease(4,today.AddDays(1));
Expect((await TenantDemos("one")).Single().MoveOut == null, "Future sandbox move-out accepted.");
await Booking("owner","PropertyOwner").EndSandboxLease(4,today);
Expect((await TenantDemos("one")).Single().MoveOut == today, "Sandbox tenancy missing from past homes.");
Expect(await Booking("owner","PropertyOwner").EndSandboxLease(2,today) is NotFoundResult, "Sandbox move-out modified a live lease.");
await ApplyLegacy("two");
await Approve(5);
await Pay(5,"two");
provider.Reference = (await Row(5)).Reference;
provider.Risk = "1";
await Booking("","").Notify(provider.Reference,"receipt");
Expect((await Row(5)).Stage == BookingStage.Disputed, "Gateway risk allowed handover.");
await Decide(5,"admin","Admin","refund");
await Booking("admin","Admin").Settle(5,"demo-refund");
Expect((await Row(5)).Stage == BookingStage.Refunded && !(await Row(5)).HoldsUnit, "Dispute refund did not reopen inventory.");
var finalLease = new LeaseAgreement { UnitId = unit.Id, TenantId = "one", StartDate = today.AddMonths(-2),
    MonthlyRent = 20000, Deposit = 20000, LastMonthPrepaid = true, DueDay = 10 };
db.Add(finalLease);
await db.SaveChangesAsync();
await ops.BillAsync("owner",finalLease.Id,today,0,0,0,750);
await ops.ApplyFinalRentAsync("owner",finalLease.Id);
Expect(finalLease.EndDate == null && finalLease.FinalRentCreditMonth == new DateOnly(today.Year,today.Month,1),
    "Final rent must be credited before the due date without ending occupancy.");
try { await ops.ApplyFinalRentAsync("owner",finalLease.Id); throw new Exception("Advance was applied twice."); }
catch (ArgumentException) { }
await ops.EndAsync("owner",finalLease.Id,today);
try { await ops.EndAsync("owner",finalLease.Id,today); throw new Exception("Move-out was applied twice."); }
catch (ArgumentException) { }
var finalBill = await db.Invoices.AsNoTracking().Include(i=>i.Charges).Include(i=>i.Payments)
    .SingleAsync(i=>i.LeaseAgreementId == finalLease.Id);
Expect(finalBill.Balance == 750 && finalBill.Charges.Count(c=>c.Amount == -20000) == 1 &&
    finalLease.AdvanceRefundDue == 0, "Final advance must cover rent exactly once and leave utilities payable.");
var printable = (ViewResult)await Booking("owner","PropertyOwner").Receipt(2,rentPayment.Id,true);
Expect(printable.Model is RentalReceipt { Amount: 17500, Owner: "owner", Tenant: "two", Sandbox: false }, "Incorrect printable receipt.");
// The owner can sign before move-in. A refund closes that agreement without charging rent.
config["SslCommerz:Mode"] = "Live";
config["RentalBookings:LiveCollectionsEnabled"] = "true";
gateway = new SslCommerzGateway(http,config,db,protector);
provider.Risk = "0";
await Booking("one","Tenant").Apply(listing.Id,today.AddDays(5),1,true);
await Booking("owner","PropertyOwner").Decide(6,"approve",null,100,200,300,400);
Expect(await Booking("one","Tenant").Pay(6,"01700000000","Test","Dhaka") is RedirectToActionResult,
    "An unreviewed owner collected a new live payment.");
await As(new AccountReviewController(db),"admin","Admin").OwnerReview("owner",true,"Merchant identity checked");
await Booking("owner","PropertyOwner").Decide(6,"approve",null,100,200,300,400);
provider.Expected = 16000 + RentalBooking.ProratedRent(15000,today.AddDays(5));
provider.Amount = provider.Expected.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
await Pay(6,"one");
provider.Reference = (await Row(6)).Reference;
await Booking("","").Notify(provider.Reference,"receipt");
Expect(await Booking("one","Tenant").Collect(6,null,"01700000000","Test","Dhaka") is RedirectToActionResult &&
    !await db.Set<TenancyPayment>().AnyAsync(p => p.RentalBookingId == 6), "Separate advance checkout opened.");
await Booking("owner","PropertyOwner").ConfirmLease(6);
var future = await Row(6);
Expect(future.LeaseId.HasValue && future.Unit.OccupancyStatus == UnitOccupancyStatus.Reserved,"Future lease did not preserve reservation.");
await Decide(6,"one","Tenant","keys");
Expect(!(await Row(6)).TenantConfirmed,"Early key handover accepted.");
await Decide(6,"owner","PropertyOwner","refund");
var cancelledAgreement = await db.Leases.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == future.LeaseId);
Expect(cancelledAgreement.EndDate.HasValue && !await db.Invoices.AnyAsync(i => i.LeaseAgreementId == future.LeaseId) &&
    (await Row(6)).Unit.OccupancyStatus == UnitOccupancyStatus.Vacant,"Refunded agreement kept a hold or charged rent.");
// Two pending homes can be compared, but only one owner can reserve for this tenant.
var secondOwner = new ApplicationUser { Id = "other-owner", FullName = "Other owner", Email = "other@example.test" };
var otherHome = new Property { Title = "Other home", Address = "Other road", MonthlyRent = 8000,
    OwnerId = secondOwner.Id, ListingStatus = ListingStatus.Approved, Unit = new RentalUnit { UnitNumber = "B",
    Floor = new Floor { Building = new Building { OwnerId = secondOwner.Id, Name = "Other building" } } } };
db.AddRange(secondOwner,otherHome);
await db.SaveChangesAsync();
var siblingHome = new Property { Title = "Same owner's second home", Address = "Other road", MonthlyRent = 8000,
    OwnerId = secondOwner.Id, ListingStatus = ListingStatus.Approved,
    Unit = new RentalUnit { UnitNumber = "C", FloorId = otherHome.Unit!.FloorId } };
db.Add(siblingHome);
await db.SaveChangesAsync();
secondOwner.OwnerVerifiedUtc = DateTime.UtcNow;
await db.SaveChangesAsync();
await As(new RentalMerchantController(db,protector,gateway),secondOwner.Id,"PropertyOwner").Save("ownerstore","otherkey");
await Booking("two","Tenant").Apply(otherHome.Id,today,1,true);
await Booking("two","Tenant").Apply(listing.Id,today.AddDays(1),1,true);
await Booking("two","Tenant").Apply(siblingHome.Id,today,1,true);
await Booking(secondOwner.Id,"PropertyOwner").Decide(7,"approve",null,120,230,350,300);
await Booking(secondOwner.Id,"PropertyOwner").Decide(9,"approve",null);
Expect((await Row(9)).Stage == BookingStage.Applied, "One owner reserved two apartments for the same tenant.");
await Approve(8);
Expect((await Row(8)).Stage == BookingStage.Applied, "Two different owners approved the same tenant.");
await Booking("two","Tenant").Apply((await db.Properties.OrderBy(p=>p.Id).FirstAsync()).Id,today,1,true);
Expect(await db.Set<RentalBooking>().CountAsync()==9,"Tenant applied to another home while reserved.");
try { await ops.StartAsync("owner",unit.Id,"two",today,15000,0,10); throw new Exception("Manual lease bypassed tenant reservation."); }
catch (ArgumentException) { }
var firstRent = RentalBooking.ProratedRent(8000,today);
provider.Expected = 9000 + firstRent;
provider.Amount = provider.Expected.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
await Pay(7,"two");
provider.Reference=(await Row(7)).Reference;
await Booking("","").Notify(provider.Reference,"receipt");
await Booking("","").Notify(provider.Reference,"receipt");
await Booking(secondOwner.Id,"PropertyOwner").ConfirmLease(7);
await Booking(secondOwner.Id,"PropertyOwner").ConfirmLease(7);
await Decide(7,secondOwner.Id,"PropertyOwner","keys");
await Decide(7,"two","Tenant","keys");
var combinedLease=(await Row(7)).LeaseId!.Value;
var liveHome = (ViewResult)await As(new TenantController(db), "two", "Tenant").RentalHistory(default);
Expect(((List<TenantRentalStay>)liveHome.Model!).Any(h => h.LeaseId == combinedLease && h.MoveOut == null) &&
    ((List<LeaseAgreement>)(await OwnerDesk(secondOwner.Id)).Model!).Any(l => l.Id == combinedLease),
    "Completed live handover missing from tenant history or owner's desk.");
var prepaid = await db.Invoices.AsNoTracking().Include(i=>i.Charges).Include(i=>i.Payments).SingleAsync(i=>i.LeaseAgreementId==combinedLease);
Expect(prepaid.Balance == 0 && prepaid.UtilitiesPosted && prepaid.Payments.Single().Amount == firstRent + 1000 &&
    prepaid.Charges.Count==5 && (await db.Leases.FindAsync(combinedLease))!.Deposit==8000,
    "Move-in rent, utilities and final-month advance were not allocated exactly once.");
await Approve(8);
Expect((await Row(8)).Stage==BookingStage.Applied,"Active tenant won another apartment.");
Expect(RentalBooking.ProratedRent(31000, new DateOnly(2026,12,28)) == 4000 &&
    RentalBooking.ProratedRent(29000, new DateOnly(2028,2,29)) == 1000 &&
    RentalBooking.ProratedRent(10000, new DateOnly(2026,4,30)) == 333.33m, "Calendar-day proration is incorrect.");
var previous = await db.Leases.SingleAsync(l => l.Id == combinedLease);
previous.AgreedUntil = today;
await db.SaveChangesAsync();
var desk = As(new RentalDeskController(ops,null!,null!,db),"two","Tenant");
await desk.ConfirmDeparture(previous.Id, today);
Expect(await db.TenantHasHomeAsync("two",today) && !await db.TenantHasHomeAsync("two",today.AddDays(1)),
    "Confirmed move-out did not separate the inclusive lease intervals.");
await Approve(8);
Expect((await Row(8)).Stage == BookingStage.AwaitingAdvance, "A tenant could not reserve the next home after departure.");
var apps = As(new ApplicationsController(db),"two","Tenant");
await apps.AskOwner(8,"Could we arrange a visit?");
await apps.AskOwner(8,"Retry");
Expect(await db.PropertyInquiries.CountAsync(i => i.PropertyId == listing.Id && i.TenantId == "two") == 1, "Duplicated booking inquiry.");
Expect(await As(new ApplicationsController(db),"one","Tenant").AskOwner(8,"other tenant") is NotFoundResult, "Unrelated tenant contacted an owner through another booking.");
Expect(await apps.Index() is ViewResult { Model: List<ApplicationHome> homes } && homes.Any(h => h.Id == otherHome.Id && h.ContactId == secondOwner.Id),
    "Application workspace omitted the tenant's home.");
Expect(await apps.Details(otherHome.Id,secondOwner.Id) is ViewResult { Model: List<ApplicationActivity> events } && events.Any(e => e.Id == 7 && e.Kind == ActivityKind.Booking),
    "Application workspace lost the booking.");
Expect(await As(new ApplicationsController(db),"one","Tenant").Details(otherHome.Id,secondOwner.Id) is NotFoundResult,
    "Unrelated tenant saw another tenant's activity.");
var feed = new NotificationFeed(db);
var otherFeed = await feed.GetAsync(Booking("one","Tenant").User,1,100,default);
Expect(!otherFeed.Items.Any(n => (n.Kind == "booking" || n.Kind == "collection") && n.Target == 2),
    "Another tenant's booking leaked into notifications.");
var adminFeed = await feed.GetAsync(Booking("admin","Admin").User,1,100,default);
Expect(!adminFeed.Items.Any(n => n.Kind is "booking" or "collection" or "message"), "Private activity leaked into admin notifications.");
// New monthly terms include a single late charge only on outstanding base rent.
var period = new DateOnly(today.Year,today.Month,1).AddMonths(1);
var nextDue = period.AddDays(9);
// Fixture #7 already has a confirmed departure; extend only this isolated test fixture.
await db.OccupancyLeases.Where(l => l.Id == combinedLease).ExecuteUpdateAsync(u => u
    .SetProperty(l => l.ConfirmedMoveOut,(DateOnly?)null).SetProperty(l => l.NextRentInvoiceMonth,period));
db.ChangeTracker.Clear();
await RecurringRent.IssueAsync(db, period, default, leaseId: combinedLease);
var nextBill = await db.Invoices.Include(i => i.Charges).Include(i => i.Payments)
    .SingleAsync(i => i.LeaseAgreementId == combinedLease && i.Month == period);
Expect(nextBill.DueDate == nextDue && nextBill.Balance == 9000, "Next month omitted the agreed utilities or billed the advance twice.");
nextBill.Payments.Add(new ManualPayment { Amount = 3000, ConfirmedBy = "fixture", Reference = "partial" });
await db.SaveChangesAsync();
await RentLateFees.AssessAsync(db,nextDue,default,invoice:nextBill.Id);
Expect(!nextBill.Charges.Any(c => c.Description == RentLateFees.Description),"Fee charged on the due date.");
var pending = new TenancyPayment { RentalBookingId = 7, RentInvoiceId = nextBill.Id, Amount = 6000 };
db.Add(pending);
await db.SaveChangesAsync();
await RentLateFees.AssessAsync(db,nextDue.AddDays(1),default,invoice:nextBill.Id);
Expect(!nextBill.Charges.Any(c => c.Description == RentLateFees.Description),"Existing checkout changed amount.");
pending.Status = TenancyPaymentStatus.Closed;
await db.SaveChangesAsync();
await RentLateFees.AssessAsync(db,nextDue.AddDays(1),default,invoice:nextBill.Id);
await RentLateFees.AssessAsync(db,nextDue.AddDays(4),default,invoice:nextBill.Id);
Expect(nextBill.Charges.Single(c => c.Description == RentLateFees.Description).Amount == 50 && nextBill.Balance == 6050,
    "Repeated assessment or utilities increased the fee on 5,000 of remaining rent.");
var largeBill = new RentInvoice { LeaseAgreementId = combinedLease, Month = period.AddMonths(1),
    DueDate = nextDue.AddMonths(1), Charges = [new() { Description = "Rent", Amount = 60000 }] };
db.Add(largeBill);
await db.SaveChangesAsync();
await RentLateFees.AssessAsync(db,largeBill.DueDate.AddDays(1),default,invoice:largeBill.Id);
Expect(largeBill.Balance == 60300,"Late fee exceeded the per-invoice cap.");

// Earlier versions kept completed test handovers for a single unit without assigning a lease.
var oldUnit = new RentalUnit { UnitNumber = "legacy", FloorId = unit.FloorId };
db.Add(oldUnit);
var oldOccupants = new[] { "past-demo-1", "past-demo-2" };
foreach (var user in oldOccupants) db.Users.Add(new ApplicationUser { Id = user, FullName = user });
await db.SaveChangesAsync();
var old = oldOccupants.Select(t => new RentalBooking { OwnerId = "owner", TenantId = t, UnitId = oldUnit.Id,
    PropertyId = listing.Id, MoveIn = today.AddMonths(-2), MonthlyRent = 10000, Advance = 20000,
    DirectTerms = true, CombinedMoveIn = true, Sandbox = true, PaidUtc = DateTime.UtcNow, Stage = BookingStage.Completed,
    TenantConfirmed = true, OwnerConfirmed = true, LeaseConfirmedUtc = DateTime.UtcNow }).ToArray();
db.AddRange(old);
await db.SaveChangesAsync();
Expect((await TenantDemos(oldOccupants[0])).Single().NeedsReview, "Ambiguous historical occupancy presented as active.");
Expect(await Booking(secondOwner.Id,"PropertyOwner").ReviewOccupancy(old[0].Id,"keep") is NotFoundResult,
    "Wrong owner resolved a disputed unit.");
await Booking("owner","PropertyOwner").ReviewOccupancy(old[1].Id,"keep");
Expect((await TenantDemos(oldOccupants[0])).Single().Archived && (await TenantDemos(oldOccupants[1])).Single().LeaseId.HasValue &&
    await db.OccupancyLeases.CountAsync(l => l.UnitId == oldUnit.Id && l.EndDate == null) == 1,
    "Reconciliation did not preserve both receipts and select exactly one occupant.");
var resolved = await Row(old[1].Id);
await RecurringRent.IssueAsync(db,today,default,leaseId:resolved.LeaseId);
await RentLateFees.AssessAsync(db,today.AddMonths(1),default,oldOccupants[1]);
Expect(!await db.OccupancyInvoices.AnyAsync(i => i.LeaseAgreementId == resolved.LeaseId &&
    i.Charges.Any(c => c.Description == RentLateFees.Description)), "Legacy lease was penalized without agreement.");
Expect(!await db.Invoices.AnyAsync(i => i.LeaseAgreementId == resolved.LeaseId),"Test invoices leaked into real income.");
// Phase 2: initial offline lease terms, deposit evidence and participant-only printing.
var manualUnit = new RentalUnit { UnitNumber = "phase2-offline", FloorId = unit.FloorId };
db.Add(manualUnit);
db.Users.Add(new ApplicationUser { Id = "phase2-tenant", FullName = "Phase 2 tenant" });
db.UserRoles.Add(new IdentityUserRole<string> { UserId = "phase2-tenant", RoleId = "Tenant" });
await db.SaveChangesAsync();
var invalidDetails = new OfflineLeaseDetails(today.AddMonths(1), null, 12000, "Cash", "R-invalid", today);
try { await ops.StartAsync("owner", manualUnit.Id, "phase2-tenant", today, 10000, 10000, 5, invalidDetails); throw new Exception("Excess deposit accepted."); }
catch (ArgumentException) { }
Expect(!await db.OccupancyLeases.AnyAsync(l => l.UnitId == manualUnit.Id), "Invalid deposit created a lease.");
var missingReference = invalidDetails with { DepositReceived = 5000, PaymentReference = null };
try { await ops.StartAsync("owner", manualUnit.Id, "phase2-tenant", today, 10000, 10000, 5, missingReference); throw new Exception("Missing receipt accepted."); }
catch (ArgumentException) { }
var futureReceipt = missingReference with { PaymentReference = "R-future", ReceivedOn = today.AddDays(1) };
try { await ops.StartAsync("owner", manualUnit.Id, "phase2-tenant", today, 10000, 10000, 5, futureReceipt); throw new Exception("Future receipt accepted."); }
catch (ArgumentException) { }
var badEnd = invalidDetails with { AgreedUntil = today.AddDays(-1), DepositReceived = null, PaymentMethod = null, PaymentReference = null, ReceivedOn = null };
try { await ops.StartAsync("owner", manualUnit.Id, "phase2-tenant", today, 10000, 10000, 5, badEnd); throw new Exception("Invalid agreed end accepted."); }
catch (ArgumentException) { }
var details = new OfflineLeaseDetails(today.AddMonths(1), "Return keys", 5000, "Cash", "R-5000", today);
await ops.StartAsync("owner", manualUnit.Id, "phase2-tenant", today, 10000, 10000, 5, details);
db.ChangeTracker.Clear();
var manual = await db.Leases.AsNoTracking().Include(l => l.Unit).SingleAsync(l => l.UnitId == manualUnit.Id);
Expect(manual.Deposit == 10000 && manual.OfflineDepositReceived == 5000 && manual.OfflineDepositMethod == "Cash" &&
    manual.OfflineDepositReference == "R-5000" && manual.OfflineDepositReceivedOn == today && manual.OfflineDepositRecordedUtc.HasValue &&
    manual.AgreedUntil == today.AddMonths(1) && manual.DepositObligations == "Return keys" && manual.Unit.OccupancyStatus == UnitOccupancyStatus.Occupied,
    "Initial lease terms or deposit evidence not persisted.");
Expect(!await db.Invoices.AnyAsync(i => i.LeaseAgreementId == manual.Id), "Deposit was incorrectly booked as monthly rent.");
Expect(await db.AuditEvents.AnyAsync(a => a.Resource == $"Lease/{manual.Id}" && a.ActorId == "owner" && a.Action == "Initial offline deposit recorded"), "Deposit audit missing.");
RentalDeskController Phase2Desk(string actor, string role) => As(new RentalDeskController(ops,null!,null!,db),actor,role);
Expect(await Phase2Desk("owner","PropertyOwner").Agreement(manual.Id) is ViewResult { Model: LeaseAgreementRecord }, "Owner cannot view lease record.");
Expect(await Phase2Desk("phase2-tenant","Tenant").Agreement(manual.Id) is ViewResult { Model: LeaseAgreementRecord }, "Tenant cannot view lease record.");
Expect(await Phase2Desk("two","Tenant").Agreement(manual.Id) is NotFoundResult, "Unrelated tenant accessed lease record.");
Expect(await Phase2Desk(secondOwner.Id,"PropertyOwner").Agreement(manual.Id) is NotFoundResult, "Unrelated owner accessed lease record.");
Expect(await Phase2Desk("owner","PropertyOwner").Agreement(resolved.LeaseId!.Value) is ViewResult { Model: LeaseAgreementRecord sandboxRecord } && sandboxRecord.Lease.IsSandbox, "Sandbox lease record unavailable or unlabeled.");
Expect(await Phase2Desk(secondOwner.Id,"PropertyOwner").Agreement(combinedLease) is ViewResult { Model: LeaseAgreementRecord onlineRecord } &&
    onlineRecord.Booking?.CombinedMoveIn == true && onlineRecord.Booking.Id == 7 && !onlineRecord.Lease.IsSandbox,
    "Online move-in payment evidence missing from lease record.");
foreach (var (suffix, amount) in new (string, decimal?)[] { ("unknown", null), ("zero", 0m) })
{
    var extraUnit = new RentalUnit { UnitNumber = "phase2-" + suffix, FloorId = unit.FloorId };
    var extraTenant = "phase2-" + suffix;
    db.Add(extraUnit);
    db.Users.Add(new ApplicationUser { Id = extraTenant, FullName = extraTenant });
    db.UserRoles.Add(new IdentityUserRole<string> { UserId = extraTenant, RoleId = "Tenant" });
    await db.SaveChangesAsync();
    await ops.StartAsync("owner", extraUnit.Id, extraTenant, today, 10000, 10000, 5,
        new OfflineLeaseDetails(null, null, amount, null, null, null));
    var entry = await db.Leases.AsNoTracking().SingleAsync(l => l.UnitId == extraUnit.Id);
    Expect(entry.OfflineDepositReceived == amount && entry.OfflineDepositRecordedUtc.HasValue == amount.HasValue,
        "Unknown and explicitly zero received deposits were confused.");
}

// Phase 3: deposits are separate from invoices; only participants can acknowledge or print.
db.ChangeTracker.Clear();
async Task RejectPhase3(Func<Task> operation)
{
    db.ChangeTracker.Clear();
    try { await operation(); }
    catch (ArgumentException) { db.ChangeTracker.Clear(); return; }
    throw new Exception("Invalid Phase 3 payment was accepted.");
}
await RejectPhase3(() => ops.RecordDepositAsync("owner", manual.Id, 5001, "D-over", "Cash", today));
await RejectPhase3(() => ops.RecordDepositAsync("owner", manual.Id, 1000, "R-5000", "Cash", today));
await RejectPhase3(() => ops.RecordDepositAsync(secondOwner.Id, manual.Id, 1000, "D-other", "Cash", today));
await RejectPhase3(() => ops.RecordDepositAsync("owner", manual.Id, 1000, "D-future", "Cash", today.AddDays(1)));
await ops.RecordDepositAsync("owner", manual.Id, 2000, "D-2000", "Cash", today);
await ops.RecordDepositAsync("owner", manual.Id, 3000, "D-3000", "bKash", today);
db.ChangeTracker.Clear();
var installments = await db.DepositPayments.AsNoTracking().Where(p => p.LeaseAgreementId == manual.Id).OrderBy(p => p.Id).ToListAsync();
Expect(installments.Count == 2 && installments.Sum(p => p.Amount) == 5000, "Deposit installments not preserved.");
Expect(!await db.Invoices.AnyAsync(i => i.LeaseAgreementId == manual.Id), "Deposit counted as invoice revenue.");
await RejectPhase3(() => ops.RecordDepositAsync("owner", manual.Id, 1, "D-over2", "Cash", today));
await RejectPhase3(() => ops.AcknowledgeAsync("two", installments[0].Id, "deposit"));
await ops.AcknowledgeAsync("phase2-tenant", manual.Id, "initial");
await ops.AcknowledgeAsync("phase2-tenant", installments[0].Id, "deposit");
await ops.AcknowledgeAsync("phase2-tenant", installments[0].Id, "deposit");
Expect(await db.DepositPayments.AnyAsync(p => p.Id == installments[0].Id && p.TenantAcknowledgedUtc != null), "Deposit acknowledgement missing.");
Expect(await Phase2Desk("two","Tenant").PaymentRecord(installments[0].Id,"deposit") is NotFoundResult, "Deposit record leaked.");
Expect(await Phase2Desk("phase2-tenant","Tenant").PaymentRecord(installments[0].Id,"deposit") is ViewResult, "Deposit record unavailable.");
var offlineBill = new RentInvoice { LeaseAgreementId = manual.Id, Month = new DateOnly(today.Year,today.Month,1),
    DueDate = today, Charges = [new InvoiceCharge { Description = "Rent", Amount = 10000 }] };
db.Add(offlineBill);
await db.SaveChangesAsync();
var offlineBillId = offlineBill.Id;
await RejectPhase3(() => ops.ConfirmAsync("owner", offlineBillId, 100, "D-2000", "Cash", today));
await RejectPhase3(() => ops.ConfirmAsync("owner", offlineBillId, 100, "I-invalid", "Invalid", today));
await RejectPhase3(() => ops.ConfirmAsync(secondOwner.Id, offlineBillId, 100, "I-other", "Cash", today));
await ops.ConfirmAsync("owner", offlineBillId, 4000, "I-4000", "Cash", today);
await RejectPhase3(() => ops.ConfirmAsync("owner", offlineBillId, 4000, "I-4000", "Cash", today));
await RejectPhase3(() => ops.ConfirmAsync("owner", offlineBillId, 6001, "I-over", "Cash", today));
await ops.ConfirmAsync("owner", offlineBillId, 6000, "I-6000", "Bank transfer", today);
db.ChangeTracker.Clear();
var paidOfflineBill = await db.Invoices.AsNoTracking().Include(i => i.Charges).Include(i => i.Payments).SingleAsync(i => i.Id == offlineBillId);
Expect(paidOfflineBill.Balance == 0 && paidOfflineBill.Payments.Count == 2, "Partial payment balance incorrect.");
var receiptId = paidOfflineBill.Payments.First(p => p.Reference == "I-4000").Id;
await RejectPhase3(() => ops.AcknowledgeAsync("two", receiptId, "invoice"));
await ops.AcknowledgeAsync("phase2-tenant", receiptId, "invoice");
Expect(await Phase2Desk("owner","PropertyOwner").PaymentRecord(receiptId,"invoice") is ViewResult, "Owner payment record unavailable.");
Expect(await Phase2Desk("two","Tenant").PaymentRecord(receiptId,"invoice") is NotFoundResult, "Invoice payment record leaked.");
// Phase 3.1: use the same calendar-day rules in manual and automatic invoices.
{
    var sample = new LeaseAgreement { StartDate = new DateOnly(2026, 12, 13), DueDay = 5,
        MonthlyRent = 30000m, ProrateFirstMonth = true };
    Expect(LeaseBilling.RentForMonth(sample, sample.StartDate) == 18387.10m &&
        LeaseBilling.DueForMonth(sample, sample.StartDate) == new DateOnly(2026, 12, 13),
        "December first-month rent or due date is wrong.");
    Expect(LeaseBilling.RentForMonth(sample, new DateOnly(2027, 1, 1)) == 30000m &&
        LeaseBilling.DueForMonth(sample, new DateOnly(2027, 1, 1)) == new DateOnly(2027, 1, 5),
        "Normal monthly rent was prorated or shifted.");
    sample.ProrateFirstMonth = false;
    Expect(LeaseBilling.RentForMonth(sample, sample.StartDate) == 30000m &&
        LeaseBilling.DueForMonth(sample, sample.StartDate) == sample.StartDate, "Full first month incorrectly billed.");
    sample.ProrateFirstMonth = null;
    Expect(LeaseBilling.RentForMonth(sample, sample.StartDate) == 30000m, "Legacy rent changed.");
    sample.ProrateFirstMonth = true;
    sample.StartDate = new DateOnly(2028, 2, 29);
    sample.MonthlyRent = 29000m;
    Expect(LeaseBilling.RentForMonth(sample, sample.StartDate) == 1000m, "Leap day proration incorrect.");
    sample.StartDate = new DateOnly(2027, 2, 1);
    Expect(LeaseBilling.RentForMonth(sample, sample.StartDate) == 29000m &&
        LeaseBilling.DueForMonth(sample, sample.StartDate) == new DateOnly(2027, 2, 5),
        "First-day lease must retain the regular due day and full rent.");

    db.ChangeTracker.Clear();
    var currentMonth = LeaseBilling.MonthOf(today);
    var firstMonth = currentMonth.AddMonths(-1);
    var start = firstMonth.AddDays(12);
    var plan = await db.AccountingPlanForAsync("owner");
    plan.AccessFrom = firstMonth.AddMonths(-1);
    plan.AccessThrough = today.AddMonths(1);
    await db.SaveChangesAsync();

    async Task<int> NewBillingLease(string suffix, bool prorated)
    {
        var newUnit = new RentalUnit { UnitNumber = "phase31-" + suffix, FloorId = unit.FloorId };
        var newTenant = "phase31-" + suffix;
        db.Add(newUnit);
        db.Users.Add(new ApplicationUser { Id = newTenant, FullName = newTenant });
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = newTenant, RoleId = "Tenant" });
        await db.SaveChangesAsync();
        await ops.StartAsync("owner", newUnit.Id, newTenant, start, 30000m, 0, 5,
            new OfflineLeaseDetails(null, null, null, null, null, null, prorated));
        db.ChangeTracker.Clear();
        var created = await db.Leases.SingleAsync(l => l.UnitId == newUnit.Id);
        Expect(created.ProrateFirstMonth == prorated, "First-month policy was not persisted.");
        return created.Id;
    }

    var manualBillingId = await NewBillingLease("manual", true);
    var expectedRent = RentalBooking.ProratedRent(30000m, start);
    await RejectPhase3(() => ops.BillAsync("owner", manualBillingId, firstMonth.AddMonths(-1), 0, 0, 0, 0));
    await RejectPhase3(() => ops.BillAsync("owner", manualBillingId, currentMonth.AddMonths(1), 0, 0, 0, 0));
    await ops.BillAsync("owner", manualBillingId, firstMonth, 500, 1000, 1500, 500);
    await RejectPhase3(() => ops.BillAsync("owner", manualBillingId, firstMonth, 0, 0, 0, 0));
    await ops.BillAsync("owner", manualBillingId, currentMonth, 0, 0, 0, 0);
    var manualBills = await db.Invoices.AsNoTracking().Include(i => i.Charges)
        .Where(i => i.LeaseAgreementId == manualBillingId).OrderBy(i => i.Month).ToListAsync();
    Expect(manualBills.Count == 2 && manualBills[0].DueDate == start &&
        manualBills[0].Charges.Single(c => c.Description == "Rent").Amount == expectedRent &&
        manualBills[0].Balance == expectedRent + 3500m && manualBills[1].Balance == 30000m &&
        manualBills[1].DueDate == currentMonth.AddDays(4), "Manual billing periods or utility amounts incorrect.");

    var automaticId = await NewBillingLease("automatic", true);
    var automaticLease = await db.Leases.SingleAsync(l => l.Id == automaticId);
    automaticLease.NextRentInvoiceMonth = firstMonth.AddMonths(-1);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();
    await RecurringRent.IssueAsync(db, today, default, leaseId: automaticId);
    await RecurringRent.IssueAsync(db, today, default, leaseId: automaticId);
    var automaticBills = await db.Invoices.AsNoTracking().Include(i => i.Charges)
        .Where(i => i.LeaseAgreementId == automaticId).OrderBy(i => i.Month).ToListAsync();
    Expect(automaticBills.Count == 2 && automaticBills[0].Month == firstMonth &&
        automaticBills[0].DueDate == start && automaticBills[0].Balance == expectedRent &&
        automaticBills[1].Balance == 30000m && automaticBills[1].DueDate == currentMonth.AddDays(4),
        "Automatic billing diverged from manual billing, duplicated a bill or billed before move-in.");

    var fullId = await NewBillingLease("full", false);
    await ops.BillAsync("owner", fullId, firstMonth, 0, 0, 0, 0);
    var fullBill = await db.Invoices.AsNoTracking().Include(i => i.Charges).SingleAsync(i => i.LeaseAgreementId == fullId);
    Expect(fullBill.Balance == 30000m && fullBill.DueDate == start, "Full first-month billing option failed.");
    await ops.EndAsync("owner", fullId, currentMonth.AddDays(-1));
    await RejectPhase3(() => ops.BillAsync("owner", fullId, currentMonth, 0, 0, 0, 0));

    var previousPaid = await db.Invoices.AsNoTracking().Include(i => i.Charges).Include(i => i.Payments)
        .SingleAsync(i => i.Id == offlineBillId);
    Expect(previousPaid.Balance == 0 && previousPaid.Charges.Sum(c => c.Amount) == 10000m &&
        previousPaid.Payments.Count == 2, "Existing paid invoice was rewritten.");
}
Console.WriteLine("Booking, lease recording, offline accounting and Phase 3.1 billing tests passed.");
// Phase 4: report calculations and owner-scoped source data.
{
    var date = new DateOnly(2026, 12, 14);
    var stamp = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
    var cash = new StatementReceipt(stamp, "cash", 80m, "Cash", date, "owner", stamp);
    var online = new StatementReceipt(stamp, "online", 20m, null, null, "SSLCOMMERZ", null);
    var legacy = new StatementReceipt(stamp, "old", 10m, null, null, "owner", null);
    StatementInvoice Invoice(int id, decimal amount, params StatementReceipt[] receipts) =>
        new(id, 1, new DateOnly(2026, 12, 1), date, "Fixture", 1, "101", "Tenant", null,
            [new StatementCharge("Rent", amount)], receipts.ToList());
    var partial = Invoice(1, 100m, cash);
    var credit = Invoice(2, 10m, online);
    var paid = Invoice(3, 10m, legacy);
    var unpaid = Invoice(4, 30m);
    var report = new RentStatementPage(new RentStatementFilter { Period = "Day", PaymentDate = date },
        [], [], [partial, credit, paid, unpaid], "Fixture", "Owner");
    Expect(partial.Status == "Partial" && credit.Status == "Credit" &&
        paid.Status == "Paid" && unpaid.Status == "Unpaid", "Statement status incorrect.");
    Expect(report.TotalBilled == 150m && report.TotalPaid == 110m &&
        report.Outstanding == 50m && report.Credit == 10m, "Statement credits hid outstanding balances.");
    Expect(cash.DhakaDate == date && cash.Evidence == "Tenant acknowledged" &&
        online.DhakaDate == date.AddDays(1) && online.Method == "SSLCOMMERZ" &&
        legacy.Method == "Unspecified (legacy)", "Receipt date or method classification incorrect.");
    Expect(report.ScopedReceipts.Sum(p => p.Amount) == 80m &&
        report.Methods.Single().Method == "Cash", "Daily receipt totals include another date.");
    report.Filter.Period = "ReceivedMonth";
    report.Filter.Month = "2026-12";
    Expect(report.ScopedReceipts.Sum(p => p.Amount) == 110m &&
        report.Months.Single().Outstanding == 50m, "Receipt month or month totals incorrect.");

    var statement = As(new RentStatementsController(db), "owner", "PropertyOwner");
    statement.Request.QueryString = new QueryString("?Period=All&Status=Paid");
    var result = await statement.Index(new RentStatementFilter { Period = "All", Status = "Paid",
        Tenant = "phase2-tenant" }, default);
    Expect(result is ViewResult { Model: RentStatementPage }, "Owner report not available.");
    var page = (RentStatementPage)((ViewResult)result).Model!;
    Expect(page.Invoices.Any(i => i.Id == offlineBillId && i.Paid == 10000m && i.Status == "Paid") &&
        page.Invoices.All(i => i.Status == "Paid") && page.Deposits.Sum(d => d.Amount) == 10000m,
        "Owner report lost recorded payments or mixed deposits into invoices.");
    var outsider = As(new RentStatementsController(db), secondOwner.Id, "PropertyOwner");
    outsider.Request.QueryString = new QueryString("?Period=All");
    var otherResult = await outsider.Index(new RentStatementFilter { Period = "All", Tenant = "phase2-tenant" }, default);
    Expect(otherResult is ViewResult { Model: RentStatementPage otherPage } &&
        otherPage.Invoices.Count == 0 && otherPage.Deposits.Count == 0, "Report leaked another owner's ledger.");
}
Console.WriteLine("Phase 4 rent statement tests passed.");


sealed class FakeGateway : HttpMessageHandler
{
    public string Reference = "";
    public string Amount = "1000.00";
    public string Risk = "0";
    public decimal Expected = 1000;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        var uri=request.RequestUri!;
        object payload;
        if (request.Method==HttpMethod.Post)
        {
            var form=QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(token));
            if (form["ipn_url"]!="https://local.example/Bookings/Notify" || !decimal.TryParse(form["total_amount"],out var amount) || amount!=Expected ||
                form["store_id"]!=(uri.Host.StartsWith("sandbox") ? "fixture" : "ownerstore"))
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
