using System.Linq.Expressions;
using Kept.Core.Access;
using Kept.Core.Ai;
using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.Organisations;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Infrastructure.Identity;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Kept.Infrastructure.Persistence;

/// <summary>
/// The one DbContext. Every <see cref="IOrgScoped"/> entity has the named query filter <see cref="OrgFilter"/>:
/// a query sees only rows of <see cref="ICurrentOrg"/>, and nothing at all while no org is set (fail closed).
/// <list type="bullet">
/// <item>Web requests: <c>CurrentOrgMiddleware</c> sets the org from the signed-in user.</item>
/// <item>Background jobs, commands and seeding: <c>using (currentOrg.Use(orgId)) { ... }</c> before querying.</item>
/// <item>Genuinely cross-org code (rare, e.g. a nightly job listing orgs' rows): <c>.IgnoreQueryFilters([KeptDbContext.OrgFilter])</c>.</item>
/// </list>
/// Writes are checked too: an added row without an org gets the current org, and a row for another org throws.
/// Identity tables and <see cref="Organisation"/> itself are not filtered (sign-in runs before the org is known).
/// </summary>
public sealed class KeptDbContext(DbContextOptions<KeptDbContext> options, ICurrentOrg currentOrg)
    : IdentityDbContext<KeptUser, IdentityRole<Guid>, Guid>(options), IDataProtectionKeyContext
{
    public const string OrgFilter = "org";

    /// <summary>Read by the query filter on every query (EF parameterises it per context instance).</summary>
    public Guid? CurrentOrgId => currentOrg.OrgId;

    public DbSet<Organisation> Organisations => Set<Organisation>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();
    public DbSet<WorkingHours> WorkingHours => Set<WorkingHours>();
    public DbSet<Constant> Constants => Set<Constant>();
    public DbSet<LoadTarget> LoadTargets => Set<LoadTarget>();

    public DbSet<WorkItem> WorkItems => Set<WorkItem>();
    public DbSet<PlanEvent> PlanEvents => Set<PlanEvent>();
    public DbSet<UndoableChange> PlanChanges => Set<UndoableChange>();
    public DbSet<FrameMiss> FrameMisses => Set<FrameMiss>();
    public DbSet<Goal> Goals => Set<Goal>();
    public DbSet<Context> Contexts => Set<Context>();
    public DbSet<UserContextSetting> UserContextSettings => Set<UserContextSetting>();
    public DbSet<RecurringWork> RecurringWork => Set<RecurringWork>();
    public DbSet<Routine> Routines => Set<Routine>();
    public DbSet<Commitment> Commitments => Set<Commitment>();
    public DbSet<ScheduledBlock> ScheduledBlocks => Set<ScheduledBlock>();
    public DbSet<TimeEntry> TimeEntries => Set<TimeEntry>();
    public DbSet<AttentionDismissal> AttentionDismissals => Set<AttentionDismissal>();
    public DbSet<CalendarEvent> CalendarEvents => Set<CalendarEvent>();
    public DbSet<PublicHoliday> PublicHolidays => Set<PublicHoliday>();

    public DbSet<ResponsePolicy> ResponsePolicies => Set<ResponsePolicy>();
    public DbSet<TriggerEvent> TriggerEvents => Set<TriggerEvent>();
    public DbSet<ClientTierRule> ClientTierRules => Set<ClientTierRule>();
    public DbSet<ClientTier> ClientTiers => Set<ClientTier>();
    public DbSet<ClientTierAssignment> ClientTierAssignments => Set<ClientTierAssignment>();
    public DbSet<TriggerThread> TriggerThreads => Set<TriggerThread>();
    public DbSet<CrmRecord> CrmRecords => Set<CrmRecord>();
    public DbSet<JobLease> JobLeases => Set<JobLease>();
    public DbSet<Kept.Core.Alerts.Alert> Alerts => Set<Kept.Core.Alerts.Alert>();
    public DbSet<Kept.Core.Intake.IncomingSignal> IncomingSignals => Set<Kept.Core.Intake.IncomingSignal>();
    public DbSet<Kept.Core.Intake.WorkItemSource> WorkItemSources => Set<Kept.Core.Intake.WorkItemSource>();
    public DbSet<Kept.Core.Intake.IntakeRule> IntakeRules => Set<Kept.Core.Intake.IntakeRule>();
    public DbSet<Kept.Core.Intake.SkippedSourceItem> SkippedSourceItems => Set<Kept.Core.Intake.SkippedSourceItem>();

    public DbSet<Connection> Connections => Set<Connection>();
    public DbSet<ExternalIdentity> ExternalIdentities => Set<ExternalIdentity>();
    public DbSet<ExternalItem> ExternalItems => Set<ExternalItem>();
    public DbSet<SlackSettings> SlackSettings => Set<SlackSettings>();
    public DbSet<ConnectorAppCredentials> ConnectorApps => Set<ConnectorAppCredentials>();
    public DbSet<GitHubInstallation> GitHubInstallations => Set<GitHubInstallation>();

    public DbSet<McpClient> McpClients => Set<McpClient>();
    public DbSet<PersonalAccessToken> PersonalAccessTokens => Set<PersonalAccessToken>();
    public DbSet<AiProvider> AiProviders => Set<AiProvider>();
    public DbSet<AiUsage> AiUsage => Set<AiUsage>();
    public DbSet<AiSettings> AiSettings => Set<AiSettings>();
    public DbSet<AiBudgetAlert> AiBudgetAlerts => Set<AiBudgetAlert>();
    public DbSet<McpCall> McpCalls => Set<McpCall>();
    public DbSet<Kept.Core.Agents.AgentSession> AgentSessions => Set<Kept.Core.Agents.AgentSession>();
    public DbSet<Kept.Core.Search.SearchDocument> SearchDocuments => Set<Kept.Core.Search.SearchDocument>();

    public DbSet<Kept.Core.Notifications.PushDevice> PushDevices => Set<Kept.Core.Notifications.PushDevice>();
    public DbSet<Kept.Core.Notifications.NotificationSettings> NotificationSettings => Set<Kept.Core.Notifications.NotificationSettings>();
    public DbSet<Kept.Core.Notifications.Notification> Notifications => Set<Kept.Core.Notifications.Notification>();
    public DbSet<Kept.Core.Notifications.VapidKeys> VapidKeys => Set<Kept.Core.Notifications.VapidKeys>();
    public DbSet<Kept.Core.Notifications.PlanSnapshot> PlanSnapshots => Set<Kept.Core.Notifications.PlanSnapshot>();
    public DbSet<Kept.Core.Notifications.MorningMessage> MorningMessages => Set<Kept.Core.Notifications.MorningMessage>();
    public DbSet<Kept.Core.Notifications.CheckIn> CheckIns => Set<Kept.Core.Notifications.CheckIn>();
    public DbSet<Kept.Core.Notifications.ReminderLevel> ReminderLevels => Set<Kept.Core.Notifications.ReminderLevel>();
    public DbSet<Kept.Core.Notifications.ReminderAssignment> ReminderAssignments => Set<Kept.Core.Notifications.ReminderAssignment>();
    public DbSet<Kept.Core.Notifications.TaskAcceptance> TaskAcceptances => Set<Kept.Core.Notifications.TaskAcceptance>();

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        // Enums are stored by name so the database stays readable and reordering an enum is safe.
        configuration.Properties<Enum>().HaveConversion<string>().HaveMaxLength(32);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(KeptDbContext).Assembly);

        foreach (var type in builder.Model.GetEntityTypes().Where(t => typeof(IOrgScoped).IsAssignableFrom(t.ClrType) && !t.IsOwned()).ToList())
        {
            var e = Expression.Parameter(type.ClrType, "e");
            var orgId = Expression.Convert(Expression.Property(e, nameof(IOrgScoped.OrgId)), typeof(Guid?));
            var current = Expression.Property(Expression.Constant(this), nameof(CurrentOrgId));
            builder.Entity(type.ClrType).HasQueryFilter(OrgFilter, Expression.Lambda(Expression.Equal(orgId, current), e));
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardOrg();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        GuardOrg();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void GuardOrg()
    {
        foreach (var entry in ChangeTracker.Entries<IOrgScoped>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            var org = entry.Property(nameof(IOrgScoped.OrgId));
            if (entry.State == EntityState.Added && (Guid)org.CurrentValue! == Guid.Empty)
            {
                org.CurrentValue = CurrentOrgId
                    ?? throw new InvalidOperationException($"{entry.Metadata.ClrType.Name} has no org and no current org is set.");
            }
            else if (CurrentOrgId is { } current && (Guid)org.CurrentValue! != current)
            {
                throw new InvalidOperationException($"Refusing to write a {entry.Metadata.ClrType.Name} of another organisation.");
            }
        }
    }
}
