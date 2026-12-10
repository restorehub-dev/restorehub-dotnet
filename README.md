# Restore Hub .NET SDK

[![CI](https://github.com/restorehub-dev/restorehub-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/restorehub-dev/restorehub-dotnet/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/RestoreHub.Sdk.svg)](https://www.nuget.org/packages/RestoreHub.Sdk)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/restorehub-dev/restorehub-dotnet/blob/main/LICENSE)

Official .NET client for the [Restore Hub](https://restorehub.net) API: Discord verification, server backups and member restore.
Covers all 182 operations of the public OpenAPI spec. Targets `net8.0` and `netstandard2.0`.

## Install

```sh
dotnet add package RestoreHub.Sdk
dotnet add package RestoreHub.Sdk.AspNetCore   # optional: webhook middleware
```

## Quickstart

```csharp
using RestoreHub.Sdk;

using var client = new RestoreHubClient(Environment.GetEnvironmentVariable("RESTOREHUB_API_KEY")!);

var me = await client.ApiKeys.GetMeAsync();            // scopes, plan, writesAllowed
var servers = await client.Servers.ListServersAsync();
var job = await client.Members.PullAsync(dstServerId, new { sourceServerId = srcServerId });
var status = await client.Members.GetJobsAsync(job.GetProperty("data").GetProperty("jobId").GetString()!);
```

Operations are grouped by OpenAPI tag (`client.Servers`, `client.Members`, `client.Backups`, ...).
Each method documents its HTTP route and required scopes. Responses are `JsonElement`
unless the spec has a schema (`Models.WidgetConfig`, `Models.MembershipResult`, ...).
Request bodies are any object serialized with `System.Text.Json` (camelCase).

To share an `HttpClient` (e.g. from `IHttpClientFactory`):

```csharp
var client = new RestoreHubClient(new RestoreHubClientOptions { ApiKey = key, MaxRetries = 3 }, httpClient);
```

## Pagination

List operations that take `page` or `cursor` also get an `...AutoPagingAsync` variant:

```csharp
await foreach (var member in client.Members.ListMembersAutoPagingAsync(serverId))
    Console.WriteLine(member.GetProperty("discordUserId"));
```

Pages are fetched one at a time (the API asks clients not to fan out).

## Errors and retries

Non-2xx responses throw a `RestoreHubException` subclass:

| Status | Exception |
|---|---|
| 400 | `ValidationException` (`Details`) |
| 401 | `AuthenticationException` |
| 403 | `PermissionDeniedException` (`RequiredScope`, `YourScopes`) |
| 403/429 with `upgradeUrl` | `PlanLimitException` (`Code`, `Plan`, `PlanSource`, `RequiredPlan`, `LimitName`, `LimitValue`, `LimitCurrent`, `UpgradeUrl`) |
| 404 | `NotFoundException` |
| 409 | `ConflictException` |
| 429 | `RateLimitException` (`RetryAfter`, `CooldownRemainingMs`) |
| 5xx | `ServerException` |

Retries (up to `MaxRetries`, default 3) honor `Retry-After`, else exponential backoff:

- 429 is retried on any method.
- 5xx and network errors (`HttpRequestException`) are retried only for GET and HEAD, never for POST, PUT, PATCH or DELETE, so a write is never sent twice.
Plan gates are never retried: show `UpgradeUrl` to the user.

## Webhooks

```csharp
bool ok = WebhookSignature.Verify(secret, rawBody, request.Headers["X-RestoreHub-Signature"]); // 300s tolerance
```

ASP.NET Core:

```csharp
app.UseRestoreHubWebhooks("/webhooks/restorehub", builder.Configuration["RestoreHub:WebhookSecret"]!);
```

Invalid or stale signatures get `401`; the body stays readable for your handler.

## OAuth provider endpoints

`client.OAuthProvider` exposes the OIDC discovery, JWKS and userinfo routes. For the
`/api/oauth2/token` and `/api/oauth2/revoke` endpoints (form-encoded, client credentials),
use a standard OAuth library such as [IdentityModel](https://github.com/IdentityModel/IdentityModel):

```csharp
var disco = await http.GetDiscoveryDocumentAsync("https://api.restorehub.net/api/oauth2");
var token = await http.RequestAuthorizationCodeTokenAsync(new AuthorizationCodeTokenRequest
{
    Address = disco.TokenEndpoint, ClientId = clientId, ClientSecret = clientSecret,
    Code = code, RedirectUri = redirectUri,
});
await http.RevokeTokenAsync(new TokenRevocationRequest
{
    Address = disco.RevocationEndpoint, ClientId = clientId, ClientSecret = clientSecret, Token = token.AccessToken,
});
```

## Regenerating

The resources and models in `src/RestoreHub.Sdk/Generated` come from `spec/openapi.json`:

```sh
python3 tools/generate.py
```

## License

MIT
