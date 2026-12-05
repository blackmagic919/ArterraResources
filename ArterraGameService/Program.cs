using Arterra.Game.Validators;
using Arterra.Game.Routing;
using Arterra.Game.Authentication;
using Arterra.Game.Handlers;
using Arterra.Game.Providers;
using Arterra.Game.Schemas;
using Arterra.Game.Storage;
using Amazon.DynamoDBv2;
using Amazon.S3;
using Microsoft.AspNetCore.Authentication;
using FluentValidation;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IAmazonDynamoDB>(_ => new AmazonDynamoDBClient());
builder.Services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client());
builder.Services.AddHttpClient("Identity", client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton<IIdentityProvider, AnonymousIdentityProvider>();
AddOidc("google", "GOOGLE_CLIENT_ID", "https://accounts.google.com", "https://accounts.google.com/o/oauth2/v2/auth",
    "https://oauth2.googleapis.com/token", "openid profile", "127.0.0.1",
    new() { ["access_type"] = "offline", ["prompt"] = "consent" }, ["https://accounts.google.com", "accounts.google.com"], "GOOGLE_CLIENT_SECRET");
AddOidc("unity", "UNITY_CLIENT_ID", "https://player-login.unity.com", "https://player-login.unity.com/v1/oauth2/auth",
    "https://player-login.unity.com/v1/oauth2/token", "openid;offline_access", "localhost",
    new() { ["response_mode"] = "query" });
builder.Services.AddSingleton<IIdentityStore>(services => new DynamoIdentityStore(
    services.GetRequiredService<IAmazonDynamoDB>(), Required("IDENTITY_TABLE")));
builder.Services.AddSingleton<ILoginTokenStore>(services => new DynamoLoginTokenStore(
    services.GetRequiredService<IAmazonDynamoDB>(), Required("LOGIN_TABLE")));
builder.Services.AddSingleton<IValidator<LoginRequest>, LoginRequestValidator>();
builder.Services.AddSingleton<IValidator<OidcCredential>, OidcCredentialValidator>();
builder.Services.AddSingleton<IValidator<AnonymousCredential>, AnonymousCredentialValidator>();
builder.Services.AddSingleton<IValidator<CreateSessionRequest>, CreateSessionValidator>();
builder.Services.AddSingleton<IValidator<SessionQuery>, SessionQueryValidator>();
builder.Services.AddSingleton<LoginService>();
builder.Services.AddSingleton<ISessionStore>(services => new DynamoSessionStore(
    services.GetRequiredService<IAmazonDynamoDB>(), Required("SESSION_TABLE"), Required("METADATA_BUCKET"), services.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<ISessionMetadata>(services => new S3SessionMetadata(
    services.GetRequiredService<IAmazonS3>(), Required("METADATA_BUCKET")));
builder.Services.AddSingleton(new NetworkEndpoint(Required("CONNECTIVITY_HOST"), int.Parse(Required("CONNECTIVITY_PORT"))));
builder.Services.AddSingleton<IConnectionTicketStore>(services => new DynamoConnectionTicketStore(
    services.GetRequiredService<IAmazonDynamoDB>(), Required("TICKET_TABLE"), services.GetRequiredService<TimeProvider>()));
var supportedVersions = JsonSerializer.Deserialize<Dictionary<string, SupportedVersionRange>>(
    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "version-compatibility.json")),
    new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new();
builder.Services.AddSingleton<IReadOnlyDictionary<string, SupportedVersionRange>>(supportedVersions);
builder.Services.AddSingleton<SessionService>();
builder.Services.AddAuthentication(LoginAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, LoginAuthenticationHandler>(LoginAuthenticationHandler.SchemeName, _ => { });
builder.Services.AddAuthorization();
builder.Services.AddProblemDetails();

var app = builder.Build();
app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapLogin();
app.MapPlayers();
app.MapSessions();
app.Run();

string Required(string key) => builder.Configuration[key]
    ?? throw new InvalidOperationException($"Missing required setting {key}.");

void AddOidc(string name, string setting, string issuer, string authorization, string token,
    string scope, string callbackHost, Dictionary<string, string> parameters, string[]? validIssuers = null, string? secretSetting = null) {
    string? clientId = builder.Configuration[setting]?.Trim();
    if (string.IsNullOrEmpty(clientId)) return;
    builder.Services.AddSingleton<IIdentityProvider>(services => new OidcIdentityProvider(
        new LoginProvider(name, clientId, authorization, scope, callbackHost, parameters), issuer, token,
        services.GetRequiredService<IHttpClientFactory>().CreateClient("Identity"),
        services.GetRequiredService<IValidator<OidcCredential>>(), validIssuers,
        secretSetting == null ? null : builder.Configuration[secretSetting] ?? ""));
}
