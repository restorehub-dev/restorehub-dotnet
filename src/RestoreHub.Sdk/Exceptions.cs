using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;

namespace RestoreHub.Sdk
{
    /// <summary>Base error for any non-2xx response. Fields come from the API error envelope.</summary>
    public class RestoreHubException : Exception
    {
        /// <summary>Creates the exception.</summary>
        public RestoreHubException(HttpStatusCode status, string message, string? code, JsonElement? body, string? rawBody, TimeSpan? retryAfter)
            : base(message)
        {
            StatusCode = status; Code = code; Body = body; RawBody = rawBody; RetryAfter = retryAfter;
        }
        /// <summary>HTTP status.</summary>
        public HttpStatusCode StatusCode { get; }
        /// <summary>Machine-readable <c>code</c>, when present.</summary>
        public string? Code { get; }
        /// <summary>Parsed JSON body, when it was JSON.</summary>
        public JsonElement? Body { get; }
        /// <summary>Raw response body.</summary>
        public string? RawBody { get; }
        /// <summary>From the Retry-After header or the <c>retryAfter</c> field.</summary>
        public TimeSpan? RetryAfter { get; }
        /// <summary><c>details</c> object (validation issues, ...).</summary>
        public JsonElement? Details => Prop("details");

        /// <summary>Reads a top-level body field.</summary>
        protected JsonElement? Prop(string name) =>
            Body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : (JsonElement?)null;
        /// <summary>Reads a top-level string field.</summary>
        protected string? Str(string name) => Prop(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    }

    /// <summary>400: validation failed. See <see cref="RestoreHubException.Details"/>.</summary>
    public sealed class ValidationException : RestoreHubException
    {
        internal ValidationException(HttpStatusCode s, string m, string? c, JsonElement? b, string? r) : base(s, m, c, b, r, null) { }
    }

    /// <summary>401: key missing or invalid. Do not retry.</summary>
    public sealed class AuthenticationException : RestoreHubException
    {
        internal AuthenticationException(HttpStatusCode s, string m, string? c, JsonElement? b, string? r) : base(s, m, c, b, r, null) { }
    }

    /// <summary>403: missing scope or not your resource.</summary>
    public sealed class PermissionDeniedException : RestoreHubException
    {
        internal PermissionDeniedException(HttpStatusCode s, string m, string? c, JsonElement? b, string? r) : base(s, m, c, b, r, null) { }
        /// <summary>Scope the call needed.</summary>
        public string? RequiredScope => Str("requiredScope")
            ?? (Details is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty("requiredScope", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null);
        /// <summary>Scopes your key has.</summary>
        public IReadOnlyList<string> YourScopes
        {
            get
            {
                var list = new List<string>();
                if (Prop("yourScopes") is { ValueKind: JsonValueKind.Array } a)
                    foreach (var s in a.EnumerateArray()) if (s.ValueKind == JsonValueKind.String) list.Add(s.GetString()!);
                return list;
            }
        }
    }

    /// <summary>404.</summary>
    public sealed class NotFoundException : RestoreHubException
    {
        internal NotFoundException(HttpStatusCode s, string m, string? c, JsonElement? b, string? r) : base(s, m, c, b, r, null) { }
    }

    /// <summary>409: conflict. Re-fetch state.</summary>
    public sealed class ConflictException : RestoreHubException
    {
        internal ConflictException(HttpStatusCode s, string m, string? c, JsonElement? b, string? r) : base(s, m, c, b, r, null) { }
    }

    /// <summary>429 rate limit or cooldown without a plan upgrade path. Retried automatically first.</summary>
    public class RateLimitException : RestoreHubException
    {
        internal RateLimitException(HttpStatusCode s, string m, string? c, JsonElement? b, string? r, TimeSpan? ra) : base(s, m, c, b, r, ra) { }
        /// <summary><c>cooldownRemainingMs</c> for pull cooldowns.</summary>
        public long? CooldownRemainingMs => Prop("cooldownRemainingMs") is { ValueKind: JsonValueKind.Number } v ? v.GetInt64() : (long?)null;
    }

    /// <summary>403/429 plan or limit gate (body has <c>upgradeUrl</c>). Not retried: surface <see cref="UpgradeUrl"/>.</summary>
    public sealed class PlanLimitException : RestoreHubException
    {
        internal PlanLimitException(HttpStatusCode s, string m, string? c, JsonElement? b, string? r, TimeSpan? ra) : base(s, m, c, b, r, ra) { }
        /// <summary>Current plan, e.g. FREE.</summary>
        public string? Plan => Str("plan");
        /// <summary>account / subscription / manual / free.</summary>
        public string? PlanSource => Str("planSource");
        /// <summary>Lowest plan that lifts the gate, when it applies.</summary>
        public string? RequiredPlan => Str("requiredPlan");
        /// <summary>Pricing page.</summary>
        public string? UpgradeUrl => Str("upgradeUrl");
        /// <summary>Limit name, e.g. maxServers.</summary>
        public string? LimitName => Prop("limit") is { } l && l.TryGetProperty("name", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        /// <summary>Limit value.</summary>
        public double? LimitValue => Num("value");
        /// <summary>Current usage against the limit.</summary>
        public double? LimitCurrent => Num("current");
        private double? Num(string n) => Prop("limit") is { ValueKind: JsonValueKind.Object } l && l.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : (double?)null;
    }

    /// <summary>5xx after retries were exhausted.</summary>
    public sealed class ServerException : RestoreHubException
    {
        internal ServerException(HttpStatusCode s, string m, string? c, JsonElement? b, string? r, TimeSpan? ra) : base(s, m, c, b, r, ra) { }
    }
}
