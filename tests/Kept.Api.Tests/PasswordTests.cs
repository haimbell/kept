using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Kept.Api.Auth;
using Kept.Infrastructure.Identity;

namespace Kept.Api.Tests;

/// <summary>One-time passwords: a person whose password an admin resets sets their own before using Kept.</summary>
public sealed class PasswordTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private const string NewPassword = "my-own-long-password";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Adds someone (invited, no password yet) and resets their password to a one-time one.</summary>
    private async Task<(Guid Id, string Password)> AddPersonAsync(HttpClient admin, string email)
    {
        var created = await admin.PostAsJsonAsync("/api/people", new { displayName = email, email, access = "member" }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("person").GetProperty("id").GetGuid();
        var reset = await admin.PostAsync($"/api/people/{id}/reset-password", null, Ct);
        return (id, (await reset.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("temporaryPassword").GetString()!);
    }

    private async Task<HttpClient> SignInAsync(string email, string password)
    {
        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password }, Ct)).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<bool> MustChangeAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/me", Ct)).GetProperty("mustChangePassword").GetBoolean();

    [Fact]
    public async Task A_person_with_a_one_time_password_is_held_until_they_set_their_own()
    {
        var dana = await factory.ManagerAsync();
        Assert.False(await MustChangeAsync(dana));
        var (_, oneTime) = await AddPersonAsync(dana, "noa.pw@example.com");
        Assert.Matches("^kept-[0-9a-f]{16}$", oneTime);

        var noa = await SignInAsync("noa.pw@example.com", oneTime);
        Assert.True(await MustChangeAsync(noa));
        var held = await noa.GetAsync("/api/tasks", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, held.StatusCode);
        Assert.Equal("must-change-password", (await held.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString());

        // Wrong current password, too short, or the same one again: field errors, still held.
        var wrong = await noa.PostAsJsonAsync("/api/auth/password", new { currentPassword = "kept-0000000000000000", newPassword = NewPassword }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.True((await wrong.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").TryGetProperty("currentPassword", out _));
        var weak = await noa.PostAsJsonAsync("/api/auth/password", new { currentPassword = oneTime, newPassword = "short" }, Ct);
        Assert.True((await weak.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors").TryGetProperty("newPassword", out _));
        var same = await noa.PostAsJsonAsync("/api/auth/password", new { currentPassword = oneTime, newPassword = oneTime }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noa.GetAsync("/api/tasks", Ct)).StatusCode);

        var changed = await noa.PostAsJsonAsync("/api/auth/password", new { currentPassword = oneTime, newPassword = NewPassword }, Ct);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.False((await changed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("mustChangePassword").GetBoolean());
        // The refreshed cookie lets the same session in at once.
        Assert.Equal(HttpStatusCode.OK, (await noa.GetAsync("/api/tasks", Ct)).StatusCode);
        Assert.False(await MustChangeAsync(noa));

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email = "noa.pw@example.com", password = oneTime }, Ct)).StatusCode);
        var again = await SignInAsync("noa.pw@example.com", NewPassword);
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync("/api/tasks", Ct)).StatusCode);
    }

    [Fact]
    public async Task Anyone_can_change_their_own_password()
    {
        var (member, _) = await factory.MemberAsync("omer.pw@example.com");
        Assert.False(await MustChangeAsync(member));
        Assert.Equal(HttpStatusCode.OK, (await member.PostAsJsonAsync("/api/auth/password", new { currentPassword = TestPeople.Password, newPassword = NewPassword }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/tasks", Ct)).StatusCode);
        await SignInAsync("omer.pw@example.com", NewPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PostAsJsonAsync("/api/auth/password", new { currentPassword = "x", newPassword = NewPassword }, Ct)).StatusCode);
    }

    [Fact]
    public async Task An_admin_resets_a_lost_password_to_a_new_one_time_one()
    {
        var dana = await factory.ManagerAsync();
        var (id, first) = await AddPersonAsync(dana, "lior.pw@example.com");
        var lior = await SignInAsync("lior.pw@example.com", first);
        (await lior.PostAsJsonAsync("/api/auth/password", new { currentPassword = first, newPassword = NewPassword }, Ct)).EnsureSuccessStatusCode();

        var reset = await dana.PostAsync($"/api/people/{id}/reset-password", null, Ct);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var oneTime = (await reset.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("temporaryPassword").GetString()!;
        Assert.Matches("^kept-[0-9a-f]{16}$", oneTime);
        Assert.NotEqual(first, oneTime);

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email = "lior.pw@example.com", password = NewPassword }, Ct)).StatusCode);
        var back = await SignInAsync("lior.pw@example.com", oneTime);
        Assert.True(await MustChangeAsync(back));
        Assert.Equal(HttpStatusCode.Forbidden, (await back.GetAsync("/api/tasks", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await dana.PostAsync($"/api/people/{Guid.NewGuid()}/reset-password", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Only_admins_reset_passwords()
    {
        var dana = await factory.ManagerAsync();
        var (id, _) = await AddPersonAsync(dana, "maya.pw@example.com");
        var (member, _) = await factory.MemberAsync("eli.pw@example.com");

        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"/api/people/{id}/reset-password", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().PostAsync($"/api/people/{id}/reset-password", null, Ct)).StatusCode);
    }

    [Fact]
    public void A_single_sign_on_session_is_never_held()
    {
        static ClaimsPrincipal Session(string method) => new(new ClaimsIdentity(
            [new Claim(KeptClaims.MustChangePassword, "true"), new Claim(ClaimTypes.AuthenticationMethod, method)], "Identity.Application"));

        Assert.True(PasswordChangeGate.Holds(Session("pwd")));
        Assert.False(PasswordChangeGate.Holds(Session(OidcOptions.Scheme)));
        Assert.False(PasswordChangeGate.Holds(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.AuthenticationMethod, "pwd")], "Identity.Application"))));
    }
}
