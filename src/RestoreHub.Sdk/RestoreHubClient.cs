using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RestoreHub.Sdk
{
    /// <summary>Restore Hub API client. Operations are grouped by resource, e.g. <c>client.Servers.ListServersAsync()</c>.</summary>
    public sealed partial class RestoreHubClient : IDisposable
    {
        private readonly HttpClient _http;
        private readonly bool _ownsHttp;
        private readonly RestoreHubClientOptions _options;

        /// <summary>JSON settings used for requests and responses.</summary>
        public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        /// <summary>Creates a client with an API key.</summary>
        public RestoreHubClient(string apiKey) : this(new RestoreHubClientOptions { ApiKey = apiKey }) { }

        /// <summary>Creates a client. Pass your own <paramref name="httpClient"/> (e.g. from IHttpClientFactory) to control its lifetime.</summary>
        public RestoreHubClient(RestoreHubClientOptions options, HttpClient? httpClient = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _ownsHttp = httpClient == null;
            _http = httpClient ?? new HttpClient();
        }

        /// <summary>Number of operations generated from the OpenAPI spec.</summary>
        public static int OperationCount => GeneratedInfo.OperationCount;

        /// <inheritdoc/>
        public void Dispose() { if (_ownsHttp) _http.Dispose(); }

        internal async Task<T> SendAsync<T>(string method, string path, (string, object?)[]? query, object? body, CancellationToken ct)
        {
            using var response = await SendRawAsync(method, path, query, body, ct).ConfigureAwait(false);
            var text = response.Content == null ? "" : await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text)) return default!;
            return JsonSerializer.Deserialize<T>(text, JsonOptions)!;
        }

        internal async IAsyncEnumerable<JsonElement> PaginateAsync(string path, (string, object?)[]? query, bool cursorMode, [EnumeratorCancellation] CancellationToken ct)
        {
            var baseQuery = query ?? new (string, object?)[0];
            object? cursor = null;
            long page = 1;
            while (true)
            {
                var q = new List<(string, object?)>(baseQuery) { cursorMode ? ("cursor", cursor) : ("page", (object?)page) };
                var doc = await SendAsync<JsonElement>("GET", path, q.ToArray(), null, ct).ConfigureAwait(false);
                if (doc.ValueKind != JsonValueKind.Object) yield break;
                var items = ItemsOf(doc);
                var count = 0;
                foreach (var item in items) { count++; yield return item; }
                if (count == 0) yield break;

                if (doc.TryGetProperty("nextCursor", out var nc) && nc.ValueKind == JsonValueKind.String)
                {
                    cursor = nc.GetString();
                    cursorMode = true;
                    continue;
                }
                if (cursorMode) yield break;
                // page mode: stop at pagination.totalPages when sent, else when a page comes back empty
                if (doc.TryGetProperty("pagination", out var p) && p.ValueKind == JsonValueKind.Object
                    && p.TryGetProperty("totalPages", out var tp) && tp.ValueKind == JsonValueKind.Number && page >= tp.GetInt64())
                    yield break;
                page++;
            }
        }

        private static IEnumerable<JsonElement> ItemsOf(JsonElement doc)
        {
            foreach (var name in new[] { "items", "data" })
                if (doc.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    return arr.EnumerateArray();
            foreach (var prop in doc.EnumerateObject())
                if (prop.Value.ValueKind == JsonValueKind.Array) return prop.Value.EnumerateArray();
            return new JsonElement[0];
        }

        private async Task<HttpResponseMessage> SendRawAsync(string method, string path, (string, object?)[]? query, object? body, CancellationToken ct)
        {
            var uri = new Uri(_options.BaseUrl, path + BuildQuery(query));
            for (var attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(new HttpMethod(method), uri);
                request.Headers.UserAgent.ParseAdd("restorehub-dotnet/1.0.0");
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (!string.IsNullOrEmpty(_options.ApiKey))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
                if (body is HttpContent content)
                    request.Content = content; // shortcut: multipart content can't be replayed, so uploads are not retried
                else if (body != null)
                    request.Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");

                // Same rules in every Restore Hub SDK: 429 on any method (never plan gates);
                // 5xx and network errors only on GET/HEAD, since writes may already have taken effect.
                var idempotent = method == "GET" || method == "HEAD";
                var canRetry = attempt < _options.MaxRetries && !(body is HttpContent);
                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, ct).ConfigureAwait(false);
                }
                catch (HttpRequestException) when (idempotent && canRetry)
                {
                    await Task.Delay(Backoff(attempt, null), ct).ConfigureAwait(false);
                    continue;
                }
                if (response.IsSuccessStatusCode) return response;

                var raw = response.Content == null ? "" : await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var error = ToException(response, raw);
                var retryable = error is RateLimitException || (error is ServerException && idempotent);
                response.Dispose();
                if (!retryable || !canRetry) throw error;
                await Task.Delay(Backoff(attempt, error.RetryAfter), ct).ConfigureAwait(false);
            }
        }

        private TimeSpan Backoff(int attempt, TimeSpan? retryAfter)
        {
            var delay = retryAfter ?? TimeSpan.FromMilliseconds(_options.InitialRetryDelay.TotalMilliseconds * Math.Pow(2, attempt));
            return delay > _options.MaxRetryDelay ? _options.MaxRetryDelay : delay;
        }

        private static string BuildQuery((string, object?)[]? query)
        {
            if (query == null) return "";
            var sb = new StringBuilder();
            foreach (var (name, value) in query)
            {
                if (value == null) continue;
                var s = value switch
                {
                    bool b => b ? "true" : "false",
                    IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                    _ => value.ToString(),
                };
                sb.Append(sb.Length == 0 ? '?' : '&').Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(s ?? ""));
            }
            return sb.ToString();
        }

        internal static RestoreHubException ToException(HttpResponseMessage response, string raw)
        {
            JsonElement? body = null;
            try { if (!string.IsNullOrWhiteSpace(raw)) body = JsonDocument.Parse(raw).RootElement.Clone(); } catch (JsonException) { }
            string? Field(string n) => body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            var status = response.StatusCode;
            var message = Field("error") ?? Field("message") ?? $"HTTP {(int)status} {response.ReasonPhrase}";
            var code = Field("code");
            TimeSpan? retryAfter = null;
            var ra = response.Headers.RetryAfter;
            if (ra?.Delta is { } d) retryAfter = d;
            else if (ra?.Date is { } date) retryAfter = date - DateTimeOffset.UtcNow;
            else if (body is { ValueKind: JsonValueKind.Object } bb && bb.TryGetProperty("retryAfter", out var rv) && rv.ValueKind == JsonValueKind.Number)
                retryAfter = TimeSpan.FromSeconds(rv.GetDouble());
            if (retryAfter < TimeSpan.Zero) retryAfter = TimeSpan.Zero;

            var s = (int)status;
            if ((s == 403 || s == 429) && Field("upgradeUrl") != null) return new PlanLimitException(status, message, code, body, raw, retryAfter);
            if (s == 429) return new RateLimitException(status, message, code, body, raw, retryAfter);
            if (s >= 500) return new ServerException(status, message, code, body, raw, retryAfter);
            return s switch
            {
                400 => new ValidationException(status, message, code, body, raw),
                401 => new AuthenticationException(status, message, code, body, raw),
                403 => new PermissionDeniedException(status, message, code, body, raw),
                404 => new NotFoundException(status, message, code, body, raw),
                409 => new ConflictException(status, message, code, body, raw),
                _ => new RestoreHubException(status, message, code, body, raw, retryAfter),
            };
        }
    }
}
