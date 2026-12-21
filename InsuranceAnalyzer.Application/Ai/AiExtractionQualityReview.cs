using System.Globalization;
using System.Text.RegularExpressions;

namespace InsuranceAnalyzer.Application.Ai;

public enum AiQualityReviewCode
{
    LiteralValueNotSupported,
    PercentageNotSupported,
    DateNotClearlySupported,
    ClassificationNotSupported,
    RuleTextNotDirectlySupported,
    EmptyFinding
}

// Local diagnostics, separate from provider-supplied issue codes. Do not include
// excerpts, extracted values, user identifiers or raw provider responses here.
public sealed record AiQualityReviewFlag(
    AiQualityReviewCode Code, string FieldPath, IReadOnlyList<int> PageNumbers);

// A conservative second-stage screen, NOT an entailment or completeness verifier.
// Call only after successful contract validation against the actual masked request.
// Lack of a flag is not proof that a field is correct. Never select an alternative,
// infer missing values or perform financial arithmetic.
public static class AiExtractionQualityReview
{
    private static readonly Regex Number = new(
        @"(?<![\p{L}\p{N}.,])[-+]?(?:[0-9]{1,3}(?:,[0-9]{2,3})+|[0-9]+)(?:\.[0-9]+)?(?![\p{L}\p{N}]|[.,][0-9])",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Percent = new(
        @"^\s*(?:%|percent\b|per\s+cent\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex CurrencyPrefix = new(
        @"(?:\b(?:INR|USD|EUR|GBP|Rs)\.?|[₹$€£])\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex CurrencySuffix = new(
        @"^\s*(?:\b(?:INR|USD|EUR|GBP|rupees|dollars|euros|pounds)\b|[₹$€£])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex YearPrefix = new(
        @"\byear\s*[:=]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex YearSuffix = new(
        @"^\s*years?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private enum NumberKind { Amount, Year, Percentage }

    private static readonly Regex NegativeGuarantee = new(
        @"\b(?:non[\s-]*guaranteed|not\s+(?:a\s+)?guaranteed|no\s+guarantee|not\s+a\s+guarantee)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PositiveGuarantee = new(
        @"\bguaranteed\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex GuaranteedSurrender = new(
        @"\b(?:guaranteed\s+surrender(?:\s+value)?|gsv)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex SpecialSurrender = new(
        @"\b(?:special\s+surrender(?:\s+value)?|ssv)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Conditional = new(
        @"\b(?:if|provided|subject\s+to|conditional|only|after|once)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Unconditional = new(
        @"\b(?:unconditional|without\s+conditions?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static IReadOnlyList<AiQualityReviewFlag> Assess(
        AiPolicyExtractionResult result, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        cancellationToken.ThrowIfCancellationRequested();
        var flags = new List<AiQualityReviewFlag>();
        if (result.Provider == "Mock" || result.Status is AiExtractionStatus.Failed or AiExtractionStatus.NoFindings)
            return flags.AsReadOnly();

        void Flag(AiQualityReviewCode code, string path, IReadOnlyList<AiSourceReference>? sources)
        {
            flags.Add(new(code, path, Array.AsReadOnly((sources ?? [])
                .Select(s => s.PageNumber).Distinct().OrderBy(x => x).ToArray())));
        }
        void Check<T>(AiField<T>? field, string path, AiQualityReviewCode code,
            Func<T, IReadOnlyList<AiSourceReference>?, bool> supported)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (field is null) return;
            if (field.Status == AiValueStatus.Extracted && field.Value is { } value &&
                !supported(value, field.Sources))
                Flag(code, path, field.Sources);
            if (field.Alternatives is null) return;
            for (int i = 0; i < field.Alternatives.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var alternative = field.Alternatives[i];
                if (!supported(alternative.Value, alternative.Sources))
                    Flag(code, $"{path}.Alternatives[{i}]", alternative.Sources);
            }
        }
        void Text(AiField<string>? field, string path) => Check(field, path,
            AiQualityReviewCode.LiteralValueNotSupported, TextSupported);
        void Rule(AiField<string>? field, string path) => Check(field, path,
            AiQualityReviewCode.RuleTextNotDirectlySupported, TextSupported);
        void Amount(AiField<decimal?>? field, string path) => Check(field, path,
            AiQualityReviewCode.LiteralValueNotSupported, (v, s) => v is decimal n && NumberSupported(n, s, NumberKind.Amount));
        void Years(AiField<int?>? field, string path) => Check(field, path,
            AiQualityReviewCode.LiteralValueNotSupported, (v, s) => v is int n && NumberSupported(n, s, NumberKind.Year));
        void Percentage(AiField<decimal?>? field, string path) => Check(field, path,
            AiQualityReviewCode.PercentageNotSupported, (v, s) => v is decimal n && NumberSupported(n, s, NumberKind.Percentage));
        void Date(AiField<DateOnly?>? field, string path) => Check(field, path,
            AiQualityReviewCode.DateNotClearlySupported, (v, s) => v is DateOnly d &&
                TextSupported(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), s));
        void Guarantee(AiField<AiGuaranteeType?>? field, string path) => Check(field, path,
            AiQualityReviewCode.ClassificationNotSupported, GuaranteeSupported);
        void Eligibility(AiField<AiEligibilityType?>? field, string path) => Check(field, path,
            AiQualityReviewCode.ClassificationNotSupported, EligibilitySupported);

        Text(result.PolicyNumber, "PolicyNumber");
        Text(result.InsurerName, "InsurerName");
        Text(result.ProductName, "ProductName");
        Text(result.Currency, "Currency");
        Text(result.PremiumFrequency, "PremiumFrequency");
        Years(result.PolicyTermYears, "PolicyTermYears");
        Years(result.PremiumPaymentTermYears, "PremiumPaymentTermYears");
        Amount(result.PremiumAmount, "PremiumAmount");
        Amount(result.SumAssured, "SumAssured");
        Date(result.CommencementDate, "CommencementDate");
        Date(result.MaturityDate, "MaturityDate");

        for (int i = 0; i < result.Benefits.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var b = result.Benefits[i];
            var path = $"Benefits[{i}]";
            Check(b.Type, path + ".Type", AiQualityReviewCode.ClassificationNotSupported, BenefitSupported);
            Guarantee(b.Guarantee, path + ".Guarantee");
            Eligibility(b.Eligibility, path + ".Eligibility");
            Amount(b.Amount, path + ".Amount");
            Years(b.PolicyYear, path + ".PolicyYear");
            Text(b.Currency, path + ".Currency");
            Percentage(b.Percentage, path + ".Percentage");
            Rule(b.EligibilityConditions, path + ".EligibilityConditions");
            Rule(b.CalculationBasis, path + ".CalculationBasis");
            Rule(b.CalculationRule, path + ".CalculationRule");
            Rule(b.PaymentTiming, path + ".PaymentTiming");
            Rule(b.ApplicablePolicyYears, path + ".ApplicablePolicyYears");
            Rule(b.AdjustmentRule, path + ".AdjustmentRule");
            if (!HasFinding(b.Type) && !HasFinding(b.Guarantee) && !HasFinding(b.Amount) &&
                !HasFinding(b.PolicyYear) && !HasFinding(b.Description) && !HasFinding(b.Currency) &&
                !HasFinding(b.Eligibility) && !HasFinding(b.EligibilityConditions) && !HasFinding(b.Percentage) &&
                !HasFinding(b.CalculationBasis) && !HasFinding(b.CalculationRule) && !HasFinding(b.PaymentTiming) &&
                !HasFinding(b.ApplicablePolicyYears) && !HasFinding(b.AdjustmentRule))
                Flag(AiQualityReviewCode.EmptyFinding, path, null);
        }
        for (int i = 0; i < result.SurrenderValues.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var s = result.SurrenderValues[i];
            var path = $"SurrenderValues[{i}]";
            Check(s.Type, path + ".Type", AiQualityReviewCode.ClassificationNotSupported, SurrenderSupported);
            Guarantee(s.Guarantee, path + ".Guarantee");
            Eligibility(s.Eligibility, path + ".Eligibility");
            Amount(s.Amount, path + ".Amount");
            Years(s.PolicyYear, path + ".PolicyYear");
            Text(s.Currency, path + ".Currency");
            Percentage(s.SurrenderFactorPercent, path + ".SurrenderFactorPercent");
            Rule(s.Conditions, path + ".Conditions");
            Rule(s.CalculationBasis, path + ".CalculationBasis");
            Rule(s.CalculationRule, path + ".CalculationRule");
            Rule(s.AdjustmentRule, path + ".AdjustmentRule");
            if (!HasFinding(s.Type) && !HasFinding(s.Guarantee) && !HasFinding(s.Amount) &&
                !HasFinding(s.PolicyYear) && !HasFinding(s.Conditions) && !HasFinding(s.Currency) &&
                !HasFinding(s.Eligibility) && !HasFinding(s.SurrenderFactorPercent) &&
                !HasFinding(s.CalculationBasis) && !HasFinding(s.CalculationRule) && !HasFinding(s.AdjustmentRule))
                Flag(AiQualityReviewCode.EmptyFinding, path, null);
        }
        for (int i = 0; i < result.Clauses.Count; i++)
        {
            var c = result.Clauses[i];
            Rule(c.Text, $"Clauses[{i}].Text");
            if (!HasFinding(c.Category) && !HasFinding(c.Text))
                Flag(AiQualityReviewCode.EmptyFinding, $"Clauses[{i}]", null);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return flags.AsReadOnly();
    }

    private static bool HasFinding<T>(AiField<T>? field) =>
        field is { Status: AiValueStatus.Extracted or AiValueStatus.Ambiguous or AiValueStatus.Conflicting };

    private static IEnumerable<string> Excerpts(IReadOnlyList<AiSourceReference>? sources) =>
        (sources ?? []).Where(s => !string.IsNullOrWhiteSpace(s.Excerpt)).Select(s => s.Excerpt!);

    private static string Normalize(string value) =>
        string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool TextSupported(string value, IReadOnlyList<AiSourceReference>? sources)
    {
        var needle = Normalize(value);
        if (needle.Length == 0) return false;
        return Excerpts(sources).Any(excerpt =>
        {
            var haystack = Normalize(excerpt);
            for (int start = 0; start < haystack.Length;)
            {
                var index = haystack.IndexOf(needle, start, StringComparison.OrdinalIgnoreCase);
                if (index < 0) return false;
                var end = index + needle.Length;
                if ((index == 0 || !char.IsLetterOrDigit(haystack[index - 1])) &&
                    (end == haystack.Length || !char.IsLetterOrDigit(haystack[end])))
                    return true;
                start = index + 1;
            }
            return false;
        });
    }

    private static bool NumberSupported(decimal expected, IReadOnlyList<AiSourceReference>? sources, NumberKind kind)
    {
        foreach (var excerpt in Excerpts(sources))
        {
            try
            {
                var matches = Number.Matches(excerpt).Cast<Match>().Select(match =>
                {
                    // Only lexical markers; no currency/amount inference.
                    var start = Math.Max(0, match.Index - 64);
                    var end = match.Index + match.Length;
                    var before = excerpt[start..match.Index];
                    var after = excerpt[end..Math.Min(excerpt.Length, end + 64)];
                    return (Match: match, Currency: CurrencyPrefix.IsMatch(before) || CurrencySuffix.IsMatch(after),
                        Year: YearPrefix.IsMatch(before) || YearSuffix.IsMatch(after),
                        Percent: Percent.IsMatch(after));
                }).ToArray();
                var currencyCount = matches.Count(m => m.Currency);
                foreach (var item in matches)
                {
                    if (!decimal.TryParse(item.Match.Value, NumberStyles.AllowLeadingSign |
                        NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out var actual) || actual != expected)
                        continue;
                    if (kind switch
                    {
                        NumberKind.Percentage => item.Percent && !item.Currency,
                        NumberKind.Year => !item.Percent && !item.Currency,
                        NumberKind.Amount => !item.Percent && !item.Year &&
                            (currencyCount == 0 || currencyCount == 1 && item.Currency),
                        _ => false
                    }) return true;
                }
            }
            catch (RegexMatchTimeoutException) { /* Uncertain evidence requires review. */ }
        }
        return false;
    }

    private static bool GuaranteeSupported(AiGuaranteeType? value, IReadOnlyList<AiSourceReference>? sources)
    {
        if (value == AiGuaranteeType.Unspecified) return true;
        var text = string.Join(" ", Excerpts(sources));
        var negative = NegativeGuarantee.IsMatch(text);
        var positive = PositiveGuarantee.IsMatch(NegativeGuarantee.Replace(text, ""));
        return value switch
        {
            AiGuaranteeType.Guaranteed => positive && !negative,
            AiGuaranteeType.NonGuaranteed => negative && !positive,
            _ => false
        };
    }
    private static bool EligibilitySupported(AiEligibilityType? value, IReadOnlyList<AiSourceReference>? sources)
    {
        if (value == AiEligibilityType.Unspecified) return true;
        var text = string.Join(" ", Excerpts(sources));
        return value switch
        {
            AiEligibilityType.Conditional => Conditional.IsMatch(text) && !Unconditional.IsMatch(text),
            AiEligibilityType.Unconditional => Unconditional.IsMatch(text) && !Conditional.IsMatch(text),
            _ => false
        };
    }
    private static bool SurrenderSupported(AiSurrenderValueType? value, IReadOnlyList<AiSourceReference>? sources)
    {
        var text = string.Join(" ", Excerpts(sources));
        return value switch
        {
            AiSurrenderValueType.GuaranteedSurrenderValue => GuaranteedSurrender.IsMatch(NegativeGuarantee.Replace(text, "")) &&
                !SpecialSurrender.IsMatch(text),
            AiSurrenderValueType.SpecialSurrenderValue => SpecialSurrender.IsMatch(text) &&
                !GuaranteedSurrender.IsMatch(text),
            AiSurrenderValueType.Other or AiSurrenderValueType.Unspecified => true,
            _ => false
        };
    }
    private static bool BenefitSupported(AiBenefitType? value, IReadOnlyList<AiSourceReference>? sources) => value switch
    {
        AiBenefitType.GuaranteedSurrender => SurrenderSupported(AiSurrenderValueType.GuaranteedSurrenderValue, sources),
        AiBenefitType.SpecialSurrender => SurrenderSupported(AiSurrenderValueType.SpecialSurrenderValue, sources),
        AiBenefitType.Other => true,
        AiBenefitType.Surrender => TextSupported("surrender", sources),
        AiBenefitType.Maturity => TextSupported("maturity", sources),
        AiBenefitType.Survival => TextSupported("survival", sources),
        AiBenefitType.Bonus => TextSupported("bonus", sources),
        AiBenefitType.Rider => TextSupported("rider", sources),
        _ => false
    };
}
