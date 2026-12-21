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
        if (request.Pages.Any(p => p.QualityStatus is not ("Good" or "NeedsReview" or "Missing" or "NotEvaluated")))
            throw new ArgumentException("Unknown page quality status.", nameof(request));
        if (request.Pages.Select(p => p.PageNumber).Distinct().Count() != request.Pages.Count)
            throw new ArgumentException("Page numbers must be unique.", nameof(request));
    }

    public static IReadOnlyList<string> ValidateResult(
        AiPolicyExtractionRequest request, AiPolicyExtractionResult result)
    {
        return ValidateCore(request, result, out _);
    }

    // Review status is determined locally; it is not a guarantee of semantic accuracy.
    public static AiPolicyExtractionResult ValidateAndNormalize(
        AiPolicyExtractionRequest request, AiPolicyExtractionResult result)
    {
        var errors = ValidateCore(request, result, out var review);
        if (errors.Count != 0)
            throw new InvalidOperationException("AI extraction contract validation failed.");
        return review && result.Status != AiExtractionStatus.Failed
            ? result with { Status = AiExtractionStatus.NeedsReview }
            : result;
    }

    private static IReadOnlyList<string> ValidateCore(
        AiPolicyExtractionRequest request, AiPolicyExtractionResult result, out bool requiresReview)
    {
        ValidateRequest(request);
        ArgumentNullException.ThrowIfNull(result);
        var review = request.Pages.Any(p => p.QualityStatus != "Good" || string.IsNullOrWhiteSpace(p.Text));
        requiresReview = review;
        var hasFinding = false;
        var errors = new List<string>();
        var validPages = request.Pages.ToDictionary(p => p.PageNumber);
        if (!Enum.IsDefined(result.Status)) errors.Add("Invalid extraction status.");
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
            if (field.Status is AiValueStatus.Ambiguous or AiValueStatus.Conflicting)
            {
                review = true;
                hasFinding = true;
                if (field.Value is not null)
                    errors.Add($"{name}: uncertain fields cannot select a value.");
            }
            if (field.Status == AiValueStatus.Extracted) hasFinding = true;
            if ((field.Status is AiValueStatus.Missing or AiValueStatus.Extracted) &&
                (field.Alternatives?.Count ?? 0) != 0)
                errors.Add($"{name}: missing or extracted fields cannot have alternatives.");
            if (field.Status == AiValueStatus.Missing && (field.Sources?.Count ?? 0) != 0)
                errors.Add($"{name}: missing fields cannot have sources.");
            CheckValue(field.Value, name);
            if (field.Confidence is < 0m or > 1m) errors.Add($"{name} confidence must be between 0 and 1.");
            if (field.Status == AiValueStatus.Missing && field.Value is not null)
                errors.Add($"{name}: missing fields cannot have a value.");
            if (field.Status == AiValueStatus.Extracted && field.Value is null)
                errors.Add($"{name}: extracted fields require a value.");
            if (field.Status == AiValueStatus.Conflicting && (field.Alternatives?.Count ?? 0) < 2)
                errors.Add($"{name}: conflicting fields require at least two alternatives.");
            if (!Enum.IsDefined(field.Status)) errors.Add($"{name}: invalid field status.");
            if (field.Status == AiValueStatus.Extracted &&
                !(field.Sources?.Any(s => s is not null && !string.IsNullOrWhiteSpace(s.Excerpt)) ?? false))
                errors.Add($"{name}: extracted fields require source evidence.");
            if (field.Alternatives is not null)
            {
                if (field.Alternatives.Where(a => a is not null).Select(a => a.Value).Distinct().Count() != field.Alternatives.Count)
                    errors.Add($"{name}: alternatives must be distinct.");
                foreach (var alternative in field.Alternatives)
                {
                    if (alternative is null || alternative.Value is null ||
                        !(alternative.Sources?.Any(s => s is not null && !string.IsNullOrWhiteSpace(s.Excerpt)) ?? false))
                    { errors.Add($"{name}: alternatives require values and individual evidence."); continue; }
                    CheckValue(alternative.Value, name);
                    CheckSources(alternative.Sources, name);
                }
            }
            CheckSources(field.Sources, name);
        }
        void CheckValue(object? value, string name)
        {
            if (value is string str)
            {
                if (string.IsNullOrWhiteSpace(str)) errors.Add($"{name}: blank values are invalid.");
                if (str.Contains("[REDACTED]", StringComparison.OrdinalIgnoreCase))
                    errors.Add($"{name}: redaction markers are not extracted evidence.");
            }
            if (value is Enum enumeration && !Enum.IsDefined(enumeration.GetType(), enumeration))
                errors.Add($"{name}: undefined enum value.");
            if (value is decimal amount && amount < 0)
                errors.Add($"{name}: financial values cannot be negative.");
            if (value is int years && (years < 0 || (years == 0 && name != "PremiumPaymentTermYears")))
                errors.Add($"{name}: invalid policy year or term.");
        }
        void CheckSources(IReadOnlyList<AiSourceReference>? sources, string name)
        {
            if (sources is null) return;
            foreach (var s in sources)
                {
                if (s is null || !validPages.TryGetValue(s.PageNumber, out var page))
                    errors.Add($"{name}: invalid source page reference.");
                else if (page.QualityStatus == "Missing" || string.IsNullOrWhiteSpace(page.Text))
                    errors.Add($"{name}: source page has no usable text.");
                else if (s.Excerpt?.Contains("[REDACTED]", StringComparison.OrdinalIgnoreCase) == true)
                    errors.Add($"{name}: redaction markers are not source evidence.");
                else if (!string.IsNullOrWhiteSpace(s.Excerpt) &&
                    !Normalize(page.Text).Contains(Normalize(s.Excerpt), StringComparison.Ordinal))
                    errors.Add($"{name}: source excerpt does not occur on the cited page.");
            }
        }
        static string Normalize(string value) => string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        void Optional<T>(AiField<T>? field, string name) { if (field is not null) Check(field, name); }
        Optional(result.ProductName, "ProductName");
        Optional(result.CommencementDate, "CommencementDate");
        Optional(result.MaturityDate, "MaturityDate");
        Optional(result.PremiumAmount, "PremiumAmount");
        Optional(result.PremiumFrequency, "PremiumFrequency");
        Optional(result.PremiumPaymentTermYears, "PremiumPaymentTermYears");
        Optional(result.SumAssured, "SumAssured");
        Optional(result.Currency, "Currency");
        Check(result.PolicyNumber, "PolicyNumber");
        Check(result.InsurerName, "InsurerName");
        Check(result.PolicyTermYears, "PolicyTermYears");
        foreach (var benefit in result.Benefits)
        {
            if (benefit is null) { errors.Add("Null benefit."); continue; }
            Check(benefit.Type, "Benefit.Type");
            Check(benefit.Guarantee, "Benefit.Guarantee");
            Optional(benefit.Eligibility, "Benefit.Eligibility");
            Optional(benefit.Percentage, "Benefit.Percentage");
            Optional(benefit.CalculationBasis, "Benefit.CalculationBasis");
            Optional(benefit.CalculationRule, "Benefit.CalculationRule");
            Optional(benefit.PaymentTiming, "Benefit.PaymentTiming");
            Optional(benefit.ApplicablePolicyYears, "Benefit.ApplicablePolicyYears");
            Optional(benefit.AdjustmentRule, "Benefit.AdjustmentRule");
            Check(benefit.Amount, "Benefit.Amount");
            Check(benefit.PolicyYear, "Benefit.PolicyYear");
            Check(benefit.Description, "Benefit.Description");
            if (benefit.PolicyYear?.Value is int year &&
                result.PolicyTermYears?.Value is int term && year > term) review = true;
            Optional(benefit.Currency, "Benefit.Currency");
            Optional(benefit.EligibilityConditions, "Benefit.EligibilityConditions");
        }
        foreach (var item in result.SurrenderValues)
        {
            if (item is null) { errors.Add("Null surrender value."); continue; }
            Check(item.Guarantee, "Surrender.Guarantee");
            Optional(item.Type, "Surrender.Type");
            Optional(item.Eligibility, "Surrender.Eligibility");
            Optional(item.CalculationBasis, "Surrender.CalculationBasis");
            Optional(item.CalculationRule, "Surrender.CalculationRule");
            Optional(item.AdjustmentRule, "Surrender.AdjustmentRule");
            Check(item.PolicyYear, "Surrender.PolicyYear");
            Check(item.Amount, "Surrender.Amount");
            if (item.PolicyYear?.Value is int year &&
                result.PolicyTermYears?.Value is int term && year > term) review = true;
            Check(item.Conditions, "Surrender.Conditions");
            Optional(item.Currency, "Surrender.Currency");
            Optional(item.SurrenderFactorPercent, "Surrender.Factor");
        }
        foreach (var clause in result.Clauses)
        {
            if (clause is null) { errors.Add("Null clause."); continue; }
            Check(clause.Category, "Clause.Category");
            Check(clause.Text, "Clause.Text");
        }
        foreach (var issue in result.Issues)
        {
            if (issue is null) { errors.Add("Null issue."); continue; }
            if (!Enum.IsDefined(issue.Severity) || string.IsNullOrWhiteSpace(issue.Code) ||
                string.IsNullOrWhiteSpace(issue.Message))
                errors.Add("Invalid issue code, message or severity.");
            if (issue.Code?.Contains("[REDACTED]", StringComparison.OrdinalIgnoreCase) == true ||
                issue.Message?.Contains("[REDACTED]", StringComparison.OrdinalIgnoreCase) == true)
                errors.Add("Redaction markers are not issue evidence.");
            if (issue.Severity is AiIssueSeverity.Warning or AiIssueSeverity.Error) review = true;
            CheckSources(issue.Sources, "Issue");
        }
        if ((result.Status is AiExtractionStatus.NoFindings or AiExtractionStatus.Failed) &&
            (hasFinding || result.Benefits.Count != 0 || result.SurrenderValues.Count != 0 || result.Clauses.Count != 0))
            errors.Add("NoFindings or Failed cannot contain policy findings.");
        if (result.Status == AiExtractionStatus.Completed && !hasFinding)
            review = true;
        if (result.CommencementDate?.Value is DateOnly start &&
            result.MaturityDate?.Value is DateOnly end && end < start)
            review = true;
        if (result.PremiumPaymentTermYears?.Value is int paymentTerm &&
            result.PolicyTermYears?.Value is int policyTerm && paymentTerm > policyTerm)
            review = true;
        foreach (var benefit in result.Benefits)
        {
            if (benefit is null) continue;
            if (benefit.Type?.Value == AiBenefitType.GuaranteedSurrender &&
                benefit.Guarantee?.Value == AiGuaranteeType.NonGuaranteed) review = true;
            if (benefit.Eligibility?.Value == AiEligibilityType.Conditional &&
                benefit.EligibilityConditions?.Status != AiValueStatus.Extracted) review = true;
        }
        foreach (var item in result.SurrenderValues)
        {
            if (item is null) continue;
            if (item.Type?.Value == AiSurrenderValueType.GuaranteedSurrenderValue &&
                item.Guarantee?.Value == AiGuaranteeType.NonGuaranteed) review = true;
            if (item.Eligibility?.Value == AiEligibilityType.Conditional &&
                item.Conditions?.Status != AiValueStatus.Extracted) review = true;
        }
        requiresReview = review;
        return errors;
    }
}
