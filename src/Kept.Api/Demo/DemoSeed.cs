using System.Security.Cryptography;
using Kept.Api.Platform;
using Kept.Core.Calendar;
using Kept.Core.Integrations;
using Kept.Core.Organisations;
using Kept.Core.People;
using Kept.Core.Planning;
using Kept.Core.Policies;
using Kept.Core.Scheduling;
using Kept.Infrastructure.Identity;
using Kept.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Demo;

/// <summary>
/// Adds a slice's own sample data to <c>seed-demo</c>. Implementations are discovered by reflection and run after
/// the core seed, in <see cref="Order"/>, with the org already set as the current org. Realistic data only.
/// </summary>
public interface IDemoSeeder
{
    int Order => 0;

    Task SeedAsync(DemoContext demo, CancellationToken ct);
}

/// <summary>What a demo seeder gets: the org, its people by key, and the demo week in the org's time zone.</summary>
public sealed class DemoContext
{
    public required KeptDbContext Db { get; init; }
    public required Organisation Org { get; init; }
    public required TimeZoneInfo Zone { get; init; }

    /// <summary>Monday of the demo week.</summary>
    public required DateOnly WeekStart { get; init; }

    /// <summary>dana (admin and Sales manager), maya, tom, noa, sam (Sales), oren (partnerships manager).</summary>
    public required IReadOnlyDictionary<string, KeptUser> People { get; init; }

    public required Team Sales { get; init; }

    public required IReadOnlyDictionary<string, Context> Contexts { get; init; }

    /// <summary>An instant in the demo week: day 0 is Monday.</summary>
    public DateTimeOffset At(int day, string hhmm) => PlanningCalendar.At(WeekStart.AddDays(day), TimeOnly.Parse(hhmm), Zone);
}

/// <summary>
/// <c>dotnet Kept.Api.dll seed-demo</c>: a realistic sample org for dogfooding (Halden Group, Maya Cohen's week from
/// the designs). Only on an empty install; it never runs by itself and refuses if an organisation exists.
/// </summary>
public static class DemoSeed
{
    private const string TimeZone = "Asia/Jerusalem";

    public static async Task<int> RunAsync(IServiceProvider services, TextWriter output, CancellationToken ct = default)
    {
        var db = services.GetRequiredService<KeptDbContext>();
        var users = services.GetRequiredService<UserManager<KeptUser>>();
        var roles = services.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var currentOrg = services.GetRequiredService<ICurrentOrg>();
        var clock = services.GetRequiredService<TimeProvider>();

        await db.Database.MigrateAsync(ct);
        if (await db.Organisations.AnyAsync(ct))
        {
            await output.WriteLineAsync("seed-demo: this install already has an organisation; the demo only seeds an empty install.");
            return 1;
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
        // On a weekend, show the coming week so there is a week to look at.
        var weekStart = PlanningCalendar.WeekStart(today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? today.AddDays(2) : today, DayOfWeek.Monday);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var org = new Organisation { Name = "Halden Group", Mode = OrgMode.Organisation, TimeZone = TimeZone, DefaultLanguage = "en", WeekStartsOn = DayOfWeek.Monday };
        db.Organisations.Add(org);
        await db.SaveChangesAsync(ct);

        // Seeding runs outside a request: set the org so the query filter and write guard apply.
        using var _ = currentOrg.Use(org.Id);

        foreach (var role in Roles.All)
        {
            if (!await roles.RoleExistsAsync(role))
            {
                await roles.CreateAsync(new IdentityRole<Guid>(role));
            }
        }

        var password = "demo-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var people = new Dictionary<string, KeptUser>();
        async Task<KeptUser> Person(string key, string name, string email, string? jobRole, params string[] userRoles)
        {
            var user = new KeptUser
            {
                OrgId = org.Id,
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = name,
                Language = "en",
                TimeZone = TimeZone,
                JobRole = jobRole,
                // The demo is ready to look at: nobody is sent into the setup wizard.
                SetupCompletedAt = DateTimeOffset.UtcNow,
            };
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(string.Join("; ", result.Errors.Select(e => e.Description)));
            }

            await users.AddToRolesAsync(user, userRoles);
            people[key] = user;
            return user;
        }

        var dana = await Person("dana", "Dana Levi", "dana@halden.example", "Head of sales", Roles.Admin, Roles.Manager, Roles.Member);
        var maya = await Person("maya", "Maya Cohen", "maya@halden.example", "Account owner", Roles.Member);
        var tom = await Person("tom", "Tom Weiss", "tom@halden.example", "Account owner", Roles.Member);
        var noa = await Person("noa", "Noa Peretz", "noa@halden.example", "Sales rep", Roles.Member);
        var sam = await Person("sam", "Sam Ortiz", "sam@halden.example", "Sales rep", Roles.Member);
        var oren = await Person("oren", "Oren Bar", "oren@halden.example", "Partnerships lead", Roles.Manager, Roles.Member);

        var sales = new Team { OrgId = org.Id, Name = "Sales", ManagerId = dana.Id };
        sales.Members.AddRange(new[] { maya, tom, noa, sam }.Select(u => new TeamMember { OrgId = org.Id, TeamId = sales.Id, UserId = u.Id }));
        db.Teams.Add(sales);

        foreach (var user in people.Values)
        {
            var end = user == noa ? new TimeOnly(15, 0) : new TimeOnly(17, 30);
            db.WorkingHours.Add(new WorkingHours
            {
                OrgId = org.Id,
                UserId = user.Id,
                Periods = [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
                    .Select(d => new WorkingPeriod { Day = d, Start = new TimeOnly(9, 0), End = end })],
            });
        }

        var contexts = new Dictionary<string, Context>
        {
            ["email"] = new() { OrgId = org.Id, Name = "Email", SwitchCostMinutes = 10 },
            ["research"] = new() { OrgId = org.Id, Name = "Research", SwitchCostMinutes = 15 },
            ["calls"] = new() { OrgId = org.Id, Name = "Calls", SwitchCostMinutes = 5 },
            ["crm"] = new() { OrgId = org.Id, Name = "CRM", SwitchCostMinutes = 10 },
            ["docs"] = new() { OrgId = org.Id, Name = "Docs", SwitchCostMinutes = 10 },
        };
        db.Contexts.AddRange(contexts.Values);

        var demo = new DemoContext { Db = db, Org = org, Zone = zone, WeekStart = weekStart, People = people, Sales = sales, Contexts = contexts };
        SeedPlanning(demo);
        SeedPolicies(demo);
        await db.SaveChangesAsync(ct);

        foreach (var type in ModuleDiscovery.Implementations<IDemoSeeder>()
                     .Select(t => (IDemoSeeder)ActivatorUtilities.CreateInstance(services, t))
                     .OrderBy(s => s.Order))
        {
            await type.SeedAsync(demo, ct);
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);

        await output.WriteLineAsync($"seed-demo: created Halden Group with {people.Count} people for the week of {weekStart:d MMMM yyyy}.");
        await output.WriteLineAsync($"  Sign in as maya@halden.example (member) or dana@halden.example (admin and manager), password: {password}");
        return 0;
    }

    private static void SeedPlanning(DemoContext d)
    {
        var (db, org) = (d.Db, d.Org);
        var (maya, dana, oren, tom, noa, sam) = (d.People["maya"], d.People["dana"], d.People["oren"], d.People["tom"], d.People["noa"], d.People["sam"]);
        var email = d.Contexts["email"];

        // Calendars: two weeks of standups for Sales, plus Maya's week from the designs.
        foreach (var week in new[] { 0, 7 })
        {
            for (var day = 0; day < 5; day++)
            {
                foreach (var person in new[] { maya, tom, noa, sam, dana })
                {
                    db.CalendarEvents.Add(Meeting(d, person, "Team standup", week + day, "09:00", "09:30", MeetingAudience.Internal));
                }
            }
        }

        db.CalendarEvents.AddRange(
            Meeting(d, maya, "Call · Lumen Labs", 0, "13:00", "14:00", MeetingAudience.Client),
            Meeting(d, maya, "Team meeting", 1, "14:00", "15:30", MeetingAudience.Internal),
            new CalendarEvent { OrgId = org.Id, UserId = maya.Id, Title = "Out from 13:00", Start = d.At(2, "13:00"), End = d.At(2, "17:30"), Kind = CalendarEventKind.Leave, Fixed = true },
            Meeting(d, maya, "Client call · Halden & Co", 3, "13:00", "14:00", MeetingAudience.Client),
            Meeting(d, maya, "Pipeline review", 7, "11:00", "12:00", MeetingAudience.Internal),
            Meeting(d, tom, "Client call · Northwind", 1, "10:00", "11:00", MeetingAudience.Client),
            Meeting(d, dana, "Leadership sync", 0, "15:00", "16:00", MeetingAudience.Internal));

        // Constants: Maya keeps lunch, school pickup and a morning walk; Dana set two for the Sales team.
        db.Constants.AddRange(
            new Constant { OrgId = org.Id, OwnerId = maya.Id, Name = "Lunch", Days = Weekdays(), DurationMinutes = 45, WindowStart = new(12, 0), WindowEnd = new(14, 0), ManagerSees = ConstantVisibility.Name },
            new Constant { OrgId = org.Id, OwnerId = maya.Id, Name = "School pickup", Days = [DayOfWeek.Tuesday, DayOfWeek.Thursday], DurationMinutes = 45, WindowStart = new(15, 30), WindowEnd = new(16, 15), ManagerSees = ConstantVisibility.Busy },
            new Constant { OrgId = org.Id, OwnerId = maya.Id, Name = "Morning walk", Days = [DayOfWeek.Monday, DayOfWeek.Wednesday], DurationMinutes = 60, WindowStart = new(7, 0), WindowEnd = new(10, 0), ManagerSees = ConstantVisibility.Unnamed },
            new Constant { OrgId = org.Id, TeamId = d.Sales.Id, Name = "Team lunch", Days = [DayOfWeek.Friday], DurationMinutes = 60, WindowStart = new(12, 30), WindowEnd = new(13, 30), ManagerSees = ConstantVisibility.Name },
            new Constant { OrgId = org.Id, TeamId = d.Sales.Id, Name = "Weekly planning", Days = [DayOfWeek.Monday], DurationMinutes = 30, WindowStart = new(9, 30), WindowEnd = new(10, 0), ManagerSees = ConstantVisibility.Name });

        db.LoadTargets.AddRange(
            new LoadTarget { OrgId = org.Id, Scope = LoadTargetScope.Organisation, MinPercent = 50, MaxPercent = 80 },
            new LoadTarget { OrgId = org.Id, Scope = LoadTargetScope.Team, TeamId = d.Sales.Id, MinPercent = 55, MaxPercent = 80 },
            new LoadTarget { OrgId = org.Id, Scope = LoadTargetScope.Role, Role = "Account owner", MinPercent = 60, MaxPercent = 85 },
            new LoadTarget { OrgId = org.Id, Scope = LoadTargetScope.Person, UserId = noa.Id, MinPercent = 30, MaxPercent = 70, Until = d.WeekStart.AddDays(48), Note = "New joiner" });

        var jira = new ExternalItem { OrgId = org.Id, Provider = "jira", ExternalId = "FIN-230", Url = "https://halden.example/jira/browse/FIN-230", Title = "Pricing model for Q1", State = "In progress" };
        db.ExternalItems.Add(jira);

        var checkIns = new RecurringWork { OrgId = org.Id, OwnerId = maya.Id, Title = "Weekly client check-ins", MinMinutes = 60, TargetMinutes = 60, MaxMinutes = 90, ContextId = d.Contexts["calls"].Id, Rank = 40, MinBlockMinutes = 30 };
        db.RecurringWork.AddRange(
            checkIns,
            new RecurringWork { OrgId = org.Id, OwnerId = tom.Id, Title = "Pipeline hygiene", MinMinutes = 60, TargetMinutes = 90, MaxMinutes = 120, ContextId = d.Contexts["crm"].Id, Rank = 30 });

        var lina = new TriggerEvent
        {
            OrgId = org.Id,
            Source = TriggerSource.Mailbox,
            ExternalId = "demo-thread-brightpath-pricing",
            OccurredAt = d.At(3, "09:40"),
            Summary = "Lina Park (Brightpath) · Question about the new pricing tiers",
            ClientTier = "Key account",
        };
        var lumen = new TriggerEvent
        {
            OrgId = org.Id,
            Source = TriggerSource.Webhook,
            ExternalId = "demo-signup-lumen-labs",
            OccurredAt = d.At(3, "10:00"),
            Summary = "New signup · Lumen Labs (team plan)",
        };
        db.TriggerEvents.AddRange(lina, lumen);

        WorkItem Task(KeptUser? owner, KeptUser by, string title, int minutes, Action<WorkItem>? more = null)
        {
            var item = new WorkItem { OrgId = org.Id, OwnerId = owner?.Id, CreatedById = by.Id, Title = title, EffortSeconds = minutes * 60 };
            more?.Invoke(item);
            db.WorkItems.Add(item);
            db.PlanEvents.Add(new PlanEvent { OrgId = org.Id, WorkItemId = item.Id, ActorId = by.Id, Kind = PlanEventKind.Created });
            return item;
        }

        Task(maya, dana, "Research pricing options", 240, t =>
        {
            t.Splittable = true;
            t.MinBlockMinutes = 60;
            t.Rank = 70;
            t.Tags = ["#pricing", "Q1 plan"];
            t.ContextId = d.Contexts["research"].Id;
            t.ExternalItemId = jira.Id;
            t.ManagerEffortSeconds = 180 * 60;
        });
        Task(maya, maya, "Reply to Lina · Brightpath", 20, t =>
        {
            t.TimeClass = TimeClass.DeadlineBound;
            t.TargetAt = d.At(3, "12:00");
            t.DeadlineAt = d.At(3, "14:00");
            t.MinBlockMinutes = 20;
            t.Rank = 80;
            t.Tags = ["key account"];
            t.ContextId = email.Id;
            t.TriggerEventId = lina.Id;
        });
        Task(maya, oren, "Q1 partner report draft", 180, t =>
        {
            t.EffortSeconds = null;
            t.ManagerEffortSeconds = 180 * 60;
            t.Splittable = true;
            t.MinBlockMinutes = 60;
            t.Rank = 60;
            t.ContextId = d.Contexts["docs"].Id;
        });
        var quote = Task(maya, maya, "Send renewal quote · Halden & Co", 30, t =>
        {
            t.TimeClass = TimeClass.DeadlineBound;
            t.DeadlineAt = d.At(2, "16:00");
            t.Rank = 75;
            t.Tags = ["renewal"];
            t.ContextId = email.Id;
        });
        db.Commitments.Add(new Commitment { OrgId = org.Id, WorkItemId = quote.Id, CommittedById = maya.Id, DueAt = d.At(2, "16:00"), EstimateSeconds = 1800, State = CommitmentState.Missed, ClosedAt = d.At(2, "16:00") });
        Task(maya, maya, "CRM cleanup", 60, t =>
        {
            t.Horizon = Horizon.WhenThereIsRoom;
            t.Rank = 20;
            t.ContextId = d.Contexts["crm"].Id;
        });
        Task(null, dana, "Signup · Lumen Labs", 30, t =>
        {
            t.TimeClass = TimeClass.DeadlineBound;
            t.TargetAt = d.At(3, "11:00");
            t.DeadlineAt = d.At(4, "11:00");
            t.TriggerEventId = lumen.Id;
            t.ContextId = d.Contexts["calls"].Id;
            t.Tags = ["signup"];
        });

        Task(tom, dana, "Northwind renewal proposal", 150, t => { t.Splittable = true; t.MinBlockMinutes = 45; t.Rank = 70; t.ContextId = d.Contexts["docs"].Id; t.Tags = ["renewal"]; });
        Task(tom, tom, "Follow up on demo requests", 45, t => { t.Rank = 50; t.ContextId = email.Id; });
        Task(noa, dana, "Shadow two discovery calls", 120, t => { t.Splittable = true; t.MinBlockMinutes = 60; t.Rank = 60; t.ContextId = d.Contexts["calls"].Id; t.Tags = ["onboarding"]; });
        Task(sam, sam, "Prepare the Q1 territory plan", 240, t => { t.Splittable = true; t.MinBlockMinutes = 60; t.Rank = 65; t.ContextId = d.Contexts["docs"].Id; });
        Task(dana, dana, "Review the Q1 pricing proposal", 60, t => { t.Rank = 70; t.Tags = ["#pricing"]; t.Horizon = Horizon.Today; });
        Task(oren, oren, "Partner newsletter", 90, t => { t.Rank = 40; t.ContextId = d.Contexts["docs"].Id; });
    }

    private static void SeedPolicies(DemoContext d)
    {
        var (db, org, dana) = (d.Db, d.Org, d.People["dana"]);
        db.ClientTierRules.AddRange(
            new ClientTierRule { OrgId = org.Id, Pattern = "brightpath.example", Tier = "Key account" },
            new ClientTierRule { OrgId = org.Id, Pattern = "haldenco.example", Tier = "Key account" },
            new ClientTierRule { OrgId = org.Id, Pattern = "lumenlabs.example", Tier = "Standard" });

        List<EscalationStep> Steps() =>
        [
            new() { AtPercent = 0, Notify = EscalationAudience.Owner },
            new() { AtPercent = 75, Notify = EscalationAudience.OwnerAndManager },
            new() { AtPercent = 100, Notify = EscalationAudience.OwnerAndManager },
        ];
        db.ResponsePolicies.AddRange(
            new ResponsePolicy { OrgId = org.Id, Name = "Client email · key accounts", Status = PolicyStatus.On, Source = TriggerSource.Mailbox, ClientTier = "Key account", CheckWording = true, Assignment = AssignmentStrategy.CrmOwner, BackupUserId = dana.Id, TargetMinutes = 60, DeadlineMinutes = 240, TaskEffortSeconds = 1200, TaskContextId = d.Contexts["email"].Id, Escalation = Steps() },
            new ResponsePolicy { OrgId = org.Id, Name = "Client email · standard", Status = PolicyStatus.On, Source = TriggerSource.Mailbox, Assignment = AssignmentStrategy.CrmOwner, BackupUserId = dana.Id, TargetMinutes = 240, DeadlineMinutes = 1440, TaskEffortSeconds = 1200, TaskContextId = d.Contexts["email"].Id, Escalation = Steps() },
            new ResponsePolicy { OrgId = org.Id, Name = "New signup outreach", Status = PolicyStatus.On, Source = TriggerSource.Webhook, Assignment = AssignmentStrategy.RoundRobin, TargetMinutes = 60, DeadlineMinutes = 1440, Clock = PolicyClock.BusinessDays, TaskEffortSeconds = 1800, TaskContextId = d.Contexts["calls"].Id, Escalation = Steps() },
            new ResponsePolicy { OrgId = org.Id, Name = "Support inbox", Status = PolicyStatus.Draft, Source = TriggerSource.SharedInbox, Assignment = AssignmentStrategy.LeastLoaded, TargetMinutes = 240, DeadlineMinutes = 1440, Escalation = Steps() });
    }

    private static CalendarEvent Meeting(DemoContext d, KeptUser user, string title, int day, string from, string to, MeetingAudience audience) => new()
    {
        OrgId = d.Org.Id,
        UserId = user.Id,
        Title = title,
        Start = d.At(day, from),
        End = d.At(day, to),
        Kind = CalendarEventKind.Meeting,
        Fixed = true,
        Audience = audience,
        Lateness = audience == MeetingAudience.Client ? Lateness.BeOnTime : Lateness.LateIsOk,
    };

    private static List<DayOfWeek> Weekdays() => [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];
}
