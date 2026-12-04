using Microsoft.EntityFrameworkCore;

namespace AcmeBilling.McpServer.Data;

public sealed class BillingDbContext(DbContextOptions<BillingDbContext> options, ITenantContext tenant)
    : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<ReminderDraft> ReminderDrafts => Set<ReminderDraft>();

    /// <summary>
    /// Read by the global query filters on every query. Throws when no tenant is resolved,
    /// so a query without a tenant fails instead of returning every tenant's rows (AR-DATA-01).
    /// </summary>
    internal string CurrentTenantId => tenant.TenantId ?? throw new TenantNotResolvedException();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TenantId, x.Name });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<Invoice>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TenantId, x.DueOn });
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId);
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<ReminderDraft>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId);
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampTenant();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampTenant();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>Writes always land in the current tenant; a row stamped with another tenant is refused.</summary>
    private void StampTenant()
    {
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            var current = CurrentTenantId;
            if (string.IsNullOrEmpty(entry.Entity.TenantId))
            {
                entry.Entity.TenantId = current;
            }
            else if (!string.Equals(entry.Entity.TenantId, current, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("A tenant-owned row cannot be written for another tenant.");
            }
        }
    }
}
