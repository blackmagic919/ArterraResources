using Arterra.Game.Schemas;
using FluentValidation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Arterra.Game.Providers;

public sealed class AnonymousIdentityProvider(IValidator<AnonymousCredential> validator) : IIdentityProvider {
    public string Name => "anonymous";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ProviderIdentity> AuthenticateAsync(JsonElement credential, CancellationToken cancellationToken) {
        AnonymousCredential input;
        try { input = credential.Deserialize<AnonymousCredential>(Json) ?? throw new JsonException(); }
        catch (JsonException) { throw new ArgumentException("Invalid guest credential."); }
        await validator.ValidateAndThrowAsync(input, cancellationToken);
        // The random installation secret is the guest's credential. Only its digest is stored.
        string subject = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.Secret)));
        return new ProviderIdentity(new ExternalIdentity("arterra:anonymous", subject, DateTimeOffset.MaxValue));
    }
}
