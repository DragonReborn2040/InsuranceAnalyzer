using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Ai;

internal static class AiUsageValidation
{
    // SQL decimal(28,12), nonnegative. Validate even exception-supplied usage.
    private const decimal MaximumCost = 9999999999999999.999999999999m;

    internal static bool IsValid(AiUsageDiagnostics? value) => value is null ||
        (value.EstimatedMaximumUsd is >= 0 and <= MaximumCost &&
         value.Usage is not { IsValid: false } &&
         (value.ReportedCostUsd is null ||
          value.Usage is not null && value.ReportedCostUsd is >= 0 and <= MaximumCost));

    internal static AiUsageDiagnostics? Sanitize(AiUsageDiagnostics? value)
    {
        if (IsValid(value)) return value;
        return value!.EstimatedMaximumUsd is >= 0 and <= MaximumCost
            ? new(null, value.EstimatedMaximumUsd, null) : null;
    }
}
