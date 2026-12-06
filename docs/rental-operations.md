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

Open **Rent statements** on the property owner dashboard. Expand a building to see each unit’s current occupancy, current tenant and agreed rent, or follow a vacant unit’s public listing. **Rent history** opens the unit’s all-time bookings, leases and issued invoices across tenants. A reserved unit shows its booking even before its first rent invoice. Choose a billing period or payment date to narrow the invoice report. Current inventory is independent of the historical dates selected below it.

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
| FR-19 | Free inventory and listings, one opt-in 30-day accounting trial per owner, and verified ৳199 bKash Merchant payments for the next calendar month | Admin sets the merchant number and verifies each reference against the merchant record. Tenants use the site free. |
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

After applying the MonthlyOwnerRenewals migration, open **Subscription payments** as Admin and enter the real bKash Merchant number. Owners can list properties immediately. From **Rent accounting**, an owner can start the trial once or, in the renewal window, select **Pay ৳199 with bKash** to reserve the displayed month. The owner then pays the displayed merchant and submits the 10-character transaction ID. Admin checks the recipient, reference and actual ৳199 received in the merchant account, then confirms or returns the reference with a reason. Each confirmed payment extends coverage exactly once. A returned reference can be corrected and resubmitted without sending another payment if the transfer was valid.

Coverage includes the displayed last day in Bangladesh. Renewal opens in the final three days of the month for the following calendar month. The previous trial or paid period retains its recorded dates. Owners who miss the window can purchase the following cycle at the next month-end. New invoices for manually created leases require active coverage. Direct online leases include monthly billing under their booking terms. Automatic billing resumes for enabled leases from the current coverage period, skipping whole months in a lapse. Collecting old invoices, tenant receipts and historical statements continue. Previously confirmed calendar-month payments and unexpired trials carry forward through the latest covered date. Previous plan invoices remain available as read-only records.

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
4. Restart the app. Sign in as a Property Owner, open **Rent accounting** during the last three days of the month, select **Pay ৳199 with SSLCOMMERZ (sandbox test)** and complete the provider’s sandbox checkout. The history entry should become **Test payment verified**. Sandbox receipts stay out of confirmed income and do not extend subscription access.
5. For live payments, use the production merchant agreement, live store credentials and public HTTPS deployment. Configure the same settings using the hosting platform’s secret store with `Mode` set to `Live`. Live verification checks the transaction reference, validation ID, BDT currency, full amount and provider risk flag. During the last three calendar days in Dhaka, the owner can pay once for the next calendar month. Trial access lasts 30 days. Both bKash and SSLCOMMERZ reserve the same month and a verified sandbox checkout consumes the test opportunity without granting paid access. Verification uses the month quoted when checkout opened, including when the IPN and browser return arrive independently. SSLCOMMERZ determines which payment methods appear for the store. The manual bKash option can still be used if configured.

Owners and admins can use **Check payment status** when a return was interrupted. Keep the transaction reference for reconciliation if a checkout is on hold. Run the offline contract checks with `dotnet run --project tests/SubscriptionGateway`. [Official hosted checkout sample](https://github.com/sslcommerz/SSLCommerz-PHP) · [SSLCOMMERZ integration guide](https://developer.sslcommerz.com/doc/v4/index.html)


### Subscription history and PDF reports

Open **Subscription payments** (Admin) or **Rent accounting** (Property Owner). **Check payment status** contacts the gateway from the web server and displays the result next to the transaction reference in a status message. This check can run on localhost even when a public callback is interrupted. Keep the same transaction reference if a payment is still unverified.

Under **Payment history**, open **Subscription report & PDF**. Select the same month for a monthly statement, or January through December for a full year. Admin can search by owner email or reference. Each owner sees only their own transactions. **Download PDF** includes every matching transaction, each month’s confirmed amount, and the start and inclusive end dates of paid coverage. The report groups by the review date in Dhaka time and uses submission time for unreviewed transactions. Confirmed legacy plan invoices appear with their original calendar-month coverage. Sandbox, pending, held, closed and returned payments contribute zero to the confirmed total.

### Online rental bookings

1. As a registered tenant, open **Browse properties → View details → Apply to book this home** on an available residential listing linked to an inventory unit. Choose the move-in date, enter the household size and accept the displayed rent and payment terms. Applying is free.
2. The owner opens the listing and tenant under **Rental applications**, selects the booking, quotes water, gas, electricity and service fees (zero for included utilities) and confirms availability. An admin records the owner identity review under Reports and accounts before the owner requests a new live payment. Approval reserves the home for 24 hours. One reservation is permitted at a time. An owner may set an agreed end date on a current lease. Once the tenant confirms it as their final day, a new online reservation may start the next day or later. Actual move-out must be recorded before the new keys are handed over. Pending applications are checked again on approval.
3. The tenant reviews the quote and pays one SSLCOMMERZ checkout covering one month of final rent in advance, rent from the move-in date through month-end (inclusive days divided by days in the month, rounded to two decimal places) and that month's utilities. A verified receipt is available to both parties. Use **Check payment status** after an interrupted checkout.
4. The owner opens the paid booking and selects **Confirm lease**. The app saves the agreement against the registered payer and the booked unit. Both parties confirm physical handover on or after the move-in date. The first rent invoice shows the move-in month and its utilities paid in full, while the advance is held for the final month.
5. From the next calendar month the scheduler issues rent with the quoted recurring utility amounts and any allocated shared charges. The owner can enter actual utilities once before the tenant opens checkout or records payment. **Tenant dashboard → Monthly rent payments** shows the itemized form from the start of the month, due on the 10th in Dhaka. For new online applications, the booking terms specify one late fee from the 11th of 1% of unpaid base rent, capped at ৳300 per invoice. The calculation excludes utilities and prepaid final rent. A pending gateway checkout keeps its quoted amount. Older agreements retain their original terms. An overdue balance remains payable. A fully paid bill remains in payment history.
6. To leave, the tenant opens **Bills and receipts → Request move-out** and sends a proposed key-return date. The owner records the actual return under **Tenants and leases → Record move-out**. Sending notice alone keeps the unit occupied. At the beginning of the agreed final month, the owner opens **Use advance for this month’s rent → Apply final rent advance** in the rental desk. The final rent credit appears immediately, and the unit stays occupied until actual move-out. Recording move-out applies any unused advance automatically if the owner skipped this step. Utilities remain payable. If the tenant has already paid that rent, the unused advance appears as money to return. The owner issues the actual refund through the merchant or banking channel and records its completed transaction reference. Both parties can see the refund record.

For a 28 December move-in with rent of ৳31,000 and quoted utilities of ৳1,200, four days of rent cost ৳4,000. The checkout totals ৳36,200 including the full final-month advance. The next monthly bill is ৳32,200, due 10 January if utilities stay the same. After the final month's advance credit, only ৳1,200 remains for utilities.

**Sandbox demo.** Apply pending migrations and configure the sandbox settings in the SSLCOMMERZ setup section above. Keep the public HTTPS URL reachable for both `/Bookings/Notify` and `/Bookings/Return`. Test the combined move-in checkout with separate Tenant and Property Owner accounts. Sandbox receipts are labelled as tests. After both parties confirm the keys, the tenant can open the sandbox lease under **My home → Current home** and the owner under **Tenants and leases**. Both can open the original booking and its test receipt. Open test handovers made before occupancy tracking appear under occupancy review. Record any genuine prior move-outs first. Select the tenant who holds the keys with **Confirm as current occupant**. The other unresolved test records on that unit are archived with their receipts. If the tenant also has an unresolved handover elsewhere, its owner must review that record. Active sandbox leases reserve the unit and tenant and generate monthly test invoices. Sandbox transactions stay outside live income reports. Record the key return to release the unit.

**Live setup.** Configure `SslCommerz:Enabled`, live mode, a stable HTTPS `SslCommerz:PublicBaseUrl` and `RentalBookings:LiveCollectionsEnabled` on the server. Each owner opens **Rent and reports → Building accounting tools → Rental payment account** and enters credentials from their SSLCOMMERZ live rental merchant account. The first live checkout fixes the merchant store for that booking. SSLCOMMERZ settles the money according to that owner's merchant agreement. Subscription payments continue using the platform store. Persist and protect the ASP.NET Core Data Protection key ring across restarts and instances so the server can read the stored merchant credentials.

**Exceptions and history.** Admin can handle disputes, inspect account history and suspend accounts. Either party can report a problem before handover. A provider risk flag or overdue handover pauses the booking for review. Blocking a user or opening a dispute does not reverse a bank payment. Booking, advance, invoice and refund references remain available to the parties. Existing checkouts, receipts and leases retain their recorded amounts. Only new applications receive prorated quotes. Earlier applications, payments and invoices keep their original terms, including the utility amounts recorded when they were approved.

**Notifications.** The header bell opens a panel with the six latest updates for the signed-in account. A dot indicates unread activity. Open **All notifications** for older activity or **Mark all as read**. Each update links to the related record. Admin sees review work, including reported listings, flagged bookings and subscription payments. Messages and routine private bookings appear for their participants.

### Site assistant

**Ask DhakaRent** is available on public and signed-in pages. The built-in assistant matches free-form English, বাংলা and Banglish questions to labeled examples, then gives role-specific numbered instructions and page links. It runs in the browser without credentials. Select **Topics** to browse the guides or **Walk me through it** to go one step at a time. Maintain the bilingual instructions and example questions in `DhakaRent.Web.UI/wwwroot/help/guides.json` when routes or payment rules change.

For optional generative answers, run Ollama on the web server at `127.0.0.1:11434`, install a chat model that supports the intended languages, and set the web application's `HelpChat__Model` environment variable to its installed model name. Restart the app. The server sends the question, role, language, previous topic ID and relevant public help articles to that local model. Chat has no account lookup or transaction actions. When the model is unset, busy, unavailable or unable to answer from the guides, the browser uses the built-in assistant.
