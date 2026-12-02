using Arterra.Game.Schemas;
using FluentValidation;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.Text.Json;

namespace Arterra.Game.Providers;

public sealed class OidcIdentityProvider : IIdentityProvider {
    public string Name => Settings.Name;
    public LoginProvider Settings { get; }
    private readonly string issuer;
    private readonly string[] validIssuers;
    private readonly ConfigurationManager<OpenIdConnectConfiguration> configuration;
    private readonly IValidator<OidcCredential> validator;
    private readonly JsonWebTokenHandler handler = new() { MaximumTokenSizeInBytes = 16 * 1024 };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public OidcIdentityProvider(LoginProvider settings, string issuer, HttpClient http,
        IValidator<OidcCredential> validator, string[]? validIssuers = null) {
        Settings = settings;
        this.issuer = issuer;
        this.validIssuers = validIssuers ?? [issuer];
        this.validator = validator;
        configuration = new ConfigurationManager<OpenIdConnectConfiguration>(
            $"{issuer}/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever(http)) { AutomaticRefreshInterval = TimeSpan.FromHours(8) };
    }

    public async Task<ExternalIdentity> ValidateAsync(JsonElement credential, CancellationToken cancellationToken) {
        OidcCredential input;
        try { input = credential.Deserialize<OidcCredential>(Json) ?? throw new JsonException(); }
        catch (JsonException) { throw new ArgumentException("Invalid OpenID credential."); }
        await validator.ValidateAndThrowAsync(input, cancellationToken);
        var keys = await configuration.GetConfigurationAsync(cancellationToken);
        var validation = await handler.ValidateTokenAsync(input.IdToken, new TokenValidationParameters {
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
        if (string.IsNullOrWhiteSpace(token.Subject) || token.Subject.Length > 256
            || (token.TryGetClaim("azp", out var party) && party.Value != Settings.ClientId))
            throw new UnauthorizedAccessException();
        string? name = token.TryGetClaim("name", out var claim) ? claim.Value.Trim() : null;
        if (string.IsNullOrEmpty(name) || name.Length > 128 || name.Any(char.IsControl)) name = null;
        // Normalize Google's two accepted issuer spellings to one identity key.
        return new ExternalIdentity(issuer, token.Subject, new DateTimeOffset(token.ValidTo, TimeSpan.Zero), name);
    }
}
