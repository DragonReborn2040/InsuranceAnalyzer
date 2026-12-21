using System.Text.Json;
using System.Text.Json.Serialization;
using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Infrastructure.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace InsuranceAnalyzer.Tests.Ai;

public sealed class AiExtractionOrchestratorTests
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private static AiField<T> Missing<T>() => new(default, AiValueStatus.Missing, Sources: [], Alternatives: []);
    private static PolicyExtractionPayload Payload(AiExtractionStatus status = AiExtractionStatus.Completed) =>
        new(status, Missing<string>(),
            status == AiExtractionStatus.Completed
                ? new("Synthetic Insurer", AiValueStatus.Extracted, Sources: [new(1, "Synthetic Insurer")], Alternatives: [])
                : Missing<string>(),
            Missing<int?>(), [], [], [], [], Missing<string>(), Missing<DateOnly?>(), Missing<DateOnly?>(),
            Missing<decimal?>(), Missing<string>(), Missing<int?>(), Missing<decimal?>(), Missing<string>());

    private static AiInputPreparationResult Input(string text = "Synthetic Insurer", string quality = "Good",
        string sourceFingerprint = "source-v1") => new(
        quality == "Good" ? AiInputEligibility.Ready : AiInputEligibility.ReadyWithReview,
        new(7, [new(1, text, quality, "PdfPig")], SourceFingerprint: sourceFingerprint), 1);

    private sealed class Reader : IAiInputPreparationService
    {
        public AiInputPreparationResult Current { get; set; } = Input();
        public int Reads { get; private set; }
        public Task<AiInputPreparationResult> PrepareAsync(int documentId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads++;
            return Task.FromResult(Current);
        }
    }

    private sealed class Monitor(AiExtractionOptions settings) : IOptionsMonitor<AiExtractionOptions>
    {
        public AiExtractionOptions CurrentValue { get; set; } = settings;
        public AiExtractionOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<AiExtractionOptions, string?> listener) => null;
    }

    private sealed class Transport : IOpenAiPolicyTransport
    {
        public int Calls { get; private set; }
        public string? Data { get; private set; }
        public string? Instructions { get; private set; }
        public string? Schema { get; private set; }
        public Func<CancellationToken, Task<OpenAiTransportResult>> Respond { get; set; } =
            _ => Task.FromResult(new OpenAiTransportResult(JsonSerializer.Serialize(Payload(), Json), new(100, 20, 40, 120)));
        public Task<OpenAiTransportResult> CompleteAsync(string instructions, string pageData, string schema,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            Data = pageData;
            Instructions = instructions;
            Schema = schema;
            return Respond(cancellationToken);
        }
    }

    private sealed class Factory(Transport transport) : IAiExecutionProviderFactory
    {
        public int Calls { get; private set; }
        public IAiPolicyExtractionProvider? Override { get; set; }
        public IAiPolicyExtractionProvider Create(AiExtractionOptions settings)
        {
            Calls++;
            return Override ?? (settings.Provider == "Mock"
                ? new MockAiPolicyExtractionProvider()
                : new OpenAiPolicyExtractionProvider(transport, settings.OpenAI));
        }
    }

    private sealed class Fixture
    {
        public Reader Reader { get; } = new();
        public Monitor Options { get; } = new(new()
        {
            Enabled = true, Provider = "OpenAI", OpenAI = TestAiOptions.Authorized()
        });
        public Transport Transport { get; } = new();
        public Factory Factory { get; }
        public AiExecutionGate Gate { get; } = new();
        public Fixture()
        {
            Factory = new(Transport);
            Options.CurrentValue.OpenAI.Model = "synthetic-model";
            Options.CurrentValue.OpenAI.ApiKey = "synthetic-key";
        }
        public AiExtractionOrchestrator Orchestrator() => new(Reader, Options, Factory, Gate);
        public async Task<AiExtractionAuthorization> Approve()
        {
            var preparation = await Orchestrator().PrepareAsync(7);
            Assert.Equal(AiOrchestrationOutcome.Ready, preparation.Outcome);
            Assert.NotNull(preparation.Preview);
            Assert.Equal(0, Transport.Calls);
            return new(preparation.Preview!.Fingerprint);
        }
    }

    [Fact]
    public async Task DisabledDoesNotReadDocumentOrCreateProvider()
    {
        var f = new Fixture();
        f.Options.CurrentValue.Enabled = false;
        Assert.Equal(AiOrchestrationOutcome.Disabled, (await f.Orchestrator().PrepareAsync(7)).Outcome);
        Assert.Equal(AiOrchestrationOutcome.Disabled, (await f.Orchestrator().ExecuteAsync(7)).Outcome);
        Assert.Equal(0, f.Reader.Reads);
        Assert.Equal(0, f.Factory.Calls);
    }

    [Fact]
    public async Task ExternalTransmissionDisabledEvenWithApproval()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        f.Options.CurrentValue.OpenAI.AllowExternalAi = false;
        Assert.Equal(AiOrchestrationOutcome.Disabled, (await f.Orchestrator().ExecuteAsync(7, approval)).Outcome);
        Assert.Equal(0, f.Factory.Calls);
    }

    [Theory]
    [InlineData(AiInputEligibility.DocumentNotFound)]
    [InlineData(AiInputEligibility.ProcessingIncomplete)]
    [InlineData(AiInputEligibility.InvalidPageRecords)]
    [InlineData(AiInputEligibility.NoUsableText)]
    [InlineData(AiInputEligibility.PrivacyPreparationFailed)]
    public async Task IneligibleNeverInvokesProvider(AiInputEligibility eligibility)
    {
        var f = new Fixture();
        f.Reader.Current = new(eligibility);
        Assert.Equal(AiOrchestrationOutcome.NotEligible, (await f.Orchestrator().PrepareAsync(7)).Outcome);
        Assert.Equal(AiOrchestrationOutcome.NotEligible, (await f.Orchestrator().ExecuteAsync(7)).Outcome);
        Assert.Equal(0, f.Factory.Calls);
    }

    [Fact]
    public async Task MissingConsentDoesNotInvokeProvider()
    {
        var f = new Fixture();
        Assert.Equal(AiOrchestrationOutcome.AuthorizationRequired, (await f.Orchestrator().ExecuteAsync(7)).Outcome);
        Assert.Equal(0, f.Factory.Calls);
        Assert.Equal(0, f.Transport.Calls);
    }

    [Fact]
    public async Task BooleanAloneCannotInvokeLowLevelProvider()
    {
        var f = new Fixture();
        var request = Input().Request! with { ExternalAiAuthorized = true };
        var provider = new OpenAiPolicyExtractionProvider(f.Transport, f.Options.CurrentValue.OpenAI);
        var ex = await Assert.ThrowsAsync<AiExtractionException>(() => provider.ExtractAsync(request));
        Assert.Equal(AiFailureKind.AuthorizationRequired, ex.Kind);
        Assert.Equal(0, f.Transport.Calls);
    }

    [Fact]
    public async Task DeterministicPreviewMatchesActualTransportInput()
    {
        var f = new Fixture();
        var orchestrator = f.Orchestrator();
        var a = (await orchestrator.PrepareAsync(7)).Preview!;
        var b = (await orchestrator.PrepareAsync(7)).Preview!;
        Assert.Equal(a.Fingerprint, b.Fingerprint);
        Assert.Equal(0, f.Transport.Calls);
        var result = await orchestrator.ExecuteAsync(7, new(a.Fingerprint));
        Assert.Equal(AiOrchestrationOutcome.Succeeded, result.Outcome);
        Assert.Equal("Synthetic Insurer", result.Result!.InsurerName.Value);
        Assert.Equal(a.PageData, f.Transport.Data);
        Assert.Equal(a.Schema, f.Transport.Schema);
        Assert.Equal(a.Instructions, f.Transport.Instructions);
        Assert.Equal(120, result.Usage!.Usage!.TotalTokens);
        Assert.Equal(3, f.Reader.Reads);
        Assert.Equal(1, f.Transport.Calls);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("source")]
    [InlineData("quality")]
    [InlineData("model")]
    [InlineData("key")]
    [InlineData("budget")]
    [InlineData("pricing")]
    [InlineData("limit")]
    [InlineData("timeout")]
    [InlineData("retries")]
    [InlineData("provider")]
    [InlineData("deleted")]
    public async Task ChangedInputOrSettingsRejectApproval(string change)
    {
        var f = new Fixture();
        var approval = await f.Approve();
        var options = f.Options.CurrentValue.OpenAI;
        switch (change)
        {
            case "text": f.Reader.Current = Input("Different content"); break;
            case "source": f.Reader.Current = Input(sourceFingerprint: "source-v2"); break;
            case "quality": f.Reader.Current = Input(quality: "NeedsReview"); break;
            case "model": options.Model = "changed"; break;
            case "key": options.ApiKey = "changed"; break;
            case "budget": options.MaxRequestCostUsd = 0.01m; break;
            case "pricing": options.Pricing.OutputUsdPerMillion = 3; break;
            case "limit": options.MaxPageDataBytes = 1; break;
            case "timeout": options.TimeoutSeconds++; break;
            case "retries": options.MaxRetries--; break;
            case "provider": f.Options.CurrentValue.Provider = "Mock"; break;
            case "deleted": f.Reader.Current = new(AiInputEligibility.DocumentNotFound); break;
        }
        Assert.Equal(AiOrchestrationOutcome.StalePreparation, (await f.Orchestrator().ExecuteAsync(7, approval)).Outcome);
        Assert.Equal(0, f.Factory.Calls);
    }

    [Fact]
    public async Task ModifiedRequestCannotBypassProviderFingerprint()
    {
        var f = new Fixture();
        var approval = await f.Approve();
        var request = Input("altered").Request! with
        {
            ExternalAiAuthorized = true, AuthorizedFingerprint = approval.Fingerprint
        };
        var provider = new OpenAiPolicyExtractionProvider(f.Transport, f.Options.CurrentValue.OpenAI);
        Assert.Equal(AiFailureKind.StalePreparation,
            (await Assert.ThrowsAsync<AiExtractionException>(() => provider.ExtractAsync(request))).Kind);
        Assert.Equal(0, f.Transport.Calls);
    }

    [Theory]
    [InlineData("Good")]
    [InlineData("NeedsReview")]
    public async Task MockIsExplicitlyNotARealFinding(string quality)
    {
        var f = new Fixture();
        f.Options.CurrentValue.Provider = "Mock";
        f.Reader.Current = Input(quality: quality);
        var result = await f.Orchestrator().ExecuteAsync(7);
        Assert.Equal(AiOrchestrationOutcome.MockCompleted, result.Outcome);
        Assert.Equal(AiExtractionStatus.NoFindings, result.Result!.Status);
        Assert.Equal("MOCK_ONLY", Assert.Single(result.Result.Issues).Code);
        Assert.Null(result.Usage);
        Assert.Equal(0, f.Transport.Calls);
    }

    [Theory]
    [InlineData(AiExtractionStatus.NoFindings, "Good", AiOrchestrationOutcome.NoFindings)]
    [InlineData(AiExtractionStatus.NoFindings, "NeedsReview", AiOrchestrationOutcome.RequiresReview)]
    [InlineData(AiExtractionStatus.Completed, "NeedsReview", AiOrchestrationOutcome.RequiresReview)]
    [InlineData(AiExtractionStatus.NeedsReview, "Good", AiOrchestrationOutcome.RequiresReview)]
    [InlineData(AiExtractionStatus.Failed, "Good", AiOrchestrationOutcome.Failed)]
    public async Task MapsProviderOutcomes(AiExtractionStatus status, string quality, AiOrchestrationOutcome expected)
    {
        var f = new Fixture();
        f.Reader.Current = Input(quality: quality);
        f.Transport.Respond = _ => Task.FromResult(new OpenAiTransportResult(JsonSerializer.Serialize(Payload(status), Json)));
        var output = await f.Orchestrator().ExecuteAsync(7, await f.Approve());
        Assert.Equal(expected, output.Outcome);
        Assert.Null(output.Usage!.Usage);
        Assert.Null(output.Usage.ReportedCostUsd);
        if (expected == AiOrchestrationOutcome.Failed) Assert.Null(output.Result);
    }

    [Theory]
    [InlineData(AiFailureKind.Refused)]
    [InlineData(AiFailureKind.Truncated)]
    [InlineData(AiFailureKind.InvalidResponse)]
    public async Task TerminalFailurePreservesUsage(AiFailureKind failure)
    {
        var f = new Fixture();
        f.Transport.Respond = _ => Task.FromResult(new OpenAiTransportResult("", new(100, 20, 40, 120), failure));
        var output = await f.Orchestrator().ExecuteAsync(7, await f.Approve());
        Assert.Equal(AiOrchestrationOutcome.Failed, output.Outcome);
        Assert.Equal(failure, output.Failure);
        Assert.Null(output.Result);
        Assert.Equal(120, output.Usage!.Usage!.TotalTokens);
        Assert.Equal(0.00012m, output.Usage.ReportedCostUsd);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidJsonOrEvidencePreservesUsage(bool invalidEvidence)
    {
        var f = new Fixture();
        var payload = Payload() with { InsurerName = new("Fabricated", AiValueStatus.Extracted, Sources: [new(1, "Fabricated")], Alternatives: []) };
        f.Transport.Respond = _ => Task.FromResult(new OpenAiTransportResult(
            invalidEvidence ? JsonSerializer.Serialize(payload, Json) : "{bad", new(100, 20, null, 120)));
        var output = await f.Orchestrator().ExecuteAsync(7, await f.Approve());
        Assert.Equal(AiOrchestrationOutcome.Failed, output.Outcome);
        Assert.Equal(invalidEvidence ? AiFailureKind.ContractViolation : AiFailureKind.InvalidResponse, output.Failure);
        Assert.NotNull(output.Usage!.ReportedCostUsd);
        Assert.Null(output.Result);
    }

    [Fact]
    public async Task NetworkErrorDoesNotInventDiagnostics()
    {
        var f = new Fixture();
        f.Transport.Respond = _ => throw new HttpRequestException("private data / key");
        var result = await f.Orchestrator().ExecuteAsync(7, await f.Approve());
        Assert.Equal(AiFailureKind.Network, result.Failure);
        Assert.Null(result.Usage);
        Assert.Null(result.Result);
        Assert.DoesNotContain("private data", result.ToString());
    }

    [Theory]
    [InlineData("success")]
    [InlineData("failure")]
    [InlineData("cancel")]
    public async Task GatePreventsConcurrentExecutionAndReleasesOnEveryExit(string exit)
    {
        var f = new Fixture();
        var approval = await f.Approve();
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Transport.Respond = async token =>
        {
            started.SetResult();
            await release.Task.WaitAsync(token);
            if (exit == "failure") throw new HttpRequestException();
            return new(JsonSerializer.Serialize(Payload(), Json));
        };
        var first = f.Orchestrator().ExecuteAsync(7, approval, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AiOrchestrationOutcome.AlreadyInProgress, (await f.Orchestrator().ExecuteAsync(7, approval)).Outcome);
        Assert.Equal(1, f.Transport.Calls);
        if (exit == "cancel")
        {
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        }
        else
        {
            release.SetResult();
            Assert.Equal(exit == "failure" ? AiOrchestrationOutcome.Failed : AiOrchestrationOutcome.Succeeded,
                (await first).Outcome);
        }
        f.Transport.Respond = _ => Task.FromResult(new OpenAiTransportResult(JsonSerializer.Serialize(Payload(), Json)));
        Assert.Equal(AiOrchestrationOutcome.Succeeded, (await f.Orchestrator().ExecuteAsync(7, approval)).Outcome);
    }

    private sealed class InvalidProvider : IAiPolicyExtractionProvider
    {
        public Task<AiPolicyExtractionResult> ExtractAsync(AiPolicyExtractionRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiPolicyExtractionResult(request.DocumentId, "OpenAI",
                AiExtractionStatus.Completed, Missing<string>(),
                new("Fabricated", AiValueStatus.Extracted, Sources: [new(1, "not on page")]),
                Missing<int?>(), [], [], [], [], Usage: new(new(100, 20, null, 120), 1m, 0.001m)));
    }

    [Fact]
    public async Task IndependentValidationRejectsInvalidProviderResultAndRetainsDiagnostics()
    {
        var f = new Fixture();
        f.Factory.Override = new InvalidProvider();
        var output = await f.Orchestrator().ExecuteAsync(7, await f.Approve());
        Assert.Equal(AiOrchestrationOutcome.Failed, output.Outcome);
        Assert.Equal(AiFailureKind.ContractViolation, output.Failure);
        Assert.Null(output.Result);
        Assert.Equal(120, output.Usage!.Usage!.TotalTokens);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PromptAndSchemaAreBoundToFingerprint(bool changePrompt)
    {
        var f = new Fixture();
        var preview = (await f.Orchestrator().PrepareAsync(7)).Preview!;
        var request = f.Reader.Current.Request!;
        string Digest(string instructions, string schema) => Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(new
                {
                    version = 1, request.DocumentId, request.SourceFingerprint,
                    instructions, data = preview.PageData, schema, schemaName = preview.SchemaName,
                    storedOutput = false, strictSchema = true
                }))));
        var config = OpenAiPayloadPreparation.ConfigurationFingerprint(f.Options.CurrentValue.OpenAI);
        Assert.Equal(preview.Fingerprint, config + "." + Digest(preview.Instructions, preview.Schema));
        var altered = config + "." + Digest(
            changePrompt ? preview.Instructions + " changed" : preview.Instructions,
            changePrompt ? preview.Schema : preview.Schema + " ");
        Assert.Equal(AiOrchestrationOutcome.StalePreparation,
            (await f.Orchestrator().ExecuteAsync(7, new(altered))).Outcome);
        Assert.Equal(0, f.Factory.Calls);
    }

    [Fact]
    public async Task ActualDiScopesCompeteForSameDocument()
    {
        var f = new Fixture();
        var services = new ServiceCollection().AddPolicyAiExtraction(new ConfigurationBuilder().Build());
        services.AddSingleton<IAiInputPreparationService>(f.Reader);
        services.AddSingleton<IOptionsMonitor<AiExtractionOptions>>(f.Options);
        services.AddSingleton<IAiExecutionProviderFactory>(f.Factory);
        using var serviceProvider = services.BuildServiceProvider();
        using var firstScope = serviceProvider.CreateScope();
        using var secondScope = serviceProvider.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<IAiExtractionOrchestrator>();
        var second = secondScope.ServiceProvider.GetRequiredService<IAiExtractionOrchestrator>();
        var approval = new AiExtractionAuthorization((await first.PrepareAsync(7)).Preview!.Fingerprint);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Transport.Respond = async token =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(token);
            return new(JsonSerializer.Serialize(Payload(), Json));
        };
        var run = first.ExecuteAsync(7, approval);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(AiOrchestrationOutcome.AlreadyInProgress, (await second.ExecuteAsync(7, approval)).Outcome);
            Assert.Equal(1, f.Transport.Calls);
        }
        finally { release.TrySetResult(); }
        Assert.Equal(AiOrchestrationOutcome.Succeeded, (await run).Outcome);
    }

    [Fact]
    public void DiRegistersScopedOrchestrationAndSharedGate()
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection().AddPolicyAiExtraction(config);
        services.AddSingleton<IAiInputPreparationService>(new Reader());
        using var provider = services.BuildServiceProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        Assert.NotSame(first.ServiceProvider.GetRequiredService<IAiExtractionOrchestrator>(),
            second.ServiceProvider.GetRequiredService<IAiExtractionOrchestrator>());
        Assert.Same(first.ServiceProvider.GetRequiredService<AiExecutionGate>(),
            second.ServiceProvider.GetRequiredService<AiExecutionGate>());
    }
}
