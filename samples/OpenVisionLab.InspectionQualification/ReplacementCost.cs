namespace OpenVisionLab.InspectionQualification;

internal static class ReplacementCost
{
    private sealed record Option(decimal? License, decimal? TeachingHours, decimal? IntegrationHours,
        decimal? MaintenanceHours, decimal? Reviews, decimal? CostPerReview);
    private sealed record Evidence(string Schema, string Item, string Currency, string Period, string Kind,
        string? QuoteId, string? CostRecord, string? QualificationRecord, bool? MetrologyPassed,
        bool? DecisionRiskPassed, bool? TaktPassed, decimal? LaborPerHour, Option Commercial, Option Sdk);

    internal static object Evaluate(byte[] bytes)
    {
        var s = Program.Read<Evidence>(bytes);
        if (s.Schema != "OpenVisionLab.ReplacementCost/1" || s.Kind is not ("Scenario" or "Field")
            || string.IsNullOrWhiteSpace(s.Item) || string.IsNullOrWhiteSpace(s.Currency) || string.IsNullOrWhiteSpace(s.Period)
            || s.LaborPerHour < 0 || s.Commercial == null || s.Sdk == null)
            throw new InvalidDataException("Expected a common inspection, accounting period, currency and nonnegative inputs.");
        decimal? Total(Option o)
        {
            if (new[]{o.License,o.TeachingHours,o.IntegrationHours,o.MaintenanceHours,o.Reviews,o.CostPerReview}.Any(x => x < 0)
                || (o.Reviews is decimal v && decimal.Truncate(v) != v)) throw new InvalidDataException("Invalid cost or review count.");
            return o.License + (o.TeachingHours + o.IntegrationHours + o.MaintenanceHours) * s.LaborPerHour + o.Reviews * o.CostPerReview;
        }
        decimal? vendor = Total(s.Commercial), sdk = Total(s.Sdk);
        bool passed = s.MetrologyPassed == true && s.DecisionRiskPassed == true && s.TaktPassed == true;
        bool identified = new[] { s.QuoteId, s.CostRecord, s.QualificationRecord }.All(Program.KnownIdentifier);
        decimal? saving = vendor - sdk;
        string result = s.Kind == "Scenario" ? "ScenarioOnly"
            : s.MetrologyPassed == false || s.DecisionRiskPassed == false || s.TaktPassed == false ? "QualificationFailed"
            : !passed || !identified || saving == null ? "InsufficientEvidence"
            : saving > 0 ? "EligibleForAdoptionReview" : "NoCostAdvantage";
        return new { Schema = "OpenVisionLab.ReplacementAssessment/1", InputSha256 = Program.Hash(bytes), s.Item, s.Currency, s.Period,
            s.Kind, s.QuoteId, s.CostRecord, s.QualificationRecord, CommercialTotal = vendor, SdkTotal = sdk,
            Savings = s.Kind == "Scenario" || (passed && identified) ? saving : null, Assessment = result };
    }
}
