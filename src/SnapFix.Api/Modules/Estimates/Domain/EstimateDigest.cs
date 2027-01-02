using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SnapFix.Api.Modules.Estimates.Domain;

/// <summary>One line as the digest renders it, in position order. Every amount is present: only a priced estimate is digested.</summary>
public sealed record DigestLine(
    int Position, LineKind Kind, string Description, int Quantity, decimal UnitMin, decimal UnitMax, decimal LineMin, decimal LineMax,
    Guid? PartId = null, string? PartSku = null);

/// <summary>What a confirmed estimate binds: the values the customer is shown (ADR 0026, section 11).</summary>
public sealed record EstimateBinding(
    Guid Id,
    int Number,
    long Version,
    string Currency,
    int PricingVersion,
    TaxMode TaxMode,
    int TaxRateBasisPoints,
    string TaxLabel,
    DateTimeOffset ValidUntil,
    ChargeMode ChargeMode,
    NoChargeReason? NoChargeReason,
    string? NoChargeNote,
    IReadOnlyList<DigestLine> Lines,
    EstimateTotals Totals,
    int DigestVersion = 1);

/// <summary>
/// The digest of an estimate: SHA-256 over a canonical rendering of exactly what the customer is shown, in lower-case hex.
/// The rendering is fixed and versioned by its first field. Its field order and value forms never change once a digest exists:
/// a change would make every stored digest unverifiable. The golden test pins it.
/// </summary>
/// <remarks>
/// Each field is one line, <c>name=value</c>, joined by a line feed. Text is quoted and escaped; amounts are quoted with exactly
/// two decimal places in the invariant culture; times are quoted, in UTC, to the second; an absent value is the bare token
/// <c>-</c>, which no quoted value can equal.
/// </remarks>
public static class EstimateDigest
{
    public const string Format = "snapfix-estimate-digest/1";

    /// <summary>
    /// Version 2 (ADR 0027, F4) also binds each line's part ID and SKU. It is the version of every new estimate. The format line names it,
    /// so the version is inside the hash; a stored version 1 digest is recomputed with version 1, as before.
    /// </summary>
    public const string Format2 = "snapfix-estimate-digest/2";

    /// <summary>The version new estimates are digested with.</summary>
    public const int CurrentVersion = 2;

    /// <summary>The canonical rendering of a binding.</summary>
    public static string Canonical(EstimateBinding binding)
    {
        var lines = new List<string>
        {
            $"format={Text(binding.DigestVersion == 2 ? Format2 : Format)}",
            $"id={Text(binding.Id.ToString("D", CultureInfo.InvariantCulture))}",
            $"number={binding.Number.ToString(CultureInfo.InvariantCulture)}",
            $"version={binding.Version.ToString(CultureInfo.InvariantCulture)}",
            $"currency={Text(binding.Currency)}",
            $"pricingVersion={binding.PricingVersion.ToString(CultureInfo.InvariantCulture)}",
            $"taxMode={Text(binding.TaxMode.ToString())}",
            $"taxRateBp={binding.TaxRateBasisPoints.ToString(CultureInfo.InvariantCulture)}",
            $"taxLabel={Text(binding.TaxLabel)}",
            $"validUntil={Time(binding.ValidUntil)}",
            $"chargeMode={Text(binding.ChargeMode.ToString())}",
            $"noChargeReason={(binding.NoChargeReason is { } reason ? Text(reason.ToString()) : Absent)}",
            $"noChargeNote={(binding.NoChargeNote is { } note ? Text(note) : Absent)}",
            $"lines={binding.Lines.Count.ToString(CultureInfo.InvariantCulture)}",
        };

        foreach (var line in binding.Lines.OrderBy(l => l.Position))
        {
            var fields = new List<string>
            {
                "line=" + line.Position.ToString(CultureInfo.InvariantCulture),
                Text(line.Kind.ToString()),
                Text(line.Description),
                line.Quantity.ToString(CultureInfo.InvariantCulture),
                Amount(line.UnitMin),
                Amount(line.UnitMax),
                Amount(line.LineMin),
                Amount(line.LineMax),
            };
            if (binding.DigestVersion == 2)
            {
                fields.Add(line.PartId is { } partId ? Text(partId.ToString("D", CultureInfo.InvariantCulture)) : Absent);
                fields.Add(line.PartSku is { } sku ? Text(sku) : Absent);
            }

            lines.Add(string.Join(",", fields));
        }

        lines.Add($"subtotal={Pair(binding.Totals.Subtotal)}");
        lines.Add($"tax={Pair(binding.Totals.Tax)}");
        lines.Add($"payable={Pair(binding.Totals.Payable)}");
        return string.Join('\n', lines);
    }

    /// <summary>The digest: SHA-256 of the canonical rendering's UTF-8 bytes, in lower-case hex.</summary>
    public static string Compute(EstimateBinding binding) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(binding))));

    /// <summary>The bare token for a value that is not there.</summary>
    private const string Absent = "-";

    private static string Pair(AmountRange range) => $"{Amount(range.Min)},{Amount(range.Max)}";

    private static string Amount(decimal? value) =>
        value is { } amount ? Text(amount.ToString("F2", CultureInfo.InvariantCulture)) : Absent;

    private static string Time(DateTimeOffset value) =>
        Text(value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));

    /// <summary>Quotes and escapes text, so that no value can be mistaken for a separator or for the absent token.</summary>
    private static string Text(string value)
    {
        var builder = new StringBuilder("\"");
        foreach (var character in value)
        {
            switch (character)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        return builder.Append('"').ToString();
    }
}
