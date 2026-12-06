using System.ClientModel;
using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Infrastructure.Ai;

namespace InsuranceAnalyzer.Tests.Ai;

public sealed class OpenAiResilienceTests
{
    private static OpenAiOptions Authorized(Action<OpenAiOptions>? configure = null)
    {
        var options = TestAiOptions.Authorized();
        configure?.Invoke(options);
        return options;
    }

    private static AiPolicyExtractionRequest Request() =>
        new(1, [new(1, "Policy ABC", "Good", "PdfPig")], true);

    private sealed class Transport(Func<CancellationToken, Task<string>> complete) : IOpenAiPolicyTransport
    {
        public int Calls { get; private set; }
        public async Task<OpenAiTransportResult> CompleteAsync(string instructions, string pageData, string schema,
            CancellationToken cancellationToken)
        {
            Calls++;
            return new(await complete(cancellationToken));
        }
    }

    private sealed class ServiceError : ClientResultException
    {
        public ServiceError(int status) : base("private policy text / secret key")
        {
            Status = status;
        }
    }

    [Theory]
    [InlineData(401, AiFailureKind.Authentication)]
    [InlineData(403, AiFailureKind.Authentication)]
    [InlineData(429, AiFailureKind.RateLimited)]
    [InlineData(408, AiFailureKind.Timeout)]
    [InlineData(503, AiFailureKind.ServiceUnavailable)]
    [InlineData(400, AiFailureKind.RequestRejected)]
    [InlineData(0, AiFailureKind.Network)]
    public async Task ServiceErrorsAreCategorizedAndSanitized(int status, AiFailureKind kind)
    {
        var transport = new Transport(_ => throw new ServiceError(status));
        var ex = await Assert.ThrowsAsync<AiExtractionException>(() =>
            new OpenAiPolicyExtractionProvider(transport, Authorized()).ExtractAsync(Request()));
        Assert.Equal(kind, ex.Kind);
        Assert.Equal(status == 0 ? (int?)null : status, ex.HttpStatus);
        Assert.Null(ex.InnerException);
        Assert.DoesNotContain("private", ex.ToString());
        Assert.DoesNotContain("secret", ex.ToString());
        Assert.Equal(1, transport.Calls); // SDK alone owns retries.
    }

    [Fact]
    public async Task PageLimitPreventsTransportCall()
    {
        var transport = new Transport(_ => Task.FromResult("{}"));
        var request = Request() with { Pages = [new(1, "one", "Good", "PdfPig"), new(2, "two", "Good", "PdfPig")] };
        var ex = await Assert.ThrowsAsync<AiExtractionException>(() =>
            new OpenAiPolicyExtractionProvider(transport, Authorized(o => o.MaxPages = 1)).ExtractAsync(request));
        Assert.Equal(AiFailureKind.RequestLimit, ex.Kind);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task SerializedByteLimitPreventsTransportCall()
    {
        var transport = new Transport(_ => Task.FromResult("{}"));
        var ex = await Assert.ThrowsAsync<AiExtractionException>(() =>
            new OpenAiPolicyExtractionProvider(transport, Authorized(o => o.MaxPageDataBytes = 20)).ExtractAsync(Request()));
        Assert.Equal(AiFailureKind.RequestLimit, ex.Kind);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task OversizedResponseIsRejected()
    {
        var transport = new Transport(_ => Task.FromResult(new string('x', 101)));
        var ex = await Assert.ThrowsAsync<AiExtractionException>(() =>
            new OpenAiPolicyExtractionProvider(transport, Authorized(o => o.MaxResponseBytes = 100)).ExtractAsync(Request()));
        Assert.Equal(AiFailureKind.InvalidResponse, ex.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{bad json")]
    public async Task MalformedResponseIsRejected(string response)
    {
        var transport = new Transport(_ => Task.FromResult(response));
        var ex = await Assert.ThrowsAsync<AiExtractionException>(() =>
            new OpenAiPolicyExtractionProvider(transport, Authorized()).ExtractAsync(Request()));
        Assert.Equal(AiFailureKind.InvalidResponse, ex.Kind);
        Assert.Null(ex.InnerException);
    }

    [Fact]
    public async Task DeadlineCancelsTransport()
    {
        var transport = new Transport(async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return "{}";
        });
        var ex = await Assert.ThrowsAsync<AiExtractionException>(() =>
            new OpenAiPolicyExtractionProvider(transport, Authorized(o => o.TimeoutSeconds = 1)).ExtractAsync(Request()));
        Assert.Equal(AiFailureKind.Timeout, ex.Kind);
    }

    [Fact]
    public async Task CallerCancellationIsNotTimeout()
    {
        using var cts = new CancellationTokenSource();
        var transport = new Transport(token =>
        {
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult("{}");
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new OpenAiPolicyExtractionProvider(transport, Authorized()).ExtractAsync(Request(), cts.Token));
    }

    [Theory]
    [InlineData(AiFailureKind.Refused)]
    [InlineData(AiFailureKind.Truncated)]
    public async Task TerminalResponseFailureIsNotRetried(AiFailureKind kind)
    {
        var transport = new Transport(_ => throw new AiExtractionException(kind));
        var ex = await Assert.ThrowsAsync<AiExtractionException>(() =>
            new OpenAiPolicyExtractionProvider(transport, Authorized()).ExtractAsync(Request()));
        Assert.Equal(kind, ex.Kind);
        Assert.Equal(1, transport.Calls);
    }

    [Fact]
    public void InvalidLimitsAreDetected()
    {
        Assert.False(new OpenAiOptions { MaxRetries = 4 }.HasValidLimits());
        Assert.False(new OpenAiOptions { TimeoutSeconds = 0 }.HasValidLimits());
        Assert.True(new OpenAiOptions().HasValidLimits());
    }
}
