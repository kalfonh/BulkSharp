# Phase 2 evidence: reproduction tests and measurements

> **Run on:** 2026-12-20, `main` at `bf07966`, Ubuntu 24.04, .NET SDK 8.0.134, 4 cores, 15 GB RAM,
> SQL Server 2022 (`mcr.microsoft.com/mssql/server:2022-latest`) in Docker on the same machine.
>
> These tests are **throwaway**: they live outside the solution and are not part of CI. They are
> recorded here so anyone can re-run them. The project name `BulkSharp.IntegrationTests` is used only
> to get `InternalsVisibleTo` access to `IBulkOperationProcessor` internals.

## How to re-run

```bash
docker run -d --name mssql -e ACCEPT_EULA=Y -e 'MSSQL_SA_PASSWORD=Repro_Pass123!' -p 1433:1433 mcr.microsoft.com/mssql/server:2022-latest
mkdir /tmp/repro && cd /tmp/repro   # put the four files below here; fix the ProjectReference paths
dotnet test --logger "console;verbosity=detailed" --filter "FullyQualifiedName~Repro.Repro"
ROWS=30000 CONC=8 SQL=1 dotnet test --filter PX --logger "console;verbosity=detailed"
```

## Results

| ID | Scenario | Output (verbatim) |
|---|---|---|
| R1 | Two instances call `ProcessOperationAsync` on the same `Pending` op at the same moment, 30 trials of 20 rows; plus a single-instance control | `R1 control, single instance: Completed` · `R1 30 trials, two instances started together on the same Pending op: 0 trials processed rows twice; total row calls=602 (expected 600); final states: Completed:20 x1, Validating:20 x24, Failed:20 x5` |
| R3 | Worker instance processing 100 rows (50 ms each); a second instance calls `CancelBulkOperationAsync` after 1.5 s | `R3 rows processed before cancel=27, after worker finished=100, final status=Cancelled` |
| R4 | Processing token cancelled after 1 s, as `ChannelsScheduler` does after `ShutdownTimeout` | `R4 after host-shutdown token: status=Cancelled, processed=15/100` |
| R5 | One op left in `Validating` 1 h ago (crash); one op `Running` for 10 min (live on a peer). A new instance starts with `StuckOperationTimeout=30m`, `PendingPollInterval=1s`, `EnableOrphanedStepRecovery=true` | `R5 op crashed in Validating 1h ago -> Validating; op Running on a peer for 10 min -> Failed (Operation was stuck in Running state after application restart)` |
| R6 | Row-record `UpdateBatchAsync` throws (simulated DB timeout), 300 rows | `R6 MaxRowConcurrency=1 error=simulated DB timeout` / `status=Failed successful=100/300` · `R6 MaxRowConcurrency=4 error=simulated DB timeout` / `status=Failed successful=300/300; step records Completed=0` |
| R7a | `createdBy` of 150 characters (the API accepts up to 200) | `DbUpdateException: String or binary data would be truncated in table 'r7.dbo.BulkOperations', column 'CreatedBy'` |
| R7b | Metadata validation throws a 3000-character message | `persisted status=Validating` (log: `Failed to persist final state ... status may be stale in DB`) |
| R9 | One `POST /api/bulks` through an `HttpClient` registered exactly like the gateway's backend clients (`AddStandardResilienceHandler()`, `Microsoft.Extensions.Http.Resilience` 8.10.0, the version `8.*` resolves to); backend answers 503 twice, then 200 | `R9 one POST /api/bulks from gateway -> backend received 3 POSTs, final 200` |

### What the results mean

- **R1** disproves the Phase 1 guess that two instances would *double-process rows*: rows ran once. It shows a worse outcome: when two instances race for one operation, **29 of 30 operations ended in a wrong final state** (24 stuck in `Validating` forever, 5 `Failed`) even though every row was processed. The single-instance control completes normally.
- **R6** corrects Phase 1 Surprise 6: a failed row-record write does **not** pass silently, because the operation is failed. But the rows' side effects already happened (in parallel mode all 300 rows ran) while no step record shows success, so a retry would run them again.
- **R3, R4, R5, R7, R9** confirm Phase 1 Surprises 3, 4, 2 and 5, 7, and 9.

## Throughput and memory baseline

Row operation with a no-op `ProcessRowAsync`, CSV with 2 columns, `FlushBatchSize` 100 (default), measured around `IBulkOperationProcessor.ProcessOperationAsync` only (file already stored). The SQL Server instance shares the 4 cores.

| Rows | Store | `MaxRowConcurrency` | Time | Rows/s | Peak working set |
|---|---|---|---|---|---|
| 10 000 | in-memory | 1 | 5.2 s | 1 917 | 148 MB |
| 30 000 | in-memory | 1 | 46.5 s | 645 | 136 MB |
| 1 000 000 | in-memory | 1 and 8 | did not finish in 10 min | — | — |
| 10 000 | SQL Server + file system | 1 | 15.4 s | 648 | 279 MB |
| 30 000 | SQL Server + file system | 1 | 43.1 s | 696 | 282 MB |
| 30 000 | SQL Server + file system | 8 | 23.4 s | 1 284 | 392 MB |
| 100 000 | SQL Server + file system | 8 | 74.7 s | 1 339 | 530 MB |

- SQL Server throughput is linear in row count (~700 rows/s sequential, ~1 300 rows/s with 8-way parallelism). **Projection (guess):** 1M rows ≈ 24 min sequential, ≈ 12.5 min parallel on this hardware.
- Memory stays bounded while streaming (managed heap ~100 MB after 100k rows).
- The in-memory stores are quadratic (3× rows → 9× time): `InMemoryBulkRowRecordRepository` scans `_store.Values` on every query (`src/BulkSharp.Processing/Storage/InMemory/InMemoryBulkRowRecordRepository.cs:65-157`). They are documented as dev/test only, but they are also what the quick start uses.

## Source of the reproduction tests

### `BulkSharp.IntegrationTests.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>disable</Nullable>
    <IsTestProject>true</IsTestProject>
    <AssemblyName>BulkSharp.IntegrationTests</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.8.0" />
    <PackageReference Include="xunit" Version="2.6.1" />
    <PackageReference Include="xunit.runner.visualstudio" Version="2.5.3" />
    <PackageReference Include="Microsoft.Extensions.Hosting" Version="8.0.0" />
    <PackageReference Include="Microsoft.Extensions.Http.Resilience" Version="8.10.0" />
  </ItemGroup>
  <ItemGroup>
    <ProjectReference Include="/home/user/BulkSharp/src/BulkSharp/BulkSharp.csproj" />
    <ProjectReference Include="/home/user/BulkSharp/src/BulkSharp.Data.EntityFramework/BulkSharp.Data.EntityFramework.csproj" />
  </ItemGroup>
</Project>
```

### `Repro.cs`

```csharp
using System.Collections.Concurrent;
using System.Text;
using BulkSharp.Core.Abstractions.Operations;
using BulkSharp.Core.Abstractions.Processing;
using BulkSharp.Core.Abstractions.Storage;
using BulkSharp.Core.Attributes;
using BulkSharp.Core.Domain.Operations;
using BulkSharp.Data.EntityFramework;
using BulkSharp.Core.Domain.Queries;
using BulkSharp.Processing.Scheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;
using BulkSharp;
using Xunit.Abstractions;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace Repro;

public class Row : IBulkRow { public string Name { get; set; } = ""; public string RowId { get; set; } }
public class Meta : IBulkMetadata { public string Note { get; set; } = ""; }

public static class Counter
{
    public static readonly ConcurrentDictionary<string, int> Calls = new();
    public static int DelayMs = 20;
    public static string ThrowMessage;
}

[BulkOperation("repro-op")]
public class ReproOp : IBulkRowOperation<Meta, Row>
{
    public Task ValidateMetadataAsync(Meta m, CancellationToken ct = default)
        => Counter.ThrowMessage != null ? throw new InvalidOperationException(Counter.ThrowMessage) : Task.CompletedTask;
    public Task ValidateRowAsync(Row r, Meta m, CancellationToken ct = default) => Task.CompletedTask;
    public async Task ProcessRowAsync(Row r, Meta m, CancellationToken ct = default)
    {
        Counter.Calls.AddOrUpdate(r.Name, 1, (_, v) => v + 1);
        await Task.Delay(Counter.DelayMs, ct);
    }
}

public class Fixture
{
    public static string Conn(string db) => $"Server=localhost,1433;Database={db};User Id=sa;Password=Repro_Pass123!;TrustServerCertificate=True";

    public static int Concurrency = 1;
    public static ServiceProvider Instance(string db, string files, Action<IServiceCollection> extra = null, bool channels = false, Action<ChannelsSchedulerOptions> sched = null, bool orphan = false)
    {
        var s = new ServiceCollection();
        s.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning).AddConsole());
        s.AddBulkSharp(b =>
        {
            b.AddOperationsFromAssemblyOf<ReproOp>()
             .UseFileStorage(f => f.UseFileSystem(o => o.BasePath = files))
             .UseMetadataStorage(m => m.UseSqlServer(o => o.ConnectionString = Conn(db)))
             .ConfigureOptions(o => { o.EnableOrphanedStepRecovery = orphan; o.MaxRowConcurrency = Concurrency; });
            if (channels) b.UseScheduler(x => x.UseChannels(sched));
        });
        s.AddScoped<ReproOp>();
        if (!channels) s.AddSingleton<IBulkScheduler, NullBulkScheduler>();
        extra?.Invoke(s);
        return s.BuildServiceProvider();
    }

    public static async Task<(ServiceProvider, Guid)> Seed(string db, string files, int rows, string createdBy = "tester")
    {
        var sp = Instance(db, files);
        using (var scope = sp.CreateScope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BulkSharpDbContext>>().CreateDbContext();
            await ctx.Database.EnsureDeletedAsync(); await ctx.Database.EnsureCreatedAsync();
        }
        var sb = new StringBuilder("Name,RowId\n");
        for (int i = 0; i < rows; i++) sb.Append($"r{i},id{i}\n");
        Guid id;
        using (var scope = sp.CreateScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<IBulkOperationService>();
            id = await svc.CreateBulkOperationAsync("repro-op", new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString())), "f.csv", new Meta(), createdBy);
        }
        return (sp, id);
    }

    public static async Task<BulkOperation> Get(ServiceProvider sp, Guid id)
    {
        using var scope = sp.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IBulkOperationRepository>().GetByIdAsync(id);
    }
}

public class Repros(ITestOutputHelper o)
{
    [Fact]
    public async Task R1_TwoInstances_ProcessSameOperation()
    {
        Counter.Calls.Clear(); Counter.DelayMs = 5; Counter.ThrowMessage = null;
        var (seed, first) = await Fixture.Seed("r1", "/tmp/repro-files", 20);
        var a = Fixture.Instance("r1", "/tmp/repro-files");
        var b = Fixture.Instance("r1", "/tmp/repro-files");
        using (var sc = a.CreateScope())
        {
            var cid = await sc.ServiceProvider.GetRequiredService<IBulkOperationService>().CreateBulkOperationAsync("repro-op", new MemoryStream(Encoding.UTF8.GetBytes("Name,RowId\nc1,1\nc2,2\n")), "c.csv", new Meta(), "t");
            await sc.ServiceProvider.GetRequiredService<IBulkOperationProcessor>().ProcessOperationAsync(cid);
            o.WriteLine($"R1 control, single instance: {(await Fixture.Get(seed, cid)).Status}");
        }
        int dupRuns = 0, trials = 30; var statuses = new List<string>();
        for (int t = 0; t < trials; t++)
        {
            Guid id;
            using (var scope = seed.CreateScope())
            {
                var sb = new StringBuilder("Name,RowId\n");
                for (int i = 0; i < 20; i++) sb.Append($"t{t}r{i},id{i}\n");
                id = await scope.ServiceProvider.GetRequiredService<IBulkOperationService>().CreateBulkOperationAsync("repro-op", new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString())), "f.csv", new Meta(), "t");
            }
            using var sa = a.CreateScope(); using var sbb = b.CreateScope();
            var pa = sa.ServiceProvider.GetRequiredService<IBulkOperationProcessor>();
            var pb = sbb.ServiceProvider.GetRequiredService<IBulkOperationProcessor>();
            using var gate = new Barrier(2);
            await Task.WhenAll(Task.Run(() => { gate.SignalAndWait(); return pa.ProcessOperationAsync(id); }), Task.Run(() => { gate.SignalAndWait(); return pb.ProcessOperationAsync(id); }));
            if (Counter.Calls.Where(kv => kv.Key.StartsWith($"t{t}r")).Any(kv => kv.Value > 1)) dupRuns++;
            var fin = await Fixture.Get(seed, id); statuses.Add($"{fin.Status}:{fin.ProcessedRows}");
        }
        o.WriteLine($"R1 {trials} trials, two instances started together on the same Pending op: {dupRuns} trials processed rows twice; total row calls={Counter.Calls.Values.Sum()} (expected {trials * 20}); final states: {string.Join(", ", statuses.GroupBy(x => x).Select(g => g.Key + " x" + g.Count()))}");
    }

    [Fact]
    public async Task R3_CancelFromAnotherInstance_DoesNotStopWorker()
    {
        Counter.Calls.Clear(); Counter.DelayMs = 50; Counter.ThrowMessage = null;
        var (seed, id) = await Fixture.Seed("r3", "/tmp/repro-files", 100);
        var worker = Fixture.Instance("r3", "/tmp/repro-files");
        var api = Fixture.Instance("r3", "/tmp/repro-files");
        using var sw = worker.CreateScope();
        var run = Task.Run(() => sw.ServiceProvider.GetRequiredService<IBulkOperationProcessor>().ProcessOperationAsync(id));
        await Task.Delay(1500);
        var before = Counter.Calls.Values.Sum();
        using (var s = api.CreateScope()) await s.ServiceProvider.GetRequiredService<IBulkOperationService>().CancelBulkOperationAsync(id);
        await run;
        var after = Counter.Calls.Values.Sum();
        var op = await Fixture.Get(seed, id);
        o.WriteLine($"R3 rows processed before cancel={before}, after worker finished={after}, final status={op.Status}");
    }

    [Fact]
    public async Task R4_ShutdownToken_MarksCancelled()
    {
        Counter.Calls.Clear(); Counter.DelayMs = 50; Counter.ThrowMessage = null;
        var (seed, id) = await Fixture.Seed("r4", "/tmp/repro-files", 100);
        using var cts = new CancellationTokenSource(1000);
        using var s = seed.CreateScope();
        try { await s.ServiceProvider.GetRequiredService<IBulkOperationProcessor>().ProcessOperationAsync(id, cts.Token); } catch (Exception e) { o.WriteLine("threw " + e.GetType().Name); }
        var op = await Fixture.Get(seed, id);
        o.WriteLine($"R4 after host-shutdown token: status={op.Status}, processed={op.ProcessedRows}/{op.TotalRows}");
    }

    [Fact]
    public async Task R5_Validating_IsNeverRecovered_AndRunningPeerIsFailed()
    {
        Counter.Calls.Clear(); Counter.ThrowMessage = null;
        var (seed, idV) = await Fixture.Seed("r5", "/tmp/repro-files", 5);
        Guid idR;
        using (var scope = seed.CreateScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<IBulkOperationService>();
            idR = await svc.CreateBulkOperationAsync("repro-op", new MemoryStream(Encoding.UTF8.GetBytes("Name,RowId\nx,1\n")), "g.csv", new Meta(), "t");
        }
        // Simulate: op V crashed during validation 1h ago; op R is running right now on another instance, started 10 minutes ago.
        var ctx = seed.GetRequiredService<IDbContextFactory<BulkSharpDbContext>>().CreateDbContext();
        await ctx.Database.ExecuteSqlRawAsync("UPDATE BulkOperations SET Status = {0}, StartedAt = DATEADD(hour,-1,SYSUTCDATETIME()) WHERE Id = {1}", (int)BulkOperationStatus.Validating, idV);
        await ctx.Database.ExecuteSqlRawAsync("UPDATE BulkOperations SET Status = {0}, StartedAt = DATEADD(minute,-10,SYSUTCDATETIME()) WHERE Id = {1}", (int)BulkOperationStatus.Running, idR);
        var b = Fixture.Instance("r5", "/tmp/repro-files", channels: true, sched: o2 => { o2.StuckOperationTimeout = TimeSpan.FromMinutes(30); o2.PendingPollInterval = TimeSpan.FromSeconds(1); }, orphan: true);
        foreach (var h in b.GetServices<IHostedService>()) await h.StartAsync(default);
        await Task.Delay(4000);
        foreach (var h in b.GetServices<IHostedService>()) await h.StopAsync(default);
        var v = await Fixture.Get(seed, idV); var r = await Fixture.Get(seed, idR);
        o.WriteLine($"R5 op crashed in Validating 1h ago -> {v.Status}; op Running on a peer for 10 min -> {r.Status} ({r.ErrorMessage})");
    }

    [Fact]
    public async Task R7_LongCreatedBy_AndLongErrorMessage()
    {
        Counter.Calls.Clear(); Counter.ThrowMessage = null;
        try { await Fixture.Seed("r7", "/tmp/repro-files", 1, new string('u', 150)); o.WriteLine("R7a createdBy=150 chars accepted"); }
        catch (Exception e) { o.WriteLine($"R7a createdBy=150 chars (API allows 200): {e.GetType().Name}: {(e.InnerException?.Message ?? e.Message)[..Math.Min(120, (e.InnerException?.Message ?? e.Message).Length)]}"); }

        var (seed, id) = await Fixture.Seed("r7b", "/tmp/repro-files", 3);
        Counter.ThrowMessage = new string('x', 3000);
        using (var s = seed.CreateScope()) await s.ServiceProvider.GetRequiredService<IBulkOperationProcessor>().ProcessOperationAsync(id);
        Counter.ThrowMessage = null;
        var op = await Fixture.Get(seed, id);
        o.WriteLine($"R7b metadata validation threw a 3000-char message -> persisted status={op.Status}");
    }
}

public class FailingUpdates(IBulkRowRecordRepository inner) : IBulkRowRecordRepository
{
    public Task CreateBatchAsync(IEnumerable<BulkRowRecord> r, CancellationToken c = default) => inner.CreateBatchAsync(r, c);
    public Task UpdateBatchAsync(IEnumerable<BulkRowRecord> r, CancellationToken c = default) => throw new TimeoutException("simulated DB timeout");
    public Task CreateAsync(BulkRowRecord r, CancellationToken c = default) => inner.CreateAsync(r, c);
    public Task UpdateAsync(BulkRowRecord r, CancellationToken c = default) => inner.UpdateAsync(r, c);
    public Task<BulkRowRecord> GetBySignalKeyAsync(string k, CancellationToken c = default) => inner.GetBySignalKeyAsync(k, c);
    public Task<BulkRowRecord> GetByOperationRowStepAsync(Guid o, int r, int s, CancellationToken c = default) => inner.GetByOperationRowStepAsync(o, r, s, c);
    public Task<PagedResult<BulkRowRecord>> QueryAsync(BulkRowRecordQuery q, CancellationToken c = default) => inner.QueryAsync(q, c);
    public Task<PagedResult<int>> QueryDistinctRowNumbersAsync(Guid o, int p, int ps, CancellationToken c = default) => inner.QueryDistinctRowNumbersAsync(o, p, ps, c);
}

public class Repro6(ITestOutputHelper o)
{
    [Fact]
    public async Task R6_FlushFailure_IsSwallowed()
    {
        foreach (var c in new[] { 1, 4 }) { Fixture.Concurrency = c; await Run(c); }
        Fixture.Concurrency = 1;
    }
    private async Task Run(int conc)
    {
        Counter.Calls.Clear(); Counter.DelayMs = 1; Counter.ThrowMessage = null;
        var (seed, id) = await Fixture.Seed("r6", "/tmp/repro-files", 300);
        var w = Fixture.Instance("r6", "/tmp/repro-files", s =>
        {
            var d = s.Last(x => x.ServiceType == typeof(IBulkRowRecordRepository));
            s.Remove(d);
            s.Add(new ServiceDescriptor(typeof(IBulkRowRecordRepository), sp => new FailingUpdates((IBulkRowRecordRepository)ActivatorUtilities.CreateInstance(sp, d.ImplementationType)), d.Lifetime));
        });
        using (var sc = w.CreateScope()) await sc.ServiceProvider.GetRequiredService<IBulkOperationProcessor>().ProcessOperationAsync(id);
        var op = await Fixture.Get(seed, id);
        using var s2 = seed.CreateScope();
        var repo = s2.ServiceProvider.GetRequiredService<IBulkRowRecordRepository>();
        var done = await repo.QueryAsync(new BulkRowRecordQuery { OperationId = id, State = RowRecordState.Completed, PageSize = 1 });
        var stuck = await repo.QueryAsync(new BulkRowRecordQuery { OperationId = id, State = RowRecordState.Running, PageSize = 1 });
        var pend = await repo.QueryAsync(new BulkRowRecordQuery { OperationId = id, State = RowRecordState.Pending, PageSize = 1 });
        o.WriteLine($"R6 MaxRowConcurrency={conc} error={op.ErrorMessage}");
        o.WriteLine($"R6 status={op.Status} successful={op.SuccessfulRows}/{op.TotalRows}; step records Completed={done.TotalCount} Running={stuck.TotalCount} Pending={pend.TotalCount}");
    }
}
```

### `Gateway.cs`

```csharp
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;
namespace Repro;
public class CountingHandler : HttpMessageHandler
{
    public int Posts;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
    {
        if (r.Method == HttpMethod.Post) Posts++;
        return Task.FromResult(new HttpResponseMessage(Posts < 3 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
    }
}
public class GatewayRepro(ITestOutputHelper o)
{
    [Fact]
    public async Task R9_StandardResilience_RetriesPost()
    {
        var h = new CountingHandler();
        var s = new ServiceCollection();
        // Same registration shape as src/BulkSharp.Gateway/ServiceCollectionExtensions.cs:45-62
        s.AddHttpClient("backend", c => c.BaseAddress = new Uri("http://backend")).ConfigurePrimaryHttpMessageHandler(() => h).AddStandardResilienceHandler();
        var client = s.BuildServiceProvider().GetRequiredService<IHttpClientFactory>().CreateClient("backend");
        var resp = await client.PostAsync("/api/bulks", new StringContent("file"));
        o.WriteLine($"R9 one POST /api/bulks from gateway -> backend received {h.Posts} POSTs, final {(int)resp.StatusCode}");
    }
}
```

### `Perf.cs`

```csharp
using System.Diagnostics;
using System.Text;
using BulkSharp;
using BulkSharp.Core.Abstractions.Operations;
using BulkSharp.Core.Abstractions.Processing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Xunit.Abstractions;
namespace Repro;
public class Perf(ITestOutputHelper o)
{
    async Task Run(int rows, int conc, bool sql)
    {
        Counter.Calls.Clear(); Counter.DelayMs = 0; Counter.ThrowMessage = null;
        var path = $"/tmp/perf-{rows}.csv";
        if (!File.Exists(path)) { using var w = new StreamWriter(path); w.Write("Name,RowId\n"); for (int i = 0; i < rows; i++) w.Write($"name{i},id{i}\n"); }
        ServiceProvider sp; Guid id;
        if (sql)
        {
            Fixture.Concurrency = conc;
            (sp, _) = await Fixture.Seed("perf", "/tmp/repro-files", 1);
        }
        else
        {
            var s = new ServiceCollection();
            s.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
            s.AddBulkSharp(b => b.AddOperationsFromAssemblyOf<ReproOp>().UseFileStorage(f => f.UseInMemory()).UseMetadataStorage(m => m.UseInMemory()).ConfigureOptions(x => x.MaxRowConcurrency = conc));
            s.AddScoped<ReproOp>(); s.AddSingleton<IBulkScheduler, BulkSharp.Processing.Scheduling.NullBulkScheduler>();
            sp = s.BuildServiceProvider();
        }
        using (var sc = sp.CreateScope()) await using (var f = File.OpenRead(path))
            id = await sc.ServiceProvider.GetRequiredService<IBulkOperationService>().CreateBulkOperationAsync("repro-op", f, "perf.csv", new Meta(), "perf");
        GC.Collect();
        var sw = Stopwatch.StartNew();
        using (var sc = sp.CreateScope()) await sc.ServiceProvider.GetRequiredService<IBulkOperationProcessor>().ProcessOperationAsync(id);
        sw.Stop();
        var op = await Fixture.Get(sp, id);
        Process.GetCurrentProcess().Refresh();
        o.WriteLine($"PERF rows={rows} store={(sql ? "SqlServer+FileSystem" : "InMemory")} MaxRowConcurrency={conc}: {op.Status} {op.ProcessedRows} rows in {sw.Elapsed.TotalSeconds:F1}s = {op.ProcessedRows / sw.Elapsed.TotalSeconds:F0} rows/s; peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB; managed heap now {GC.GetTotalMemory(false) / 1048576} MB");
        Fixture.Concurrency = 1;
    }
    [Fact] public Task PX() => Run(int.Parse(Environment.GetEnvironmentVariable("ROWS")), int.Parse(Environment.GetEnvironmentVariable("CONC")), Environment.GetEnvironmentVariable("SQL") == "1");
}
```

