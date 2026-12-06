"""Exercise the rental workflow on a freshly migrated local test database with a seeded admin."""

from datetime import datetime, timezone, timedelta
import os
from pathlib import Path
from urllib.parse import urlsplit
from playwright.sync_api import sync_playwright
import secrets
from shutil import which
from subprocess import check_output
from tempfile import TemporaryDirectory

base_url = os.environ["DHAKARENT_TEST_URL"]
if urlsplit(base_url).hostname not in ("localhost", "127.0.0.1", "::1"):
    raise ValueError("Use a fresh local test instance for this data-creating workflow.")
admin_email = os.environ["DHAKARENT_TEST_ADMIN_EMAIL"]
admin_password = os.environ["DHAKARENT_TEST_ADMIN_PASSWORD"]
fixtures = Path(__file__).parent / "fixtures"
today = datetime.now(timezone.utc) + timedelta(hours=6)

with sync_playwright() as pw:
    browser = pw.chromium.launch(executable_path=os.getenv("CHROMIUM_PATH"))
    page = browser.new_page(viewport={"width": 1440, "height": 1000}, base_url=base_url)

    def visit(path):
        assert page.goto(path).ok, path
        assert page.evaluate("document.documentElement.scrollWidth <= innerWidth"), path

    page.route("https://tile.openstreetmap.org/**", lambda route: route.abort())
    visit("/")
    def help_question(question, expected_path):
        page.get_by_role("button", name="Ask DhakaRent").click()
        chat = page.locator("#help-chat")
        chat.locator("#help-question").fill(question)
        chat.locator("button[type=submit]").click()
        answer = chat.locator(".help-answer").last
        answer.locator("ol").wait_for()
        assert answer.locator("a").get_attribute("href") == expected_path
        assert answer.locator("li").count() >= 2
        page.keyboard.press("Escape")
        assert not chat.is_visible()

    help_question("how can I register a new account?", "/Account/Register")
    guest = browser.new_context(base_url=base_url).request
    password = "Ui1!" + secrets.token_hex(12)
    for role in ["Tenant", "PropertyOwner"]:
        visit("/Account/Register")
        page.locator("#FullName").fill(f"Test {role}")
        email = role.lower() + secrets.token_hex(3) + "@example.test"
        if role == "Tenant":
            tenant = email
        else:
            owner = email
        page.locator("#Email").fill(email)
        page.locator("#Password").fill(password)
        page.locator("#ConfirmPassword").fill(password)
        page.locator("#RegistrationConsent").check()
        page.locator("#AccountType").select_option(role)
        mobile = page.get_by_label("Mobile Number (required)")
        assert mobile.evaluate("el => el.required && el.validity.valueMissing")
        form = page.locator('form[action$="/Register"]')
        fields = form.evaluate("el => Object.fromEntries(new FormData(el))")
        fields["RegistrationConsent"] = "true"
        for value, error in [(None, "Mobile number is required."), ("12345", "Enter a Bangladesh mobile number")]:
            payload = {k: v for k, v in fields.items() if k != "MobileNumber"}
            if value is not None:
                payload["MobileNumber"] = value
            response = page.request.post("/Account/Register", form=payload, max_redirects=0)
            assert response.status == 200 and f">{error}" in response.text()
        mobile.fill("01700000001" if role == "Tenant" else "+8801700000002")
        page.locator("main button[type=submit]").click()
        if role == "Tenant":
            menu = page.locator("#site-menu")
            for name in ["AI rent estimator", "My wishlist", "My conversations"]:
                assert menu.get_by_role("link", name=name, exact=True).is_visible()
            help_question("poconder basa save korbo wishlist", "/SavedProperty")
            page.locator("#site-menu").get_by_role("link", name="Dashboard", exact=True).click()
            assert page.get_by_role("heading", name="Tenant dashboard").is_visible()
        else:
            help_question("How do I publish an apartment listing?", "/PropertyOwner/CreateProperty")
            page.get_by_role("link", name="Buildings and units", exact=True).click()
            visit("/Building/Create")
            for key, value in [
                ("Name", "Garden Court"),
                ("Area", "Mirpur"),
                ("Address", "42 Garden Road"),
            ]:
                page.locator("#" + key).fill(value)
            page.locator("main button[type=submit]").click()
            assert page.get_by_text("Garden Court", exact=True).is_visible()
            page.locator('a[href*="/Floor?"]').first.click()
            page.locator('a[href*="/Floor/Create"]').first.click()
            assert (
                page.get_by_role("navigation", name="Breadcrumb")
                .get_by_role("link", name="Building floors")
                .is_visible()
            )
            page.locator("#FloorNumber").fill("1")
            page.locator("#Label").fill("First floor")
            page.locator("main button[type=submit]").click()
            page.locator('a[href*="/RentalUnit?"]').first.click()
            page.locator('a[href*="/RentalUnit/Create"]').first.click()
            crumbs = page.get_by_role("navigation", name="Breadcrumb")
            assert "buildingId=" in crumbs.get_by_role(
                "link", name="Building floors"
            ).get_attribute("href")
            assert "floorId=" in crumbs.get_by_role(
                "link", name="Rental units"
            ).get_attribute("href")
            for key, value in [
                ("UnitNumber", "1A"),
                ("SizeInSqFt", "850"),
                ("StandardMonthlyRent", "22000"),
                ("Bedrooms", "2"),
                ("Bathrooms", "1"),
            ]:
                page.locator("#" + key).fill(value)
            page.locator("main button[type=submit]").click()
            assert page.get_by_text("1A", exact=True).is_visible()
            page.get_by_role("link", name="List this unit").click()
            assert page.locator("#UnitId").input_value() == "1"
            for key, value in [
                ("Title", "Garden apartment"),
                ("Area", "Mirpur"),
                ("Address", "42 Garden Road"),
                ("Description", "Two-bedroom rental in Mirpur."),
                ("SizeInSqFt", "850"),
                ("MonthlyRent", "22000"),
                ("Bedrooms", "2"),
                ("Bathrooms", "1"),
                ("AvailableFrom", (today + timedelta(days=5)).strftime("%Y-%m-%d")),
            ]:
                page.locator("#" + key).fill(value)
            page.locator("#PropertyType").select_option("1")
            page.locator("#UnitId").select_option(index=1)
            page.locator("#Latitude").fill("23.81")
            page.locator("#Longitude").fill("90.41")
            page.locator("#Uploads").set_input_files(
                [
                    fixtures / "sample.png",
                    fixtures / "sample.mp4",
                    fixtures / "plan.pdf",
                ]
            )
            page.locator("main button[type=submit]").click()
            assert page.get_by_text(
                "Garden apartment", exact=True
            ).is_visible(), page.locator("main").inner_text()
            visit("/PropertyOwner/CreateProperty")
            assert page.locator('#UnitId option[value="1"]').count() == 0
            assert "No vacant units" in page.locator("main").inner_text()
            assert page.get_by_role("button", name="Submit Property").is_disabled()
        page.get_by_role("button", name="Log out").click()
    assert guest.get("/listing-media/1").status == 404
    assert guest.get("/Properties/Details/1").status == 404
    visit("/Account/Login")
    page.locator("#Email").fill(admin_email)
    page.locator("#Password").fill(admin_password)
    page.locator("main button[type=submit]").click()
    page.get_by_role("link", name="Review listings", exact=True).click()
    assert page.get_by_text("Garden apartment", exact=True).is_visible()
    page.locator('main a[href*="/Admin/ReviewProperty"]').first.click()
    page.once("dialog", lambda dialog: dialog.accept())
    page.get_by_role("button", name="Approve Property").click()
    visit("/")
    page.get_by_role("button", name="Search rentals").click()
    page.locator("#filter-area").fill("Mirpur")
    page.locator("#filter-max").fill("25000")
    page.get_by_role("button", name="Search properties").click()
    page.get_by_role("link", name="View details for Garden apartment").click()
    assert page.get_by_role("heading", name="Garden apartment").is_visible()

    assert page.locator("main video").count() == 1
    assert page.locator("[data-map-lat]").count() == 1
    image_url = page.locator("main img.listing-asset").get_attribute("src")
    video_url = page.locator("main video").get_attribute("src")
    assert (
        guest.get("/listing-media/3")
        .headers["content-disposition"]
        .startswith("attachment")
    )
    assert guest.get("/Properties/Details/1").status == 200
    assert guest.get(image_url).body() == (fixtures / "sample.png").read_bytes()
    assert page.request.get(video_url, headers={"Range": "bytes=0-23"}).status == 206

    def login(email):
        page.get_by_role("button", name="Log out").click()
        visit("/Account/Login")
        page.locator("#Email").fill(email)
        page.locator("#Password").fill(admin_password if email == admin_email else password)
        page.locator("main button[type=submit]").click()

    def protected_post(path, values):
        token = page.locator("input[name=__RequestVerificationToken]").first.input_value()
        return page.request.post(path, form=dict(values, __RequestVerificationToken=token))

    assert "/Account/Login" in guest.get("/RentEstimate").url
    login(owner)
    assert page.request.get("/RentEstimate").status == 403
    visit("/PropertyOwner/CreateProperty")
    assert page.locator('#UnitId option[value="1"]').count() == 0
    visit("/PropertyOwner/EditProperty/1")
    assert page.locator("#UnitId").input_value() == "1"
    page.locator('[name=RemoveMedia][value="3"]').check()
    page.locator("main button[type=submit]").click()
    assert guest.get(image_url).status == 404, (
        page.url,
        page.locator("main").inner_text(),
        page.locator("input:invalid").evaluate_all("els=>els.map(el=>el.name)"),
    )
    page.get_by_role("button", name="Log out").click()
    visit("/Account/Login")
    page.locator("#Email").fill(admin_email)
    page.locator("#Password").fill(admin_password)
    page.locator("main button[type=submit]").click()
    visit("/Admin/Dashboard")
    help_question("মালিকের পরিচয় যাচাই", "/AccountReview")
    assert not page.locator("#notice-panel").is_visible()
    page.get_by_role("button", name="Notifications", exact=True).click()
    page.get_by_role("link", name="All notifications").click()
    page.locator("main").get_by_role("link", name="Garden apartment · Pending").click()
    assert "/Admin/ReviewProperty/1" in page.url
    page.once("dialog", lambda dialog: dialog.accept())
    page.get_by_role("button", name="Approve Property").click()
    assert guest.get(image_url).status == 200
    assert guest.get("/listing-media/3").status == 404
    guest_page = browser.new_page(base_url=base_url)
    guest_page.goto("/Properties?Area=Mirpur")
    guest_page.get_by_role("button", name="Save to wishlist").click()
    assert guest_page.locator("#account-prompt").is_visible()
    guest_page.close()

    login(tenant)
    visit("/Properties/Details/1")
    assert page.locator("#booking summary").is_visible()
    visit("/Properties")
    page.locator("article").filter(has_text="Garden apartment").get_by_role("link", name="Apply to book this home").click()
    assert page.locator("#booking").get_attribute("open") is not None
    application = page.locator('form[action="/Bookings/Apply"]')
    application.locator('[name=accepted]').check()
    application.locator("button").click()
    booking_url = page.url
    page.get_by_role("link", name="All activity for this home").click()
    assert "Test PropertyOwner" in page.locator("main").inner_text()
    page.get_by_label("Ask the owner").fill("Private question about water charges")
    page.get_by_role("button", name="Send inquiry").click()
    assert page.get_by_role("link", name="Pending · Open inquiry").is_visible()
    visit(booking_url)
    assert "Awaiting owner response" in page.locator("main").inner_text()
    login(owner)
    visit("/PropertyOwner/Dashboard")
    assert not page.locator("#notice-panel").is_visible()
    page.get_by_role("button", name="Notifications", exact=True).click()
    panel = page.locator("#notice-panel")
    panel.get_by_role("button", name="Mark all as read").click()
    panel.locator('[data-unread="false"]').wait_for()
    assert not page.locator(".notice-dot").is_visible()
    panel.get_by_role("link", name="All notifications").click()
    assert page.locator("main strong").filter(has_text="New").count() == 0
    page.get_by_role("link", name="Booking #1 · Tenant applied", exact=False).click()
    assert page.url == booking_url
    approve_booking = page.get_by_role("button", name="Confirm availability and request payment")
    if approve_booking.count():
        approve_booking.click()
        assert guest.get("/Properties/Details/1").status == 404
    else:
        assert "checkout must be enabled" in page.locator("main").inner_text()
    visit("/RentStatements")
    page.get_by_role("row").filter(has_text="1 / 1A").get_by_role("link", name="Rent history").click()
    report = page.locator("#rent-report")
    assert report.get_by_role("link", name="Booking #1").is_visible()
    assert report.get_by_text("No rent invoices have been issued for this selection.").is_visible()
    assert report.locator("[data-invoice]").count() == 0
    login(tenant)
    visit(booking_url)
    page.get_by_text("Close unpaid request", exact=True).first.click()
    cancel = page.locator('form').filter(has=page.get_by_role("button", name="Close unpaid request"))
    cancel.locator('[name=note]').fill("Changed plans")
    cancel.locator("button").click()
    assert "Cancelled" in page.locator("main").inner_text()
    visit("/Properties/Details/1")
    page.get_by_role("link", name="Compare rent with AI").click()
    assert page.locator("#Input_Neighborhood").input_value() == "mirpur"
    assert float(page.locator("#Input_Area").input_value()) == 850
    assert page.locator("#Input_Bedrooms").input_value() == "2"
    assert page.locator("#Input_Bathrooms").input_value() == "1"
    page.get_by_role("button", name="Estimate monthly rent").click()
    answer = page.locator(".estimate-answer")
    assert answer.locator("[data-estimate-bdt]").get_attribute("data-estimate-bdt") == "13056"
    assert "৳22,000" in answer.inner_text() and "৳8,944 above" in answer.inner_text()
    estimate_url = page.url
    page.reload()
    assert page.locator("[data-estimate-bdt]").is_visible()
    visit("/Properties")
    page.get_by_role("link", name="AI rent estimate", exact=True).click()
    page.locator("#Input_Neighborhood").select_option("dhanmondi")
    page.locator("#Input_Area").fill("1200")
    page.locator("#Input_Bedrooms").fill("3")
    page.locator("#Input_Bathrooms").fill("2")
    page.get_by_role("button", name="Estimate monthly rent").click()
    assert page.locator("[data-estimate-bdt]").get_attribute("data-estimate-bdt") == "27509"
    assert "Asking rent" not in page.locator(".estimate-answer").inner_text()
    invalid = page.request.post("/RentEstimate/Predict", form={
        "__RequestVerificationToken": page.locator('form[action*="Predict"] [name=__RequestVerificationToken]').input_value(),
        "Input.Neighborhood": "unknown", "Input.Area": "5", "Input.Bedrooms": "2", "Input.Bathrooms": "1",
    })
    assert "Choose a neighborhood" in invalid.text() and "Enter a value from" in invalid.text()
    visit("/Properties?Area=Mirpur")
    heart = page.get_by_role("button", name="Wishlist for Garden apartment")
    assert heart.get_attribute("aria-pressed") == "false"
    heart.click()
    page.wait_for_selector('.wishlist-toggle[aria-pressed="true"]')
    assert "Area=Mirpur" in page.url
    page.wait_for_function("""getComputedStyle(document.querySelector('[data-wishlist-form] svg')).fill === "rgb(201, 35, 70)" """)
    page.reload()
    assert heart.get_attribute("aria-pressed") == "true"
    visit("/SavedProperty")
    assert "Garden apartment" in page.locator("main").inner_text()
    visit("/Properties?Area=Mirpur")
    heart.click()
    page.wait_for_selector('.wishlist-toggle[aria-pressed="false"]')
    visit("/SavedProperty")
    assert "Garden apartment" not in page.locator("main").inner_text()

    visit("/PropertyInquiry/Create?propertyId=1")
    assert page.locator("main textarea").is_visible()
    visit("/PropertyInquiry")
    assert owner in page.locator(".contact-person").inner_text()
    visit("/ViewingRequest/Create?propertyId=1")
    page.locator("#RequestedDateTimeLocal").fill((today + timedelta(days=2)).strftime("%Y-%m-%dT14:00"))
    page.locator("#TenantMessage").fill("Private viewing note")
    page.locator("main button[type=submit]").click()
    visit("/ViewingRequest")
    assert owner in page.locator(".contact-person").inner_text()
    login(owner)
    # A second vacant unit on the same floor can have its own listing.
    visit("/RentalUnit/Create?floorId=1")
    for name, value in dict(UnitNumber="102", SizeInSqFt="700", StandardMonthlyRent="18000", Bedrooms="2", Bathrooms="1").items():
        page.locator("#" + name).fill(value)
    page.locator("main button[type=submit]").click()
    visit("/PropertyOwner/CreateProperty")
    assert page.locator('#UnitId option[value="2"]').count() == 1
    assert page.locator('#UnitId option[value="1"]').count() == 0
    for name, value in dict(Title="Second unit", Area="Mirpur", Address="42 Garden Road",
                            Description="Apartment on the same floor.", SizeInSqFt="700",
                            MonthlyRent="18000", Bedrooms="2", Bathrooms="1").items():
        page.locator("#" + name).fill(value)
    page.locator("#PropertyType").select_option("1")
    page.locator("#UnitId").select_option("2")
    # Submit the same valid form concurrently, as from two browser tabs.
    responses = page.locator('form[action*="CreateProperty"]').evaluate("""async form =>
        Promise.all([1, 2].map(async () => {
            const response = await fetch(form.action, { method: 'POST', body: new FormData(form) });
            return [response.status, response.redirected, await response.text()];
        }))""")
    assert sorted((status, redirected) for status, redirected, _ in responses) == [(200, False), (200, True)]
    assert "listing" in next(html for _, redirected, html in responses if not redirected).lower()
    visit("/PropertyOwner/Dashboard")
    second = page.locator("tr").filter(has_text="Second unit")
    assert second.count() == 1
    second.get_by_role("link", name="Edit").click()
    assert page.locator("#UnitId").input_value() == "2"
    blocked_edit = page.locator('form[action*="EditProperty"]').evaluate("""async form => {
        const data = new FormData(form);
        data.set('UnitId', '1');
        return (await fetch(form.action, {method: 'POST', body: data})).text();
    }""")
    assert "Choose a vacant unit without an existing listing" in blocked_edit
    visit("/PropertyOwner/Dashboard")
    page.once("dialog", lambda dialog: dialog.accept())
    second.get_by_role("button", name="Deactivate").click()
    visit("/PropertyOwner/CreateProperty")
    assert page.locator('#UnitId option[value="2"]').count() == 1
    assert page.locator('#UnitId option[value="1"]').count() == 0
    visit("/OwnerInquiry")
    assert tenant in page.locator(".contact-person").inner_text()
    page.locator("[name=replyContent]").fill("Private owner reply")
    page.get_by_role("button", name="Send Reply").click()
    for path in ["/OwnerViewingRequest", "/Messaging", "/Messaging/Details/1"]:
        visit(path)
        assert tenant in page.locator(".contact-person").inner_text()
    login(tenant)
    for path in ["/Messaging", "/Messaging/Details/1"]:
        visit(path)
        assert owner in page.locator(".contact-person").inner_text()
    visit("/Applications")
    page.get_by_role("link", name="Garden apartment · Test PropertyOwner").click()
    assert "Private owner reply" in page.locator("main").inner_text()
    assert "Viewing · " in page.locator("main").inner_text()
    for action in ["Open inquiry", "Open viewing appointment", "Open messages", "Open booking"]:
        assert page.get_by_role("link", name=action, exact=False).is_visible()
    assert page.request.get("/CommunicationOverview").status == 403
    visit("/Properties/Details/1")
    page.get_by_text("Report this listing").click()
    f = page.locator('form[action$="/Submit"]')
    f.locator("[name=reason]").fill("Incorrect area")
    f.locator("textarea").fill("Please check the address")
    f.locator("button").click()
    login(owner)
    visit("/PropertyOwner/Dashboard")
    page.locator("#site-menu").get_by_role("link", name="Rent and reports").click()
    assert page.get_by_role("link", name="Listed on Browse properties").get_attribute("href").endswith("/Properties/Details/1")
    assert page.locator("dt").filter(has_text="Active buildings").locator("..").locator("dd").inner_text() == "1"
    visit("/RentalDesk")
    page.get_by_text("Start a lease", exact=True).click()

    def fill_form(action, values):
        form = page.locator(f'form[action$="/{action}"]')
        for k, v in values.items():
            el = form.locator(f'[name="{k}" i]')
            if el.evaluate("e=>e.tagName") == "SELECT":
                el.select_option(value=v)
            elif el.get_attribute("type") == "checkbox":
                el.set_checked(bool(v))
            else:
                el.fill(v)
        form.locator("button").click()
        assert not page.locator("main [role=alert]").count(), page.locator(
            "main"
        ).inner_text()

    previous_month = today.replace(day=1) - timedelta(days=1)
    fill_form(
        "Start",
        dict(
            unitId="1",
            tenantEmail=tenant,
            start=previous_month.strftime("%Y-%m-01"),
            rent="18000",
            deposit="18000",
            dueDay="5",
        ),
    )
    assert guest.get("/Properties/Details/1").status == 404
    assert guest.get(image_url).status == 404
    visit("/OwnerViewingRequest")
    assert not page.locator('form[action*="/Accept"]').count()
    blocked_viewing = page.request.post("/OwnerViewingRequest/Accept", form={
        "__RequestVerificationToken": page.locator('input[name=__RequestVerificationToken]').first.input_value(),
        "requestId": "1",
    })
    assert "no longer available for viewings" in blocked_viewing.text()
    visit("/RentalDesk")
    assert page.get_by_text("Issue monthly invoice", exact=True).count() == 0
    assert "before issuing a new invoice" in protected_post("/RentalDesk/Bill",
        {"leaseId": "1", "month": today.strftime("%Y-%m")}).text()
    assert "to enable automatic invoices" in protected_post("/RentalDesk/Terms",
        {"leaseId": "1", "automaticRent": "true"}).text()
    visit("/Subscriptions")
    page.get_by_role("button", name="Start 30-day free trial").click()
    trial_end = (today + timedelta(days=29)).strftime("%d %b %Y")
    assert "Active through " + trial_end in page.locator("main").inner_text()
    assert "already been used" in protected_post("/Subscriptions/Trial", {}).text()
    assert protected_post("/Subscriptions/Merchant", {"number":"01700000000"}).status == 403
    visit("/RentalDesk")
    page.get_by_text("Agreement, renewal and deposit").click()
    fill_form(
        "Terms",
        dict(
            agreedUntil=(today + timedelta(days=20)).strftime("%Y-%m-%d"),
            depositObligations="Refund after inspection",
        ),
    )
    visit("/Portfolio")
    page.get_by_text("Add building expense").click()
    fill_form(
        "Expense",
        dict(
            incurredOn=today.strftime("%Y-%m-%d"),
            description="Cleaning supplies",
            amount="800",
        ),
    )
    page.get_by_text("Share an expense equally across leases").click()
    fill_form("Allocate", dict(expenseId="1", month=today.strftime("%Y-%m")))
    page.get_by_text("Manage building access").click()
    fill_form("Assign", dict(email=tenant, accounts=True, repairs=True))
    visit("/RentalDesk")
    page.get_by_text("Issue monthly invoice").click()
    page.get_by_text("Metered electricity").click()
    fill_form(
        "Bill",
        dict(
            water="500",
            gas="1000",
            electricity="0",
            service="0",
            previous="100",
            current="200",
            rate="12",
        ),
    )
    assert "21,500.00" in page.locator("main").inner_text()
    page.get_by_text("Record a received payment").click()
    fill_form("Confirm", dict(amount="10000", reference="Cash receipt 100 · ভাড়া"))
    assert "11,500.00" in page.locator("main").inner_text()
    assert "10000.00,11500.00" in page.request.get("/RentalDesk/Export").text()
    page.get_by_text("Issue monthly invoice").click()
    fill_form("Bill", dict(month=previous_month.strftime("%Y-%m"), water="0", gas="0", electricity="0", service="250"))
    visit("/RentStatements")
    assert page.locator("dt").filter(has_text="Occupied units").locator("..").locator("dd").inner_text() == "1"
    assert page.get_by_role("link", name="Listed on Browse properties").count() == 0
    page.get_by_role("row").filter(has_text="1 / 102").get_by_role("link", name="Rent history").click()
    assert page.get_by_text("No bookings, leases or rent invoices", exact=False).is_visible()
    visit("/RentStatements?period=Month&month=2020-01&tenant=missing")
    page.get_by_role("row").filter(has_text="1 / 1A").get_by_role("link", name="Rent history").click()
    form = page.locator("#statement-search")
    assert form.get_by_label("Search by").input_value() == "All"
    form.get_by_label("Billing month / start month").wait_for(state="hidden")
    assert not form.get_by_label("Tenant name or exact email").input_value()
    full = page.locator("#rent-report")
    assert full.locator("[data-statement-month]").count() == 2
    assert full.get_by_role("link", name="Booking #1").is_visible()
    assert full.get_by_text("Lease #1", exact=False).is_visible()
    assert "Cancelled" in full.inner_text() and "Cash receipt 100" in full.inner_text()
    with page.expect_download() as all_history:
        full.get_by_role("button", name="Download PDF", exact=True).click()
    if which("pdftotext"):
        pdf_text = check_output(["pdftotext", "-layout", str(all_history.value.path()), "-"]).decode()
        assert all(term in pdf_text for term in ["Booking #1", "Lease #1", "Cash receipt 100"])

    form.get_by_label("Search by").select_option("Range")
    form.get_by_label("Billing month / start month").fill(previous_month.strftime("%Y-%m"))
    form.get_by_label("End month").fill(today.strftime("%Y-%m"))
    form.get_by_label("Tenant name or exact email").fill(tenant)
    form.get_by_label("Building", exact=True).select_option("1")
    form.get_by_label("Unit", exact=True).select_option("1")
    form.get_by_role("button", name="Show history").click()
    report = page.locator("#rent-report")
    assert report.locator("[data-statement-month]").count() == 2
    totals = report.locator("[data-total]").inner_text()
    assert all(amount in totals for amount in ["39,750.00", "10,000.00", "29,750.00"])
    assert all(line in report.inner_text() for line in ["Water", "Gas", "Meter", "Service fee", "Shared building expense", "Cash receipt 100"])
    with TemporaryDirectory() as tmp:
        for button, filename in [(report.get_by_role("button", name="Download PDF", exact=True), "all"),
                                 (report.get_by_role("button", name="Download month PDF").first, "month")]:
            with page.expect_download() as result:
                button.click()
            path = Path(tmp) / (filename + ".pdf")
            result.value.save_as(path)
            assert path.read_bytes().startswith(b"%PDF-")
            if which("pdftotext"):
                rendered = check_output(["pdftotext", "-layout", str(path), "-"]).decode()
                assert "Service fee" in rendered and "18,250.00" in rendered
                assert ("Cash receipt 100" in rendered) == (filename == "all")
                assert ("39,750.00" in rendered) == (filename == "all")
    page.evaluate("window.print = () => { window.statementPrintRequested = true; }")
    report.get_by_role("button", name="Print statement").click()
    assert page.evaluate("window.statementPrintRequested")
    page.emulate_media(media="print")
    assert not form.is_visible() and not page.locator("header").is_visible()
    assert report.locator("[data-invoice]").last.is_visible()
    with TemporaryDirectory() as tmp:
        path = Path(tmp) / "print.pdf"
        page.pdf(path=path, prefer_css_page_size=True)
        if which("pdftotext"):
            printed = check_output(["pdftotext", "-layout", str(path), "-"]).decode()
            assert all(s in printed for s in ["39,750.00", "Service fee", "Cash receipt 100"])
            assert "Current inventory" not in printed
    page.emulate_media(media="screen")
    visit("/RentStatements?period=Year&year=" + str(today.year))
    assert report.locator("[data-invoice]").count() == (2 if previous_month.year == today.year else 1)
    visit("/RentStatements?period=Day&paymentDate=" + today.strftime("%Y-%m-%d"))
    assert report.locator("[data-invoice]").count() == 1
    assert "10,000.00" in report.locator("[data-total]").last.inner_text()
    visit("/RentStatements?tenant=nobody-matches")
    assert report.get_by_text("No issued invoices match this search.").is_visible()
    visit("/RentStatements?period=Range&month=2025-12&endMonth=2025-01")
    assert page.get_by_text("Choose a valid period.", exact=False).is_visible()
    login(tenant)
    visit("/Tenant/Dashboard")
    page.locator('main a[href="/Tenant/RentalHistory"]').click()
    current_home = page.get_by_role("heading", name="Current home", exact=True).locator("..")
    stay_days = (today.date() - previous_month.date().replace(day=1)).days + 1
    for label in ["Garden Court", "Test PropertyOwner", "18,000.00", f"{stay_days} days including today"]:
        assert label in current_home.inner_text()
    assert page.request.get("/RentStatements").status == 403
    assert page.request.get("/ViewingRequest/Create?propertyId=1").status == 404
    for history in ["/ViewingRequest", "/PropertyInquiry"]:
        visit(history)
        assert page.locator('main a[href="/Properties/Details/1"]').count() == 0
    visit("/RentalDesk")
    assert "11,500.00" in page.locator("main").inner_text()
    assert "10,000.00" in page.request.get("/RentalDesk/Receipt/1").text()
    assert "Cleaning supplies" in page.request.get("/BuildingAccounts/Export/1").text()
    fill_form("RequestRepair", dict(description="Kitchen tap is leaking"))
    visit("/AssignedRepairs")
    assert "Kitchen tap is leaking" in page.locator("main").inner_text()
    fill_form("Start", {})
    assert "In progress" in page.locator("main").inner_text()
    visit("/Documents")
    f = page.locator('form[action$="/Upload"]')
    f.locator("[type=file]").set_input_files(fixtures / "plan.pdf")
    f.locator("[name=consent]").check()
    f.locator("button").click()
    assert page.request.get("/Documents/Download/1").body().startswith(b"%PDF-")
    login(owner)
    visit("/RentalDesk")
    fill_form("CompleteRepair", dict(expense="450"))
    assert "450.00" in page.locator("main").inner_text()
    assert page.request.get("/Documents/Download/1").status == 404
    visit("/Portfolio")
    assert "1,250.00" in page.locator("main").inner_text()
    fill_form("Revoke", {})
    login(tenant)
    assert page.request.get("/BuildingAccounts/Export/1").status == 404
    page.get_by_role("button", name="Log out").click()
    visit("/Account/Login")
    page.locator("#Email").fill(admin_email)
    page.locator("#Password").fill(admin_password)
    page.locator("main button[type=submit]").click()
    visit("/Documents")
    page.get_by_role("button", name="Accept for profile").click()
    for kind in ["Conversations", "Inquiries", "Viewings"]:
        visit("/CommunicationOverview?kind=" + kind)
        rendered = page.locator("main").inner_text()
        assert all(value in rendered for value in [tenant, owner, "Test Tenant", "Test PropertyOwner", "Garden apartment"])
        assert all(value not in rendered for value in ["Private owner reply", "Private viewing note", "Private question about water charges"])
    assert page.request.get("/Applications").status == 403
    assert page.request.get("/Messaging/Details/1").status == 403
    visit("/ListingReports")
    page.locator("[name=remarks]").fill("Address checked")
    page.get_by_role("button", name="Mark resolved").click()
    visit("/Subscriptions")
    fill_form("Merchant", dict(number="01700000000"))
    login(owner)
    visit("/Subscriptions")
    next_start = (today.date().replace(day=28) + timedelta(days=4)).replace(day=1)
    next_end = (next_start.replace(day=28) + timedelta(days=4)).replace(day=1) - timedelta(days=1)
    request_month = {"recipientId": "1", "renewalMonth": next_start.isoformat()}
    pay = page.get_by_role("button", name="Pay ৳199 with bKash")
    if today.date() >= next_start - timedelta(days=3) and today.date() + timedelta(days=29) < next_end:
        pay.click()
        fill_form("Submit", dict(transactionId="aaa2222222"))
        assert "Awaiting verification" in page.locator("main").inner_text()
        assert "open payment" in protected_post("/Subscriptions/StartManual", request_month).text()
        assert protected_post("/Subscriptions/Approve", {"id":"1","verified":"true"}).status == 403
        login(admin_email)
        visit("/Subscriptions")
        page.get_by_text("Return for correction", exact=True).click()
        fill_form("Reject", dict(reason="Check the transaction ID on your receipt."))
        login(owner)
        visit("/Subscriptions")
        assert "Check the transaction ID on your receipt." in page.locator("main").inner_text()
        page.get_by_text("Correct a receipt for money already sent", exact=True).click()
        fill_form("Submit", dict(transactionId="abc2222222"))
        login(admin_email)
        visit("/Subscriptions")
        assert "Match the amount" in protected_post("/Subscriptions/Approve", {"id":"2"}).text()
        approval = page.locator('form[action$="/Approve"]')
        approval.locator("[name=verified]").check()
        # Two admin tabs verifying the same transfer must grant exactly one calendar month.
        results = approval.evaluate("""async form => Promise.all([1, 2].map(async () =>
            (await fetch(form.action, {method: 'POST', body: new FormData(form)})).status))""")
        assert results == [200, 200]
        visit("/Subscriptions")
        assert "৳199 confirmed" in page.locator("main").inner_text()
        assert "already been reviewed" in protected_post("/Subscriptions/Approve", {"id":"2", "verified":"true"}).text()
        login(owner)
        visit("/Subscriptions")
        assert next_end.strftime("%d %b %Y") in page.locator("main").inner_text()
        assert "already been recorded" in protected_post("/Subscriptions/StartManual", request_month).text()
    else:
        assert pay.count() == 0
        response = protected_post("/Subscriptions/StartManual", request_month).text()
        assert "already covers" in response or "opens on" in response
    visit("/Building/Create")
    for key, value in [
        ("Name", "Second building"),
        ("Area", "Mirpur"),
        ("Address", "1 Garden Road"),
    ]:
        page.locator("#" + key).fill(value)
    page.locator("main button[type=submit]").click()
    assert "Second building" in page.locator("main").inner_text()
    assert page.request.get("/Tenant/RentalHistory").status == 403
    page.get_by_role("button", name="Log out").click()
    visit("/Account/Register")
    page.locator("#FullName").fill("Independent tenant")
    page.locator("#Email").fill(f"other-{secrets.token_hex(4)}@example.test")
    page.locator("#Password").fill(password)
    page.locator("#ConfirmPassword").fill(password)
    page.locator("#MobileNumber").fill("01700000003")
    page.locator("#RegistrationConsent").check()
    page.locator("main button[type=submit]").click()
    visit("/Tenant/RentalHistory?tenantId=1")
    assert "Garden Court" not in page.locator("main").inner_text()
    assert "No completed tenancies yet." in page.locator("main").inner_text()
    assert page.request.get("/Subscriptions").status == 403
    assert page.request.get(estimate_url).status == 404
    assert page.request.get("/RentEstimate?listingId=1").status == 404
    assert page.request.get("/Messaging/Details/1").status == 404
    assert page.request.get("/RentalDesk/Receipt/1").status == 404
    assert page.request.get("/Documents/Download/1").status == 404
    assert page.request.get("/BuildingAccounts/Export/1").status == 404
    visit("/RentalDesk")
    assert "no leases for this account" in page.locator("main").inner_text()
    print(
        "Access, private documents, review, allocation, meter billing, subscription verification and scoped accounting passed."
    )
    print(
        "Owner listing with map, image, MP4, moderation, gallery, range playback, lease, itemized bill, partial payment, receipt, export and maintenance passed."
    )
    page.get_by_role("button", name="Log out").click()
    visit("/Account/Register")
    page.locator("#FullName").fill("Independent owner")
    page.locator("#Email").fill(f"other-owner-{secrets.token_hex(4)}@example.test")
    page.locator("#Password").fill(password)
    page.locator("#ConfirmPassword").fill(password)
    page.locator("#MobileNumber").fill("01700000004")
    page.locator("#RegistrationConsent").check()
    page.locator("#AccountType").select_option("PropertyOwner")
    page.locator("main button[type=submit]").click()
    visit("/RentStatements")
    assert "Garden Court" not in page.locator("main").inner_text()
    assert page.request.get("/RentStatements?buildingId=1").status == 404
    assert page.request.get("/RentStatements?unitId=1&period=All").status == 404
    print("Owner inventory, date and tenant filters, monthly and combined PDFs, printing and owner isolation passed.")
    visit("/Subscriptions")
    assert "ABC2222222" not in page.locator("main").inner_text()
    assert "Open your bKash request" in protected_post("/Subscriptions/Submit", {"id":"1","transactionId":"ABC2222222"}).text()

    login(owner)
    visit("/RentalDesk")
    page.get_by_text("Record move-out", exact=True).click()
    fill_form("End", dict(end=today.strftime("%Y-%m-%d")))
    login(tenant)
    visit("/Tenant/RentalHistory")
    assert "No current lease" in page.locator("main").inner_text()
    history = page.get_by_role("heading", name="Past homes", exact=True).locator("..")
    assert "Garden Court" in history.inner_text() and f"{stay_days} days including move-out day" in history.inner_text()
    print("Tenant current home, move-out history and tenant isolation passed.")

    # A suspension must also revoke an already-issued tenant cookie.
    staff = browser.new_page(base_url=base_url)
    staff.goto("/Account/Login")
    staff.locator("#Email").fill(admin_email)
    staff.locator("#Password").fill(admin_password)
    staff.locator("main button[type=submit]").click()
    staff.goto("/AccountReview")
    staff.get_by_label("Name or email").fill(tenant)
    staff.get_by_role("button", name="Search", exact=True).click()
    staff.locator("main article a").first.click()
    staff.get_by_label("Reason for account decision").fill("Verified test incident")
    staff.get_by_role("button", name="Suspend account").click()
    assert "/Account/Login" in page.request.get("/Bookings").url
    staff.get_by_label("Reason for account decision").fill("Appeal reviewed")
    staff.get_by_role("button",name="Restore account access").click()
    assert "Appeal reviewed" in staff.locator("main").inner_text()
    staff.close()
    print("Online booking application, review, account suspension, existing-session revocation and restoration passed.")
