using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Kern.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kern.Contrib.Teams.Tests;

public sealed partial class TeamsHttpAndSecurityTests
{
    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex AntiforgeryTokenRegex();

    [Fact]
    public async Task TeamsUiAndEndpoints_EnforceAuthCsrfUnknownFieldsTeamSwitchingAndPermissions()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        KernOptions options = new()
        {
            EnableStaticAssets = false,
            ConfigureBuilder = static builder => builder.WebHost.UseTestServer(),
        };
        options.Packages.Add(new HeaderAuthTestPackage());
        options.Packages.Add(new KernTeamsPackage(static teams =>
        {
            teams.AuthorizationPolicy = "Authenticated";
            teams.AddRole("owner", "*", "members:manage", "projects:edit");
            teams.AddRole("member", "projects:edit");
            teams.AddRole("viewer");
        }));
        options.Routes.Api += static api =>
        {
            api.MapPost("/projects", (IKernTeamContextAccessor ctx) =>
                Results.Ok(new { team = ctx.Current.CurrentTeam?.Slug, role = ctx.Current.CurrentRole }))
                .RequireTeamPermission("projects:edit");
        };

        await using WebApplication app = KernApp.Build([], options);
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();

        // 1. Unauthenticated requests are rejected.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri("/teams", UriKind.Relative), ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(new Uri("/api/projects", UriKind.Relative), null, ct)).StatusCode);

        // 2. Authenticated user fetches /teams and gets CSRF cookie + token + no-store header.
        using HttpRequestMessage getIndex = new(HttpMethod.Get, new Uri("/teams", UriKind.Relative));
        getIndex.Headers.Add("X-Test-User", "alice");
        HttpResponseMessage indexResp = await client.SendAsync(getIndex, ct);
        Assert.Equal(HttpStatusCode.OK, indexResp.StatusCode);
        Assert.Contains("no-store", indexResp.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        string html = await indexResp.Content.ReadAsStringAsync(ct);
        string csrfCookie = indexResp.Headers.GetValues("Set-Cookie")
            .First(static c => c.Contains("Antiforgery", StringComparison.OrdinalIgnoreCase))
            .Split(';', 2)[0];
        string csrfToken = AntiforgeryTokenRegex().Match(html).Groups[1].Value;

        // 3. Missing CSRF token rejected with 400.
        using HttpRequestMessage noCsrf = new(HttpMethod.Post, new Uri("/teams/create", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent([new("name", "Alpha")]),
        };
        noCsrf.Headers.Add("X-Test-User", "alice");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(noCsrf, ct)).StatusCode);

        // 4. Unknown form field rejected with 400.
        using HttpRequestMessage badField = new(HttpMethod.Post, new Uri("/teams/create", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(
            [
                new("__RequestVerificationToken", csrfToken),
                new("name", "Alpha"),
                new("unexpected", "boom"),
            ]),
        };
        badField.Headers.Add("X-Test-User", "alice");
        badField.Headers.Add("Cookie", csrfCookie);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badField, ct)).StatusCode);

        // 5. Valid team creation redirects and sets active team cookie.
        using HttpRequestMessage createTeam = new(HttpMethod.Post, new Uri("/teams/create", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(
            [
                new("__RequestVerificationToken", csrfToken),
                new("name", "Alpha Team"),
                new("slug", "alpha-team"),
            ]),
        };
        createTeam.Headers.Add("X-Test-User", "alice");
        createTeam.Headers.Add("Cookie", csrfCookie);
        HttpResponseMessage createResp = await client.SendAsync(createTeam, ct);
        Assert.Equal(HttpStatusCode.Redirect, createResp.StatusCode);
        Assert.Equal("/teams/alpha-team?status=team-created", createResp.Headers.Location?.ToString());

        // 6. Non-member (bob) cannot view /teams/alpha-team or call RequireTeamPermission endpoint (403).
        using HttpRequestMessage bobDetail = new(HttpMethod.Get, new Uri("/teams/alpha-team", UriKind.Relative));
        bobDetail.Headers.Add("X-Test-User", "bob");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(bobDetail, ct)).StatusCode);

        using HttpRequestMessage bobProject = new(HttpMethod.Post, new Uri("/api/projects", UriKind.Relative));
        bobProject.Headers.Add("X-Test-User", "bob");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(bobProject, ct)).StatusCode);

        // 7. Owner (alice) can call RequireTeamPermission("projects:edit") -> 200.
        using HttpRequestMessage aliceProject = new(HttpMethod.Post, new Uri("/api/projects", UriKind.Relative));
        aliceProject.Headers.Add("X-Test-User", "alice");
        HttpResponseMessage aliceProjectResp = await client.SendAsync(aliceProject, ct);
        Assert.Equal(HttpStatusCode.OK, aliceProjectResp.StatusCode);

        // 8. Add bob as viewer -> can view /teams/alpha-team, CANNOT call projects:edit (403).
        await using (AsyncServiceScope scope = app.Services.CreateAsyncScope())
        {
            IKernTeamManager manager = scope.ServiceProvider.GetRequiredService<IKernTeamManager>();
            TeamRecord team = (await manager.GetTeamBySlugAsync("alpha-team", ct))!;
            await manager.SetMemberRoleAsync(team.Id, "bob", "viewer", "alice", ct);
        }

        using HttpRequestMessage bobDetailAllowed = new(HttpMethod.Get, new Uri("/teams/alpha-team", UriKind.Relative));
        bobDetailAllowed.Headers.Add("X-Test-User", "bob");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(bobDetailAllowed, ct)).StatusCode);

        using HttpRequestMessage bobViewerProject = new(HttpMethod.Post, new Uri("/api/projects", UriKind.Relative));
        bobViewerProject.Headers.Add("X-Test-User", "bob");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(bobViewerProject, ct)).StatusCode);
    }

    private sealed class HeaderAuthTestPackage : IKernPackage
    {
        public void Register(KernPackageRegistrar app)
        {
            app.ConfigureServices(static services =>
            {
                services.AddAuthentication("Test")
                    .AddScheme<AuthenticationSchemeOptions, HeaderAuthHandler>("Test", static _ => { });
                services.AddAuthorizationBuilder()
                    .AddPolicy("Authenticated", static p => p.RequireAuthenticatedUser());
            });
            app.ConfigureMiddleware(static webApp =>
            {
                webApp.UseAuthentication();
                webApp.UseAuthorization();
            });
        }
    }

    private sealed class HeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-User", out var user) || string.IsNullOrWhiteSpace(user.ToString()))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            ClaimsIdentity identity = new([new(ClaimTypes.NameIdentifier, user.ToString())], "Test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Test")));
        }
    }
}
