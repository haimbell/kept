using System.Net;
using System.Net.Http.Json;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

/// <summary>Signed-in clients for the setup admin (a manager) and for new members.</summary>
internal static class TestPeople
{
    public const string Password = "correct-horse-battery";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<HttpClient> ManagerAsync(this KeptApiFactory factory)
    {
        var client = factory.CreateClient();
        var setup = await client.PostAsJsonAsync("/api/setup", new
        {
            orgName = "Halden Group",
            mode = "organisation",
            displayName = "Dana Levi",
            email = "dana@example.com",
            password = Password,
            language = "en",
            timeZone = "Europe/Malta",
        }, Ct);
        if (setup.StatusCode == HttpStatusCode.Conflict)
        {
            (await client.PostAsJsonAsync("/api/auth/login", new { email = "dana@example.com", password = Password }, Ct)).EnsureSuccessStatusCode();
        }

        return client;
    }

    public static async Task<(HttpClient Client, Guid Id)> MemberAsync(this KeptApiFactory factory, string email)
    {
        await factory.ManagerAsync();
        Guid id;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<KeptUser>>();
            var org = await scope.ServiceProvider.GetRequiredService<KeptDbContext>().Organisations.FirstAsync(Ct);
            var user = new KeptUser { OrgId = org.Id, UserName = email, Email = email, DisplayName = email, Language = "en", TimeZone = "Europe/Malta" };
            Assert.True((await users.CreateAsync(user, Password)).Succeeded);
            await users.AddToRoleAsync(user, Roles.Member);
            id = user.Id;
        }

        var client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password }, Ct)).EnsureSuccessStatusCode();
        return (client, id);
    }

    /// <summary>Runs <paramref name="work"/> with a DbContext scoped to the (single) test org, as background code would.</summary>
    public static async Task AsOrgAsync(this KeptApiFactory factory, Func<KeptDbContext, Guid, Task> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var orgId = await db.Organisations.Select(o => o.Id).FirstAsync(Ct);
        using (scope.ServiceProvider.GetRequiredService<Kept.Core.Organisations.ICurrentOrg>().Use(orgId))
        {
            await work(db, orgId);
            await db.SaveChangesAsync(Ct);
        }
    }

    /// <summary>Reads something with a DbContext scoped to the (single) test org.</summary>
    public static async Task<T> AsOrgAsync<T>(this KeptApiFactory factory, Func<KeptDbContext, Guid, Task<T>> work)
    {
        var result = default(T)!;
        await factory.AsOrgAsync(async (db, org) => { result = await work(db, org); });
        return result;
    }
}
