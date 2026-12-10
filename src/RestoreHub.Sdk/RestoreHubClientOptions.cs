using System;

namespace RestoreHub.Sdk
{
    /// <summary>Settings for <see cref="RestoreHubClient"/>.</summary>
    public sealed class RestoreHubClientOptions
    {
        /// <summary>API key (<c>rh_...</c>). Optional for public endpoints only.</summary>
        public string? ApiKey { get; set; }

        /// <summary>API origin. Operation paths already include <c>/api/v1</c>.</summary>
        public Uri BaseUrl { get; set; } = new Uri("https://api.restorehub.net");

        /// <summary>Retries for 429 (any method, never plan gates) and for 5xx / network errors on GET and HEAD only. AGENTS.md recommends at most 3.</summary>
        public int MaxRetries { get; set; } = 3;

        /// <summary>First backoff delay; doubles per attempt when no Retry-After header is sent.</summary>
        public TimeSpan InitialRetryDelay { get; set; } = TimeSpan.FromMilliseconds(500);

        /// <summary>Upper bound for a single wait, including Retry-After.</summary>
        public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(60);
    }
}
