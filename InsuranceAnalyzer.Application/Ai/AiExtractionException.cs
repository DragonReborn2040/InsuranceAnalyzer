namespace InsuranceAnalyzer.Application.Ai;

// Only fixed messages and safe numeric status codes cross the provider boundary.
public enum AiFailureKind
{
    AuthorizationRequired, BudgetExceeded, RequestLimit, Timeout, Authentication, RateLimited, ServiceUnavailable,
    Network, RequestRejected, Refused, Truncated, InvalidResponse, ContractViolation, StalePreparation, ProviderReportedFailure, Unexpected
}

public sealed class AiExtractionException(AiFailureKind kind, int? httpStatus = null, AiUsageDiagnostics? usage = null)
    : InvalidOperationException(MessageFor(kind))
{
    public AiFailureKind Kind { get; } = kind;
    public int? HttpStatus { get; } = httpStatus;
    public AiUsageDiagnostics? Usage { get; } = usage;

    private static string MessageFor(AiFailureKind kind) => kind switch
    {
        AiFailureKind.AuthorizationRequired => "External AI authorization is required.",
        AiFailureKind.BudgetExceeded => "AI request exceeds the configured estimated cost budget.",
        AiFailureKind.RequestLimit => "AI extraction request exceeds configured limits.",
        AiFailureKind.Timeout => "AI extraction timed out.",
        AiFailureKind.Authentication => "AI service authentication or authorization failed.",
        AiFailureKind.RateLimited => "AI service rate or quota limit reached.",
        AiFailureKind.ServiceUnavailable => "AI service temporarily unavailable.",
        AiFailureKind.Network => "AI service communication failed.",
        AiFailureKind.RequestRejected => "AI service rejected the request.",
        AiFailureKind.Refused => "AI service refused the extraction.",
        AiFailureKind.Truncated => "AI extraction response was truncated.",
        AiFailureKind.InvalidResponse => "AI extraction response was invalid.",
        AiFailureKind.ContractViolation => "AI extraction contract validation failed.",
        AiFailureKind.StalePreparation => "AI authorization no longer matches the prepared payload.",
        _ => "AI extraction failed."
    };
}
