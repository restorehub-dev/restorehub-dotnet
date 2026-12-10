using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using RestoreHub.Sdk;
using RestoreHub.Sdk.AspNetCore;
using Xunit;

public sealed class FakeHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();
    public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = new();

    public FakeHandler Enqueue(HttpStatusCode status, string json, Action<HttpResponseMessage>? configure = null)
    {
        _responses.Enqueue(_ =>
        {
            var r = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            configure?.Invoke(r);
            return r;
        });
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add((request, request.Content == null ? null : await request.Content.ReadAsStringAsync(ct)));
        return _responses.Dequeue()(request);
    }
}

public class ClientTests
{
    private static (RestoreHubClient, FakeHandler) Make()
    {
        var h = new FakeHandler();
        var c = new RestoreHubClient(new RestoreHubClientOptions { ApiKey = "rh_test", InitialRetryDelay = TimeSpan.FromMilliseconds(1) }, new HttpClient(h));
        return (c, h);
    }

    [Fact]
    public void GeneratedOperationCountIs182()
    {
        var ops = typeof(RestoreHubClient).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods())
            .Select(m => m.GetCustomAttribute<RestoreHubOperationAttribute>())
            .Where(a => a != null)
            .Select(a => a!.Method + " " + a.Path)
            .Distinct()
            .Count();
        Assert.Equal(182, ops);
        Assert.Equal(182, RestoreHubClient.OperationCount);
    }

    [Fact]
    public async Task SendsAuthPathQueryAndBody()
    {
        var (c, h) = Make();
        h.Enqueue(HttpStatusCode.OK, "{\"data\":{\"ok\":true}}");
        var res = await c.Members.ListMembersAsync("srv 1", page: 2, limit: 10);
        var (req, _) = h.Requests.Single();
        Assert.Equal("Bearer rh_test", req.Headers.Authorization!.ToString());
        Assert.Equal("https://api.restorehub.net/api/v1/servers/srv%201/members?page=2&limit=10", req.RequestUri!.AbsoluteUri);
        Assert.True(res.GetProperty("data").GetProperty("ok").GetBoolean());

        h.Enqueue(HttpStatusCode.OK, "{}");
        await c.Members.PullAsync("s", new { sourceServerId = "x" });
        Assert.Equal("{\"sourceServerId\":\"x\"}", h.Requests[1].Body);
    }

    [Fact]
    public async Task RetriesRateLimitHonoringRetryAfterThenSucceeds()
    {
        var (c, h) = Make();
        h.Enqueue((HttpStatusCode)429, "{\"error\":\"slow\",\"code\":\"RATE_LIMITED\"}", r => r.Headers.Add("Retry-After", "0"))
         .Enqueue(HttpStatusCode.BadGateway, "{\"error\":\"bad\"}")
         .Enqueue(HttpStatusCode.OK, "{\"ok\":1}");
        var res = await c.Servers.ListServersAsync();
        Assert.Equal(3, h.Requests.Count);
        Assert.Equal(1, res.GetProperty("ok").GetInt32());
    }

    [Fact]
    public async Task PostWith503IsNotRetried()
    {
        var (c, h) = Make();
        h.Enqueue(HttpStatusCode.ServiceUnavailable, "{\"error\":\"down\"}");
        await Assert.ThrowsAsync<ServerException>(() => c.Servers.CreateServersAsync(new { }));
        Assert.Single(h.Requests);
    }

    [Fact]
    public async Task GetWith503IsRetried()
    {
        var (c, h) = Make();
        h.Enqueue(HttpStatusCode.ServiceUnavailable, "{\"error\":\"down\"}").Enqueue(HttpStatusCode.OK, "{}");
        await c.Servers.ListServersAsync();
        Assert.Equal(2, h.Requests.Count);
    }

    [Fact]
    public async Task PostWith429IsRetried()
    {
        var (c, h) = Make();
        h.Enqueue((HttpStatusCode)429, "{\"error\":\"slow\",\"code\":\"RATE_LIMITED\"}", r => r.Headers.Add("Retry-After", "0"))
         .Enqueue(HttpStatusCode.OK, "{}");
        await c.Servers.CreateServersAsync(new { });
        Assert.Equal(2, h.Requests.Count);
    }

    [Fact]
    public async Task GivesUpAfterMaxRetries()
    {
        var (c, h) = Make();
        for (var i = 0; i < 4; i++) h.Enqueue(HttpStatusCode.InternalServerError, "{\"error\":\"boom\"}");
        var ex = await Assert.ThrowsAsync<ServerException>(() => c.Servers.ListServersAsync());
        Assert.Equal(4, h.Requests.Count);
        Assert.Equal("boom", ex.Message);
    }

    [Fact]
    public async Task PlanErrorIsTypedAndNotRetried()
    {
        var (c, h) = Make();
        h.Enqueue(HttpStatusCode.Forbidden, "{\"error\":\"Server limit reached (1/1).\",\"code\":\"MAX_SERVERS_REACHED\",\"limit\":{\"name\":\"maxServers\",\"value\":1,\"current\":1},\"plan\":\"FREE\",\"planSource\":\"account\",\"requiredPlan\":\"STARTER\",\"upgradeUrl\":\"https://restorehub.net/pricing\"}");
        var ex = await Assert.ThrowsAsync<PlanLimitException>(() => c.Servers.CreateServersAsync(new { }));
        Assert.Single(h.Requests);
        Assert.Equal("MAX_SERVERS_REACHED", ex.Code);
        Assert.Equal("maxServers", ex.LimitName);
        Assert.Equal(1, ex.LimitCurrent);
        Assert.Equal("STARTER", ex.RequiredPlan);
        Assert.Equal("https://restorehub.net/pricing", ex.UpgradeUrl);
    }

    [Theory]
    [InlineData(400, typeof(ValidationException))]
    [InlineData(401, typeof(AuthenticationException))]
    [InlineData(403, typeof(PermissionDeniedException))]
    [InlineData(404, typeof(NotFoundException))]
    [InlineData(409, typeof(ConflictException))]
    public async Task MapsStatusToException(int status, Type expected)
    {
        var (c, h) = Make();
        h.Enqueue((HttpStatusCode)status, "{\"error\":\"nope\",\"requiredScope\":\"servers:read\",\"yourScopes\":[\"a\"]}");
        var ex = await Assert.ThrowsAnyAsync<RestoreHubException>(() => c.Servers.GetServersAsync("1"));
        Assert.IsType(expected, ex);
        if (ex is PermissionDeniedException p) { Assert.Equal("servers:read", p.RequiredScope); Assert.Equal(new[] { "a" }, p.YourScopes); }
    }

    [Fact]
    public async Task CursorPagination()
    {
        var (c, h) = Make();
        h.Enqueue(HttpStatusCode.OK, "{\"items\":[{\"id\":1},{\"id\":2}],\"nextCursor\":\"abc\"}")
         .Enqueue(HttpStatusCode.OK, "{\"items\":[{\"id\":3}],\"nextCursor\":null}");
        var ids = new List<int>();
        await foreach (var i in c.Members.ListPullsAutoPagingAsync("s", limit: 2)) ids.Add(i.GetProperty("id").GetInt32());
        Assert.Equal(new[] { 1, 2, 3 }, ids);
        Assert.Contains("cursor=abc", h.Requests[1].Request.RequestUri!.Query);
    }

    [Fact]
    public async Task PagePagination()
    {
        var (c, h) = Make();
        h.Enqueue(HttpStatusCode.OK, "{\"data\":[{\"id\":1}],\"pagination\":{\"page\":1,\"totalPages\":2}}")
         .Enqueue(HttpStatusCode.OK, "{\"data\":[{\"id\":2}],\"pagination\":{\"page\":2,\"totalPages\":2}}");
        var n = 0;
        await foreach (var _ in c.Servers.ListServersAutoPagingAsync()) n++;
        Assert.Equal(2, n);
        Assert.Equal(2, h.Requests.Count);
    }

    [Fact]
    public void WebhookSignatureVerification()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var body = "{\"type\":\"member.verified\"}";
        var header = WebhookSignature.Sign("whsec", body, now);
        Assert.True(WebhookSignature.Verify("whsec", body, header, now: now));
        Assert.False(WebhookSignature.Verify("other", body, header, now: now));
        Assert.False(WebhookSignature.Verify("whsec", body + " ", header, now: now));
        Assert.False(WebhookSignature.Verify("whsec", body, header, now: now.AddSeconds(301)));
        Assert.False(WebhookSignature.Verify("whsec", body, "garbage", now: now));
        Assert.False(WebhookSignature.Verify("whsec", body, null, now: now));
    }

    [Fact]
    public async Task MiddlewareRejectsBadSignatureAndPassesGoodOne()
    {
        var body = "{\"a\":1}";
        string? seen = null;
        var mw = new WebhookVerificationMiddleware(async ctx => { seen = await new StreamReader(ctx.Request.Body).ReadToEndAsync(); },
            new RestoreHubWebhookOptions { Secret = "whsec" });

        HttpContext Ctx(string sig)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            ctx.Request.Headers[WebhookSignature.HeaderName] = sig;
            return ctx;
        }

        var bad = Ctx("t=1,v1=00");
        await mw.InvokeAsync(bad);
        Assert.Equal(401, bad.Response.StatusCode);
        Assert.Null(seen);

        await mw.InvokeAsync(Ctx(WebhookSignature.Sign("whsec", body, DateTimeOffset.UtcNow)));
        Assert.Equal(body, seen);
    }
}
