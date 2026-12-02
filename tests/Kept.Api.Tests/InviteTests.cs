using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kept.Api.Tests;

/// <summary>Invites: a person an admin adds gets an email with a single-use link, sets their password from it and is in.</summary>
public sealed partial class InviteTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private const string Chosen = "my-own-long-password";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(Guid Id, JsonElement Invite)> InviteAsync(HttpClient admin, string email, string name = "Noa Peretz")
    {
        var created = await admin.PostAsJsonAsync("/api/people", new { displayName = name, email, access = "member" }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (body.GetProperty("person").GetProperty("id").GetGuid(), body.GetProperty("invite"));
    }

    /// <summary>The user id and token from a /welcome link.</summary>
    private static (Guid User, string Token) Parse(string link)
    {
        var query = new Uri(link).Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        return (Guid.Parse(query["user"]), query["token"]);
    }

    private Task<HttpResponseMessage> AcceptAsync(HttpClient client, string link, string password)
    {
        var (user, token) = Parse(link);
        return client.PostAsJsonAsync("/api/auth/invite", new { userId = user, token, password }, Ct);
    }

    [GeneratedRegex(@"https?://\S+/welcome\?\S+")]
    private static partial Regex WelcomeLink();

    [Fact]
    public async Task An_invited_person_gets_an_email_with_a_link_sets_their_password_and_is_in()
    {
        var dana = await factory.ManagerAsync();
        var (id, invite) = await InviteAsync(dana, "noa.invite@example.com");
        Assert.True(invite.GetProperty("emailed").GetBoolean());

        var mail = factory.Email.To("noa.invite@example.com");
        Assert.Equal("Dana Levi invited you to join Halden Group on Kept", mail.Subject);
        Assert.StartsWith("Hi Noa,", mail.Text);
        Assert.Contains("getting-started.md", mail.Text);
        Assert.DoesNotContain("password:", mail.Text, StringComparison.OrdinalIgnoreCase);
        var link = WelcomeLink().Match(mail.Text).Value;
        Assert.Equal(invite.GetProperty("link").GetString(), link);
        Assert.Contains(link.Replace("&", "&amp;"), mail.Html);

        // Listed as not signed in yet; no password works before they choose one.
        var people = await dana.GetFromJsonAsync<JsonElement>("/api/people", Ct);
        Assert.Equal(JsonValueKind.Null, people.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == id).GetProperty("lastActiveAt").ValueKind);

        var visitor = factory.CreateClient();
        var (user, token) = Parse(link);
        var info = await visitor.GetFromJsonAsync<JsonElement>($"/api/auth/invite?user={user}&token={Uri.EscapeDataString(token)}", Ct);
        Assert.Equal(("Noa Peretz", "noa.invite@example.com", "Halden Group"), (info.GetProperty("name").GetString(), info.GetProperty("email").GetString(), info.GetProperty("org").GetString()));

        var weak = await AcceptAsync(visitor, link, "short");
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        var accepted = await AcceptAsync(visitor, link, Chosen);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.False((await accepted.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("mustChangePassword").GetBoolean());
        // Signed in by the same response, straight into the app.
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/api/tasks", Ct)).StatusCode);

        // The link works once; the password they chose works from now on.
        Assert.Equal(HttpStatusCode.Gone, (await AcceptAsync(factory.CreateClient(), link, "someone-elses-password")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().PostAsJsonAsync("/api/auth/login", new { email = "noa.invite@example.com", password = Chosen }, Ct)).StatusCode);
        people = await dana.GetFromJsonAsync<JsonElement>("/api/people", Ct);
        Assert.NotEqual(JsonValueKind.Null, people.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == id).GetProperty("lastActiveAt").ValueKind);

        // Joined: no new invite, a password reset instead.
        Assert.Equal(HttpStatusCode.Conflict, (await dana.PostAsync($"/api/people/{id}/invite", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_resent_invite_replaces_the_last_link_and_a_made_up_one_is_gone()
    {
        var dana = await factory.ManagerAsync();
        var (id, first) = await InviteAsync(dana, "tom.invite@example.com", "Tom Bar");
        var resent = await dana.PostAsync($"/api/people/{id}/invite", null, Ct);
        Assert.Equal(HttpStatusCode.OK, resent.StatusCode);
        var second = await resent.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(2, factory.Email.Sent.Count(m => m.To == "tom.invite@example.com"));

        var visitor = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Gone, (await AcceptAsync(visitor, first.GetProperty("link").GetString()!, Chosen)).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await visitor.GetAsync($"/api/auth/invite?user={id}&token=made-up", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await visitor.GetAsync($"/api/auth/invite?user={Guid.NewGuid()}&token=made-up", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(visitor, second.GetProperty("link").GetString()!, Chosen)).StatusCode);
    }

    [Fact]
    public async Task Without_email_set_up_or_when_sending_fails_the_admin_gets_the_link_to_pass_on()
    {
        var dana = await factory.ManagerAsync();
        factory.Email.Enabled = false;
        try
        {
            var (_, invite) = await InviteAsync(dana, "lior.invite@example.com", "Lior");
            Assert.False(invite.GetProperty("emailed").GetBoolean());
            Assert.Equal("not-configured", invite.GetProperty("problem").GetString());
            Assert.Contains("/welcome?user=", invite.GetProperty("link").GetString());
        }
        finally
        {
            factory.Email.Enabled = true;
        }

        factory.Email.Fail = true;
        try
        {
            var (_, invite) = await InviteAsync(dana, "maya.invite@example.com", "Maya");
            Assert.Equal("failed", invite.GetProperty("problem").GetString());
            Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(factory.CreateClient(), invite.GetProperty("link").GetString()!, Chosen)).StatusCode);
        }
        finally
        {
            factory.Email.Fail = false;
        }
    }

    [Fact]
    public async Task Only_admins_invite()
    {
        var dana = await factory.ManagerAsync();
        var (id, _) = await InviteAsync(dana, "eli.invite@example.com", "Eli");
        var (member, _) = await factory.MemberAsync("omer.invite@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"/api/people/{id}/invite", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/people", new { displayName = "X", email = "x.invite@example.com" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await dana.PostAsync($"/api/people/{Guid.NewGuid()}/invite", null, Ct)).StatusCode);
    }
}
