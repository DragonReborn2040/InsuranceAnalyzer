namespace InsuranceAnalyzer.Infrastructure.Ai;

public interface IOpenAiPolicyTransport
{
    Task<string> CompleteAsync(string instructions, string pageData, string schema,
        CancellationToken cancellationToken);
}
