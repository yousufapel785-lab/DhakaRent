using System.Text.Json;

namespace DhakaRent.Web.UI.Services;

public sealed record HelpGuide(string Id, string[] Roles, Dictionary<string, string> Title,
    Dictionary<string, string[]> Steps);

public sealed class HelpLibrary
{
    public IReadOnlyDictionary<string, HelpGuide> Guides { get; }

    public HelpLibrary(IWebHostEnvironment environment)
    {
        using var file = environment.WebRootFileProvider.GetFileInfo("help/guides.json").CreateReadStream();
        var guides = JsonSerializer.Deserialize<List<HelpGuide>>(file, JsonSerializerOptions.Web)!;
        Guides = guides.ToDictionary(g => g.Id);
    }
}
