using Arterra.Game.Schemas;

namespace Arterra.Game.Storage;

public interface IIdentityStore {
    Task<PlayerProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken);
    Task<Guid> GetOrCreateUserAsync(ExternalIdentity identity, CancellationToken cancellationToken);
}
