namespace SnapFix.Api.Modules.Estimates.Domain;

/// <summary>A minimum and a maximum amount, in the shop's currency.</summary>
public sealed record AmountRange(decimal Min, decimal Max);

/// <summary>The subtotal, the tax and the amount payable of an estimate, each as a minimum and a maximum (ADR 0026, decision 3).</summary>
public sealed record EstimateTotals(AmountRange Subtotal, AmountRange Tax, AmountRange Payable);

/// <summary>
/// Money for estimates. Amounts are decimals with two places, which is what the columns hold (numeric(14,2)). Tax is
/// computed once on each total, the minimum and the maximum separately, and rounded half away from zero (ADR 0026,
/// decision 3, with the decimal rule): nothing is rounded silently when a price is copied, because a copy with more places
/// is refused instead (<see cref="EstimateRules"/>).
/// </summary>
public static class EstimateMoney
{
    /// <summary>The largest amount a column holds: numeric(14,2).</summary>
    public const decimal MaxAmount = 999_999_999_999.99m;

    /// <summary>A tax rate is in basis points: 0 to 10,000, which is 0% to 100%.</summary>
    public const int MaxRateBasisPoints = 10_000;

    /// <summary>True when the amount has no more than two decimal places, so that storing it rounds nothing.</summary>
    public static bool HasTwoPlacesOrFewer(decimal amount) => decimal.Round(amount, 2) == amount;

    /// <summary>
    /// The tax on one total. Exclusive: the rate applies to the total, which is added to it. Inclusive: the total already holds
    /// the tax, so the tax is the total less its net. None: no tax.
    /// </summary>
    public static decimal Tax(TaxMode mode, int rateBasisPoints, decimal total) => mode switch
    {
        TaxMode.Exclusive => Math.Round(total * rateBasisPoints / 10000m, 2, MidpointRounding.AwayFromZero),
        TaxMode.Inclusive => total - Net(rateBasisPoints, total),
        TaxMode.None => 0m,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>The net of an inclusive total: the total divided by (1 + rate), rounded half away from zero.</summary>
    public static decimal Net(int rateBasisPoints, decimal total) =>
        Math.Round(total * 10000m / (10000m + rateBasisPoints), 2, MidpointRounding.AwayFromZero);

    /// <summary>The totals from a subtotal. The payable amount is the subtotal plus tax when tax is exclusive, and the subtotal otherwise.</summary>
    public static EstimateTotals Totals(TaxMode mode, int rateBasisPoints, AmountRange subtotal)
    {
        var tax = new AmountRange(Tax(mode, rateBasisPoints, subtotal.Min), Tax(mode, rateBasisPoints, subtotal.Max));
        var payable = mode == TaxMode.Exclusive
            ? new AmountRange(subtotal.Min + tax.Min, subtotal.Max + tax.Max)
            : subtotal;
        return new EstimateTotals(subtotal, tax, payable);
    }
}
