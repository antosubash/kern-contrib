using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kern.Contrib.Admin;
using Kern.Core;
using Kern.Core.Audit;
using Kern.Core.Features;
using Kern.Core.Maintenance;
using Kern.Core.UI;
using Kern.Data.Audit;
using Kern.Data.Features;
using Kern.Data.Maintenance;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Kern.Contrib.Admin.Tests;

public sealed partial class AdminControlPlaneTests
{
    private const string _validSecret = "bypass-secret-token-with-plenty-of-entropy-1234";
    private static readonly DateTimeOffset _fixedNow = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AdminControlActions_RequireCsrfRejectUnknownFieldsToggleStateAndRecordAuditEvents()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
        };
        options.Packages.Add(new TestAdminAuthPackage());
        options.Packages.Add(new KernUiPackage());
        options.Packages.Add(new KernAuditPackage());
        options.Packages.Add(new KernFeatureFlagsPackage(static f =>
            f.DeclareFlag("beta.mode", "Beta mode", defaultEnabled: false)));
        options.Packages.Add(new KernMaintenancePackage(static m =>
        {
            m.CacheTtl = TimeSpan.Zero;
            m.BypassAuthorizationPolicy = "KernAdmin";
        }));
        options.Packages.Add(new KernAdminPackage(static admin => admin.AuthorizationPolicy = "KernAdmin"));

        await using WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();

        // 1. Missing CSRF token is rejected with 400.
        using HttpRequestMessage noCsrf = new(HttpMethod.Post, new Uri("/_kern/admin/actions/maintenance/toggle", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent([new("mode", "down")]),
        };
        noCsrf.Headers.Add("X-Test-Role", "Admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(noCsrf, ct)).StatusCode);

        // 2. Fetch dashboard HTML to obtain real antiforgery cookie + token.
        using HttpRequestMessage getDash = new(HttpMethod.Get, new Uri("/_kern/admin", UriKind.Relative));
        getDash.Headers.Add("X-Test-Role", "Admin");
        HttpResponseMessage dashResp = await client.SendAsync(getDash, ct);
        Assert.Equal(HttpStatusCode.OK, dashResp.StatusCode);
        string dashHtml = await dashResp.Content.ReadAsStringAsync(ct);
        string csrfCookie = dashResp.Headers.GetValues("Set-Cookie")
            .First(static c => c.Contains("Antiforgery", StringComparison.OrdinalIgnoreCase))
            .Split(';', 2)[0];
        Match tokenMatch = AntiforgeryTokenRegex().Match(dashHtml);
        Assert.True(tokenMatch.Success);
        string csrfToken = tokenMatch.Groups[1].Value;

        // 3. Unknown form field is rejected with 400.
        using HttpRequestMessage badField = new(HttpMethod.Post, new Uri("/_kern/admin/actions/maintenance/toggle", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(
            [
                new("__RequestVerificationToken", csrfToken),
                new("mode", "down"),
                new("unexpected", "boom"),
            ]),
        };
        badField.Headers.Add("X-Test-Role", "Admin");
        badField.Headers.Add("Cookie", csrfCookie);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badField, ct)).StatusCode);

        // 4. Valid maintenance enable -> redirects + enables maintenance + records audit event.
        using HttpRequestMessage enableMaint = new(HttpMethod.Post, new Uri("/_kern/admin/actions/maintenance/toggle", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(
            [
                new("__RequestVerificationToken", csrfToken),
                new("mode", "down"),
                new("retryAfterSeconds", "120"),
                new("pauseWorkers", "true"),
            ]),
        };
        enableMaint.Headers.Add("X-Test-Role", "Admin");
        enableMaint.Headers.Add("Cookie", csrfCookie);
        HttpResponseMessage enableResp = await client.SendAsync(enableMaint, ct);
        Assert.Equal(HttpStatusCode.Redirect, enableResp.StatusCode);

        IKernMaintenanceService maintenance = app.Services.GetRequiredService<IKernMaintenanceService>();
        MaintenanceState maintState = await maintenance.GetStateAsync(ct);
        Assert.True(maintState.IsEnabled);
        Assert.Equal(120, maintState.RetryAfterSeconds);
        Assert.True(maintState.PauseQueueWorkers);

        // 5. Valid feature flag toggle -> updates store + records audit event.
        IFeatureFlagStore flagStore = app.Services.GetRequiredService<IFeatureFlagStore>();
        await flagStore.SetAsync(new FeatureFlagDefinition("beta.mode", false, 0, [], [], "Beta", TimeProvider.System.GetUtcNow()), ct);

        using HttpRequestMessage toggleFlag = new(HttpMethod.Post, new Uri("/_kern/admin/actions/features/toggle", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(
            [
                new("__RequestVerificationToken", csrfToken),
                new("flag", "beta.mode"),
                new("enabled", "true"),
            ]),
        };
        toggleFlag.Headers.Add("X-Test-Role", "Admin");
        toggleFlag.Headers.Add("Cookie", csrfCookie);
        Assert.Equal(HttpStatusCode.Redirect, (await client.SendAsync(toggleFlag, ct)).StatusCode);
        Assert.True((await flagStore.GetAsync("beta.mode", ct))?.Enabled);

        // 6. Verify both admin mutations were recorded in IKernAuditLog.
        IKernAuditLog auditLog = app.Services.GetRequiredService<IKernAuditLog>();
        IReadOnlyList<AuditEvent> events = await auditLog.QueryAsync(new AuditQuery { Limit = 20 }, ct);
        Assert.Contains(events, static e => e.Action == "admin.maintenance.enable");
        Assert.Contains(events, static e => e.Action == "admin.feature.toggle");
    }

    [Fact]
    public async Task AdminDashboard_DisplaysRedactedMaintenanceBanner_WithoutSecretOrHash()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
        };
        options.Packages.Add(new TestAdminAuthPackage());
        options.Packages.Add(new KernUiPackage());
        options.Packages.Add(new KernMaintenancePackage(static m =>
        {
            m.CacheTtl = TimeSpan.Zero;
            m.BypassAuthorizationPolicy = "KernAdmin";
        }));
        options.Packages.Add(new KernAdminPackage(static admin => admin.AuthorizationPolicy = "KernAdmin"));

        await using WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();

        IKernMaintenanceService maintenance = app.Services.GetRequiredService<IKernMaintenanceService>();
        MaintenanceState state = await maintenance.EnableAsync(
            new MaintenanceEnableRequest(90, "Admin banner check", _validSecret, PauseQueueWorkers: true),
            ct);

        using HttpRequestMessage htmlReq = new(HttpMethod.Get, new Uri("/_kern/admin", UriKind.Relative));
        htmlReq.Headers.Add("X-Test-Role", "Admin");
        HttpResponseMessage htmlResp = await client.SendAsync(htmlReq, ct);
        Assert.Equal(HttpStatusCode.OK, htmlResp.StatusCode);
        string html = await htmlResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("Maintenance mode active", html, StringComparison.Ordinal);
        Assert.Contains("paused", html, StringComparison.Ordinal);
        Assert.DoesNotContain(_validSecret, html, StringComparison.Ordinal);
        Assert.DoesNotContain(state.BypassSecretHash!, html, StringComparison.Ordinal);

        using HttpRequestMessage jsonReq = new(HttpMethod.Get, new Uri("/_kern/admin/api/snapshot", UriKind.Relative));
        jsonReq.Headers.Add("X-Test-Role", "Admin");
        HttpResponseMessage jsonResp = await client.SendAsync(jsonReq, ct);
        Assert.Equal(HttpStatusCode.OK, jsonResp.StatusCode);
        string json = await jsonResp.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain(_validSecret, json, StringComparison.Ordinal);
        Assert.DoesNotContain(state.BypassSecretHash!, json, StringComparison.Ordinal);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement maintEl = doc.RootElement.GetProperty("maintenance");
        Assert.True(maintEl.GetProperty("available").GetBoolean());
        Assert.True(maintEl.GetProperty("isEnabled").GetBoolean());
        Assert.True(maintEl.GetProperty("pauseQueueWorkers").GetBoolean());
        Assert.Equal(90, maintEl.GetProperty("retryAfterSeconds").GetInt32());
    }

    [Fact]
    public async Task AdminSnapshot_IncludesRedactedAuditStatsAndRecentEvents()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new(_fixedNow);

        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureServices = services =>
            {
                services.AddSingleton<TimeProvider>(time);
                services.AddAuthorizationBuilder()
                    .AddPolicy("Ops", static policy => policy.RequireAssertion(static _ => true));
            },
        };
        options.Packages.Add(new KernAuditPackage());
        options.Packages.Add(new KernAdminPackage(static admin => admin.AuthorizationPolicy = "Ops"));

        await using WebApplication app = KernApp.Build([], options);
        IKernAuditLog auditLog = app.Services.GetRequiredService<IKernAuditLog>();
        await auditLog.RecordAsync(
            new AuditEventInput
            {
                Action = "task.created",
                ActorType = AuditActorType.User,
                ActorId = "sensitive-user-id",
                ResourceType = "task",
                ResourceId = "42",
                Outcome = AuditOutcome.Denied,
            },
            ct);

        using IServiceScope scope = app.Services.CreateScope();
        KernAdminSnapshotService snapshotService = scope.ServiceProvider.GetRequiredService<KernAdminSnapshotService>();
        AdminDashboardSnapshot snapshot = await snapshotService.CaptureAsync(ct);

        Assert.NotNull(snapshot.Audit);
        Assert.True(snapshot.Audit.Available);
        Assert.Equal("in-memory", snapshot.Audit.DriverName);
        Assert.Equal(1, snapshot.Audit.TotalCount);
        Assert.Equal(1, snapshot.Audit.Last24HoursCount);
        Assert.Equal(1, snapshot.Audit.DeniedLast24HoursCount);
        Assert.Single(snapshot.Audit.RecentEvents);
        Assert.Equal("task.created", snapshot.Audit.RecentEvents[0].Action);
        Assert.DoesNotContain("sensitive-user-id", snapshot.Audit.RecentEvents[0].Actor, StringComparison.Ordinal);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex AntiforgeryTokenRegex();

    private sealed class TestAdminAuthPackage : IKernPackage
    {
        public void Register(KernPackageRegistrar app)
        {
            app.ConfigureServices(static services =>
            {
                services.AddAuthentication("Test")
                    .AddScheme<AuthenticationSchemeOptions, TestAdminAuthHandler>("Test", static _ => { });
                services.AddAuthorizationBuilder()
                    .AddPolicy("KernAdmin", static p => p.RequireRole("Admin"));
            });
            app.ConfigureMiddleware(static webApp =>
            {
                webApp.UseAuthentication();
                webApp.UseAuthorization();
            });
        }
    }

    private sealed class TestAdminAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-Role", out var roles) || string.IsNullOrWhiteSpace(roles.ToString()))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            ClaimsIdentity identity = new(
                [new(ClaimTypes.NameIdentifier, "admin-user-1"), new(ClaimTypes.Role, roles.ToString())],
                "Test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Test")));
        }
    }
}
