using Kept.Core.Organisations;

namespace Kept.Core.Integrations;

/// <summary>
/// A background job's schedule and lease ("sync:{connection}", "policies:{org}", "notify:{org}", "morning:{org}", "routines:{org}"). Several API replicas share the
/// table: a replica runs a job only after taking its lease with one atomic UPDATE, so nothing runs twice.
/// </summary>
public sealed class JobLease : IOrgScoped
{
    public required string Key { get; init; }
    public Guid OrgId { get; init; }
    public Guid? ConnectionId { get; init; }
    public DateTimeOffset NextRunAt { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public string? LastError { get; set; }
    public int Failures { get; set; }

    public static string SyncKey(Guid connectionId) => $"sync:{connectionId}";
    public static string PoliciesKey(Guid orgId) => $"policies:{orgId}";
    public static string NotifyKey(Guid orgId) => $"notify:{orgId}";
    public static string MorningKey(Guid orgId) => $"morning:{orgId}";
    public static string RoutinesKey(Guid orgId) => $"routines:{orgId}";
}
