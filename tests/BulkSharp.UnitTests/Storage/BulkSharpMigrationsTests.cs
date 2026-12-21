using BulkSharp.Data.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using System.Text.RegularExpressions;

namespace BulkSharp.UnitTests.Storage;

/// <summary>
/// Guards the migrations shipped in BulkSharp.Data.EntityFramework. None of these open a
/// database connection; applying the migrations to SQL Server is covered by the opt-in
/// tests in BulkSharp.IntegrationTests.
/// </summary>
[Trait("Category", "Unit")]
public partial class BulkSharpMigrationsTests
{
    private static BulkSharpDbContext CreateSqlServerContext() =>
        new(new DbContextOptionsBuilder<BulkSharpDbContext>()
            .UseSqlServer("Server=(unit-test);Database=BulkSharp")
            .Options);

    [Fact]
    public void Migrations_CoverTheCurrentModel()
    {
        // A model change without a matching migration would leave hosts that call
        // MigrateBulkSharpDatabaseAsync with a schema the code cannot use.
        using var context = CreateSqlServerContext();

        var snapshot = context.GetService<IMigrationsAssembly>().ModelSnapshot;
        snapshot.Should().NotBeNull("the package ships a model snapshot alongside its migrations");

        IModel snapshotModel = snapshot!.Model;
        if (snapshotModel is IMutableModel mutable)
            snapshotModel = mutable.FinalizeModel();
        snapshotModel = context.GetService<IModelRuntimeInitializer>().Initialize(snapshotModel);

        var current = context.GetService<IDesignTimeModel>().Model;
        var differences = context.GetService<IMigrationsModelDiffer>()
            .GetDifferences(snapshotModel.GetRelationalModel(), current.GetRelationalModel());

        differences.Should().BeEmpty(
            "every change to BulkSharpDbContext needs a migration: run 'dotnet ef migrations add <Name> -o Migrations' in src/BulkSharp.Data.EntityFramework");
    }

    [Fact]
    public void Migrations_AreOrderedByRelease()
    {
        using var context = CreateSqlServerContext();

        context.Database.GetMigrations().Should().Equal(
            BulkSharpDatabaseMigrationExtensions.InitialCreateMigration,
            BulkSharpDatabaseMigrationExtensions.AddOperationEventsMigration);
    }

    [Fact]
    public void ShippedSchemaScript_MatchesTheMigrations()
    {
        using var context = CreateSqlServerContext();
        var expected = context.GetService<IMigrator>()
            .GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);

        var shipped = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "BulkSharp.Data.EntityFramework", "Sql", "bulksharp-schema.sql"));

        // The shipped file is a hand-written header, ending at the first GO, followed by the
        // generated script verbatim.
        var header = Regex.Match(shipped, @"\A.*?^GO\r?$", RegexOptions.Singleline | RegexOptions.Multiline);
        header.Success.Should().BeTrue("the script starts with a header batch");
        header.Value.Should().Contain("SET QUOTED_IDENTIFIER ON;", "sqlcmd leaves it OFF and the filtered indexes need it");

        Normalize(shipped[header.Length..]).Should().Be(Normalize(expected),
            "regenerate the part after the header with 'dotnet ef migrations script --idempotent' after adding a migration");
    }

    [Fact]
    public async Task Migrate_RejectsDerivedContext()
    {
        var context = new DerivedContext(new DbContextOptionsBuilder<DerivedContext>()
            .UseSqlServer("Server=(unit-test);Database=BulkSharp")
            .Options);
        await using var _ = context;

        var act = () => context.MigrateBulkSharpDatabaseAsync();

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*dotnet ef migrations add*");
    }

    [Fact]
    public async Task Migrate_RejectsNonSqlServerProvider()
    {
        await using var context = new BulkSharpDbContext(new DbContextOptionsBuilder<BulkSharpDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

        var act = () => context.MigrateBulkSharpDatabaseAsync();

        await act.Should().ThrowAsync<NotSupportedException>();
    }

    private sealed class DerivedContext(DbContextOptions<DerivedContext> options) : BulkSharpDbContext(options);

    // The package targets several EF Core majors but ships one script. The generators emit the same
    // statements and differ only in batching: where GO separators fall, whether each migration gets its
    // own transaction (EF 9 wraps them all in one), and the EF version recorded in __EFMigrationsHistory.
    // Compare the statements without those.
    private static string Normalize(string sql)
    {
        var lines = sql.TrimStart('\uFEFF')
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Where(line => line.Trim() is { Length: > 0 } and not ("GO" or "COMMIT;" or "BEGIN TRANSACTION;"))
            .Select(line => ProductVersionLiteral().Replace(line, "N'<ef-version>')"));
        return string.Join('\n', lines);
    }

    [GeneratedRegex(@"N'\d+\.\d+\.\d+'\)")]
    private static partial Regex ProductVersionLiteral();

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !Directory.Exists(Path.Combine(directory.FullName, "src", "BulkSharp.Data.EntityFramework")))
            directory = directory.Parent;

        return directory?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate the repository root from " + AppContext.BaseDirectory);
    }
}
