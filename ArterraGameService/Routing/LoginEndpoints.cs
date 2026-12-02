using Arterra.Game.Handlers;
using Arterra.Game.Schemas;
using Arterra.Game.Providers;

namespace Arterra.Game.Routing;

public static class LoginEndpoints {
    public static void MapLogin(this IEndpointRouteBuilder endpoints) {
        endpoints.MapGet("/login/providers", (IEnumerable<IIdentityProvider> providers, HttpContext context) => {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(providers.OfType<OidcIdentityProvider>().Where(provider => provider.IsConfigured).Select(provider => provider.Settings));
        });
        endpoints.MapPost("/login", async (LoginRequest request, LoginService login, HttpContext context) => {
            context.Response.Headers.CacheControl = "no-store";
            try {
                return Results.Ok(await login.LoginAsync(request, context.RequestAborted));
            } catch (OAuthLoginException error) {
                return Results.Json(new { error = error.Code }, statusCode: error.Code == "provider_unavailable" ? 503 : 400);
            } catch (ArgumentException exception) {
                return Results.BadRequest(new { error = exception.Message });
            } catch (UnauthorizedAccessException) {
                return Results.Unauthorized();
            }
        }).AddEndpointFilter<PayloadValidation>();
    }
}
