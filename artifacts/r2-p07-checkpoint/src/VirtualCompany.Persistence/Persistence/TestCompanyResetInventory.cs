using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VirtualCompany.Domain.Entities;

namespace VirtualCompany.Infrastructure.Persistence;

// Metadata-driven, read-only inventory for fail-closed reset coverage. Decisions stay
// in the owning participants. Scalar snapshots are hashed, never returned as wire data.
public static class TestCompanyResetInventory
{
    public sealed class SqlTable
    {
        public string TableSchema { get; set; } = null!;
        public string TableName { get; set; } = null!;
        public string? CompanyColumn { get; set; }
    }
    public static Task<List<SqlTable>> SqlTablesAsync(VirtualCompanyDbContext db, CancellationToken ct) => db.Database.SqlQueryRaw<SqlTable>("""
        SELECT SCHEMA_NAME(t.schema_id) AS TableSchema, t.name AS TableName, c.CompanyColumn
        FROM sys.tables t OUTER APPLY (
            SELECT TOP (1) name AS CompanyColumn FROM sys.columns
            WHERE object_id = t.object_id AND name IN ('CompanyId', 'company_id') ORDER BY column_id
        ) c
        """).ToListAsync(ct);
    public static Task<int> HasUnmappedCompanyRowsAsync(VirtualCompanyDbContext db, SqlTable table, Guid company, CancellationToken ct)
    {
        static string Identifier(string value) => "[" + value.Replace("]", "]]", StringComparison.Ordinal) + "]";
        var sql = $"SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM {Identifier(table.TableSchema)}.{Identifier(table.TableName)} WHERE {Identifier(table.CompanyColumn!)} = @p0) THEN 1 ELSE 0 END AS int) AS [Value]";
        return db.Database.SqlQueryRaw<int>(sql, company).SingleAsync(ct);
    }
    public static async Task<IReadOnlyList<object>> ReadAsync(VirtualCompanyDbContext db, Type type, Guid company, CancellationToken ct)
    {
        var method = typeof(TestCompanyResetInventory).GetMethod(nameof(ReadTypedAsync), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);
        return await (Task<IReadOnlyList<object>>)method.Invoke(null, [db, company, ct])!;
    }
    private static async Task<IReadOnlyList<object>> ReadTypedAsync<T>(VirtualCompanyDbContext db, Guid company, CancellationToken ct) where T : class, ICompanyOwnedEntity =>
        (await db.Set<T>().IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == company).OrderBy(x => x.CompanyId).Take(10001).ToListAsync(ct)).Cast<object>().ToArray();
    public static async Task<bool> HasRowsAsync(VirtualCompanyDbContext db, Type type, Guid company, CancellationToken ct)
    {
        var method = typeof(TestCompanyResetInventory).GetMethod(nameof(HasRowsTypedAsync), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);
        return await (Task<bool>)method.Invoke(null, [db, company, ct])!;
    }
    private static Task<bool> HasRowsTypedAsync<T>(VirtualCompanyDbContext db, Guid company, CancellationToken ct) where T : class, ICompanyOwnedEntity =>
        db.Set<T>().IgnoreQueryFilters().AnyAsync(x => x.CompanyId == company, ct);
    public static string Snapshot(VirtualCompanyDbContext db, Type type, IEnumerable<object> rows)
    {
        var props = db.Model.FindEntityType(type)!.GetProperties().Where(x => !x.IsShadowProperty()).OrderBy(x => x.Name).ToArray();
        return string.Join('\n', rows.Select(row => JsonSerializer.Serialize(props.ToDictionary(p => p.Name, p => p.PropertyInfo!.GetValue(row)))).Order(StringComparer.Ordinal));
    }
}
