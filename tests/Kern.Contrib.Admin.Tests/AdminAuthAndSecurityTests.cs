using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Kern.Auth;
using Kern.Cache;
using Kern.Contrib.Admin;
using Kern.Core;
using Kern.Core.UI;
using Kern.Jobs;
using Kern.Jobs.Workflows;
using Kern.RateLimiting;
using Kern.Verify;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Kern.Contrib.Admin.Tests;

public sealed partial class AdminAuthAndSecurityTests
{
    private const string _policyName = "KernAdmin";
    private const string _secretConnectionString = "Host=db.internal;Database=prod;Username=svc;Password=ULTRA_SECRET_PG_PASS";
    private const string _secretSessionKey = "SESSION_KEY_NEVER_EXPOSE_987654";
    private const string _secretApiToken = "kern_pat_SECRET_TOKEN_1234567890abcdef";
    private const string _secretJobPayload = "JOB_PAYLOAD_CREDIT_CARD_4111111111111111";
    private const string _secretWorkflowPayload = "WORKFLOW_SECRET_APPROVAL_TOKEN_XYZ999";
    private const string _secretCacheKey = "cache:secret-user-email@example.com";
    private const string _secretCacheValue = "CACHE_SECRET_SSN_000112222";
    private const string _secretPartitionKey = "auth-login:203.0.113.42:secret-user";

    [Fact]
    public void StartupValidation_FailsClosedWhenAuthorizationPolicyMissing()
    {
        KernOptions options = new();
        options.Packages.Add(new KernAdminPackage());

        KernStartupException ex = Assert.Throws<KernStartupException>(() => KernStartupValidator.Validate(options));
        Assert.Contains(ex.Errors, static e => e.Contains("AuthorizationPolicy", StringComparison.Ordinal));
    }

    [Fact]
    public void StartupValidation_AggregatesAllInvalidAdminOptionsAtOnce()
    {
        KernOptions options = new();
        options.Packages.Add(new KernAdminPackage(static admin =>
        {
            admin.AuthorizationPolicy = "   ";
            admin.RoutePrefix = "admin/";
            admin.Title = string.Empty;
            admin.MaxFailedJobs = 0;
            admin.MaxWorkflowRuns = 999;
            admin.MaxSessions = -1;
            admin.MaxRateLimitWindows = 1000;
            admin.QueueNames.Add("INVALID QUEUE!");
        }));

        KernStartupException ex = Assert.Throws<KernStartupException>(() => KernStartupValidator.Validate(options));
        Assert.Contains(ex.Errors, static e => e.Contains("AuthorizationPolicy", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, static e => e.Contains("RoutePrefix", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, static e => e.Contains("Title", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, static e => e.Contains("MaxFailedJobs", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, static e => e.Contains("MaxWorkflowRuns", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, static e => e.Contains("MaxSessions", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, static e => e.Contains("MaxRateLimitWindows", StringComparison.Ordinal));
        Assert.Contains(ex.Errors, static e => e.Contains("QueueNames[0]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AdminEndpoints_EnforceFailClosedAuthAndServeAssets()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await StartAdminTestAppAsync(enableSafeActions: true, ct);

        using HttpClient anonClient = app.GetTestClient();
        using HttpResponseMessage anonHtml = await anonClient.GetAsync(new Uri("/_kern/admin", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.Redirect, anonHtml.StatusCode);
        Assert.Contains("/login", anonHtml.Headers.Location?.ToString(), StringComparison.Ordinal);

        using HttpResponseMessage anonJson = await anonClient.GetAsync(new Uri("/_kern/admin/api/snapshot", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonJson.StatusCode);

        using HttpResponseMessage anonRetry = await anonClient.PostAsync(
            new Uri("/_kern/admin/actions/jobs/retry", UriKind.Relative),
            new FormUrlEncodedContent([]),
            ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonRetry.StatusCode);

        string memberCookie = await MintSessionCookieAsync(app, "member-1", "Member", ct);
        using HttpResponseMessage memberHtml = await SendWithCookieAsync(anonClient, HttpMethod.Get, "/_kern/admin", memberCookie, ct);
        Assert.Equal(HttpStatusCode.Forbidden, memberHtml.StatusCode);

        using HttpResponseMessage memberJson = await SendWithCookieAsync(anonClient, HttpMethod.Get, "/_kern/admin/api/snapshot", memberCookie, ct);
        Assert.Equal(HttpStatusCode.Forbidden, memberJson.StatusCode);

        string adminCookie = await MintSessionCookieAsync(app, "admin-1", "Admin", ct);
        using HttpResponseMessage adminHtml = await SendWithCookieAsync(anonClient, HttpMethod.Get, "/_kern/admin", adminCookie, ct);
        Assert.Equal(HttpStatusCode.OK, adminHtml.StatusCode);
        string html = await adminHtml.Content.ReadAsStringAsync(ct);
        Assert.Contains("/vendor/kern-ui/kern-ui.css", html, StringComparison.Ordinal);
        Assert.Contains("/vendor/kern-admin/kern-admin.css", html, StringComparison.Ordinal);

        using HttpResponseMessage adminJson = await SendWithCookieAsync(anonClient, HttpMethod.Get, "/_kern/admin/api/snapshot", adminCookie, ct);
        Assert.Equal(HttpStatusCode.OK, adminJson.StatusCode);

        using HttpResponseMessage uiCss = await anonClient.GetAsync(new Uri("/vendor/kern-ui/kern-ui.css", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, uiCss.StatusCode);
        using HttpResponseMessage adminCss = await anonClient.GetAsync(new Uri("/vendor/kern-admin/kern-admin.css", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, adminCss.StatusCode);

        await app.StopAsync(ct);
    }

    [Fact]
    public async Task AdminEndpoints_RedactSecretsFromHtmlAndJson()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await StartAdminTestAppAsync(enableSafeActions: true, ct);
        await SeedSensitiveDataAsync(app, ct);

        using HttpClient client = app.GetTestClient();
        string adminCookie = await MintSessionCookieAsync(app, "admin-redaction", "Admin", ct);

        using HttpResponseMessage htmlResponse = await SendWithCookieAsync(client, HttpMethod.Get, "/_kern/admin", adminCookie, ct);
        Assert.Equal(HttpStatusCode.OK, htmlResponse.StatusCode);
        string html = await htmlResponse.Content.ReadAsStringAsync(ct);

        using HttpResponseMessage jsonResponse = await SendWithCookieAsync(client, HttpMethod.Get, "/_kern/admin/api/snapshot", adminCookie, ct);
        Assert.Equal(HttpStatusCode.OK, jsonResponse.StatusCode);
        string json = await jsonResponse.Content.ReadAsStringAsync(ct);

        string[] forbiddenSecrets =
        [
            _secretConnectionString,
            "ULTRA_SECRET_PG_PASS",
            _secretSessionKey,
            _secretApiToken,
            "SECRET_TOKEN_1234567890abcdef",
            _secretJobPayload,
            "4111111111111111",
            _secretWorkflowPayload,
            _secretCacheKey,
            _secretCacheValue,
            _secretPartitionKey,
            "203.0.113.42",
        ];

        foreach (string secret in forbiddenSecrets)
        {
            Assert.DoesNotContain(secret, html, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, json, StringComparison.Ordinal);
        }

        Assert.Contains("window #1", json, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", html, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", json, StringComparison.Ordinal);

        string redactedEmail = KernAdminRedactor.RedactDiagnostic("link=kern_ev_SENSITIVE_EMAIL_TOKEN_123");
        string redactedReset = KernAdminRedactor.RedactDiagnostic("link=kern_pr_SENSITIVE_RESET_TOKEN_456");
        Assert.DoesNotContain("SENSITIVE_EMAIL_TOKEN_123", redactedEmail, StringComparison.Ordinal);
        Assert.DoesNotContain("SENSITIVE_RESET_TOKEN_456", redactedReset, StringComparison.Ordinal);

        await app.StopAsync(ct);
    }

    [Fact]
    public async Task AdminActions_RequireValidAntiforgeryTokenAndRejectUnknownFields()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplication app = await StartAdminTestAppAsync(enableSafeActions: true, ct);
        await SeedSensitiveDataAsync(app, ct);

        using HttpClient client = app.GetTestClient();
        string adminCookie = await MintSessionCookieAsync(app, "admin-csrf", "Admin", ct);
        string memberCookie = await MintSessionCookieAsync(app, "victim-member", "Member", ct);

        // Missing CSRF token is refused.
        using HttpRequestMessage missingCsrf = new(HttpMethod.Post, "/_kern/admin/actions/jobs/retry")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("jobId", "1")]),
        };
        missingCsrf.Headers.Add("Cookie", adminCookie);
        using HttpResponseMessage missingCsrfResp = await client.SendAsync(missingCsrf, ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrfResp.StatusCode);

        // Fetch dashboard to get valid antiforgery cookie + hidden form field token.
        using HttpResponseMessage dashResp = await SendWithCookieAsync(client, HttpMethod.Get, "/_kern/admin", adminCookie, ct);
        string dashHtml = await dashResp.Content.ReadAsStringAsync(ct);
        string antiforgeryCookie = ExtractAntiforgeryCookie(dashResp);
        string csrfToken = ExtractAntiforgeryToken(dashHtml);
        string combinedCookies = $"{adminCookie}; {antiforgeryCookie}";

        // Unknown form field is refused (Rule 11).
        using HttpRequestMessage unknownFieldReq = new(HttpMethod.Post, "/_kern/admin/actions/jobs/retry")
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("__RequestVerificationToken", csrfToken),
                new KeyValuePair<string, string>("unexpected", "boom"),
            ]),
        };
        unknownFieldReq.Headers.Add("Cookie", combinedCookies);
        using HttpResponseMessage unknownFieldResp = await client.SendAsync(unknownFieldReq, ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknownFieldResp.StatusCode);

        // Blank jobId is refused instead of silently retrying all failed jobs.
        using HttpRequestMessage blankJobIdReq = new(HttpMethod.Post, "/_kern/admin/actions/jobs/retry")
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("__RequestVerificationToken", csrfToken),
                new KeyValuePair<string, string>("jobId", "   "),
            ]),
        };
        blankJobIdReq.Headers.Add("Cookie", combinedCookies);
        using HttpResponseMessage blankJobIdResp = await client.SendAsync(blankJobIdReq, ct);
        Assert.Equal(HttpStatusCode.BadRequest, blankJobIdResp.StatusCode);

        // Valid CSRF retry succeeds with PRG redirect.
        IQueueDriver queue = app.Services.GetRequiredService<IQueueDriver>();
        IReadOnlyList<FailedJobRecord> failedBefore = await queue.GetFailedAsync(10, ct);
        long failedJobId = Assert.Single(failedBefore).Id;

        using HttpRequestMessage retryReq = new(HttpMethod.Post, "/_kern/admin/actions/jobs/retry")
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("__RequestVerificationToken", csrfToken),
                new KeyValuePair<string, string>("jobId", failedJobId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ]),
        };
        retryReq.Headers.Add("Cookie", combinedCookies);
        using HttpResponseMessage retryResp = await client.SendAsync(retryReq, ct);
        Assert.Equal(HttpStatusCode.Redirect, retryResp.StatusCode);
        Assert.Contains("notice=job-retried", retryResp.Headers.Location?.ToString(), StringComparison.Ordinal);
        Assert.Empty(await queue.GetFailedAsync(10, ct));

        // Valid CSRF session revoke succeeds.
        IKernSessionManager sessionManager = app.Services.GetRequiredService<IKernSessionManager>();
        IReadOnlyList<AuthSessionSummary> activeBefore = await sessionManager.ListActiveSessionsAsync("victim-member", 10, ct);
        Guid victimSessionId = Assert.Single(activeBefore).SessionId;

        using HttpRequestMessage revokeReq = new(HttpMethod.Post, "/_kern/admin/actions/sessions/revoke")
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("__RequestVerificationToken", csrfToken),
                new KeyValuePair<string, string>("sessionId", victimSessionId.ToString("D")),
            ]),
        };
        revokeReq.Headers.Add("Cookie", combinedCookies);
        using HttpResponseMessage revokeResp = await client.SendAsync(revokeReq, ct);
        Assert.Equal(HttpStatusCode.Redirect, revokeResp.StatusCode);
        Assert.Contains("notice=session-revoked", revokeResp.Headers.Location?.ToString(), StringComparison.Ordinal);
        Assert.Empty(await sessionManager.ListActiveSessionsAsync("victim-member", 10, ct));

        // Revoked member cookie is now rejected.
        using HttpResponseMessage afterRevoke = await SendWithCookieAsync(client, HttpMethod.Get, "/_kern/admin", memberCookie, ct);
        Assert.Equal(HttpStatusCode.Redirect, afterRevoke.StatusCode);

        await app.StopAsync(ct);
    }

    [Fact]
    public async Task AdminEndpoints_RespectEnableSafeActionsFalseAndMissingSubsystems()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        KernOptions options = new()
        {
            EnableStaticAssets = false,
            TimeProvider = timeProvider,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
            ConfigureServices = static services =>
            {
                services.AddAuthorizationBuilder()
                    .AddPolicy(_policyName, static policy => policy.RequireRole("Admin"));
                services.AddAuthentication("TestScheme")
                    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, HeaderTestAuthHandler>("TestScheme", static _ => { });
            },
        };
        options.Packages.Add(new KernAdminPackage(static admin =>
        {
            admin.AuthorizationPolicy = _policyName;
            admin.EnableSafeActions = false;
        }));

        await using WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);

        using HttpClient client = app.GetTestClient();
        using HttpRequestMessage htmlReq = new(HttpMethod.Get, "/_kern/admin");
        htmlReq.Headers.Add("X-Test-Role", "Admin");
        using HttpResponseMessage htmlResp = await client.SendAsync(htmlReq, ct);
        Assert.Equal(HttpStatusCode.OK, htmlResp.StatusCode);
        string html = await htmlResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("is not registered", html, StringComparison.Ordinal);
        Assert.DoesNotContain("/actions/jobs/retry", html, StringComparison.Ordinal);

        using HttpRequestMessage retryReq = new(HttpMethod.Post, "/_kern/admin/actions/jobs/retry");
        retryReq.Headers.Add("X-Test-Role", "Admin");
        using HttpResponseMessage retryResp = await client.SendAsync(retryReq, ct);
        Assert.Equal(HttpStatusCode.NotFound, retryResp.StatusCode);

        await app.StopAsync(ct);
    }

    [Fact]
    public async Task AdminAssets_SupportWebRootOverride()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string tempRoot = Path.Combine(Path.GetTempPath(), $"kern-admin-override-{Guid.NewGuid():N}");
        string uiOverrideDir = Path.Combine(tempRoot, "vendor", "kern-ui");
        string adminOverrideDir = Path.Combine(tempRoot, "vendor", "kern-admin");
        Directory.CreateDirectory(uiOverrideDir);
        Directory.CreateDirectory(adminOverrideDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(uiOverrideDir, "kern-ui.css"), "/* custom-ui-override */", ct);
            await File.WriteAllTextAsync(Path.Combine(adminOverrideDir, "kern-admin.css"), "/* custom-admin-override */", ct);

            KernOptions options = new()
            {
                EnableStaticAssets = false,
                ConfigureBuilder = builder =>
                {
                    builder.WebHost.UseTestServer();
                    builder.Environment.WebRootPath = tempRoot;
                    builder.Environment.WebRootFileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(tempRoot);
                },
                ConfigureServices = static services =>
                {
                    services.AddAuthorizationBuilder()
                        .AddPolicy(_policyName, static policy => policy.RequireRole("Admin"));
                },
            };
            options.Packages.Add(new KernAdminPackage(static admin => admin.AuthorizationPolicy = _policyName));

            await using WebApplication app = KernApp.Build([], options);
            await app.StartAsync(ct);

            using HttpClient client = app.GetTestClient();
            string uiCss = await client.GetStringAsync(new Uri("/vendor/kern-ui/kern-ui.css", UriKind.Relative), ct);
            string adminCss = await client.GetStringAsync(new Uri("/vendor/kern-admin/kern-admin.css", UriKind.Relative), ct);

            Assert.Equal("/* custom-ui-override */", uiCss);
            Assert.Equal("/* custom-admin-override */", adminCss);

            await app.StopAsync(ct);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    internal static async Task<WebApplication> StartAdminTestAppAsync(bool enableSafeActions, CancellationToken ct)
    {
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        KernOptions options = new()
        {
            EnableStaticAssets = false,
            TimeProvider = timeProvider,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
            ConfigureServices = static services =>
            {
                services.AddAuthorizationBuilder()
                    .AddPolicy(_policyName, static policy => policy.RequireRole("Admin"));
            },
        };

        options.Packages.Add(new KernJobsPackage());
        options.Packages.Add(new KernAuthPackage(static auth => auth.RequireHttpsCookie = false));
        options.Packages.Add(new KernCachePackage(static cache => cache.KeyPrefix = "admin-test"));
        options.Packages.Add(new KernRateLimitingPackage());
        options.Packages.Add(new KernVerifyPackage());
        options.Packages.Add(new KernAdminPackage(admin =>
        {
            admin.AuthorizationPolicy = _policyName;
            admin.EnableSafeActions = enableSafeActions;
        }));

        options.Routes.Web = static web =>
        {
            web.MapGet("/test-mint", async (HttpContext ctx, IKernSessionManager sessions) =>
            {
                string userId = ctx.Request.Query["userId"].ToString();
                string role = ctx.Request.Query["role"].ToString();
                ClaimsPrincipal principal = new(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId),
                        new Claim(ClaimTypes.Name, userId),
                        new Claim(ClaimTypes.Role, role),
                    ],
                    KernAuthDefaults.AuthenticationScheme));
                await sessions.SignInAsync(ctx, principal, cancellationToken: ctx.RequestAborted);
                return Results.Ok();
            });
        };

        WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);
        return app;
    }

    internal static async Task SeedSensitiveDataAsync(WebApplication app, CancellationToken ct)
    {
        IQueueDriver queue = app.Services.GetRequiredService<IQueueDriver>();
        await queue.PushAsync(
            new QueueEnqueueItem("default", "billing.charge", _secretJobPayload, 3, TimeSpan.Zero, null),
            ct);
        IReadOnlyList<ReservedJob> reserved = await queue.ReserveBatchAsync("default", 1, TimeSpan.FromMinutes(5), "worker-1", ct);
        await queue.FailAsync(
            reserved[0].Id,
            reserved[0].LeaseToken,
            "InvalidOperationException",
            $"Failed connecting {_secretConnectionString} with {_secretApiToken} session_key={_secretSessionKey}",
            ct);

        IWorkflowStore workflows = app.Services.GetRequiredService<IWorkflowStore>();
        WorkflowStartResult run = await workflows.CreateRunAsync(
            new WorkflowCreateRequest(Guid.CreateVersion7(), "approval.flow", "default", _secretWorkflowPayload, 3, null),
            ct);
        LeasedWorkflowRun? leased = await workflows.TryAcquireRunLeaseAsync(run.RunId, "worker-1", TimeSpan.FromMinutes(5), ct);
        if (leased is not null)
        {
            await workflows.FailRunPermanentlyAsync(
                run.RunId,
                leased.LeaseToken,
                "TimeoutException",
                $"Upstream error {_secretConnectionString} token={_secretApiToken}",
                ct);
        }

        IKernCacheStore cache = app.Services.GetRequiredService<IKernCacheStore>();
        await cache.SetAsync(
            _secretCacheKey,
            System.Text.Encoding.UTF8.GetBytes(_secretCacheValue),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10) },
            ct);

        IRateLimitStore rateLimits = app.Services.GetRequiredService<IRateLimitStore>();
        await rateLimits.TryAcquireFixedWindowAsync(_secretPartitionKey, 20, TimeSpan.FromMinutes(1), 1, ct);

        IKernVerifyReportStore reportStore = app.Services.GetRequiredService<IKernVerifyReportStore>();
        reportStore.Record(new VerifyReport(
            1,
            true,
            new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero),
            "in-process",
            new VerifySummary(2, 2, 0, 0, 12.5),
            [
                new VerifyCheckReport("health", "framework:health", "Health check", VerifyCategory.Framework, VerifyStatus.Passed, 4.1, "Healthy", []),
                new VerifyCheckReport("admin", "admin:redaction", "Redaction check", VerifyCategory.Feature, VerifyStatus.Passed, 8.4, $"Checked {_secretConnectionString}", []),
            ]));
    }

    internal static async Task<string> MintSessionCookieAsync(WebApplication app, string userId, string role, CancellationToken ct)
    {
        using HttpClient client = app.GetTestClient();
        using HttpResponseMessage response = await client.GetAsync(
            new Uri($"/test-mint?userId={Uri.EscapeDataString(userId)}&role={Uri.EscapeDataString(role)}", UriKind.Relative),
            ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string setCookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        return setCookie.Split(';', 2)[0];
    }

    private static async Task<HttpResponseMessage> SendWithCookieAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string cookieHeader,
        CancellationToken ct)
    {
        using HttpRequestMessage request = new(method, path);
        request.Headers.Add("Cookie", cookieHeader);
        return await client.SendAsync(request, ct);
    }

    private static string ExtractAntiforgeryCookie(HttpResponseMessage response)
    {
        string setCookie = response.Headers.GetValues("Set-Cookie")
            .First(static header => header.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal));
        return setCookie.Split(';', 2)[0];
    }

    private static string ExtractAntiforgeryToken(string html)
    {
        Match match = AntiforgeryTokenRegex().Match(html);
        Assert.True(match.Success, "Dashboard HTML did not render a hidden antiforgery input.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    [GeneratedRegex(@"name=""__RequestVerificationToken""\s+value=""([^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex AntiforgeryTokenRegex();

    private sealed class HeaderTestAuthHandler : Microsoft.AspNetCore.Authentication.AuthenticationHandler<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions>
    {
        public HeaderTestAuthHandler(
            Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions> options,
            Microsoft.Extensions.Logging.ILoggerFactory logger,
            System.Text.Encodings.Web.UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Role", out Microsoft.Extensions.Primitives.StringValues role))
            {
                return Task.FromResult(Microsoft.AspNetCore.Authentication.AuthenticateResult.NoResult());
            }

            ClaimsPrincipal principal = new(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "test"), new Claim(ClaimTypes.Role, role.ToString())],
                Scheme.Name));
            return Task.FromResult(Microsoft.AspNetCore.Authentication.AuthenticateResult.Success(
                new Microsoft.AspNetCore.Authentication.AuthenticationTicket(principal, Scheme.Name)));
        }
    }
}
