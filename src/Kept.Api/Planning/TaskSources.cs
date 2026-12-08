using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Planning;

/// <summary>
/// Where tasks came from, as the chips the plan views and the tasks table show: the tracker item, the trigger (an email,
/// a Slack message), recurring work, a pasted link, and the person who gave it to the owner. Loaded once for many tasks.
/// </summary>
public sealed class TaskSources
{
    private Dictionary<Guid, Core.Integrations.ExternalItem> _external = [];
    private Dictionary<Guid, TriggerEvent> _triggers = [];
    private Dictionary<Guid, string> _people = [];
    private Dictionary<Guid, string> _accounts = [];

    /// <summary>Loads what <paramref name="tasks"/> link to. A task the owner made themselves gets no person chip.</summary>
    public static async Task<TaskSources> LoadAsync(KeptDbContext db, IReadOnlyCollection<WorkItem> tasks, Guid ownerId, Guid orgId, CancellationToken ct)
    {
        var externalIds = tasks.Where(t => t.ExternalItemId is not null).Select(t => t.ExternalItemId!.Value).Distinct().ToList();
        var triggerIds = tasks.Where(t => t.TriggerEventId is not null).Select(t => t.TriggerEventId!.Value).Distinct().ToList();
        var peopleIds = tasks.Select(t => t.CreatedById).Where(id => id != ownerId).Distinct().ToList();
        return new TaskSources
        {
            _external = await db.ExternalItems.AsNoTracking().Where(x => externalIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct),
            _triggers = await db.TriggerEvents.AsNoTracking().Where(x => triggerIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct),
            _people = await db.Users.AsNoTracking().Where(u => peopleIds.Contains(u.Id) && u.OrgId == orgId).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct),
            _accounts = await Kept.Api.Sources.ConnectionPrivacy.TaskLabelsAsync(db, [.. tasks.Select(t => t.Id)], ct),
        };
    }

    public List<SourceDto> For(WorkItem t)
    {
        var sources = new List<SourceDto>();
        if (t.ExternalItemId is { } x && _external.TryGetValue(x, out var item))
        {
            sources.Add(new SourceDto(item.Provider, item.ExternalId, item.Url));
        }

        if (t.TriggerEventId is { } trigger && _triggers.TryGetValue(trigger, out var e))
        {
            sources.Add(new SourceDto(TriggerSources.ChipKind(e.Source), e.Summary, e.Url));
        }

        if (t.RecurringWorkId is not null || t.RoutineId is not null)
        {
            sources.Add(new SourceDto("recurring", null, null));
        }

        if (t.SourceUrl is { } url)
        {
            sources.Add(new SourceDto("link", Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : null, url));
        }

        if (_people.TryGetValue(t.CreatedById, out var name))
        {
            sources.Add(new SourceDto("person", name, null));
        }

        Kept.Api.Sources.ConnectionPrivacy.Label(sources, _accounts.GetValueOrDefault(t.Id));
        return sources;
    }
}
