using Arterra.Game.Handlers;
using Arterra.Game.Schemas;
using System.Text.Json;

namespace Arterra.Game.Providers;

public sealed class VersionCompatibilityProvider(IHttpClientFactory clients, IConfiguration configuration,
    ILogger<VersionCompatibilityProvider> logger) {
    private const string UnavailableMessage = "Version compatibility is temporarily unavailable.";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string? appConfigPath = configuration["VERSION_COMPATIBILITY_APPCONFIG_PATH"];
    private volatile IReadOnlyDictionary<string, SupportedVersionRange>? snapshot;

    public async Task<IReadOnlyDictionary<string, SupportedVersionRange>> GetAsync(CancellationToken cancel) {
        if (string.IsNullOrWhiteSpace(appConfigPath)) {
            logger.LogError("Missing setting VERSION_COMPATIBILITY_APPCONFIG_PATH.");
            throw new SessionRequestException(503, UnavailableMessage);
        }

        try {
            // The Lambda extension caches the config and polls AppConfig for deployments.
            using var client = clients.CreateClient(nameof(VersionCompatibilityProvider));
            var json = await client.GetStringAsync(appConfigPath, cancel);
            var versions = Parse(json);
            snapshot = versions;
            return versions;
        } catch (Exception error) when (!cancel.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or JsonException) {
            var lastValidPolicy = snapshot;
            if (lastValidPolicy == null) {
                logger.LogError(error, "Could not load the initial version compatibility policy from AppConfig.");
                throw new SessionRequestException(503, UnavailableMessage);
            }
            logger.LogWarning(error, "Could not refresh version compatibility from AppConfig. Using the last valid policy.");
            return lastValidPolicy;
        }
    }

    private static IReadOnlyDictionary<string, SupportedVersionRange> Parse(string json) {
        var versions = JsonSerializer.Deserialize<Dictionary<string, SupportedVersionRange>>(json, JsonOptions);
        if (versions == null || versions.Values.Any(range => range == null))
            throw new JsonException("Version compatibility must be a JSON object mapping versions to range objects.");
        return versions;
    }
}
