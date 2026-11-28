using Kept.Core.Organisations;
using Kept.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kept.Infrastructure.Persistence.Configurations;

internal static class OrgScopedExtensions
{
    /// <summary>The table name plus the FK to its organisation. The org query filter is added for all IOrgScoped types in the DbContext.</summary>
    public static EntityTypeBuilder<T> OrgTable<T>(this EntityTypeBuilder<T> b, string table, Action<TableBuilder<T>>? configure = null) where T : class, IOrgScoped
    {
        if (configure is null)
        {
            b.ToTable(table);
        }
        else
        {
            b.ToTable(table, configure);
        }

        b.HasOne<Organisation>().WithMany().HasForeignKey(x => x.OrgId).OnDelete(DeleteBehavior.Restrict);
        return b;
    }

    public static ReferenceCollectionBuilder<KeptUser, T> User<T>(this EntityTypeBuilder<T> b, System.Linq.Expressions.Expression<Func<T, object?>> key, DeleteBehavior onDelete = DeleteBehavior.Cascade)
        where T : class =>
        b.HasOne<KeptUser>().WithMany().HasForeignKey(key).OnDelete(onDelete);
}
