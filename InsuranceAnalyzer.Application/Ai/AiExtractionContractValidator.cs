namespace InsuranceAnalyzer.Application.Ai;

public static class AiExtractionContractValidator
{
    public static void ValidateRequest(AiPolicyExtractionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.DocumentId <= 0)
            throw new ArgumentOutOfRangeException(nameof(request), "Document ID must be positive.");
        ArgumentNullException.ThrowIfNull(request.Pages);
        if (request.Pages.Count == 0)
            throw new ArgumentException("At least one extracted page is required.", nameof(request));
        if (request.Pages.Any(p => p is null || p.PageNumber <= 0 || p.Text is null))
            throw new ArgumentException("Pages require a positive number and non-null text.", nameof(request));
        if (request.Pages.Select(p => p.PageNumber).Distinct().Count() != request.Pages.Count)
            throw new ArgumentException("Page numbers must be unique.", nameof(request));
    }

    public static IReadOnlyList<string> ValidateResult(
        AiPolicyExtractionRequest request, AiPolicyExtractionResult result)
    {
        ValidateRequest(request);
        ArgumentNullException.ThrowIfNull(result);
        var errors = new List<string>();
        var validPages = request.Pages.Select(p => p.PageNumber).ToHashSet();
        if (result.DocumentId != request.DocumentId) errors.Add("Document ID mismatch.");
        if (string.IsNullOrWhiteSpace(result.Provider)) errors.Add("Provider must be specified.");
        if (result.Benefits is null || result.SurrenderValues is null ||
            result.Clauses is null || result.Issues is null)
        {
            errors.Add("Finding and issue collections cannot be null.");
            return errors;
        }
        void Check<T>(AiField<T>? field, string name)
        {
            if (field is null) { errors.Add($"{name} cannot be null."); return; }
            if (field.Confidence is < 0m or > 1m) errors.Add($"{name} confidence must be between 0 and 1.");
            if (field.Status == AiValueStatus.Missing && field.Value is not null)
                errors.Add($"{name}: missing fields cannot have a value.");
            if (field.Status == AiValueStatus.Extracted && field.Value is null)
                errors.Add($"{name}: extracted fields require a value.");
            if (field.Status == AiValueStatus.Conflicting && (field.Alternatives?.Count ?? 0) < 2)
                errors.Add($"{name}: conflicting fields require at least two alternatives.");
            CheckSources(field.Sources, name);
        }
        void CheckSources(IReadOnlyList<AiSourceReference>? sources, string name)
        {
            if (sources is null) return;
            foreach (var s in sources)
                if (s is null || !validPages.Contains(s.PageNumber))
                    errors.Add($"{name}: invalid source page reference.");
        }
        Check(result.PolicyNumber, "PolicyNumber");
        Check(result.InsurerName, "InsurerName");
        Check(result.PolicyTermYears, "PolicyTermYears");
        foreach (var benefit in result.Benefits)
        {
            if (benefit is null) { errors.Add("Null benefit."); continue; }
            Check(benefit.Amount, "Benefit.Amount");
            Check(benefit.PolicyYear, "Benefit.PolicyYear");
            Check(benefit.Description, "Benefit.Description");
        }
        foreach (var item in result.SurrenderValues)
        {
            if (item is null) { errors.Add("Null surrender value."); continue; }
            Check(item.PolicyYear, "Surrender.PolicyYear");
            Check(item.Amount, "Surrender.Amount");
            Check(item.Conditions, "Surrender.Conditions");
        }
        foreach (var clause in result.Clauses)
        {
            if (clause is null) { errors.Add("Null clause."); continue; }
            Check(clause.Text, "Clause.Text");
        }
        foreach (var issue in result.Issues)
        {
            if (issue is null) { errors.Add("Null issue."); continue; }
            CheckSources(issue.Sources, "Issue");
        }
        return errors;
    }
}
