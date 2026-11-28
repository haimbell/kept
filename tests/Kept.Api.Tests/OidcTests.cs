using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Kept.Api.Auth;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kept.Api.Tests;

public sealed class OidcTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private const string Issuer = "https://idp.example.com";

    [Fact]
    public async Task Sso_is_hidden_when_not_configured()
    {
        var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal("{\"oidc\":null}", await client.GetStringAsync("/api/auth/providers", ct));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/auth/oidc/login", ct)).StatusCode);
    }

    [Fact]
    public async Task Verified_email_links_an_existing_user_and_the_link_outlives_an_email_change()
    {
        await EnsureSetupAsync();
        var first = await ResolveAsync(new OidcOptions(), "sub-dana", "dana@example.com");
        Assert.Equal("dana@example.com", first?.Email);

        var again = await ResolveAsync(new OidcOptions(), "sub-dana", "dana.levi@other.example");
        Assert.Equal(first!.Id, again?.Id);
    }

    [Fact]
    public async Task Unverified_email_is_not_trusted()
    {
        await EnsureSetupAsync();
        Assert.Null(await ResolveAsync(new OidcOptions(), "sub-mallory", "dana@example.com", verified: false));
    }

    [Fact]
    public async Task Same_subject_from_another_issuer_is_a_different_account()
    {
        await EnsureSetupAsync();
        Assert.NotNull(await ResolveAsync(new OidcOptions(), "sub-shared", "dana@example.com"));
        Assert.Null(await ResolveAsync(new OidcOptions(), "sub-shared", "nobody@example.com", issuer: "https://evil.example.com"));
    }

    [Fact]
    public async Task Unknown_users_are_created_as_members_only_when_allowed()
    {
        await EnsureSetupAsync();
        var provisioning = new OidcOptions { AutoProvision = true, AllowedDomains = ["halden.example"] };

        Assert.Null(await ResolveAsync(new OidcOptions(), "sub-noa", "noa@halden.example"));
        Assert.Null(await ResolveAsync(provisioning, "sub-eve", "eve@elsewhere.example"));

        var noa = await ResolveAsync(provisioning, "sub-noa", "noa@halden.example", name: "Noa Peretz");
        Assert.NotNull(noa);
        Assert.Equal("Noa Peretz", noa.DisplayName);
        Assert.Equal("he", noa.Language);
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Equal([Roles.Member], await scope.ServiceProvider.GetRequiredService<UserManager<KeptUser>>().GetRolesAsync(noa));

        // An unset env var arrives as a blank domain; it must not block provisioning.
        Assert.NotNull(await ResolveAsync(new OidcOptions { AutoProvision = true, AllowedDomains = [""] }, "sub-omer", "omer@anywhere.example"));
    }

    private async Task<KeptUser?> ResolveAsync(OidcOptions options, string subject, string email, bool verified = true, string? name = null, string issuer = Issuer)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var accounts = new OidcAccounts(services.GetRequiredService<UserManager<KeptUser>>(), services.GetRequiredService<KeptDbContext>(), Options.Create(options));
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, subject, ClaimValueTypes.String, issuer),
            new(ClaimTypes.Email, email),
            new("email_verified", verified ? "true" : "false"),
        ];
        if (name is not null)
        {
            claims.Add(new Claim("name", name));
        }

        return await accounts.ResolveAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, "oidc")));
    }

    private async Task EnsureSetupAsync()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/setup", new
        {
            orgName = "Halden Group",
            mode = "organisation",
            displayName = "Dana Levi",
            email = "dana@example.com",
            password = "correct-horse-battery",
            language = "he",
            timeZone = "Europe/Malta",
        }, TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict);
    }
}
