namespace Kept.Core.Organisations;

/// <summary>
/// The organisation the current unit of work runs for. In a web request it comes from the signed-in user;
/// background jobs, commands and seeding set it with <see cref="Use"/>. While it is unset, org-scoped
/// queries return nothing (fail closed).
/// </summary>
public interface ICurrentOrg
{
    Guid? OrgId { get; }

    /// <summary>Runs the rest of the scope as <paramref name="orgId"/>; dispose to restore the previous org.</summary>
    IDisposable Use(Guid orgId);
}

/// <summary>The scoped, settable implementation. One per DI scope (one per request).</summary>
public sealed class CurrentOrg : ICurrentOrg
{
    public Guid? OrgId { get; private set; }

    public IDisposable Use(Guid orgId)
    {
        var previous = OrgId;
        OrgId = orgId;
        return new Restore(this, previous);
    }

    private sealed class Restore(CurrentOrg owner, Guid? previous) : IDisposable
    {
        public void Dispose() => owner.OrgId = previous;
    }
}
