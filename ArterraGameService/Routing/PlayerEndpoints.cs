using Arterra.Game.Storage;

namespace Arterra.Game.Routing;

public static class PlayerEndpoints {
    public static void MapPlayers(this IEndpointRouteBuilder endpoints) {
        endpoints.MapGet("/users/{userId:guid}/player-profile",
            async (Guid userId, IIdentityStore identities, HttpContext context) => {
                context.Response.Headers.CacheControl = "no-store";
                var profile = await identities.GetProfileAsync(userId, context.RequestAborted);
                return profile == null ? Results.NotFound() : Results.Ok(profile);
            }).RequireAuthorization();
    }
}
