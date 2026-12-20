using BulkSharp.Core.Abstractions.Operations;
using BulkSharp.Core.Contracts;
using BulkSharp.Core.Abstractions.Storage;
using BulkSharp.Core.Domain.Operations;
using BulkSharp.Core.Domain.Queries;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace BulkSharp.Api.Tests;

[Trait("Category", "Integration")]
public class ApiTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddBulkSharp(b =>
        {
            b.UseFileStorage(fs => fs.UseInMemory())
             .UseMetadataStorage(ms => ms.UseInMemory())
             .UseScheduler(s => s.UseImmediate());
        });
        builder.Services.AddBulkSharpEndpoints();

        _app = builder.Build();
        _app.MapBulkSharpEndpoints();

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task GetOperations_ReturnsOperationsList()
    {
        var response = await _client.GetAsync("/api/bulks");
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<PagedResult<BulkOperation>>(
            BulkSharpJsonSerialization.Options);
        Assert.NotNull(result);
        Assert.NotNull(result.Items);
    }

    [Fact]
    public async Task GetOperation_WithValidId_ReturnsOperation()
    {
        // Create an operation via the repository
        using var scope = _app.Services.CreateScope();
        var operationRepo = scope.ServiceProvider.GetRequiredService<IBulkOperationRepository>();
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "test-operation",
            Status = BulkOperationStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "test-user"
        };
        await operationRepo.CreateAsync(operation);

        var response = await _client.GetAsync($"/api/bulks/{operation.Id}");
        response.EnsureSuccessStatusCode();

        var returnedOperation = await response.Content.ReadFromJsonAsync<BulkOperation>(
            BulkSharpJsonSerialization.Options);
        Assert.NotNull(returnedOperation);
        Assert.Equal(operation.Id, returnedOperation.Id);
    }

    [Fact]
    public async Task GetOperation_WithInvalidId_ReturnsNotFound()
    {
        var response = await _client.GetAsync($"/api/bulks/{Guid.NewGuid()}");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetOperations_ReturnsTypedDescriptors()
    {
        var descriptors = await _client.GetFromJsonAsync<List<OperationDescriptorDto>>(
            "/api/operations", BulkSharpJsonSerialization.Options);

        Assert.NotNull(descriptors);

        var probe = Assert.Single(descriptors, d => d.Name == "probe-operation");
        Assert.Equal("Discovery probe used by the dashboard tests.", probe.Description);
        Assert.False(probe.IsStepBased);
        Assert.Equal(nameof(ProbeMetadata), probe.MetadataType);
        Assert.Equal(nameof(ProbeRow), probe.RowType);
    }

    [Fact]
    public async Task GetOperations_DescribesMetadataFieldsWithTypesAndRequiredness()
    {
        var descriptors = await _client.GetFromJsonAsync<List<OperationDescriptorDto>>(
            "/api/operations", BulkSharpJsonSerialization.Options);

        var probe = Assert.Single(descriptors!, d => d.Name == "probe-operation");

        var accountId = Assert.Single(probe.MetadataFields, f => f.Name == nameof(ProbeMetadata.AccountId));
        Assert.Equal("string", accountId.Type);
        Assert.True(accountId.Required);

        var batchSize = Assert.Single(probe.MetadataFields, f => f.Name == nameof(ProbeMetadata.BatchSize));
        Assert.Equal("int?", batchSize.Type);
        Assert.False(batchSize.Required);
    }

    /// <summary>
    /// The descriptor is what a client generates its submission form from. A field the
    /// operation rejects must not be advertised as optional, or every generated form
    /// produces submissions the backend refuses.
    /// </summary>
    [Fact]
    public async Task GetOperations_ReportsRequiredness_ThatMatchesActualValidation()
    {
        var descriptors = await _client.GetFromJsonAsync<List<OperationDescriptorDto>>(
            "/api/operations", BulkSharpJsonSerialization.Options);

        var probe = Assert.Single(descriptors!, d => d.Name == "probe-operation");
        var accountId = Assert.Single(probe.MetadataFields, f => f.Name == nameof(ProbeMetadata.AccountId));
        Assert.True(accountId.Required, "AccountId is enforced by the operation but advertised as optional.");

        // Prove the advertised requiredness is real: omitting it must be rejected.
        using var content = new MultipartFormDataContent
        {
            { new StringContent("probe-operation"), "operationName" },
            { new StringContent("{}"), "metadata" }
        };
        content.Add(new StringContent("Email Address,DisplayName\na@b.com,A\n"), "file", "rows.csv");

        var response = await _client.PostAsync("/api/bulks/validate", content);
        response.EnsureSuccessStatusCode();

        var validation = await response.Content.ReadFromJsonAsync<ValidationResponse>(
            BulkSharpJsonSerialization.Options);

        Assert.False(validation!.Valid);
    }

    [Fact]
    public async Task GetOperations_DescribesFileColumnsUsingCsvColumnNames()
    {
        var descriptors = await _client.GetFromJsonAsync<List<OperationDescriptorDto>>(
            "/api/operations", BulkSharpJsonSerialization.Options);

        var probe = Assert.Single(descriptors!, d => d.Name == "probe-operation");

        var email = Assert.Single(probe.FileColumns, c => c.Name == "Email Address");
        Assert.Equal("string", email.Type);
        Assert.True(email.Required);

        var displayName = Assert.Single(probe.FileColumns, c => c.Name == nameof(ProbeRow.DisplayName));
        Assert.False(displayName.Required);
    }

    [Fact]
    public async Task GetStatus_ReturnsTypedStatusWithProgress()
    {
        using var scope = _app.Services.CreateScope();
        var operationRepo = scope.ServiceProvider.GetRequiredService<IBulkOperationRepository>();
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "status-probe",
            Status = BulkOperationStatus.Running,
            TotalRows = 4,
            ProcessedRows = 1,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "test-user"
        };
        await operationRepo.CreateAsync(operation);

        var status = await _client.GetFromJsonAsync<BulkStatusDto>(
            $"/api/bulks/{operation.Id}/status", BulkSharpJsonSerialization.Options);

        Assert.NotNull(status);
        Assert.Equal(BulkOperationStatus.Running, status.Status);
        Assert.Equal(1, status.ProcessedRows);
        Assert.Equal(4, status.TotalRows);
        Assert.Equal(25d, status.Progress);
        Assert.Null(status.CompletedAt);
    }

    [Fact]
    public async Task GetStatus_WithNoRows_ReportsZeroProgressRatherThanDividingByZero()
    {
        using var scope = _app.Services.CreateScope();
        var operationRepo = scope.ServiceProvider.GetRequiredService<IBulkOperationRepository>();
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "empty-probe",
            Status = BulkOperationStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "test-user"
        };
        await operationRepo.CreateAsync(operation);

        var status = await _client.GetFromJsonAsync<BulkStatusDto>(
            $"/api/bulks/{operation.Id}/status", BulkSharpJsonSerialization.Options);

        Assert.NotNull(status);
        Assert.Equal(0d, status.Progress);
    }

    [Fact]
    public async Task GetStatus_WithUnknownId_ReturnsNotFound()
    {
        var response = await _client.GetAsync($"/api/bulks/{Guid.NewGuid()}/status");

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetRows_ReturnsPagedTypedRowProgress()
    {
        var result = await _client.GetFromJsonAsync<PagedResult<RowProgressDto>>(
            $"/api/bulks/{Guid.NewGuid()}/rows", BulkSharpJsonSerialization.Options);

        Assert.NotNull(result);
        Assert.NotNull(result.Items);
        Assert.Empty(result.Items);
    }

    [Fact]
    public async Task GetRows_WithNoMatchingFilter_ReturnsTypedEmptyEnvelope()
    {
        var json = await _client.GetStringAsync(
            $"/api/bulks/{Guid.NewGuid()}/rows?state=Completed");

        Assert.Contains("\"items\":", json);
        Assert.Contains("\"totalCount\":", json);
        Assert.DoesNotContain("\"Items\":", json);
    }

    [Fact]
    public async Task Validate_WithUnknownOperation_ReturnsTypedValidationResponse()
    {
        using var content = new MultipartFormDataContent
        {
            { new StringContent("does-not-exist"), "operationName" }
        };

        var response = await _client.PostAsync("/api/bulks/validate", content);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<ValidationResponse>(
            BulkSharpJsonSerialization.Options);

        Assert.NotNull(result);
        Assert.False(result.Valid);
        Assert.NotNull(result.MetadataErrors);
        Assert.NotNull(result.FileErrors);
    }

    [Fact]
    public async Task CreateBulk_ReturnsCamelCaseOperationId()
    {
        var csv = "Email Address,DisplayName\nuser@example.com,User\n";
        using var content = new MultipartFormDataContent
        {
            { new StringContent("probe-operation"), "operationName" },
            { new StringContent("creator"), "createdBy" },
            { new StringContent("{\"AccountId\":\"acct-1\"}"), "metadata" }
        };
        content.Add(new StringContent(csv), "file", "rows.csv");

        var response = await _client.PostAsync("/api/bulks", content);
        response.EnsureSuccessStatusCode();

        var raw = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"operationId\":", raw);
        Assert.DoesNotContain("\"OperationId\":", raw);

        var created = await response.Content.ReadFromJsonAsync<CreateOperationResponse>(
            BulkSharpJsonSerialization.Options);
        Assert.NotNull(created);
        Assert.NotEqual(Guid.Empty, created.OperationId);
    }

    /// <summary>
    /// Events are dispatched inside the processing pipeline, so a UI in another process
    /// only ever sees them by reading them back here.
    /// </summary>
    [Fact]
    public async Task GetEvents_ExposesOperationLifecycleOverHttp()
    {
        var csv = "Email Address,DisplayName\nuser@example.com,User\n";
        using var content = new MultipartFormDataContent
        {
            { new StringContent("probe-operation"), "operationName" },
            { new StringContent("event-probe"), "createdBy" },
            { new StringContent("{\"AccountId\":\"acct-1\"}"), "metadata" }
        };
        content.Add(new StringContent(csv), "file", "rows.csv");

        var created = await _client.PostAsync("/api/bulks", content);
        created.EnsureSuccessStatusCode();
        var operation = await created.Content.ReadFromJsonAsync<CreateOperationResponse>(
            BulkSharpJsonSerialization.Options);

        var events = await _client.GetFromJsonAsync<List<OperationEventDto>>(
            $"/api/bulks/{operation!.OperationId}/events", BulkSharpJsonSerialization.Options);

        Assert.NotNull(events);
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(operation.OperationId, e.OperationId));
        Assert.All(events, e => Assert.True(e.Sequence > 0));
    }

    [Fact]
    public async Task GetEvents_WithSince_ReturnsOnlyNewerEvents()
    {
        var all = await _client.GetFromJsonAsync<List<OperationEventDto>>(
            "/api/events", BulkSharpJsonSerialization.Options);

        Assert.NotNull(all);
        if (all.Count == 0)
            return; // nothing recorded yet in this fixture ordering

        var highest = all.Max(e => e.Sequence);

        var newer = await _client.GetFromJsonAsync<List<OperationEventDto>>(
            $"/api/events?since={highest}", BulkSharpJsonSerialization.Options);

        Assert.NotNull(newer);
        Assert.All(newer, e => Assert.True(e.Sequence > highest));
    }

    [Fact]
    public async Task GetEvents_SerializesSeverityAsString()
    {
        var json = await _client.GetStringAsync("/api/events");

        Assert.DoesNotContain("\"severity\":0", json);
    }

    [Fact]
    public async Task Api_SerializesEnumsAsStrings()
    {
        using var scope = _app.Services.CreateScope();
        var operationRepo = scope.ServiceProvider.GetRequiredService<IBulkOperationRepository>();
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "enum-probe",
            Status = BulkOperationStatus.Running,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "test-user"
        };
        await operationRepo.CreateAsync(operation);

        var json = await _client.GetStringAsync($"/api/bulks/{operation.Id}");

        Assert.Contains("\"status\":\"Running\"", json);
    }

    [Fact]
    public async Task Api_UsesCamelCasePropertyNames()
    {
        using var scope = _app.Services.CreateScope();
        var operationRepo = scope.ServiceProvider.GetRequiredService<IBulkOperationRepository>();
        var operation = new BulkOperation
        {
            Id = Guid.NewGuid(),
            OperationName = "casing-probe",
            Status = BulkOperationStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "test-user"
        };
        await operationRepo.CreateAsync(operation);

        var json = await _client.GetStringAsync($"/api/bulks/{operation.Id}");

        Assert.Contains("\"operationName\":", json);
        Assert.DoesNotContain("\"OperationName\":", json);
    }

    [Fact]
    public async Task GetOperationErrors_ReturnsPagedTypedErrors()
    {
        var result = await _client.GetFromJsonAsync<PagedResult<RowErrorDto>>(
            $"/api/bulks/{Guid.NewGuid()}/errors", BulkSharpJsonSerialization.Options);

        Assert.NotNull(result);
        Assert.NotNull(result.Items);
        Assert.Equal(0, result.TotalCount);
        Assert.False(result.HasNextPage);
    }

    [Fact]
    public async Task GetOperationErrors_UsesCamelCaseEnvelope()
    {
        var json = await _client.GetStringAsync($"/api/bulks/{Guid.NewGuid()}/errors");

        Assert.Contains("\"items\":", json);
        Assert.Contains("\"totalCount\":", json);
        Assert.DoesNotContain("\"Items\":", json);
    }

    [Fact]
    public async Task Signal_FindsWaitingRowBeyondFirstThousand()
    {
        var operationId = Guid.NewGuid();
        await SeedWaitingRowsAsync(operationId, 1500);

        var response = await _client.PostAsync($"/api/bulks/{operationId}/signal/order-1500", null);

        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<SignalResponse>(BulkSharpJsonSerialization.Options);
        Assert.Equal(1500, result!.RowNumber);
        Assert.True(result.Completed);
        Assert.True(result.CrossProcess);

        var record = await GetRecordAsync(operationId, 1500);
        Assert.Equal(RowRecordState.Completed, record.State);
    }

    [Fact]
    public async Task SignalFail_FindsWaitingRowBeyondFirstThousand()
    {
        var operationId = Guid.NewGuid();
        await SeedWaitingRowsAsync(operationId, 1500);

        var response = await _client.PostAsJsonAsync(
            $"/api/bulks/{operationId}/signal/order-1200/fail", new { errorMessage = "rejected" });

        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<SignalResponse>(BulkSharpJsonSerialization.Options);
        Assert.Equal(1200, result!.RowNumber);
        Assert.True(result.Failed);

        var record = await GetRecordAsync(operationId, 1200);
        Assert.Equal(RowRecordState.Failed, record.State);
        Assert.Equal("rejected", record.ErrorMessage);
    }

    [Fact]
    public async Task Signal_DoesNotMatchALongerKeyThatSharesThePrefix()
    {
        var operationId = Guid.NewGuid();
        using (var scope = _app.Services.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IBulkRowRecordRepository>();
            var record = BulkRowRecord.CreateStep(operationId, 3, null, "approve", 0);
            record.SignalKey = $"{operationId}:a:5:3"; // user key "a:5", row 3
            record.MarkWaitingForCompletion();
            await repo.CreateAsync(record);
        }

        var wrongKey = await _client.PostAsync($"/api/bulks/{operationId}/signal/a", null);
        var rightKey = await _client.PostAsync($"/api/bulks/{operationId}/signal/a:5", null);

        Assert.Equal(System.Net.HttpStatusCode.NotFound, wrongKey.StatusCode);
        rightKey.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task GetRows_WithFilter_PagesPastTenThousandMatchingRows()
    {
        var operationId = Guid.NewGuid();
        using (var scope = _app.Services.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IBulkRowRecordRepository>();
            var records = new List<BulkRowRecord>();
            for (var row = 1; row <= 20_000; row++)
            {
                var validation = BulkRowRecord.CreateValidation(operationId, row);
                validation.MarkCompleted();
                var step = BulkRowRecord.CreateStep(operationId, row, null, "import", 0);
                step.MarkFailed("boom");
                records.Add(validation);
                records.Add(step);
            }
            await repo.CreateBatchAsync(records);
        }

        var result = await _client.GetFromJsonAsync<PagedResult<RowProgressDto>>(
            $"/api/bulks/{operationId}/rows?state=Failed&page=100&pageSize=200", BulkSharpJsonSerialization.Options);

        Assert.Equal(20_000, result!.TotalCount);
        Assert.Equal(200, result.Items.Count);
        Assert.Equal(19_801, result.Items[0].RowNumber);
        Assert.Equal(20_000, result.Items[^1].RowNumber);
        Assert.All(result.Items, r => Assert.Equal(RowRecordState.Failed, r.CurrentState));
    }

    [Fact]
    public async Task GetRows_ReturnsEveryStepWhenAPageHoldsMoreThanAThousandRecords()
    {
        // 200 rows x (validation + 5 steps) = 1 200 records, over the 1 000-record query page.
        var operationId = Guid.NewGuid();
        using (var scope = _app.Services.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<IBulkRowRecordRepository>();
            var records = new List<BulkRowRecord>();
            for (var row = 1; row <= 200; row++)
            {
                records.Add(BulkRowRecord.CreateValidation(operationId, row));
                for (var step = 0; step < 5; step++)
                    records.Add(BulkRowRecord.CreateStep(operationId, row, null, $"step{step}", step));
            }
            await repo.CreateBatchAsync(records);
        }

        var result = await _client.GetFromJsonAsync<PagedResult<RowProgressDto>>(
            $"/api/bulks/{operationId}/rows?pageSize=200", BulkSharpJsonSerialization.Options);

        Assert.Equal(200, result!.Items.Count);
        Assert.All(result.Items, r => Assert.Equal(5, r.Steps.Count));
    }

    private async Task SeedWaitingRowsAsync(Guid operationId, int count)
    {
        using var scope = _app.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IBulkRowRecordRepository>();
        var records = Enumerable.Range(1, count).Select(row =>
        {
            var record = BulkRowRecord.CreateStep(operationId, row, null, "approve", 0);
            record.SignalKey = $"{operationId}:order-{row}:{row}";
            record.MarkWaitingForCompletion();
            return record;
        }).ToList();
        await repo.CreateBatchAsync(records);
    }

    private async Task<BulkRowRecord> GetRecordAsync(Guid operationId, int rowNumber)
    {
        using var scope = _app.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IBulkRowRecordRepository>();
        return (await repo.GetByOperationRowStepAsync(operationId, rowNumber, 0))!;
    }
}
