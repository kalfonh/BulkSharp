using System.Net;
using BulkSharp.Gateway.Configuration;
using BulkSharp.Gateway.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;

namespace BulkSharp.Gateway.Tests;

/// <summary>
/// The backend HTTP clients must honour <see cref="BulkSharpGatewayOptions"/> and never resend
/// a request that can change state (R-006).
/// </summary>
[Trait("Category", "Unit")]
public class GatewayResilienceTests
{
    private const string Backend = "svc";
    private const string ClientName = $"BulkSharpGateway_{Backend}";
    private const string PipelineOptionsName = $"{ClientName}-standard";

    /// <summary>Answers each request with the next status in the script, repeating the last.</summary>
    private sealed class ScriptedBackend(params HttpStatusCode[] script) : HttpMessageHandler
    {
        private int _calls;

        public int Calls => _calls;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref _calls);
            var status = script[Math.Min(call, script.Length) - 1];
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    private static ServiceProvider BuildGateway(
        ScriptedBackend? backend = null, Action<BulkSharpGatewayOptions>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddBulkSharpGateway(gw =>
        {
            gw.AddBackend(Backend, "http://svc.test");
            if (configure is not null)
                gw.ConfigureResilience(configure);
        });

        if (backend is not null)
            services.AddHttpClient(ClientName).ConfigurePrimaryHttpMessageHandler(() => backend);

        // Registered after the gateway's own configuration, so it only removes the backoff
        // between retries to keep the tests fast.
        services.Configure<HttpStandardResilienceOptions>(PipelineOptionsName, o => o.Retry.Delay = TimeSpan.Zero);

        return services.BuildServiceProvider();
    }

    private static HttpClient CreateClient(ServiceProvider sp)
        => sp.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);

    /// <summary>R9: one POST /api/bulks through the gateway reached the backend three times.</summary>
    [Fact]
    public async Task PostBulk_WhenBackendFailsTransiently_IsSentExactlyOnce()
    {
        var backend = new ScriptedBackend(
            HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        using var sp = BuildGateway(backend);
        var client = sp.GetRequiredService<IBackendClientFactory>().GetClient(Backend);

        using var response = await client.PostBulkAsync(new StringContent("Name\nAda"), "text/csv");

        backend.Calls.Should().Be(1);
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    /// <summary>
    /// Aspire service defaults add a standard resilience handler to every HttpClient. That
    /// handler must not resend a create on the gateway's behalf.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostBulk_WithAspireStyleClientDefaults_IsSentExactlyOnce(bool defaultsFirst)
    {
        var backend = new ScriptedBackend(HttpStatusCode.ServiceUnavailable);
        var services = new ServiceCollection();
        if (defaultsFirst)
            services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        services.AddBulkSharpGateway(gw => gw.AddBackend(Backend, "http://svc.test"));
        if (!defaultsFirst)
            services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        services.AddHttpClient(ClientName).ConfigurePrimaryHttpMessageHandler(() => backend);
        services.Configure<HttpStandardResilienceOptions>(PipelineOptionsName, o => o.Retry.Delay = TimeSpan.Zero);
        using var sp = services.BuildServiceProvider();
        var client = sp.GetRequiredService<IBackendClientFactory>().GetClient(Backend);

        using var response = await client.PostBulkAsync(new StringContent("Name\nAda"), "text/csv");

        backend.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Get_WithAspireStyleClientDefaults_UsesGatewayRetryCount()
    {
        var backend = new ScriptedBackend(HttpStatusCode.ServiceUnavailable);
        var services = new ServiceCollection();
        services.ConfigureHttpClientDefaults(http => http.AddStandardResilienceHandler());
        services.AddBulkSharpGateway(gw => gw
            .AddBackend(Backend, "http://svc.test")
            .ConfigureResilience(o => o.HttpRetryCount = 1));
        services.AddHttpClient(ClientName).ConfigurePrimaryHttpMessageHandler(() => backend);
        services.Configure<HttpStandardResilienceOptions>(PipelineOptionsName, o => o.Retry.Delay = TimeSpan.Zero);
        using var sp = services.BuildServiceProvider();

        using var response = await CreateClient(sp).GetAsync("api/bulks");

        backend.Calls.Should().Be(2);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task UnsafeMethods_AreNeverRetried(string method)
    {
        var backend = new ScriptedBackend(HttpStatusCode.ServiceUnavailable);
        using var sp = BuildGateway(backend, o => o.HttpRetryCount = 5);

        using var response = await CreateClient(sp).SendAsync(new HttpRequestMessage(new HttpMethod(method), "api/bulks"));

        backend.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Get_WithDefaultOptions_IsRetriedTwice()
    {
        var backend = new ScriptedBackend(HttpStatusCode.ServiceUnavailable);
        using var sp = BuildGateway(backend);

        using var response = await CreateClient(sp).GetAsync("api/bulks");

        backend.Calls.Should().Be(1 + new BulkSharpGatewayOptions().HttpRetryCount);
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Get_AfterTransientFailure_Succeeds()
    {
        var backend = new ScriptedBackend(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        using var sp = BuildGateway(backend);

        using var response = await CreateClient(sp).GetAsync("api/bulks");

        backend.Calls.Should().Be(2);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(4, 5)]
    public async Task Get_IsRetried_HttpRetryCountTimes(int retryCount, int expectedCalls)
    {
        var backend = new ScriptedBackend(HttpStatusCode.ServiceUnavailable);
        using var sp = BuildGateway(backend, o => o.HttpRetryCount = retryCount);

        using var response = await CreateClient(sp).GetAsync("api/bulks");

        backend.Calls.Should().Be(expectedCalls);
    }

    [Fact]
    public async Task CircuitBreaker_OpensAfterFailureThreshold()
    {
        var backend = new ScriptedBackend(HttpStatusCode.ServiceUnavailable);
        using var sp = BuildGateway(backend, o =>
        {
            o.HttpRetryCount = 0;
            o.CircuitBreakerFailureThreshold = 3;
        });
        var client = CreateClient(sp);

        for (var i = 0; i < 3; i++)
            (await client.GetAsync("api/bulks")).Dispose();

        var act = () => client.GetAsync("api/bulks");

        await act.Should().ThrowAsync<BrokenCircuitException>();
        backend.Calls.Should().Be(3);
    }

    [Fact]
    public void PipelineOptions_AreBuiltFromGatewayOptions()
    {
        using var sp = BuildGateway(configure: o =>
        {
            o.HttpTimeout = TimeSpan.FromSeconds(45);
            o.HttpRetryCount = 4;
            o.CircuitBreakerFailureThreshold = 7;
            o.CircuitBreakerBreakDuration = TimeSpan.FromSeconds(20);
        });

        var resilience = sp.GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>().Get(PipelineOptionsName);

        resilience.Retry.MaxRetryAttempts.Should().Be(4);
        resilience.TotalRequestTimeout.Timeout.Should().Be(TimeSpan.FromSeconds(45));
        resilience.AttemptTimeout.Timeout.Should().Be(TimeSpan.FromSeconds(45));
        resilience.CircuitBreaker.MinimumThroughput.Should().Be(7);
        resilience.CircuitBreaker.FailureRatio.Should().Be(1.0);
        resilience.CircuitBreaker.BreakDuration.Should().Be(TimeSpan.FromSeconds(20));
        resilience.CircuitBreaker.SamplingDuration.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(90));
    }

    /// <summary>The library's default 10-second attempt timeout no longer caps slow uploads.</summary>
    [Fact]
    public void AttemptTimeout_FollowsHttpTimeout_NotTheLibraryDefault()
    {
        using var sp = BuildGateway();

        var resilience = sp.GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>().Get(PipelineOptionsName);

        resilience.AttemptTimeout.Timeout.Should().Be(new BulkSharpGatewayOptions().HttpTimeout);
    }

    public static TheoryData<Action<BulkSharpGatewayOptions>, string> InvalidOptions => new()
    {
        { o => o.HttpRetryCount = -1, nameof(BulkSharpGatewayOptions.HttpRetryCount) },
        { o => o.HttpTimeout = TimeSpan.Zero, nameof(BulkSharpGatewayOptions.HttpTimeout) },
        { o => o.HttpTimeout = Timeout.InfiniteTimeSpan, nameof(BulkSharpGatewayOptions.HttpTimeout) },
        { o => o.HttpTimeout = TimeSpan.FromDays(1), nameof(BulkSharpGatewayOptions.HttpTimeout) },
        { o => o.CircuitBreakerFailureThreshold = 1, nameof(BulkSharpGatewayOptions.CircuitBreakerFailureThreshold) },
        { o => o.CircuitBreakerBreakDuration = TimeSpan.FromMilliseconds(100), nameof(BulkSharpGatewayOptions.CircuitBreakerBreakDuration) },
        { o => o.CircuitBreakerBreakDuration = TimeSpan.FromDays(2), nameof(BulkSharpGatewayOptions.CircuitBreakerBreakDuration) },
    };

    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void AddBulkSharpGateway_WithOutOfRangeOption_ThrowsAtStartup(
        Action<BulkSharpGatewayOptions> configure, string parameter)
    {
        var act = () => new ServiceCollection().AddBulkSharpGateway(gw => gw
            .AddBackend(Backend, "http://svc.test")
            .ConfigureResilience(configure));

        act.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be(parameter);
    }

    [Theory]
    [InlineData("GET", true)]
    [InlineData("HEAD", true)]
    [InlineData("OPTIONS", true)]
    [InlineData("TRACE", true)]
    [InlineData("POST", false)]
    [InlineData("PUT", false)]
    [InlineData("PATCH", false)]
    [InlineData("DELETE", false)]
    public void IsSafeMethod_MatchesRfc9110(string method, bool expected)
        => GatewayResilience.IsSafeMethod(new HttpMethod(method)).Should().Be(expected);
}
