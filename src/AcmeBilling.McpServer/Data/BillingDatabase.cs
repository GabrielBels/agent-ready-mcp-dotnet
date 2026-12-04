using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AcmeBilling.McpServer.Data;

/// <summary>
/// An in-memory SQLite database with synthetic data, private to this process.
/// A keeper connection holds it open; each DbContext opens its own connection to the shared cache.
/// </summary>
public sealed class BillingDatabase : IDisposable
{
    private readonly SqliteConnection _keeper;
    private readonly TimeProvider _clock;
    private readonly Lock _seedLock = new();
    private bool _seeded;

    public BillingDatabase(TimeProvider clock)
    {
        _clock = clock;
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = $"acme-billing-{Guid.NewGuid():N}",
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
        }.ToString();
        _keeper = new SqliteConnection(ConnectionString);
        _keeper.Open();
    }

    public string ConnectionString { get; }

    public void EnsureSeeded()
    {
        lock (_seedLock)
        {
            if (_seeded)
            {
                return;
            }

            using (var schema = CreateContext(new FixedTenantContext(null)))
            {
                schema.Database.EnsureCreated();
            }

            var today = DateOnly.FromDateTime(_clock.GetUtcNow().UtcDateTime);
            foreach (var tenant in SeedData.Tenants)
            {
                using var db = CreateContext(new FixedTenantContext(tenant.Id));
                db.Customers.AddRange(SeedData.Customers(tenant));
                db.Invoices.AddRange(SeedData.Invoices(tenant, today));
                db.SaveChanges();
            }

            _seeded = true;
        }
    }

    private BillingDbContext CreateContext(ITenantContext tenant) =>
        new(new DbContextOptionsBuilder<BillingDbContext>().UseSqlite(ConnectionString).Options, tenant);

    public void Dispose() => _keeper.Dispose();
}
