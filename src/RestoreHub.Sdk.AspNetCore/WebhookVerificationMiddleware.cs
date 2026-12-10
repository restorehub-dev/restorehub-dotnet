using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace RestoreHub.Sdk.AspNetCore
{
    /// <summary>Options for <see cref="WebhookVerificationMiddleware"/>.</summary>
    public sealed class RestoreHubWebhookOptions
    {
        /// <summary>Webhook signing secret from the widget settings.</summary>
        public string Secret { get; set; } = "";
        /// <summary>Allowed clock skew. Default 300s.</summary>
        public TimeSpan Tolerance { get; set; } = WebhookSignature.DefaultTolerance;
    }

    /// <summary>Rejects requests with a missing or bad <c>X-RestoreHub-Signature</c> with 401. The body stays readable downstream.</summary>
    public sealed class WebhookVerificationMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly RestoreHubWebhookOptions _options;

        /// <summary>Creates the middleware.</summary>
        public WebhookVerificationMiddleware(RequestDelegate next, RestoreHubWebhookOptions options)
        {
            _next = next;
            _options = options;
            if (string.IsNullOrEmpty(options.Secret)) throw new ArgumentException("Webhook secret is required.", nameof(options));
        }

        /// <summary>Middleware entry point.</summary>
        public async Task InvokeAsync(HttpContext context)
        {
            context.Request.EnableBuffering();
            using var ms = new MemoryStream();
            await context.Request.Body.CopyToAsync(ms, context.RequestAborted);
            context.Request.Body.Position = 0;

            var header = context.Request.Headers[WebhookSignature.HeaderName].ToString();
            if (!WebhookSignature.Verify(_options.Secret, ms.ToArray(), header, _options.Tolerance))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            await _next(context);
        }
    }

    /// <summary>Registration helpers.</summary>
    public static class RestoreHubWebhookExtensions
    {
        /// <summary>Verifies Restore Hub webhook signatures on requests under <paramref name="path"/>.</summary>
        public static IApplicationBuilder UseRestoreHubWebhooks(this IApplicationBuilder app, PathString path, string secret, TimeSpan? tolerance = null)
            => app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments(path),
                b => b.UseMiddleware<WebhookVerificationMiddleware>(new RestoreHubWebhookOptions
                {
                    Secret = secret,
                    Tolerance = tolerance ?? WebhookSignature.DefaultTolerance,
                }));
    }
}
