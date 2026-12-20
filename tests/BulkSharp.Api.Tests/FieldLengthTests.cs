using System.Net;
using BulkSharp.Api;
using BulkSharp.Core.Constants;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace BulkSharp.Api.Tests;

/// <summary>
/// R-005 (R7a): the create endpoint used to accept 200-character values for columns that
/// hold 100, so the request passed validation and then failed in SQL Server with a 500.
/// It now validates against <see cref="BulkSharpLimits"/>, the same values the schema uses.
/// </summary>
[Trait("Category", "Integration")]
public class FieldLengthTests : IAsyncLifetime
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

    private async Task<HttpResponseMessage> CreateAsync(
        string operationName = "probe-operation",
        string createdBy = "user",
        string fileName = "rows.csv")
    {
        using var content = new MultipartFormDataContent
        {
            { new StringContent(operationName), "operationName" },
            { new StringContent(createdBy), "createdBy" },
            { new StringContent("{\"AccountId\":\"acct-1\"}"), "metadata" }
        };
        content.Add(new StringContent("Email Address,DisplayName\nuser@example.com,User\n"), "file", fileName);

        return await _client.PostAsync("/api/bulks", content);
    }

    [Fact]
    public async Task CreateBulk_CreatedByLongerThanColumn_ReturnsBadRequest()
    {
        var response = await CreateAsync(createdBy: new string('u', BulkSharpLimits.CreatedByMaxLength + 1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"{BulkSharpLimits.CreatedByMaxLength} characters", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateBulk_CreatedByAtColumnLength_IsAccepted()
    {
        var response = await CreateAsync(createdBy: new string('u', BulkSharpLimits.CreatedByMaxLength));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task CreateBulk_OperationNameLongerThanColumn_ReturnsBadRequest()
    {
        var response = await CreateAsync(operationName: new string('o', BulkSharpLimits.OperationNameMaxLength + 1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"{BulkSharpLimits.OperationNameMaxLength} characters", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateBulk_FileNameLongerThanColumn_ReturnsBadRequest()
    {
        var response = await CreateAsync(fileName: new string('f', BulkSharpLimits.FileNameMaxLength) + ".csv");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"{BulkSharpLimits.FileNameMaxLength} characters", await response.Content.ReadAsStringAsync());
    }
}
