using System.Globalization;
using DhakaRent.DataAccess.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;
using DhakaRent.Entities.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace DhakaRent.Web.UI.Services;

public enum GatewayResult { Unconfirmed, Paid, Closed, Review }

public class SslCommerzGateway(HttpClient client, IConfiguration config, ApplicationDbContext? db = null, IDataProtectionProvider? protection = null)
{
    // One request must use one store and mode throughout initiation or settlement.
    private readonly string mode = config["SslCommerz:Mode"] ?? "Sandbox";
    private readonly string? storeId = config["SslCommerz:StoreId"];
    private readonly string? password = config["SslCommerz:StorePassword"];
    private readonly string? baseUrl = config["SslCommerz:PublicBaseUrl"];
    private readonly bool configured = config.GetValue<bool>("SslCommerz:Enabled");
    public string? StoreId => storeId;
    internal const string RentalStorePurpose = "DhakaRent.OwnerGatewayStore.v1";
    public async Task<SslCommerzGateway> ForRentalAsync(RentalBooking booking)
    {
        if (!booking.DirectTerms || (booking.Sandbox ?? Sandbox)) return this;
        var store = db == null ? null : await db.Set<OwnerGatewayStore>().AsNoTracking()
            .Where(s => s.OwnerId == booking.OwnerId && (booking.MerchantStore == null || s.StoreId == booking.MerchantStore))
            .OrderByDescending(s => s.UpdatedUtc).ThenByDescending(s => s.Id).FirstOrDefaultAsync();
        string? secret = null;
        if (store != null && protection != null)
        {
            try { secret = protection.CreateProtector(RentalStorePurpose, store.OwnerId, store.StoreId).Unprotect(store.ProtectedPassword); }
            catch (System.Security.Cryptography.CryptographicException) { /* The owner can reconnect after key loss. */ }
        }
        var id = store?.StoreId;
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SslCommerz:Enabled"] = configured.ToString(), ["SslCommerz:Mode"] = mode,
            ["SslCommerz:PublicBaseUrl"] = baseUrl, ["SslCommerz:StoreId"] = id, ["SslCommerz:StorePassword"] = secret
        }).Build();
        return new SslCommerzGateway(client, settings);
    }
    public bool Sandbox => mode == "Sandbox";
    private string Host => Sandbox ? "sandbox.sslcommerz.com" : "securepay.sslcommerz.com";
    public bool Enabled => configured && mode is ("Sandbox" or "Live") &&
        !string.IsNullOrWhiteSpace(storeId) && !string.IsNullOrWhiteSpace(password) &&
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;

    public bool IsHostedUrl(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Host == Host;

    public Task<string?> StartAsync(AccountingPayment p, string name, string email, string phone, string address, string city)
        => CheckoutAsync(p.TransactionId, p.Amount, false, name, email, phone, address, city);

    public async Task<string?> CheckoutAsync(string reference, decimal amount, bool booking, string name, string email,
        string phone, string address, string city, string? product = null)
    {
        var root = baseUrl!.TrimEnd('/') + (booking ? "/Bookings/" : "/SslPayment/");
        var fields = Credentials();
        fields["total_amount"] = amount.ToString(CultureInfo.InvariantCulture);
        fields["currency"] = "BDT";
        fields["emi_option"] = "0";
        fields["tran_id"] = reference;
        fields["success_url"] = fields["fail_url"] = fields["cancel_url"] = root + "Return";
        fields["ipn_url"] = root + "Notify";
        fields["cus_name"] = name;
        fields["cus_email"] = email;
        fields["cus_phone"] = phone;
        fields["cus_add1"] = address;
        fields["cus_city"] = city;
        fields["cus_country"] = "Bangladesh";
        fields["shipping_method"] = "NO";
        fields["num_of_item"] = "1";
        fields["product_name"] = booking ? product ?? "Residential booking advance" : "Monthly rent accounting";
        fields["product_category"] = booking ? "Rental deposit" : "Subscription";
        fields["product_profile"] = "non-physical-goods";
        using var content = new FormUrlEncodedContent(fields);
        using var response = await client.PostAsync($"https://{Host}/gwprocess/v4/api.php", content);
        using var data = await ReadAsync(response);
        var url = Field(data.RootElement, "GatewayPageURL");
        return Field(data.RootElement, "status") == "SUCCESS" && IsHostedUrl(url) && url!.Length <= 2048 ? url : null;
    }

    private Dictionary<string,string> Credentials() => new()
    {
        ["store_id"] = storeId!, ["store_passwd"] = password!
    };

    private static string? Field(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var item) ? item.ToString() : null;

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Payment provider unavailable.");
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
    }



    private async Task<JsonDocument> QueryAsync(
        string endpoint, string key, string value)
    {
        var fields = Credentials();
        fields["format"] = "json";
        fields["v"] = "1";
        fields[key] = value;

        using var response = await client.GetAsync(
            QueryHelpers.AddQueryString(
                $"https://{Host}/validator/api/{endpoint}",
                fields!));

        return await ReadAsync(response);
    }



    public Task<GatewayResult> VerifyAsync(AccountingPayment p, string? validationId)
        => VerifyAsync(p.TransactionId, p.Amount, validationId);

    public async Task<GatewayResult> VerifyAsync(string reference, decimal expectedAmount, string? validationId)
    {
        if (string.IsNullOrEmpty(validationId))
        {
            using var lookup = await QueryAsync("merchantTransIDvalidationAPI.php", "tran_id", reference);
            if (lookup.RootElement.ValueKind != JsonValueKind.Object || !lookup.RootElement.TryGetProperty("element", out var rows) || rows.ValueKind != JsonValueKind.Array)
                return GatewayResult.Unconfirmed;
            var closed = false;
            foreach (var row in rows.EnumerateArray())
            {
                if (Field(row, "tran_id") != reference) continue;
                if (Field(row, "status") is "VALID" or "VALIDATED")
                {
                    validationId = Field(row, "val_id");
                    if (!string.IsNullOrEmpty(validationId)) break;
                }
                closed |= Field(row, "status") is "FAILED" or "CANCELLED" or "EXPIRED";
            }
            if (string.IsNullOrEmpty(validationId)) return closed ? GatewayResult.Closed : GatewayResult.Unconfirmed;
        }
        using var validated = await QueryAsync("validationserverAPI.php", "val_id", validationId);
        var result = validated.RootElement;
        // The validation API can also report the original transaction currency as currency_type.
        var currency = Field(result, "currency");
        var originalCurrency = Field(result, "currency_type");
        if (Field(result, "status") is not ("VALID" or "VALIDATED") ||
            Field(result, "tran_id") != reference || Field(result, "val_id") != validationId ||
            (currency ?? originalCurrency) != "BDT" || originalCurrency is not (null or "" or "BDT") || !decimal.TryParse(Field(result, "amount"), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var amount) || amount != expectedAmount)
            return GatewayResult.Unconfirmed;
        return Field(result, "risk_level") == "0" ? GatewayResult.Paid : GatewayResult.Review;
    }
}
