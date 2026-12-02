using System.Text.Json;
using System.Text.Json.Serialization;

namespace Arterra.Game.Schemas;

// Exactly one provider property is accepted. Browser providers receive a code or refresh token.
public sealed record LoginRequest(JsonElement Credential);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OidcCredential(string? Code = null, string? CodeVerifier = null,
    string? RedirectUri = null, string? Nonce = null, string? RefreshToken = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AnonymousCredential(string Secret);

public sealed record ExternalIdentity(string Issuer, string Subject, DateTimeOffset ExpiresAt, string? DisplayName = null);
public sealed record ProviderIdentity(ExternalIdentity Identity, string? RefreshToken = null);
public sealed record AuthenticatedUser(Guid UserId, string? DisplayName = null);
public sealed record LoginResponse(Guid UserId, string SessionToken, DateTimeOffset ExpiresAt,
    string? DisplayName, string? RefreshToken = null);

public sealed record LoginProvider(string Name, string ClientId, string AuthorizationEndpoint,
    string Scope, string CallbackHost, Dictionary<string, string> AuthorizationParameters);
