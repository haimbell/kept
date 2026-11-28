using Kept.Core.Organisations;
using Kept.Core.Planning;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kept.Api.Tests;

/// <summary>The org query filter and write guard, and secrets at rest.</summary>
public sealed class OrgScopingTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(Guid Mine, Guid Other, Guid UserId)> TwoOrgsAsync()
    {
        await factory.ManagerAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var current = scope.ServiceProvider.GetRequiredService<ICurrentOrg>();
        var mine = await db.Organisations.Where(o => o.Name == "Halden Group").Select(o => o.Id).FirstAsync(Ct);
        var userId = await db.Users.Where(u => u.OrgId == mine).Select(u => u.Id).FirstAsync(Ct);
        var other = new Organisation { Name = "Another Co " + Guid.NewGuid(), TimeZone = "UTC", DefaultLanguage = "en" };
        db.Organisations.Add(other);
        await db.SaveChangesAsync(Ct);

        using (current.Use(mine))
        {
            db.WorkItems.Add(new WorkItem { CreatedById = userId, Title = "Ours" });
            await db.SaveChangesAsync(Ct);
        }

        return (mine, other.Id, userId);
    }

    [Fact]
    public async Task Queries_see_only_the_current_org_and_nothing_without_one()
    {
        var (mine, other, _) = await TwoOrgsAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var current = scope.ServiceProvider.GetRequiredService<ICurrentOrg>();

        Assert.Equal(0, await db.WorkItems.CountAsync(Ct));
        using (current.Use(other))
        {
            Assert.Equal(0, await db.WorkItems.CountAsync(Ct));
        }

        using (current.Use(mine))
        {
            Assert.True(await db.WorkItems.AnyAsync(w => w.Title == "Ours", Ct));
        }

        Assert.True(await db.WorkItems.IgnoreQueryFilters([KeptDbContext.OrgFilter]).AnyAsync(w => w.OrgId == mine, Ct));
    }

    [Fact]
    public async Task New_rows_take_the_current_org_and_rows_of_another_org_are_refused()
    {
        var (mine, other, userId) = await TwoOrgsAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        var current = scope.ServiceProvider.GetRequiredService<ICurrentOrg>();

        using (current.Use(mine))
        {
            var item = new WorkItem { CreatedById = userId, Title = "Gets the org" };
            db.WorkItems.Add(item);
            await db.SaveChangesAsync(Ct);
            Assert.Equal(mine, item.OrgId);

            db.WorkItems.Add(new WorkItem { OrgId = other, CreatedById = userId, Title = "Smuggled" });
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
        }
    }

    [Fact]
    public async Task Without_an_org_new_rows_are_refused()
    {
        await factory.ManagerAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
        db.Contexts.Add(new Context { Name = "Orphan" });

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public void Secrets_round_trip_and_are_not_stored_as_plaintext()
    {
        var protector = factory.Services.GetRequiredService<ISecretProtector>();

        var ciphertext = protector.Protect("ghp_example-token");

        Assert.DoesNotContain("ghp_example", ciphertext);
        Assert.Equal("ghp_example-token", protector.Unprotect(ciphertext));
    }
}
