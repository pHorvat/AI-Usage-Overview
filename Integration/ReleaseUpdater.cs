using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace AIUsageOverview;

internal sealed record ReleaseUpdate(Version Version, Uri ReleasePage, string AssetName);
internal enum ReleaseEdition { Portable, Lite }

internal static class ReleaseUpdater
{
    private const string Repository = "pHorvat/AI-Usage-Overview";
    private static readonly HttpClient Client = CreateClient();
    private static readonly string[] LegacyNames = ["CodexUsageNotch.exe", "CodexUsageNotch-lite.exe"];
    public static bool IsLegacyName(string executable) => LegacyNames.Contains(Path.GetFileName(executable), StringComparer.OrdinalIgnoreCase);
    internal static ReleaseEdition InstalledEdition => typeof(ReleaseUpdater).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(attribute => attribute.Key == "UsageOverviewEdition" && attribute.Value == "Portable") ? ReleaseEdition.Portable : ReleaseEdition.Lite;
    internal static string AssetName(ReleaseEdition edition) => edition == ReleaseEdition.Lite ? "AIUsageOverview-lite.exe" : "AIUsageOverview.exe";

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AIUsageOverview", "2.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static async Task<ReleaseUpdate?> CheckAsync(Version installed, CancellationToken token)
    {
        using var response = await Client.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        return Parse(document.RootElement, AssetName(InstalledEdition), installed);
    }

    internal static ReleaseUpdate? Parse(JsonElement release, string edition, Version installed)
    {
        if (release.ValueKind != JsonValueKind.Object || !release.TryGetProperty("tag_name", out var tagValue) ||
            tagValue.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Release metadata is missing its version.");
        var tag = tagValue.GetString();
        if (tag is null || !System.Text.RegularExpressions.Regex.IsMatch(tag, @"^v[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?$") ||
            !Version.TryParse(tag[1..], out var version))
            throw new InvalidDataException("Release metadata has an invalid version.");
        if (version <= installed) return null;
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The update has no download list.");

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object || !asset.TryGetProperty("name", out var name) ||
                name.ValueKind != JsonValueKind.String || name.GetString() != edition ||
                !asset.TryGetProperty("browser_download_url", out var urlValue) || urlValue.ValueKind != JsonValueKind.String ||
                !asset.TryGetProperty("digest", out var digestValue) || digestValue.ValueKind != JsonValueKind.String) continue;
            var expectedUrl = $"https://github.com/{Repository}/releases/download/{tag}/{edition}";
            if (urlValue.GetString() != expectedUrl) continue;
            var digest = digestValue.GetString();
            if (digest is null || !System.Text.RegularExpressions.Regex.IsMatch(digest, @"^sha256:[0-9a-fA-F]{64}$")) continue;
            return new ReleaseUpdate(version, new Uri($"https://github.com/{Repository}/releases/tag/{tag}"), edition);
        }
        throw new InvalidDataException("The update has no verified download for the installed edition.");
    }
}
