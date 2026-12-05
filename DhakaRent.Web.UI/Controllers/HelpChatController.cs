using System.Text.Json;
using DhakaRent.Web.UI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DhakaRent.Web.UI.Controllers;

[AllowAnonymous, AutoValidateAntiforgeryToken, EnableRateLimiting("help-chat")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class HelpChatController(HelpLibrary library, IConfiguration configuration, IHttpClientFactory clients) : Controller
{
    [HttpPost, RequestSizeLimit(8192)]
    public async Task<IActionResult> Answer(string question, string language, string? previous,
        string[] candidates, CancellationToken cancel)
    {
        var model = configuration["HelpChat:Model"];
        if (string.IsNullOrWhiteSpace(model)) return NoContent();
        if (string.IsNullOrWhiteSpace(question) || question.Length > 500 || language is not ("en" or "bn") ||
            candidates.Length is < 1 or > 5) return BadRequest();
        var role = User.IsInRole("Admin") ? "admin" : User.IsInRole("PropertyOwner") ? "owner" :
            User.IsInRole("Tenant") ? "tenant" : "guest";
        var articles = candidates.Append(previous ?? "").Distinct().Where(library.Guides.ContainsKey)
            .Select(id => library.Guides[id]).Select(g => new { g.Id, g.Roles, Title = g.Title[language], Steps = g.Steps[language] }).ToList();
        if (articles.Count == 0) return NoContent();
        const string instructions = """
            You are the DhakaRent site help assistant. Answer only questions about using DhakaRent.
            Use only the supplied help articles. Never invent a menu, payment amount, contact or account status.
            Explain the relevant steps for the visitor's role. If another role must act, say which role.
            For follow-ups use the previous topic if relevant. Never request passwords or payment credentials.
            Reply in the requested language. Return JSON with topic (one supplied article Id) and steps
            (1 to 5 short plain-text strings). When the articles do not answer the question, return empty steps.
            """;
        var context = JsonSerializer.Serialize(new { role, language, previous, question, articles });
        var request = new { model, stream = false, format = "json", options = new { temperature = 0, num_predict = 480 },
            messages = new[] { new { role = "system", content = instructions }, new { role = "user", content = context } } };
        try
        {
            using var response = await clients.CreateClient("help-model").PostAsJsonAsync("api/chat", request, cancel);
            if (!response.IsSuccessStatusCode) return NoContent();
            var payload = await response.Content.ReadFromJsonAsync<ModelResponse>(cancel);
            if (payload?.Message?.Content is not { Length: > 0 } content) return NoContent();
            var answer = JsonSerializer.Deserialize<HelpAnswer>(content, JsonSerializerOptions.Web);
            if (answer?.Steps is not { Length: >= 1 and <= 5 } || !articles.Any(g => g.Id == answer.Topic) ||
                answer.Steps.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 700)) return NoContent();
            return Json(answer);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException ||
            error is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            return NoContent();
        }
    }

    private sealed record ModelMessage(string? Content);
    private sealed record ModelResponse(ModelMessage? Message);
    private sealed record HelpAnswer(string Topic, string[] Steps);
}
