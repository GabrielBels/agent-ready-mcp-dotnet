using AcmeBilling.McpServer.Data;
using Microsoft.EntityFrameworkCore;

namespace AcmeBilling.McpServer.Tests;

/// <summary>AR-DATA-01: the global tenant filter fails closed and writes cannot cross tenants.</summary>
public sealed class TenantIsolationTests : IDisposable
{
    private readonly BillingDatabase _database = new(TimeProvider.System);

    public TenantIsolationTests() => _database.EnsureSeeded();

    private BillingDbContext Context(string? tenant) =>
        new(new DbContextOptionsBuilder<BillingDbContext>().UseSqlite(_database.ConnectionString).Options, new FixedTenantContext(tenant));

    [Fact]
    public async Task A_query_without_a_tenant_throws_instead_of_returning_every_row()
    {
        await using var db = Context(null);

        await Assert.ThrowsAsync<TenantNotResolvedException>(() => db.Invoices.ToListAsync());
    }

    [Theory]
    [InlineData("northwind")]
    [InlineData("contoso")]
    [InlineData("fabrikam")]
    public async Task A_tenant_sees_only_its_own_rows(string tenant)
    {
        await using var db = Context(tenant);

        var invoiceTenants = await db.Invoices.Select(i => i.TenantId).Distinct().ToListAsync();
        var customerTenants = await db.Customers.Select(c => c.TenantId).Distinct().ToListAsync();

        Assert.Equal([tenant], invoiceTenants);
        Assert.Equal([tenant], customerTenants);
    }

    [Fact]
    public async Task A_write_stamped_with_another_tenant_is_refused()
    {
        await using var db = Context("northwind");
        db.ReminderDrafts.Add(new ReminderDraft
        {
            Id = "rmd_test",
            TenantId = "contoso",
            InvoiceId = "inv_ct_001_2",
            IdempotencyKey = "cross-tenant-1",
            To = "x@example.com",
            Subject = "s",
            Body = "b",
            CreatedByUserHash = "u_test",
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public void No_production_code_bypasses_the_tenant_filter()
    {
        var sourceRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src"));
        var offenders = Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("IgnoreQueryFilters", StringComparison.Ordinal))
            .ToList();

        Assert.True(Directory.Exists(sourceRoot), $"Source folder not found: {sourceRoot}");
        Assert.Empty(offenders);
    }

    public void Dispose() => _database.Dispose();
}
