using System.Text.Json;
using System.Text.Json.Serialization;

namespace Arterra.Game.Schemas;

// Exactly one provider property is accepted, e.g. { "google": { "idToken": "..." } }.
public sealed record LoginRequest(JsonElement Credential);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OidcCredential(string IdToken);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AnonymousCredential(string Secret);

public sealed record ExternalIdentity(string Issuer, string Subject, DateTimeOffset ExpiresAt, string? DisplayName = null);
public sealed record AuthenticatedUser(Guid UserId, string? DisplayName = null);
public sealed record LoginResponse(Guid UserId, string SessionToken, DateTimeOffset ExpiresAt, string? DisplayName);

public sealed record LoginProvider(string Name, string ClientId, string AuthorizationEndpoint,
    string TokenEndpoint, string Scope, string CallbackHost, Dictionary<string, string> AuthorizationParameters);
