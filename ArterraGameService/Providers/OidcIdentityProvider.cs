using Arterra.Game.Schemas;
using FluentValidation;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Arterra.Game.Providers;

public sealed class OidcIdentityProvider : IIdentityProvider {
    public string Name => Settings.Name;
    public LoginProvider Settings { get; }
    public bool IsConfigured => clientSecret == null || !string.IsNullOrWhiteSpace(clientSecret);
    private readonly string issuer;
    private readonly string tokenEndpoint;
    private readonly string? clientSecret;
    private readonly HttpClient http;
    private readonly string[] validIssuers;
    private readonly ConfigurationManager<OpenIdConnectConfiguration> configuration;
    private readonly IValidator<OidcCredential> validator;
    private readonly JsonWebTokenHandler handler = new() { MaximumTokenSizeInBytes = 16 * 1024 };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public OidcIdentityProvider(LoginProvider settings, string issuer, string tokenEndpoint, HttpClient http,
        IValidator<OidcCredential> validator, string[]? validIssuers = null, string? clientSecret = null) {
        Settings = settings;
        this.issuer = issuer;
        this.tokenEndpoint = tokenEndpoint;
        this.clientSecret = clientSecret;
        this.http = http;
        this.validIssuers = validIssuers ?? [issuer];
        this.validator = validator;
        configuration = new ConfigurationManager<OpenIdConnectConfiguration>(
            $"{issuer}/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever(http)) { AutomaticRefreshInterval = TimeSpan.FromHours(8) };
    }

    public async Task<ProviderIdentity> AuthenticateAsync(JsonElement credential, CancellationToken cancellationToken) {
        OidcCredential input;
        try { input = credential.Deserialize<OidcCredential>(Json) ?? throw new JsonException(); }
        catch (JsonException) { throw new ArgumentException("Invalid OpenID credential."); }
        await validator.ValidateAndThrowAsync(input, cancellationToken);
        if (!IsConfigured) throw new OAuthLoginException("provider_unavailable");
        bool codeGrant = !string.IsNullOrEmpty(input.Code);
        if (codeGrant && new Uri(input.RedirectUri!).Host != Settings.CallbackHost)
            throw new ArgumentException("The callback host does not match this provider.");
        var values = new Dictionary<string, string> { ["client_id"] = Settings.ClientId };
        if (clientSecret != null) values["client_secret"] = clientSecret;
        if (codeGrant) {
            values["grant_type"] = "authorization_code";
            values["code"] = input.Code!;
            values["code_verifier"] = input.CodeVerifier!;
            values["redirect_uri"] = input.RedirectUri!;
        } else {
            values["grant_type"] = "refresh_token";
            values["refresh_token"] = input.RefreshToken!;
            values["scope"] = Settings.Scope;
        }
        // Match Unity's SDK: its scope separators must be literal even in a refresh request body.
        string form = string.Join("&", values.Select(value => Uri.EscapeDataString(value.Key) + "=" +
            (value.Key == "scope" ? Uri.EscapeDataString(value.Value).Replace("%3B", ";") : Uri.EscapeDataString(value.Value))));
        using var content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded");
        using var response = await http.PostAsync(tokenEndpoint, content, cancellationToken);
        if (!response.IsSuccessStatusCode) {
            string? error = null;
            try {
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                if (document.RootElement.TryGetProperty("error", out var code) && code.ValueKind == JsonValueKind.String)
                    error = code.GetString();
            } catch (JsonException) { }
            throw new OAuthLoginException(error);
        }
        var tokens = await response.Content.ReadFromJsonAsync<OAuthTokens>(cancellationToken)
            ?? throw new OAuthLoginException(null);
        if (string.IsNullOrWhiteSpace(tokens.IdToken) || tokens.IdToken.Length > 16 * 1024)
            throw new OAuthLoginException(null);
        var identity = await ValidateTokenAsync(tokens.IdToken, codeGrant ? input.Nonce : null, cancellationToken);
        return new ProviderIdentity(identity, tokens.RefreshToken);
    }

    private async Task<ExternalIdentity> ValidateTokenAsync(string idToken, string? expectedNonce, CancellationToken cancel) {
        var keys = await configuration.GetConfigurationAsync(cancel);
        var validation = await handler.ValidateTokenAsync(idToken, new TokenValidationParameters {
            ValidateIssuer = true,
            ValidIssuers = validIssuers,
            ValidateAudience = true,
            ValidAudience = Settings.ClientId,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = keys.SigningKeys,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ClockSkew = TimeSpan.FromSeconds(30),
        });
        if (!validation.IsValid) {
            if (validation.Exception is SecurityTokenSignatureKeyNotFoundException) configuration.RequestRefresh();
            throw new UnauthorizedAccessException();
        }
        var token = (JsonWebToken)validation.SecurityToken;
        if (expectedNonce != null && (!token.TryGetClaim("nonce", out var nonce) || nonce.Value != expectedNonce))
            throw new UnauthorizedAccessException();
        if (string.IsNullOrWhiteSpace(token.Subject) || token.Subject.Length > 256
            || (token.TryGetClaim("azp", out var party) && party.Value != Settings.ClientId))
            throw new UnauthorizedAccessException();
        string? name = token.TryGetClaim("name", out var claim) ? claim.Value.Trim() : null;
        if (string.IsNullOrEmpty(name) || name.Length > 128 || name.Any(char.IsControl)) name = null;
        return new ExternalIdentity(issuer, token.Subject, new DateTimeOffset(token.ValidTo, TimeSpan.Zero), name);
    }

    private sealed record OAuthTokens(
        [property: JsonPropertyName("id_token")] string IdToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken);
}

public sealed class OAuthLoginException : Exception {
    public string Code { get; }
    public OAuthLoginException(string? code) : base("Provider token exchange failed.") {
        Code = !string.IsNullOrEmpty(code) && code.Length <= 64 && code.All(c => c is >= 'a' and <= 'z' or '_')
            ? code : "unknown_error";
    }
}
