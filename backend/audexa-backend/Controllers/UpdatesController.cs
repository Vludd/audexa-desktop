using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;

namespace audexa_backend.Controllers;

[ApiController]
[Route("api/updates")]
public sealed partial class UpdatesController : ControllerBase
{
    private const string ManifestUrl =
        "https://github.com/Vludd/audexa-desktop/releases/latest/download/latest.json";

    private const string ReleaseBaseUrl =
        "https://github.com/Vludd/audexa-desktop/releases/download/";

    private const string ReleasesApiUrl =
        "https://api.github.com/repos/Vludd/audexa-desktop/releases?per_page=100";

    private static readonly HttpClient HttpClient = CreateHttpClient();
    private static readonly SemaphoreSlim ReleaseNotesLock = new(1, 1);
    private static string? cachedReleaseNotes;
    private static string? cachedReleaseNotesKey;
    private static DateTimeOffset releaseNotesCacheExpiresAt;

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Audexa-Updater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    [GeneratedRegex("^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Regex();

    [HttpGet("check")]
    [ProducesResponseType<UpdateCheckResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<UpdateCheckResponse>> Check(
        CancellationToken cancellationToken)
    {
        ReleaseManifest? manifest;

        try
        {
            using var response = await HttpClient.GetAsync(
                ManifestUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            response.EnsureSuccessStatusCode();

            await using var stream =
                await response.Content.ReadAsStreamAsync(cancellationToken);

            manifest = await JsonSerializer.DeserializeAsync<ReleaseManifest>(
                stream,
                new JsonSerializerOptions(JsonSerializerDefaults.Web),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (
            ex is HttpRequestException or
            TaskCanceledException or
            JsonException)
        {
            return Problem(
                statusCode: StatusCodes.Status502BadGateway,
                title: "Could not retrieve update information.",
                detail: "Check your internet connection and try again.");
        }

        if (!IsValidManifest(manifest, out var latestVersion))
        {
            return Problem(
                statusCode: StatusCodes.Status502BadGateway,
                title: "Invalid update manifest.");
        }

        var currentVersionText = GetCurrentVersion();

        if (!Version.TryParse(currentVersionText, out var currentVersion))
        {
            return Problem(
                statusCode: StatusCodes.Status500InternalServerError,
                title: "Could not determine the current Audexa version.");
        }

        var packageUrl = manifest!.PackageUrl!;
        var sha256 = manifest.Sha256!;

        var releaseNotes = await GetReleaseNotesAsync(
            currentVersion,
            latestVersion,
            manifest.ReleaseNotes ?? string.Empty,
            cancellationToken);

        return Ok(new UpdateCheckResponse(
            CurrentVersion: currentVersionText,
            LatestVersion: manifest.Version!,
            UpdateAvailable: latestVersion > currentVersion,
            ReleaseNotes: releaseNotes,
            PackageUrl: packageUrl,
            Sha256: sha256.ToLowerInvariant()));
    }


    private static async Task<string> GetReleaseNotesAsync(
        Version currentVersion,
        Version latestVersion,
        string fallback,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"{currentVersion}|{latestVersion}";

        await ReleaseNotesLock.WaitAsync(cancellationToken);
        try
        {
            if (cachedReleaseNotes is not null &&
                cachedReleaseNotesKey == cacheKey &&
                DateTimeOffset.UtcNow < releaseNotesCacheExpiresAt)
            {
                return cachedReleaseNotes;
            }

            try
            {
                using var response = await HttpClient.GetAsync(
                    ReleasesApiUrl,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);
                response.EnsureSuccessStatusCode();

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                var releases = await JsonSerializer.DeserializeAsync<List<GitHubRelease>>(
                    stream,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web),
                    cancellationToken);

                var notes = (releases ?? [])
                    .Where(release =>
                        !release.Draft &&
                        !release.Prerelease &&
                        TryParseTag(release.TagName, out var version) &&
                        version > currentVersion &&
                        version <= latestVersion)
                    .Select(release => new
                    {
                        Release = release,
                        Version = ParseTag(release.TagName)
                    })
                    .OrderBy(item => item.Version)
                    .Select(item =>
                    {
                        var body = string.IsNullOrWhiteSpace(item.Release.Body)
                            ? "Подробное описание изменений отсутствует."
                            : item.Release.Body.Trim();

                        // The workflow may already include the release title in its body.
                        // The aggregator adds its own version heading, so remove a duplicate.
                        var duplicateTitlePattern =
                            $@"^#\s+Audexa\s+v?{Regex.Escape(item.Release.TagName ?? string.Empty)}\s*(?:\r?\n|$)";
                        body = Regex.Replace(
                            body,
                            duplicateTitlePattern,
                            string.Empty,
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).TrimStart();

                        return $"## Audexa {item.Release.TagName}\n" +
                               (item.Release.PublishedAt is not null
                                   ? $"_{item.Release.PublishedAt.Value:yyyy-MM-dd}_\n\n"
                                   : "\n") +
                               body +
                               (string.IsNullOrWhiteSpace(item.Release.HtmlUrl)
                                   ? string.Empty
                                   : $"\n\n[GitHub Release]({item.Release.HtmlUrl})");
                    });

                var result = string.Join("\n\n---\n\n", notes);
                if (string.IsNullOrWhiteSpace(result))
                    result = fallback;

                cachedReleaseNotes = result;
                cachedReleaseNotesKey = cacheKey;
                releaseNotesCacheExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10);
                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (
                ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                // Release notes are supplemental: update checks must still work
                // when GitHub's Releases API is temporarily unavailable.
                return fallback;
            }
        }
        finally
        {
            ReleaseNotesLock.Release();
        }
    }

    private static bool TryParseTag(string? tag, out Version version)
    {
        if (!string.IsNullOrWhiteSpace(tag) &&
            Version.TryParse(tag.Trim().TrimStart('v', 'V'), out var parsedVersion) &&
            parsedVersion is not null)
        {
            version = parsedVersion;
            return true;
        }

        version = new Version(0, 0, 0);
        return false;
    }

    private static Version ParseTag(string? tag)
    {
        TryParseTag(tag, out var version);
        return version;
    }

    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name")] string? TagName,
        [property: JsonPropertyName("body")] string? Body,
        [property: JsonPropertyName("html_url")] string? HtmlUrl,
        [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("prerelease")] bool Prerelease);

    private static bool IsValidManifest(
        ReleaseManifest? manifest,
        out Version latestVersion)
    {
        latestVersion = new Version(0, 0, 0);

        if (manifest is null ||
            string.IsNullOrWhiteSpace(manifest.Version) ||
            !Version.TryParse(manifest.Version, out var parsedVersion) ||
            parsedVersion.Revision > 0 ||
            parsedVersion.Build < 0 ||
            string.IsNullOrWhiteSpace(manifest.PackageUrl) ||
            string.IsNullOrWhiteSpace(manifest.Sha256) ||
            !Sha256Regex().IsMatch(manifest.Sha256))
        {
            return false;
        }

        var expectedPath =
            $"/Vludd/audexa-desktop/releases/download/v{manifest.Version}/" +
            $"Audexa-Update-{manifest.Version}-win-x64.zip";

        if (!Uri.TryCreate(manifest.PackageUrl, UriKind.Absolute, out var packageUri) ||
            !string.Equals(
                packageUri.Scheme,
                Uri.UriSchemeHttps,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                packageUri.Host,
                "github.com",
                StringComparison.OrdinalIgnoreCase) ||
            packageUri.Port != 443 ||
            !string.Equals(
                packageUri.AbsolutePath,
                expectedPath,
                StringComparison.Ordinal) ||
            !string.IsNullOrEmpty(packageUri.Query) ||
            !string.IsNullOrEmpty(packageUri.Fragment))
        {
            return false;
        }

        latestVersion = parsedVersion;
        return true;
    }

    private static string GetCurrentVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();

        var informationalVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        var version = informationalVersion?.Split('+', 2)[0];

        if (!string.IsNullOrWhiteSpace(version) &&
            Version.TryParse(version, out _))
        {
            return version;
        }

        var assemblyVersion = assembly.GetName().Version;

        return assemblyVersion is not null
            ? $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{Math.Max(assemblyVersion.Build, 0)}"
            : "1.0.0";
    }

    private sealed record ReleaseManifest(
        string? Version,
        string? PackageUrl,
        string? Sha256,
        string? ReleaseNotes);
}

public sealed record UpdateCheckResponse(
    string CurrentVersion,
    string LatestVersion,
    bool UpdateAvailable,
    string ReleaseNotes,
    string PackageUrl,
    string Sha256);