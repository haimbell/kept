using Kept.Core.Organisations;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kept.Api.Holidays;

/// <summary>
/// Keeps every org's public holidays current without anyone opening the page: fetches next year's list when it is
/// published and gives new people and people who moved their country's days. Runs at start and every few hours.
/// </summary>
public sealed class HolidayJob(IServiceScopeFactory scopes, IOptions<HolidayOptions> options, ILogger<HolidayJob> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var hours = options.Value.IntervalHours;
        if (hours <= 0)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(TimeSpan.FromHours(hours), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Public holidays pass failed");
                await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        List<Guid> orgs;
        await using (var scope = scopes.CreateAsyncScope())
        {
            orgs = await scope.ServiceProvider.GetRequiredService<KeptDbContext>().Organisations.Select(o => o.Id).ToListAsync(ct);
        }

        foreach (var org in orgs)
        {
            await using var scope = scopes.CreateAsyncScope();
            using (scope.ServiceProvider.GetRequiredService<ICurrentOrg>().Use(org))
            {
                var holidays = scope.ServiceProvider.GetRequiredService<HolidayService>();
                await holidays.RefreshAsync(ct);
                await holidays.ApplyAsync(ct);
            }
        }
    }
}
