namespace SnapFix.Api.Modules.Estimates.Domain;

/// <summary>
/// The rules an estimate and its pricing terms must meet (ADR 0026). They are pure: the commands read the rows, call these, and
/// write only when every check passes. The database enforces the same shapes as check constraints.
/// </summary>
public static class EstimateRules
{
    /// <summary>An estimate has 1 to 50 lines to confirm (ADR 0026, section 2). A draft may hold fewer while it is edited.</summary>
    public const int MaxLines = 50;

    public const int MinQuantity = 1;

    public const int MaxQuantity = 99;

    public const int MaxDescriptionLength = 200;

    public const int MaxNoChargeNoteLength = 200;

    public const int MinTaxLabelLength = 1;

    public const int MaxTaxLabelLength = 20;

    /// <summary>The validity a confirmed estimate may be given when the configuration says nothing (ADR 0026, section 7).</summary>
    public const int DefaultMaxValidityDays = 30;

    /// <summary>The field errors of a tax treatment: its rate and its label. The mode is checked where it is parsed.</summary>
    public static Dictionary<string, string[]> PricingTermsErrors(TaxMode mode, int rateBasisPoints, string? label)
    {
        var errors = new Dictionary<string, string[]>();
        if (rateBasisPoints < 0 || rateBasisPoints > EstimateMoney.MaxRateBasisPoints)
        {
            errors["taxRateBasisPoints"] = ["The tax rate is from 0 to 10,000 basis points."];
        }
        else if (mode == TaxMode.None && rateBasisPoints != 0)
        {
            errors["taxRateBasisPoints"] = ["Leave the rate at 0 when no tax applies."];
        }

        var length = (label ?? string.Empty).Trim().Length;
        if (length is < MinTaxLabelLength or > MaxTaxLabelLength)
        {
            errors["taxLabel"] = [$"Write the tax's name in {MinTaxLabelLength} to {MaxTaxLabelLength} characters."];
        }

        return errors;
    }

    /// <summary>The field errors of one line, keyed by its index. A line may lack its amounts while it is a draft.</summary>
    public static Dictionary<string, string[]> LineErrors(LineDraft line, int index)
    {
        var errors = new Dictionary<string, string[]>();
        var key = $"lines[{index}]";
        var length = line.Description.Trim().Length;
        if (length is 0 or > MaxDescriptionLength)
        {
            errors[$"{key}.description"] = [$"Write 1 to {MaxDescriptionLength} characters."];
        }

        if (line.Quantity is < MinQuantity or > MaxQuantity)
        {
            errors[$"{key}.quantity"] = [$"Choose a quantity from {MinQuantity} to {MaxQuantity}."];
        }

        if ((line.UnitMin is null) != (line.UnitMax is null))
        {
            errors[$"{key}.unitMax"] = ["Give both amounts of the price, or neither until the line is priced."];
            return errors;
        }

        if (line.UnitMin is { } min && line.UnitMax is { } max)
        {
            if (!EstimateMoney.HasTwoPlacesOrFewer(min) || !EstimateMoney.HasTwoPlacesOrFewer(max))
            {
                errors[$"{key}.unitMin"] = ["Amounts have at most two decimal places."];
            }
            else if (min < 0m || max > EstimateMoney.MaxAmount || min > max)
            {
                errors[$"{key}.unitMin"] = ["The minimum is at least zero, at most the maximum, and at most 999,999,999,999.99."];
            }
        }

        return errors;
    }

    /// <summary>
    /// Whether a priced line's total (its quantity times its unit maximum) fits the column that stores it. A larger total is refused
    /// as estimate-incomplete, and nothing is written (ADR 0026, sections 3 and 17). A line without amounts has no total yet.
    /// </summary>
    public static bool LineTotalFits(LineDraft line) =>
        line.UnitMax is not { } max || max * line.Quantity <= EstimateMoney.MaxAmount;

    /// <summary>
    /// The field errors of a charge. A charge has no reason; a no-charge estimate has one, and an other reason has a note of 1 to
    /// 200 characters, and no other reason has a note (ADR 0026, section 5).
    /// </summary>
    public static Dictionary<string, string[]> ChargeErrors(ChargeMode mode, NoChargeReason? reason, string? note)
    {
        var errors = new Dictionary<string, string[]>();
        if (mode == ChargeMode.Charge)
        {
            if (reason is not null)
            {
                errors["noChargeReason"] = ["A charged estimate has no no-charge reason."];
            }

            if (note is not null)
            {
                errors["noChargeNote"] = ["A charged estimate has no no-charge note."];
            }

            return errors;
        }

        if (reason is null)
        {
            errors["noChargeReason"] = ["Choose Warranty, Goodwill or Other."];
            return errors;
        }

        var trimmed = note?.Trim();
        if (reason == NoChargeReason.Other)
        {
            if (trimmed is null || trimmed.Length is 0 or > MaxNoChargeNoteLength)
            {
                errors["noChargeNote"] = [$"Write the reason in 1 to {MaxNoChargeNoteLength} characters."];
            }
        }
        else if (note is not null)
        {
            errors["noChargeNote"] = ["Only the Other reason has a note."];
        }

        return errors;
    }

    /// <summary>Whether a price can be copied from a service exactly: both present or neither, and at most two decimal places.</summary>
    public static bool PriceCanBeCopied(decimal? min, decimal? max)
    {
        if (min is null || max is null)
        {
            return true;
        }

        return EstimateMoney.HasTwoPlacesOrFewer(min.Value) && EstimateMoney.HasTwoPlacesOrFewer(max.Value);
    }

    /// <summary>Whether a line's amounts are all present and within the column range. Used before confirmation.</summary>
    public static bool LineIsPriced(decimal? unitMin, decimal? unitMax) =>
        unitMin is not null && unitMax is not null && unitMin <= unitMax;

    /// <summary>Whether the lines can be confirmed: 1 to 50 of them, each priced (ADR 0026, section 2).</summary>
    public static bool LinesCanBeConfirmed(IReadOnlyCollection<(decimal? UnitMin, decimal? UnitMax)> lines) =>
        lines.Count is >= 1 and <= MaxLines && lines.All(line => LineIsPriced(line.UnitMin, line.UnitMax));

    /// <summary>Whether the charge matches the price limit: a charge is above zero, and no charge is zero (ADR 0026, section 5).</summary>
    public static bool ChargeMatchesTotal(ChargeMode mode, decimal payableMax) =>
        mode == ChargeMode.Charge ? payableMax > 0m : payableMax == 0m;

    /// <summary>Whether the validity is after the confirmation and at most <paramref name="maxDays"/> ahead (ADR 0026, section 7).</summary>
    public static bool ValidityAllowed(DateTimeOffset now, DateTimeOffset validUntil, int maxDays) =>
        validUntil > now && validUntil <= now.AddDays(maxDays);

    /// <summary>Whether every amount of the totals fits its column. Sums of many lines can outgrow it.</summary>
    public static bool TotalsFitColumns(EstimateTotals totals) =>
        new[]
        {
            totals.Subtotal.Min, totals.Subtotal.Max, totals.Tax.Min, totals.Tax.Max, totals.Payable.Min, totals.Payable.Max,
        }.All(amount => amount is >= 0m and <= EstimateMoney.MaxAmount);

    /// <summary>
    /// The validity as it is stored and rendered: UTC, to the second. A later instant with fractions would not be the one shown.
    /// </summary>
    public static DateTimeOffset ToWholeSecondUtc(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
    }
}
