using Arterra.Game.Handlers;
using Arterra.Game.Providers;
using Arterra.Game.Schemas;
using Arterra.Game.Storage;
using Arterra.Game.Validators;
using FluentValidation;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Arterra.Game.Tests;

internal static class Program {
    static int assertions;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    static async Task Main() {
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test-key" };
        using var wrongRsa = RSA.Create(2048);
        var wrongKey = new RsaSecurityKey(wrongRsa) { KeyId = "test-key" };
        using var http = new HttpClient(new Discovery(key));
        var google = Provider("google", "https://accounts.google.com", http);
        var unity = Provider("unity", "https://player-login.unity.com", http);
        var guest = new AnonymousIdentityProvider(new AnonymousCredentialValidator());

        string token = Token(key);
        var identity = await google.ValidateAsync(Credential(token), default);
        Check(identity.Subject == "player-123" && identity.DisplayName == "Test Player", "Valid Google identity");
        await Reject<UnauthorizedAccessException>(() => google.ValidateAsync(Credential(Token(wrongKey)), default), "Wrong signature");
        await Reject<UnauthorizedAccessException>(() => google.ValidateAsync(Credential(Token(key, issuer: "https://attacker.example")), default), "Wrong issuer");
        await Reject<UnauthorizedAccessException>(() => google.ValidateAsync(Credential(Token(key, audience: "other-app")), default), "Wrong audience");
        await Reject<UnauthorizedAccessException>(() => google.ValidateAsync(Credential(Token(key, expires: DateTime.UtcNow.AddMinutes(-5))), default), "Expired token");
        await Reject<UnauthorizedAccessException>(() => google.ValidateAsync(Credential(Token(key, party: "other-app")), default), "Wrong authorized party");
        await Reject<UnauthorizedAccessException>(() => unity.ValidateAsync(Credential(token), default), "Google token cannot authenticate as Unity");
        await Reject<ValidationException>(() => google.ValidateAsync(Credential(""), default), "Empty token");
        await Reject<ArgumentException>(() => google.ValidateAsync(JsonSerializer.SerializeToElement(new { idToken = token, extra = true }), default), "Unknown credential fields");
        var alternate = await google.ValidateAsync(Credential(Token(key, issuer: "accounts.google.com")), default);
        Check(alternate.Issuer == identity.Issuer, "Google issuer spellings normalize");
        var directUnity = await unity.ValidateAsync(Credential(Token(key, issuer: "https://player-login.unity.com")), default);
        Check(directUnity.Issuer != identity.Issuer, "Same subject remains separate between providers");

        string secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var guestCredential = JsonSerializer.SerializeToElement(new { secret });
        var anonymous = await guest.ValidateAsync(guestCredential, default);
        Check(anonymous.Subject.Length == 64 && anonymous.Subject != secret && anonymous.Issuer == "arterra:anonymous", "Guest secret is hashed");
        Check((await guest.ValidateAsync(guestCredential, default)).Subject == anonymous.Subject, "Guest identity survives login renewal");
        await Reject<ValidationException>(() => guest.ValidateAsync(JsonSerializer.SerializeToElement(new { secret = "guess" }), default), "Malformed guest secret");

        IIdentityProvider[] providers = [google, unity, guest];
        var requestValidator = new LoginRequestValidator(providers);
        Check(requestValidator.Validate(Request("google", Credential(token))).IsValid, "Google shape accepted");
        Check(!requestValidator.Validate(new LoginRequest(JsonSerializer.SerializeToElement(new { google = Credential(token), unity = Credential(token) }))).IsValid, "Exactly one provider required");
        Check(!requestValidator.Validate(Request("unknown", Credential(token))).IsValid, "Unknown provider rejected");
        Check(!requestValidator.Validate(new LoginRequest(JsonSerializer.SerializeToElement("google"))).IsValid, "Non-object rejected");
        var clock = new Clock();
        var sessions = new Sessions();
        var identities = new Identities();
        var service = new LoginService(providers, identities, sessions, clock, requestValidator);
        var login = await service.LoginAsync(Request("google", Credential(token)), default);
        Check(login.UserId != Guid.Empty && login.SessionToken.Length == 64, "Arterra issues its own session");
        Check(sessions.Tokens.Keys.All(value => value != login.SessionToken), "Only session hashes stored");
        Check((await service.AuthenticateAsync(login.SessionToken, default))?.UserId == login.UserId, "Session authenticates");
        Check((await service.LoginAsync(Request("google", Credential(token)), default)).UserId == login.UserId, "Repeated provider login preserves Arterra identity");
        var other = await service.LoginAsync(Request("unity", Credential(Token(key, issuer: "https://player-login.unity.com"))), default);
        Check(other.UserId != login.UserId, "No implicit cross-provider linking");
        clock.Now = login.ExpiresAt.AddSeconds(1);
        Check(await service.AuthenticateAsync(login.SessionToken, default) == null, "Expired Arterra session rejected without TTL cleanup");
        Check(await service.AuthenticateAsync("not-a-token", default) == null, "Malformed session rejected");
        Console.WriteLine($"Passed {assertions} direct authentication checks.");
    }

    static OidcIdentityProvider Provider(string name, string issuer, HttpClient http) => new(
        new LoginProvider(name, "our-app", issuer + "/auth", issuer + "/token", "openid", "localhost", new()),
        issuer, http, new OidcCredentialValidator(), name == "google" ? [issuer, "accounts.google.com"] : null);

    static JsonElement Credential(string token) => JsonSerializer.SerializeToElement(new { idToken = token });
    static LoginRequest Request(string name, JsonElement value) => new(JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement> { [name] = value }));
    static string Token(SecurityKey key, string issuer = "https://accounts.google.com", string audience = "our-app", DateTime? expires = null, string? party = null) {
        var claims = new Dictionary<string, object> { ["sub"] = "player-123", ["name"] = "Test Player" };
        if (party != null) claims["azp"] = party;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor {
            Issuer = issuer, Audience = audience, Claims = claims,
            IssuedAt = DateTime.UtcNow.AddHours(-1), NotBefore = DateTime.UtcNow.AddHours(-1),
            Expires = expires ?? DateTime.UtcNow.AddHours(1),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
        });
    }
    static void Check(bool valid, string name) {
        if (!valid) throw new Exception(name);
        assertions++;
    }
    static async Task Reject<T>(Func<Task> action, string name) where T : Exception {
        try { await action(); }
        catch (T) { assertions++; return; }
        throw new Exception("Expected rejection: " + name);
    }

    sealed class Discovery(RsaSecurityKey key) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            var uri = request.RequestUri!;
            string issuer = uri.GetLeftPart(UriPartial.Authority);
            string json = uri.AbsolutePath.EndsWith("openid-configuration")
                ? JsonSerializer.Serialize(new { issuer, jwks_uri = issuer + "/keys" })
                : JsonSerializer.Serialize(new { keys = new[] { JsonWebKeyConverter.ConvertFromRSASecurityKey(key) } });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
    sealed class Clock : TimeProvider {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    sealed class Identities : IIdentityStore {
        readonly Dictionary<(string, string), Guid> ids = new();
        public Task<Guid> GetOrCreateUserAsync(ExternalIdentity identity, CancellationToken token) {
            var key = (identity.Issuer, identity.Subject);
            if (!ids.TryGetValue(key, out var id)) ids[key] = id = Guid.NewGuid();
            return Task.FromResult(id);
        }
        public Task<PlayerProfile?> GetProfileAsync(Guid id, CancellationToken token) => Task.FromResult<PlayerProfile?>(null);
    }
    sealed class Sessions : ILoginTokenStore {
        public readonly Dictionary<string, (AuthenticatedUser User, DateTimeOffset Expiry)> Tokens = new();
        public Task SaveAsync(string hash, AuthenticatedUser user, DateTimeOffset expiry, CancellationToken token) {
            Tokens.Add(hash, (user, expiry));
            return Task.CompletedTask;
        }
        public Task<AuthenticatedUser?> FindUserAsync(string hash, DateTimeOffset now, CancellationToken token) =>
            Task.FromResult(Tokens.TryGetValue(hash, out var value) && now < value.Expiry ? value.User : null);
    }
}
