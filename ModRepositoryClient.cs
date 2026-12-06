using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ValheimModUpdater;

internal sealed record RepositoryRelease(string Version, string DownloadUrl);

internal sealed class ModRepositoryClient
{
    private const string HexiumApiRoot = "https://hexium.gg/api/experimental";
    private const string ThunderstoreApiRoot = "https://thunderstore.io/api/experimental";
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    { Timeout = TimeSpan.FromSeconds(90) };
    private static readonly HttpClient DownloadHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        AllowAutoRedirect = false
    })
    { Timeout = TimeSpan.FromSeconds(90) };
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static ModPageAddress ParseModPageUrl(string value)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("Paste an HTTPS mod page URL from Hexium or Thunderstore.");

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString).ToArray();
        var host = uri.IdnHost;

        if (HostIs(host, "thunderstore.io"))
        {
            var index = Array.FindIndex(segments, segment => segment.Equals("package", StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                var communityIndex = Array.FindIndex(segments, segment => segment.Equals("c", StringComparison.OrdinalIgnoreCase));
                if (communityIndex >= 0 && communityIndex + 3 < segments.Length &&
                    segments[communityIndex + 1].Equals("valheim", StringComparison.OrdinalIgnoreCase) &&
                    segments[communityIndex + 2].Equals("p", StringComparison.OrdinalIgnoreCase))
                    index = communityIndex + 2;
            }

            if (index >= 0 && index + 2 < segments.Length)
                return new ModPageAddress(ModSource.Thunderstore, segments[index + 1], segments[index + 2]);
            throw new InvalidDataException("That does not look like a Thunderstore package page URL.");
        }

        if (HostIs(host, "hexium.gg"))
        {
            if (segments.Length >= 2)
                return new ModPageAddress(ModSource.Hexium, segments[^2], segments[^1]);
            throw new InvalidDataException("That does not look like a Hexium package page URL.");
        }

        throw new InvalidDataException("Only official Hexium and Thunderstore page URLs are supported.");
    }

    public async Task<ModPageImport> ResolveModPageAsync(string pageUrl, CancellationToken cancellationToken)
    {
        var address = ParseModPageUrl(pageUrl);
        var definition = new ModDefinition(address.PackageName, address.Namespace, address.PackageName, "", [], address.Source)
        {
            PageUrl = pageUrl.Trim()
        };
        _ = await GetLatestAsync(definition, cancellationToken);
        return new ModPageImport(definition);
    }

    public Task<RepositoryRelease> GetLatestAsync(ModDefinition mod, CancellationToken cancellationToken) =>
        mod.Source switch
        {
            ModSource.Hexium => GetHexiumLatestAsync(mod, cancellationToken),
            ModSource.Thunderstore => GetThunderstoreLatestAsync(mod, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(mod), $"Unsupported source: {mod.Source}")
        };

    public async Task<string> DownloadArchiveAsync(
        ModDefinition mod,
        RepositoryRelease release,
        string destination,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(release.DownloadUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !IsAllowedDownloadHost(mod.Source, uri.Host))
            throw new InvalidDataException($"The mod download URL is not on the expected {mod.Source} host.");

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var partial = destination + ".part";
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var response = await SendDownloadRequestAsync(uri, mod.Source, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    var status = response.StatusCode;
                    var transient = status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;
                    var retryAfter = response.Headers.RetryAfter?.Delta;
                    if (transient && attempt < 2)
                    {
                        response.Dispose();
                        await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp((retryAfter ?? TimeSpan.FromMilliseconds(500 * (1 << attempt))).TotalMilliseconds, 250, 10_000)), cancellationToken);
                        continue;
                    }
                    throw new HttpRequestException($"Mod download failed with HTTP {(int)status} ({status}).", null, status);
                }

                var length = response.Content.Headers.ContentLength;
                if (length is <= 0 or > 500_000_000)
                    throw new InvalidDataException($"Unexpected package size: {length ?? 0} bytes.");

                await using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken))
                {
                    var buffer = new byte[81920];
                    long bytesCopied = 0;
                    int bytesRead;
                    while ((bytesRead = await input.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        bytesCopied = checked(bytesCopied + bytesRead);
                        if (bytesCopied > 500_000_000)
                            throw new InvalidDataException("The downloaded package exceeds the size limit.");
                        await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    }
                }

                var fileInfo = new FileInfo(partial);
                if (fileInfo.Length == 0 || (length.HasValue && fileInfo.Length != length.Value))
                    throw new InvalidDataException("The downloaded archive was empty or incomplete.");
                File.Move(partial, destination, overwrite: true);
                return destination;
            }
            catch (Exception exception) when (IsTransient(exception) && attempt < 2 && !cancellationToken.IsCancellationRequested)
            {
                if (File.Exists(partial))
                    File.Delete(partial);
                await Task.Delay(TimeSpan.FromMilliseconds(500 * (1 << attempt)), cancellationToken);
            }
            catch
            {
                if (File.Exists(partial))
                    File.Delete(partial);
                throw;
            }
        }
    }

    private async Task<RepositoryRelease> GetHexiumLatestAsync(ModDefinition mod, CancellationToken cancellationToken)
    {
        var url = $"{HexiumApiRoot}/frontend/c/valheim/p/{Uri.EscapeDataString(mod.Namespace)}/{Uri.EscapeDataString(mod.PackageName)}/";
        using var response = await SendWithRetryAsync(url, cancellationToken);
        var package = await response.Content.ReadFromJsonAsync<HexiumPackageResponse>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException($"Hexium returned an empty package record for {mod.Key}.");

        if (!package.Namespace.Equals(mod.Namespace, StringComparison.OrdinalIgnoreCase) ||
            !package.PackageName.Equals(mod.PackageName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Hexium returned a mismatched package record for {mod.Key}.");

        var latest = package.Versions
            .Where(version => version.IsActive && !string.IsNullOrWhiteSpace(version.VersionNumber))
            .OrderByDescending(version => version.VersionNumber, Comparer<string>.Create(VersionComparer.Compare))
            .FirstOrDefault()
            ?? throw new InvalidDataException($"Hexium has no active releases for {mod.Key}.");

        ValidateDownloadUrl(ModSource.Hexium, latest.DownloadUrl);
        return new RepositoryRelease(latest.VersionNumber, latest.DownloadUrl);
    }

    private async Task<RepositoryRelease> GetThunderstoreLatestAsync(ModDefinition mod, CancellationToken cancellationToken)
    {
        var url = $"{ThunderstoreApiRoot}/package/{Uri.EscapeDataString(mod.Namespace)}/{Uri.EscapeDataString(mod.PackageName)}/";
        using var response = await SendWithRetryAsync(url, cancellationToken);
        var package = await response.Content.ReadFromJsonAsync<ThunderstorePackageResponse>(JsonOptions, cancellationToken)
            ?? throw new InvalidDataException($"Thunderstore returned an empty package record for {mod.Key}.");

        if (!package.Namespace.Equals(mod.Namespace, StringComparison.OrdinalIgnoreCase) ||
            !package.Name.Equals(mod.PackageName, StringComparison.OrdinalIgnoreCase) ||
            !package.CommunityListings.Any(listing => listing.Community.Equals("valheim", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"Thunderstore returned a mismatched or non-Valheim package for {mod.Key}.");
        if (!package.Latest.IsActive || string.IsNullOrWhiteSpace(package.Latest.VersionNumber))
            throw new InvalidDataException($"Thunderstore has no active release for {mod.Key}.");

        ValidateDownloadUrl(ModSource.Thunderstore, package.Latest.DownloadUrl);
        return new RepositoryRelease(package.Latest.VersionNumber, package.Latest.DownloadUrl);
    }

    private static void ValidateDownloadUrl(ModSource source, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !IsAllowedDownloadHost(source, uri.Host))
            throw new InvalidDataException($"The {source} API returned an unexpected download URL.");
    }

    private static async Task<HttpResponseMessage> SendDownloadRequestAsync(Uri uri, ModSource source, CancellationToken cancellationToken)
    {
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !IsAllowedDownloadHost(source, uri.Host))
                throw new InvalidDataException($"The {source} download redirected to an unexpected host.");

            var response = await DownloadHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.RedirectMethod or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                return response;

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null || redirects == 5)
                throw new InvalidDataException("The mod download returned an invalid or excessive redirect chain.");
            uri = new Uri(uri, location);
        }
        throw new InvalidDataException("The mod download returned an excessive redirect chain.");
    }

    private static bool IsAllowedDownloadHost(ModSource source, string host) => source switch
    {
        ModSource.Hexium => host.Equals("cdn.hexium.gg", StringComparison.OrdinalIgnoreCase),
        ModSource.Thunderstore => host.Equals("thunderstore.io", StringComparison.OrdinalIgnoreCase) ||
                                  host.Equals("ccdn.thunderstore.io", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    private static bool HostIs(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    private static async Task<HttpResponseMessage> SendWithRetryAsync(string url, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.IsSuccessStatusCode)
                    return response;

                var transient = response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
                    (int)response.StatusCode >= 500;
                var retryAfter = response.Headers.RetryAfter?.Delta;
                var status = response.StatusCode;
                response.Dispose();
                if (transient && attempt < 2)
                {
                    var delay = retryAfter ?? TimeSpan.FromMilliseconds(500 * (1 << attempt));
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(delay.TotalMilliseconds, 250, 10_000)), cancellationToken);
                    continue;
                }

                throw new HttpRequestException($"Repository request failed with HTTP {(int)status} ({status}): {url}", null, status);
            }
            catch (Exception exception) when (IsTransient(exception) && attempt < 2 && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500 * (1 << attempt)), cancellationToken);
            }
        }
    }

    private static bool IsTransient(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: null } => true,
        TaskCanceledException => true,
        _ => false
    };
}
