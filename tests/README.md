## Demonstrate month-end renewal in the browser

From the solution folder, run the following command and open `http://127.0.0.1:5267` on the same computer. The demo starts with one owner whose trial ran from 7 November to 6 December 2026. Each date link changes the Dhaka billing date for that browser. The page uses the application's Accounting plan view, payment controllers and monthly eligibility checks. A local provider simulates SSLCOMMERZ responses. The demo keeps transactions in its own temporary SQLite database.

```powershell
dotnet run --project tests/SubscriptionGateway -- --demo
```

1. Select **28 Dec**. The plan is expired and the page gives 29 December as the next opening date.
2. Select **29 Dec**. Open **Pay ৳199 with SSLCOMMERZ (sandbox test)**. Enter sample billing details such as `01700000001`, `Demo address`, and `Dhaka`, then select **Continue to SSLCOMMERZ**.
3. In **Payment history**, select **Check payment status**. The local provider verifies the test payment for January. Refresh the page to show that the same owner cannot renew twice.
4. Select **29 Jan**. February's renewal is available for the same owner.

Press **Ctrl+C** to discard the demo data. Run the command again for a fresh demonstration. The separate automated checks run with `dotnet run --project tests/SubscriptionGateway`.

## Rental workflow browser test

Run against a new local test database with the current schema. The test expects empty rental tables and one seeded admin. It creates tenants, listings, leases, payments and subscription records. Enable private uploads on the test host with `PrivateDocuments__PolicyVersion=test` and `PrivateDocuments__RetentionDays=30`.

Install Python Playwright and its Chromium browser. Supply the local base URL in `DHAKARENT_TEST_URL` and the test admin credentials through `DHAKARENT_TEST_ADMIN_EMAIL` and `DHAKARENT_TEST_ADMIN_PASSWORD`. Set `CHROMIUM_PATH` if using a system Chromium installation.

```sh
python tests/rental_workflow.py
```

The test covers listing uploads and edits, approval and media visibility, a partial payment, maintenance, tenant document review, access revocation and trial, renewal, manual bKash verification and free inventory. Map tiles are intercepted so the test can run offline.
