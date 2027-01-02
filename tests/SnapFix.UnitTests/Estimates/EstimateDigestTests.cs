using SnapFix.Api.Modules.Estimates;
using SnapFix.Api.Modules.Estimates.Domain;

namespace SnapFix.UnitTests.Estimates;

/// <summary>
/// The canonical rendering and digest of an estimate (ADR 0026, section 11). The golden text and the golden hash pin the
/// encoding: changing either breaks every stored digest, so such a change is a new format, not an edit.
/// </summary>
public sealed class EstimateDigestTests
{
    private static readonly Guid GoldenId = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");

    /// <summary>The canonical rendering the golden binding must produce, line for line.</summary>
    private static readonly string GoldenCanonical = string.Join(
        '\n',
        "format=\"snapfix-estimate-digest/1\"",
        "id=\"01234567-89ab-cdef-0123-456789abcdef\"",
        "number=2",
        "version=3",
        "currency=\"GBP\"",
        "pricingVersion=4",
        "taxMode=\"Exclusive\"",
        "taxRateBp=2000",
        "taxLabel=\"VAT\"",
        "validUntil=\"2026-12-20T10:00:00Z\"",
        "chargeMode=\"Charge\"",
        "noChargeReason=-",
        "noChargeNote=-",
        "lines=2",
        "line=1,\"Labour\",\"Screen \\\"A\\\"\",1,\"40.00\",\"60.00\",\"40.00\",\"60.00\"",
        "line=2,\"Other\",\"Cable\\nlong\",2,\"5.50\",\"5.50\",\"11.00\",\"11.00\"",
        "subtotal=\"51.00\",\"71.00\"",
        "tax=\"10.20\",\"14.20\"",
        "payable=\"61.20\",\"85.20\"");

    /// <summary>The SHA-256 of <see cref="GoldenCanonical"/>, lower-case hex. Checked independently with sha256sum.</summary>
    private const string GoldenDigest = "38b3e40ced3b80cc8377cb297288a4283ff8dfef140f1179cb97baadc6897ba2";

    private static EstimateBinding Golden() => new(
        GoldenId,
        Number: 2,
        Version: 3,
        Currency: "GBP",
        PricingVersion: 4,
        TaxMode: TaxMode.Exclusive,
        TaxRateBasisPoints: 2000,
        TaxLabel: "VAT",
        ValidUntil: new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero),
        ChargeMode: ChargeMode.Charge,
        NoChargeReason: null,
        NoChargeNote: null,
        Lines:
        [
            new DigestLine(1, LineKind.Labour, "Screen \"A\"", 1, 40m, 60m, 40m, 60m),
            new DigestLine(2, LineKind.Other, "Cable\nlong", 2, 5.5m, 5.5m, 11m, 11m),
        ],
        Totals: new EstimateTotals(
            new AmountRange(51m, 71m),
            new AmountRange(10.2m, 14.2m),
            new AmountRange(61.2m, 85.2m)));

    [Fact]
    public void The_canonical_rendering_is_the_pinned_golden_text() =>
        Assert.Equal(GoldenCanonical, EstimateDigest.Canonical(Golden()));

    [Fact]
    public void The_digest_is_the_pinned_sha256_of_the_golden_text() =>
        Assert.Equal(GoldenDigest, EstimateDigest.Compute(Golden()));

    [Fact]
    public void A_no_charge_note_is_bound_by_the_digest()
    {
        var withNote = Golden() with { ChargeMode = ChargeMode.NoCharge, NoChargeReason = NoChargeReason.Other, NoChargeNote = "Lent unit" };
        var otherNote = withNote with { NoChargeNote = "Lent other unit" };

        Assert.Contains("noChargeNote=\"Lent unit\"", EstimateDigest.Canonical(withNote));
        Assert.NotEqual(EstimateDigest.Compute(withNote), EstimateDigest.Compute(otherNote));
    }

    [Fact]
    public void The_digest_is_64_lower_case_hex_characters()
    {
        var digest = EstimateDigest.Compute(Golden());

        Assert.Matches("^[0-9a-f]{64}$", digest);
    }

    [Fact]
    public void Lines_are_rendered_in_position_order_whatever_order_they_are_given_in()
    {
        var reversed = Golden() with { Lines = Golden().Lines.Reverse().ToArray() };

        Assert.Equal(GoldenCanonical, EstimateDigest.Canonical(reversed));
    }

    [Fact]
    public void Text_cannot_forge_a_line_of_its_own()
    {
        var hostile = Golden() with
        {
            Lines = [new DigestLine(1, LineKind.Other, "x\nsubtotal=\"0.00\",\"0.00\"", 1, 1m, 1m, 1m, 1m)],
        };

        var canonical = EstimateDigest.Canonical(hostile);

        Assert.Equal(18, canonical.Split('\n').Length);
        Assert.Contains("x\\nsubtotal=\\\"0.00\\\",\\\"0.00\\\"", canonical);
    }

    [Fact]
    public void A_missing_no_charge_reason_is_the_bare_token_not_a_quoted_text()
    {
        var withReason = Golden() with { ChargeMode = ChargeMode.NoCharge, NoChargeReason = NoChargeReason.Warranty };
        var without = Golden() with { ChargeMode = ChargeMode.NoCharge, NoChargeReason = null };

        Assert.Contains("noChargeReason=-\n", EstimateDigest.Canonical(without));
        Assert.Contains("noChargeReason=\"Warranty\"\n", EstimateDigest.Canonical(withReason));
    }

    [Theory]
    [InlineData("amount")]
    [InlineData("description")]
    [InlineData("validity")]
    [InlineData("currency")]
    [InlineData("taxLabel")]
    [InlineData("taxRate")]
    [InlineData("payable")]
    [InlineData("charge")]
    [InlineData("version")]
    public void Changing_anything_the_customer_is_shown_changes_the_digest(string change)
    {
        var changed = change switch
        {
            "amount" => Golden() with { Lines = [Golden().Lines[0] with { UnitMax = 61m, LineMax = 61m }, Golden().Lines[1]] },
            "description" => Golden() with { Lines = [Golden().Lines[0] with { Description = "Screen B" }, Golden().Lines[1]] },
            "validity" => Golden() with { ValidUntil = new DateTimeOffset(2026, 12, 20, 10, 0, 1, TimeSpan.Zero) },
            "currency" => Golden() with { Currency = "USD" },
            "taxLabel" => Golden() with { TaxLabel = "Tax" },
            "taxRate" => Golden() with { TaxRateBasisPoints = 2001 },
            "payable" => Golden() with { Totals = Golden().Totals with { Payable = new AmountRange(61.2m, 85.21m) } },
            "charge" => Golden() with { ChargeMode = ChargeMode.NoCharge, NoChargeReason = NoChargeReason.Goodwill },
            _ => Golden() with { Version = 4 },
        };

        Assert.NotEqual(EstimateDigest.Compute(Golden()), EstimateDigest.Compute(changed));
    }

    /// <summary>
    /// The same estimate in version 2, where the second line is a part (ADR 0027, F4). Only the format line and the end of each line
    /// differ. The hash was computed independently with sha256sum, as for version 1.
    /// </summary>
    private static readonly string GoldenCanonical2 = GoldenCanonical
        .Replace("digest/1", "digest/2", StringComparison.Ordinal)
        .Replace("\"40.00\",\"60.00\",\"40.00\",\"60.00\"", "\"40.00\",\"60.00\",\"40.00\",\"60.00\",-,-", StringComparison.Ordinal)
        .Replace("line=2,\"Other\"", "line=2,\"Part\"", StringComparison.Ordinal)
        .Replace("\"11.00\",\"11.00\"", "\"11.00\",\"11.00\",\"89abcdef-0123-4567-89ab-cdef01234567\",\"CBL-2\"", StringComparison.Ordinal);

    private const string GoldenDigest2 = "26528441984f0e94783425245eb03ac4983bf6ba915c30b019614994ce8ecbb7";

    private static EstimateBinding Golden2() => Golden() with
    {
        DigestVersion = 2,
        Lines =
        [
            Golden().Lines[0],
            Golden().Lines[1] with { Kind = LineKind.Part, PartId = Guid.Parse("89abcdef-0123-4567-89ab-cdef01234567"), PartSku = "CBL-2" },
        ],
    };

    [Fact]
    public void Version_2_is_pinned_by_a_golden_text_and_hash_of_its_own()
    {
        Assert.Equal(GoldenCanonical2, EstimateDigest.Canonical(Golden2()));
        Assert.Equal(GoldenDigest2, EstimateDigest.Compute(Golden2()));
    }

    [Theory]
    [InlineData(1, GoldenDigest)]
    [InlineData(2, null)]
    public void A_stored_estimate_is_verified_in_the_version_it_was_confirmed_in(int version, string? golden)
    {
        // The golden estimate as the database holds it: a draft edited twice, then confirmed.
        var binding = Golden();
        var estimate = new Estimate(GoldenId, Guid.NewGuid(), Guid.NewGuid(), binding.Number, Guid.NewGuid(), DateTimeOffset.UnixEpoch);
        estimate.EditDraft(ChargeMode.Charge, null, null);
        estimate.EditDraft(ChargeMode.Charge, null, null);
        estimate.Confirm(
            Guid.NewGuid(), DateTimeOffset.UnixEpoch, binding.ValidUntil, binding.Currency,
            new TaxTerms(binding.PricingVersion, binding.TaxMode, binding.TaxRateBasisPoints, binding.TaxLabel), binding.Totals, "stored", version);
        var lines = binding.Lines
            .Select(l => new EstimateLine(Guid.NewGuid(), estimate.TenantId, estimate.Id, l.Position, new LineDraft(l.Kind, l.Description, null, l.Quantity, l.UnitMin, l.UnitMax)))
            .ToList();

        Assert.Equal(golden ?? EstimateDigest.Compute(binding with { DigestVersion = 2 }), EstimateDigest.Compute(StoredDigest.Binding(estimate, lines)));
    }

    /// <summary>A version 2 binding with one part line, which binds the part's identity and SKU (ADR 0027, F4).</summary>
    private static EstimateBinding PartBinding(string sku, Guid partId) => Golden() with
    {
        DigestVersion = 2,
        Lines =
        [
            new DigestLine(1, LineKind.Part, "Brake pad", 2, 15m, 15m, 30m, 30m, partId, sku),
        ],
    };

    [Fact]
    public void Version_2_binds_the_part_sku_so_a_different_part_changes_the_digest() =>
        Assert.NotEqual(
            EstimateDigest.Compute(PartBinding("BRK-1", Guid.Parse("11111111-1111-1111-1111-111111111111"))),
            EstimateDigest.Compute(PartBinding("BRK-2", Guid.Parse("11111111-1111-1111-1111-111111111111"))));

    [Fact]
    public void Version_2_binds_the_part_identity_so_the_same_sku_on_another_part_changes_the_digest() =>
        Assert.NotEqual(
            EstimateDigest.Compute(PartBinding("BRK-1", Guid.Parse("11111111-1111-1111-1111-111111111111"))),
            EstimateDigest.Compute(PartBinding("BRK-1", Guid.Parse("22222222-2222-2222-2222-222222222222"))));

    [Fact]
    public void The_format_line_names_the_version_so_version_1_and_2_never_collide()
    {
        var two = EstimateDigest.Canonical(PartBinding("BRK-1", Guid.Parse("11111111-1111-1111-1111-111111111111")));
        Assert.StartsWith("format=\"snapfix-estimate-digest/2\"", two);
        Assert.StartsWith("format=\"snapfix-estimate-digest/1\"", EstimateDigest.Canonical(Golden()));
    }
}
