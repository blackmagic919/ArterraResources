# Arterra Game Service

.NET 8 management service hosted by Lambda behind an API Gateway HTTP API. This project has no LiteNetLib dependency and does not run sockets, NAT introductions, tunnels, or gameplay. `../ArterraDiscoveryService` remains the EC2 connectivity process.

## Source layout

- `Handlers/`: application operations (`LoginService`, `SessionService`).
- `Routing/`: HTTP endpoint mappings.
- `Providers/`: identity providers and their interface.
- `Authentication/`: ASP.NET bearer-token authentication handler.
- `Storage/`: persistence interfaces, implementations, and metadata cleanup.
- `Schemas/`: API/data contracts and shared discovery messages.
- `Program.cs`: dependency registration and application startup.

## Identity and login

`POST /login` accepts exactly one named provider credential. Google and Unity use the same code shape:

```json
{
  "credential": {
    "google": {
      "code": "<authorization code>",
      "codeVerifier": "<PKCE verifier>",
      "redirectUri": "http://127.0.0.1:49152/callback",
      "nonce": "<43-character login nonce>"
    }
  }
}
```

For Unity, use the `unity` property and its `http://localhost:<port>/callback` redirect. The game launches the provider directly in the browser using S256 PKCE, state, and nonce. It validates the callback state, then sends the code and verifier here over HTTPS. GameService exchanges codes with the selected provider and validates the returned RS256 ID token's signature, issuer, configured client audience, authorized party (when present), expiration, and nonce before issuing an Arterra session. Provider ID tokens and access tokens never reach the game. There is no separate code-exchange endpoint and no client-supplied ID-token login path.

`GET /login/providers` exposes enabled providers' public client ID, authorization endpoint, scope, callback host, and authorization parameters. Token endpoints and client secrets stay private in the server configuration. `GOOGLE_CLIENT_ID` and `UNITY_CLIENT_ID` come from CDK's public `lib/config.ts`. Google also requires `GOOGLE_CLIENT_SECRET`; its provider stays unavailable until that private value is configured. Unity currently needs no client secret.

Renew an expired external session through the same endpoint:

```json
{ "credential": { "unity": { "refreshToken": "<provider refresh token>" } } }
```

Code and refresh credentials are mutually exclusive. GameService performs both providers' refresh exchanges and validates the new ID token before issuing a session. A rotated refresh token replaces the old one; if the provider returns no replacement, the client retains its existing token. The client caches the Arterra session and refresh credential per service URL and never calls a provider token endpoint itself. A rejected refresh asks the player to sign in again rather than switching to a guest.

Unity's scope is `openid;offline_access`. The semicolon is literal in the browser authorization URL and the server's refresh form body, matching Unity's SDK. Both spaces and percent-encoded semicolons are rejected by Unity. Google keeps its own `openid profile`, `access_type=offline`, and consent parameters.

Guests send `{ "credential": { "anonymous": { "secret": "<43-character base64url secret>" } } }`. The client generates and persists 32 random bytes locally. DynamoDB stores only a SHA-256 digest identifying the guest; the public Arterra GUID is not a login credential. Guest login needs no Unity services.

`Identities` maps verified `(issuer, subject)` to an internal GUID. An atomic DynamoDB update makes concurrent first logins resolve to the same ID. Providers implement `IIdentityProvider.AuthenticateAsync`; identity lookup and Arterra session issuance are shared. Google credentials never pass through Unity. Account linking is not implemented, and names/emails never implicitly link identities.

Response:

```json
{
  "userId": "<guid>",
  "sessionToken": "<opaque Arterra bearer credential>",
  "expiresAt": "<UTC timestamp>",
  "displayName": "<name, if supplied>",
  "refreshToken": "<provider refresh token, if returned>"
}
```

Arterra session tokens are 32 random bytes represented as hexadecimal. Only SHA-256 hashes are stored in `LoginSessions`; provider refresh tokens and ID tokens are not stored in DynamoDB. Sessions last up to 30 minutes, capped by the verified provider token's remaining lifetime. Expiration is checked on every authenticated operation; DynamoDB TTL is only cleanup. OAuth failures expose only safe error identifiers, without callback URLs, codes, verifier values, secrets, or provider response descriptions.

Send `Authorization: Bearer <sessionToken>` on authenticated operations. This login token is distinct from a multiplayer session ID.

## Session API

| Method | Route | Authentication | Behavior |
| --- | --- | --- | --- |
| GET | `/login/providers` | Public | List configured browser providers and public OAuth settings |
| POST | `/login` | Guest secret, provider code + PKCE, or provider refresh token | Exchange and validate the credential, then issue our session |
| POST | `/sessions` | Login token | Allocate pending session and signed upload URLs |
| POST | `/sessions/{id}/complete` | Owner | Verify and publish uploaded metadata; session becomes ready |
| GET | `/sessions?limit=20&cursor=<guid>` | Public | List active, unexpired sessions |
| GET | `/sessions/{id}` | Public | Get an active session and signed metadata download URLs |
| POST | `/sessions/{id}/host` | Owner | Issue a single-use hosting ticket for a ready session |
| POST | `/sessions/{id}/join` | Login token | Return the active session and a single-use joining ticket |
| DELETE | `/sessions/{id}` | Owner | Remove the session; metadata cleanup follows asynchronously |
| GET | `/health` | Public | Process health |

### Create and upload

1. Log in.
2. `POST /sessions` with the name and **exact byte lengths** of the two files:

```json
{
  "name": "My world",
  "metadataBytes": 1234,
  "displayChunkBytes": 45678
}
```

3. The response supplies `sessionId`, the pending session's `expiresAt`, `uploadsExpireAt`, and `metadata`/`displayChunk` upload targets. Each target contains `url`, `contentType`, and `contentLength`.
4. PUT each raw file to its returned S3 URL. Send the specified `Content-Type` and exact `Content-Length`. Those headers are signed; do not use chunked transfer. Upload URLs expire after 10 minutes. If they expire, create a new pending session.
5. Call `POST /sessions/{id}/complete` with the owner login token and no body.

Metadata must be a JSON object (the config and any additional key/value data), at most 1 MiB. The compressed display chunk is a separate opaque binary object, at most 16 MiB; this service does not decompress or define the game's compression format. Limits are in `SessionService`.

Completion reads and validates the metadata, checks both object sizes, then copies the exact verified S3 objects using ETag conditions into server-only `sessions/{id}/` keys. Upload URLs only address `uploads/{id}/`, so later uploads cannot overwrite published metadata. Concurrent completion/deletion is excluded while publication is running. A normal failed publication returns to the uploading state for retry. If Lambda is forcibly terminated during publication, that pending record expires; create a replacement session.

The one-hour pending lifetime covers uploading and waiting for the host connection. Completion is idempotent once ready. Missing/changed uploads return 409; invalid metadata returns 400. Neither uploading nor ready sessions appear in discovery.

### Connectivity boundary

After completing metadata, the owner calls `POST /sessions/{id}/host`. It returns `{ ticket, expiresAt, discoveryEndpoint }`. The 60-second ticket authorizes one EC2 hosting connection. `/join` now returns `{ session, connection }`, where `connection` is the same ticket response shape for an authenticated joining user. Tickets contain 32 random bytes, are stored only as SHA-256 hashes in `ConnectionTickets`, and are consumed atomically by EC2. Expiry is checked independently of DynamoDB TTL. Neither ticket endpoint accepts a client-supplied owner identity.

DiscoveryService activates ready sessions only after the owner authenticates over its UDP connection. It records the observed public endpoint and renews a 90-second lease every 30 seconds. Disconnect hides the session and leaves it ready until its existing expiry, allowing an owner to obtain a fresh ticket and reconnect. Authentication lasts for the live connection; expiry of the login token used to obtain the ticket does not disconnect an already-authenticated host. Connection-specific lease IDs prevent delayed cleanup from affecting a replacement host.

EC2 now performs authenticated NAT introductions, with no relay fallback. See [DiscoveryService's wire protocol](../ArterraDiscoveryService/README.md) for the complete client flow. Unity transport integration remains separate.

Listings contain the host endpoint, EC2 connectivity endpoint, and short-lived download URLs for the config and chunk. The initial implementation uses a paginated DynamoDB scan with an active/expiry filter. A page may be empty and still have `nextCursor`; continue until the cursor is null. Listing is eventually consistent, so `/join` re-reads the record consistently and checks expiry.

The session row stores its owner, name, state, expiration, observed host IP/port when active, and S3 bucket/prefix. Data is isolated between Alpha/Beta/Prod. Cross-region global-table replication and connectivity routing are future changes, not enabled here.

## Storage cleanup

DynamoDB TTL eventually removes expired records; APIs filter expiry immediately. A separate `MetadataCleanup` Lambda entry point, packaged in the same artifact, handles removed session records and deletes their two published S3 objects. Explicit session deletion uses the same path. Abandoned upload objects expire through an S3 lifecycle rule after one day. Buckets are private, and clients never receive AWS credentials.

## Development and deployment

From `ArterraDiscoveryCDK`, `bash scripts/build-service.sh` builds both the EC2 artifact and this Lambda artifact. See that project's README for the pipeline and DNS setup. The Lambda uses managed .NET 8 with executable handler `Arterra.Game`; the cleanup function uses its separate class/method handler.

For local HTTP development, the same executable uses Kestrel. Supply `IDENTITY_TABLE`, `LOGIN_TABLE`, `SESSION_TABLE`, `TICKET_TABLE`, `METADATA_BUCKET`, `CONNECTIVITY_HOST`, `CONNECTIVITY_PORT`, and an AWS region/credential profile for your development resources. Do not point local mutation tests at production resources.


## OAuth application setup

Google: create/select a Google Cloud project, configure Google Auth Platform branding/audience, and add your Google account as a test user while the app is in testing. In Google Auth Platform > Clients, create an OAuth client with application type **Desktop app**. Copy its client ID into `googleClientId` in `../ArterraDiscoveryCDK/lib/config.ts`. Do not use a Web application client. The desktop client uses a random loopback port and requests only `openid profile`, not email or Google API access. GameService redeems the code using the private Google client secret. See https://developers.google.com/identity/protocols/oauth2/native-app.

Unity: in Unity Dashboard, open the Arterra project's Authentication > Identity Providers and configure Unity Player Accounts with the **PC** platform. Copy its OAuth client ID into `unityClientId` in the same config file. Desktop callbacks use Unity's documented `http://localhost/callback` format with a runtime port. This integration talks directly to Player Accounts over OAuth/OIDC and does not install or call the Unity Authentication SDK. See https://docs.unity.com/en-us/authentication/unity-player-accounts.

Store the downloaded Desktop credential's `client_secret` privately in AWS Secrets Manager in the deployment region (`us-east-1`), using secret name `arterra/google-desktop-oauth` and a JSON field named `client_secret`. The name is configured by `googleClientSecretName` in CDK; the value must never be committed or added to public provider metadata. CDK uses a CloudFormation Secrets Manager dynamic reference to populate Lambda's `GOOGLE_CLIENT_SECRET`. Create the secret before deploying this stack update. For local development, supply the secret through private environment configuration instead.

Build and deploy GameService after setting the public IDs. `GET /login/providers` on the same Alpha/Beta/Prod API used by the game should then contain the provider. Until configured, the corresponding account button reports that the provider is unavailable; guests continue to work once this service revision is deployed. This code change has not deployed infrastructure.

Account linking is intentionally separate: signing in with Google and signing in with Unity create independent Arterra identities. They are not automatically merged by name or email. Steam can be added through `IIdentityProvider` using a Steamworks ticket; no Steam SDK or Steam application configuration is included here.
