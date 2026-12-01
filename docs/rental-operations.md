# Rental operations and the seven-part package

The archive supplied a proposed design and a sample building CRUD implementation. The active MVC project already had Identity, buildings, floors, units, listing moderation, search, wishlists, inquiries, private conversations and viewings. The changes extend those entry points. Existing listings can keep an empty unit link until their owner associates a unit.

## Listing an apartment

1. From **My buildings**, create the building, floor and vacant unit.
2. From **My listings**, create a property and select its unit. Click the map or enter latitude and longitude together. **Use my current location** asks the browser for a position the owner can correct.
3. Attach up to eight public files. Photos support JPEG, PNG and WebP. Videos support MP4 and WebM. A PDF can supply a downloadable floor plan. The limit is 24 MB per file and 30 MB per submission. Existing files can be removed during an edit.
4. Submit for admin review. Approval publishes the address, pin and media. Editing a published listing returns it to review. Starting a lease, marking a unit under maintenance or archiving its building hides its linked listings from public browsing.

The map uses Leaflet and OpenStreetMap tiles. Numeric coordinates remain available when tiles cannot load. Listing files are served from SQL Server through visibility-checked requests. Lease agreements and tenant profile documents have a separate private upload and access policy.

### Listing the same inventory unit

A vacant unit can have one current listing. Pending, approved, rejected and suspended listings reserve the unit. An owner can edit a pending, approved or rejected listing from **My listings**. Deactivating it releases the unit for a new listing when the unit is vacant and its building is active. A vacant listed unit is still eligible for **Start a lease**. The inventory ID distinguishes units even when two floors or buildings use the same door number.

Apply the `OneCurrentListingPerUnit` migration to the existing database. In Visual Studio's Package Manager Console, run:

```powershell
Update-Database -Project DhakaRent.DataAccess -StartupProject DhakaRent.Web.UI
```

For pre-existing duplicates the migration keeps a suspended listing first to respect a moderation hold, otherwise an approved listing, then a pending listing, then a rejected one. Ties keep the smallest listing ID. It marks the others inactive, retains their linked messages, requests and media, and records their previous status in AuditEvents. Unlinked legacy listings keep their existing status. Rolling back the index does not republish archived duplicates.

## Owner rent statements

Open **Rent statements** on the property owner dashboard. Expand a building to see each unit’s current occupancy, current tenant and agreed rent, or follow a vacant unit’s public listing. **Rent history** selects that unit. Current inventory is independent of the historical dates selected below it.

Filter issued invoices by building, unit, tenant name or exact registered email. Choose one billing month, an inclusive month range or a calendar year. For receipts on a specific day, choose **Payment received on date**. The day uses Bangladesh time. This search shows the matching invoices, their balances and the amount received specifically on that day. Statements include ended leases and archived buildings.

**Download PDF** exports the applied search, **Download month PDF** exports one month from those results, and **Print statement** opens the browser print dialog. Each invoice shows the rent, individual charges, dated confirmed payments and outstanding balance. Months without an issued invoice contribute nothing to the totals. Deposits are recorded on leases separately. PDF generation uses local pdfmake and Noto Sans Bengali assets in the browser.

## Reference requirements

| Package requirements | Available workflow | Deployment or scope detail |
| --- | --- | --- |
| FR-01, FR-05, FR-23 | Role-based registration, account-use consent, email password reset, encrypted private documents, internal review, withdrawal, expiry and audited private downloads | Configure mail for delivery and publish a retention policy before enabling private uploads. Existing accounts have no retroactive consent timestamp. |
| FR-02–04, FR-12, FR-22 | Building and unit inventory, moderation, search, maps, wishlist, inquiries, private chat and viewings | Owners can confirm or correct pins. Optional address lookup uses a configured Nominatim-compatible search endpoint. |
| FR-06–09, FR-14 | Tenant-specific current and historical leases, renewal date, agreed deposit obligations, move-out, protected agreements, itemized invoices, manual payments, receipts and outstanding balances | A payment applies to one invoice. Deposit obligations are recorded as text. |
| FR-10–11, FR-18, FR-20 | Building occupancy, active rent, monthly collections, arrears, operating expenses, repair progress and rent, tenant and expense CSV reports | Owners explicitly grant or revoke repair and accounting permissions per building. |
| FR-13 | Listing reports, reasoned moderation decisions, report resolution and privileged-action audit records | Report resolution and listing approval have separate actions. |
| FR-15, FR-17 | Optional recurring base-rent invoices, in-app due, overdue, payment and lease-expiry notices, manual utility lines, metered electricity and equal allocation of building expenses | Enter both meter readings and the applicable tariff for the billing month. Allocate before issuing invoices. Any fractional cents are distributed in lease-ID order. Meter integrations and SMS delivery require separate services. |
| FR-19 | Free inventory and listings, one opt-in 30-day accounting trial per owner, and verified ৳199 bKash Merchant payments for 30 days | Admin sets the merchant number and verifies each reference against the merchant record. Tenants use the site free. |
| FR-16 | Manual rent receipts, bKash Merchant verification and optional SSLCOMMERZ hosted subscription checkout | Configure the provider account and public HTTPS callbacks for automated subscription verification. Tenant rent payments are recorded separately. |
| FR-21 | Tenants can estimate monthly rent and compare a listing with the trained Dhaka model | The web server runs the embedded model and stores each result under the requesting tenant. [Demo and evaluation](../ml/rent/README.md) |
| FR-24–25 | Internal document review | Official NID, tax and ownership checks require authorized providers and permission to process those records. |

## Deployment

Use .NET 10 and the matching EF Core tools. Configure the target `ConnectionStrings__DefaultConnection` through the environment. Generate and review the incremental SQL against staging, then apply the migration before starting the updated web app.

```sh
dotnet ef migrations script --idempotent --project DhakaRent.DataAccess --startup-project DhakaRent.Web.UI --output rental-operations.sql
dotnet ef database update --project DhakaRent.DataAccess --startup-project DhakaRent.Web.UI
```

- Set `PrivateDocuments__PolicyVersion` and `PrivateDocuments__RetentionDays` (1–3650) to the site's approved values. Configure a durable, protected ASP.NET Core Data Protection key ring shared by application instances before retaining documents. Losing those keys prevents decryption.
- To enable address lookup, set `Geocoding__SearchEndpoint` to the HTTPS search URL of a self-hosted or contracted Nominatim-compatible service. The form identifies the host and sends an address only when the owner requests a lookup.
- Password recovery uses `Mail__PublicOrigin` (canonical HTTPS origin), `Mail__Host`, `Mail__Port`, `Mail__From` and optional `Mail__Username` and `Mail__Password`. The SMTP transport requires TLS.
- The web host runs scheduled work on startup and every 15 minutes while running. The job catches up on overdue recurring invoice periods, records in-app reminders and deletes expired document rows and content. Expired documents immediately fail download authorization. Backup retention is managed separately.
- To run the role-based browser regression suite against a fresh local database, follow [the test instructions](../tests/README.md).

## Rent accounting payments

After applying the SimpleRentAccounting migration, open **Subscription payments** as Admin and enter the real bKash Merchant number. Owners can list properties immediately. From **Rent accounting**, an owner can start the trial once or pay the merchant and submit the 10-character transaction ID. Admin checks the recipient, reference and actual ৳199 received in the merchant account, then confirms or returns the reference with a reason. Each confirmed payment extends coverage exactly once. A returned reference can be corrected and resubmitted without sending another payment if the transfer was valid.

Coverage includes the displayed last day in Bangladesh. An early renewal begins the day after current coverage ends. A lapsed renewal starts on the approval day. Manual and automatic new invoices require active coverage. Automatic billing resumes for enabled leases from the current coverage period, skipping whole months in a lapse. Collecting old invoices, tenant receipts and historical statements continue. Previously confirmed calendar-month payments and unexpired trials carry forward through the latest covered date. Previous plan invoices remain available as read-only records.

### Set up SSLCOMMERZ for the ৳199 subscription

1. Apply all pending migrations on the same database as the web app. In Visual Studio’s Package Manager Console run `Update-Database -Project DhakaRent.DataAccess -StartupProject DhakaRent.Web.UI -Args '--environment Development'`.
2. Create a sandbox store with SSLCOMMERZ. Open **Manage User Secrets** on **DhakaRent.Web.UI**. Merge the following section into your secrets, substituting the credentials from your sandbox merchant panel and the externally reachable HTTPS base URL of this app.

   ```json
   {
     "SslCommerz": {
       "Enabled": true,
       "Mode": "Sandbox",
       "StoreId": "YOUR_SANDBOX_STORE_ID",
       "StorePassword": "YOUR_SANDBOX_STORE_PASSWORD",
       "PublicBaseUrl": "https://YOUR-PUBLIC-TEST-HOST"
     }
   }
   ```

3. For local development, point a public HTTPS tunnel at the running test app. The bank cannot deliver IPN to localhost. The app sends `/SslPayment/Return` for browser returns and `/SslPayment/Notify` for IPN. If the merchant panel asks for an IPN URL, enter the full HTTPS URL ending in `/SslPayment/Notify`.
4. Restart the app. Sign in as a Property Owner, open **Rent accounting**, select **Pay ৳199 with SSLCOMMERZ (sandbox test)** and complete the provider’s sandbox checkout. The history entry should become **Test payment verified**. Sandbox receipts stay out of confirmed income and do not extend subscription access.
5. For live payments, use the production merchant agreement, live store credentials and public HTTPS deployment. Configure the same settings using the hosting platform’s secret store with `Mode` set to `Live`. Live verification checks the transaction reference, validation ID, BDT currency, full amount and provider risk flag. A verified payment grants one 30-day renewal, including when the IPN and browser return arrive independently. SSLCOMMERZ determines which payment methods appear for the store. The manual bKash option can still be used if configured.

Owners and admins can use **Check payment status** when a return was interrupted. Keep the transaction reference for reconciliation if a checkout is on hold. Run the offline contract checks with `dotnet run --project tests/SubscriptionGateway`. [Official hosted checkout sample](https://github.com/sslcommerz/SSLCommerz-PHP) · [SSLCOMMERZ integration guide](https://developer.sslcommerz.com/doc/v4/index.html)


### Subscription history and PDF reports

Open **Subscription payments** (Admin) or **Rent accounting** (Property Owner). **Check payment status** contacts the gateway from the web server and displays the result next to the transaction reference in a status message. This check can run on localhost even when a public callback is interrupted. Keep the same transaction reference if a payment is still unverified.

Under **Payment history**, open **Subscription report & PDF**. Select the same month for a monthly statement, or January through December for a full year. Admin can search by owner email or reference. Each owner sees only their own transactions. **Download PDF** includes every matching transaction, each month’s confirmed amount, and the start and inclusive end dates of paid coverage. The report groups by the review date in Dhaka time and uses submission time for unreviewed transactions. Confirmed legacy plan invoices appear with their original calendar-month coverage. Sandbox, pending, held, closed and returned payments contribute zero to the confirmed total.

### Online rental bookings

A registered tenant opens a residential listing linked to an inventory unit and selects **Apply to book this home**, the move-in date and number of residents. Applications take no money and can coexist. Admin independently verifies the owner's identity, authority over the actual unit, address and payout beneficiary and records a verification reference. Keep private evidence in the appropriate case record. The owner can decline or approve a verified request. Approval reserves the unit exclusively and hides the public listing. Manual leasing also observes this hold.

The approved tenant has 24 hours to pay the displayed refundable security deposit through the platform merchant checkout. The deposit is the smaller of ৳1,000 and the agreed monthly rent. Rent and deposit are fixed in the application. Changed listing terms require a fresh application. Unpaid holds expire on the next scheduled sweep (startup and approximately every 15 minutes). A verified payment arriving after expiry or cancellation enters the refund queue, even if another tenant now holds the unit. Do not start a second payment to recover an interrupted checkout. Use **Check payment status**.

On or after the agreed move-in date, both people independently confirm the key handover. The admin checks the booking and authorizes the owner payout. Live acceptance creates one lease with the verified advance as its security deposit. The tenant sees it in **My rental history**. Tenant and owner can open a dispute before payout authorization. A payment flagged by the provider or an incomplete handover more than two days past move-in is held for review. The admin can authorize a refund and release the unit. A no-show alone never releases money to the owner.

Sandbox uses the existing SSLCOMMERZ sandbox settings. The app sends `/Bookings/Notify` and `/Bookings/Return` as absolute URLs using the configured public HTTPS origin. For a test run, submit a sandbox payment, confirm the keys on both accounts, then have Admin accept the demo handover and record a simulation receipt. Demo settlement releases the unit. It creates no real tenancy, transfer or subscription revenue.

**Live collections and settlement.** Standard SSLCOMMERZ checkout pays the configured merchant. It does not move funds directly into a landlord's account. Enable `RentalBookings:LiveCollectionsEnabled` on the server only after your merchant provider has approved collecting third-party rental deposits and you have an agreed refund and owner-disbursement process. The merchant operator executes the authorized refund to the original payment method or the payout to the independently verified owner using the approved merchant/banking channel. Check the beneficiary, original reference, amount and settlement status before transferring. Record the completed external receipt once in the booking. The status button confirms collection only. The app does not execute bank payouts or claim a regulated escrow service.

**Admin → Account reviews** lists tenant and owner accounts, including ones without bookings. Review bookings, disputes, lease history, listing complaints and moderation decisions. Suspension requires a reason, revokes site access, removes the owner's public listings, closes unpaid requests and freezes unresolved paid bookings. Restoring the account returns listings suspended for this reason to the listing review queue. Verify evidence before restoring access. Files and signed-in status on the payment provider are outside DhakaRent.
