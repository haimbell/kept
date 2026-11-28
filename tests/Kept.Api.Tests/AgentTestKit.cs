using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Kept.Api.Tests;

/// <summary>Helpers for the agent-first slice: tokens, MCP clients over HTTP, a second organisation.</summary>
internal static class AgentTestKit
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Stops the clock at 08:00 Malta time on the next Monday, so there is a working week ahead.</summary>
    public static DateTimeOffset NextMondayMorning(this KeptApiFactory factory)
    {
        var day = DateTime.UtcNow.Date.AddDays(1);
        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(1);
        }

        var now = new DateTimeOffset(day.AddHours(7), TimeSpan.Zero);
        factory.Clock.Set(now);
        return now;
    }

    /// <summary>Creates a personal access token through the web app as the signed-in <paramref name="client"/>.</summary>
    public static async Task<string> TokenAsync(this HttpClient client, params string[] scopes)
    {
        var response = await client.PostAsJsonAsync("/api/mcp/tokens", new { name = "Test chatbot", scopes = scopes.Length == 0 ? null : scopes }, Ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return json.GetProperty("token").GetString()!;
    }

    public static async Task<McpClient> McpAsync(this KeptApiFactory factory, string token)
    {
        var http = factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp"), TransportMode = HttpTransportMode.StreamableHttp },
            http, NullLoggerFactory.Instance, ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, cancellationToken: Ct);
    }

    public static async Task<(string Text, bool IsError)> CallAsync(this McpClient client, string tool, object? args = null)
    {
        var arguments = args is null
            ? new Dictionary<string, object?>()
            : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!;
        var result = await client.CallToolAsync(tool, arguments, cancellationToken: Ct);
        return (string.Concat(result.Content.OfType<TextContentBlock>().Select(t => t.Text)), result.IsError == true);
    }

    /// <summary>A member of a separate organisation in the same database, signed in.</summary>
    public static async Task<(HttpClient Client, Guid OrgId, Guid UserId)> OtherOrgMemberAsync(this KeptApiFactory factory, string email)
    {
        Guid orgId, userId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
            var org = new Organisation { Name = "Other Co " + email, TimeZone = "Europe/Malta", DefaultLanguage = "en" };
            db.Organisations.Add(org);
            await db.SaveChangesAsync(Ct);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<KeptUser>>();
            var user = new KeptUser { OrgId = org.Id, UserName = email, Email = email, DisplayName = email, Language = "en", TimeZone = "Europe/Malta" };
            Assert.True((await users.CreateAsync(user, TestPeople.Password)).Succeeded);
            await users.AddToRolesAsync(user, [Roles.Member, Roles.Manager]);
            (orgId, userId) = (org.Id, user.Id);
        }

        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = TestPeople.Password }, Ct)).EnsureSuccessStatusCode();
        return (client, orgId, userId);
    }

    public static async Task<Guid> CreateTaskAsync(this HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/tasks", body, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }
}
