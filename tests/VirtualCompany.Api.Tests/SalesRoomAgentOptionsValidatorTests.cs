using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VirtualCompany.Application.Sales;
using VirtualCompany.Infrastructure.Sales;

namespace VirtualCompany.Api.Tests;

public sealed class SalesRoomAgentOptionsValidatorTests
{
    private static readonly DateTime Now = new(2026, 10, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Development_starts_with_expired_evidence_but_agent_admission_remains_blocked()
    {
        var options = Valid();
        options.ProviderRateCheckedUtc = Now.AddDays(-32);
        Assert.True(Validator(Environments.Development).Validate(null, options).Succeeded);
        Assert.True(options.Enabled); // No flag, price, or timestamp is silently rewritten.
        Assert.Equal(Now.AddDays(-32), options.ProviderRateCheckedUtc);
        Assert.Equal("provider_rates_stale", SalesRoomOperationsPolicy.ConfigurationProblem(options, Now));
    }

    [Fact]
    public async Task Expired_development_agent_start_is_rejected_before_provider_or_database_access()
    {
        var options = Valid();
        options.ProviderRateCheckedUtc = Now.AddDays(-32);
        Assert.True(Validator(Environments.Development).Validate(null, options).Succeeded);
        // Unavailable dependencies prove admission stops before any provider or data work.
        var service = new SalesRoomAgentService(null!, null!, null!, null!, null!, null!, null!,
            new Monitor<SalesRoomAgentOptions>(options),
            new Monitor<SalesRoomLifecycleOptions>(new() { Enabled = true }), new Clock(), null!, []);
        var error = await Assert.ThrowsAsync<SalesRoomAgentException>(() => service.StartAsync(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new(Guid.NewGuid(), 1), default));
        Assert.Equal(SalesRoomAgentProblemCodes.Unavailable, error.Code);
        Assert.Equal(503, error.StatusCode);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Testing")]
    public void Other_environments_still_reject_expired_evidence(string environment)
    {
        var options = Valid();
        options.ProviderRateCheckedUtc = Now.AddDays(-32);
        var result = Validator(environment).Validate(null, options);
        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, x => x.Contains("provider_rates_stale") && x.Contains("ProviderRateCheckedUtc"));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public void Current_verified_configuration_is_valid(string environment) =>
        Assert.True(Validator(environment).Validate(null, Valid()).Succeeded);

    [Theory]
    [InlineData("audio")]
    [InlineData("concurrency")]
    [InlineData("cost")]
    [InlineData("dialogue")]
    [InlineData("rate_age")]
    [InlineData("rate_future")]
    [InlineData("rate_ambiguous")]
    public void Development_does_not_bypass_other_invalid_configuration(string kind)
    {
        var options = Valid();
        switch (kind)
        {
            case "audio": options.MaximumInputAudioSeconds = 0; break;
            case "concurrency": options.MaximumActiveAgentsGlobal = 0; break;
            case "cost": options.MaximumSpendPerCallUsd = 0; break;
            case "dialogue": options.ProviderSessionMinutes = 100; break;
            case "rate_age": options.ProviderRateMaximumAgeDays = 0; break;
            case "rate_future": options.ProviderRateCheckedUtc = Now.AddDays(1); break;
            case "rate_ambiguous": options.ProviderRateCheckedUtc = DateTime.SpecifyKind(Now, DateTimeKind.Unspecified); break;
        }
        Assert.True(Validator(Environments.Development).Validate(null, options).Failed);
    }

    private static SalesRoomAgentOptionsValidator Validator(string environment) =>
        new(new EnvironmentStub { EnvironmentName = environment }, new Clock(), NullLogger<SalesRoomAgentOptionsValidator>.Instance);

    private static SalesRoomAgentOptions Valid() => new()
    {
        Enabled = true, MaximumInputTokenCostPerMillionUsd = 10,
        MaximumOutputTokenCostPerMillionUsd = 20, TranscriptionCostPerMinuteUsd = 0.017m,
        MaximumSpendPerCallUsd = 5, MaximumMonthlySpendPerCompanyUsd = 25,
        ProviderRateCheckedUtc = Now, ProviderRateCardReference = "verified-fixture"
    };

    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => new(Now); }
    private sealed class Monitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
    private sealed class EnvironmentStub : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "";
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
