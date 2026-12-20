using Microsoft.EntityFrameworkCore.Design;

namespace BulkSharp.Data.EntityFramework;

/// <summary>
/// Lets <c>dotnet ef</c> build <see cref="BulkSharpDbContext"/> when maintainers add or script
/// the migrations shipped in this package. It is never used at runtime.
/// </summary>
/// <remarks>
/// Adding a migration and generating a script do not open a connection, so the connection
/// string only has to select the SQL Server provider. Pass <c>--connection</c> to
/// <c>dotnet ef database update</c> to target a real server.
/// </remarks>
internal sealed class DesignTimeBulkSharpDbContextFactory : IDesignTimeDbContextFactory<BulkSharpDbContext>
{
    public BulkSharpDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<BulkSharpDbContext>()
            .UseSqlServer("Server=(design-time);Database=BulkSharp")
            .Options;

        return new BulkSharpDbContext(options);
    }
}
