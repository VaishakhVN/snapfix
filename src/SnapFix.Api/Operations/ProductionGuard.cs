namespace SnapFix.Api.Operations;

/// <summary>
/// Settings for local development and tests only. Outside Development and Testing, the API refuses to start with any of
/// them, and says which. It names the settings, never their values. The counter's own gate (Counter:HazardWordingReviewed,
/// ADR 0013) stays where it is and is not relaxed here.
/// </summary>
public static class ProductionGuard
{
    public const string DataProtectionKeysPath = "DataProtection:KeysPath";

    /// <summary>Azurite's published development key, which anyone can read.</summary>
    public const string PublishedAzuriteKey =
        "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";

    public static bool Applies(IHostEnvironment environment) =>
        !environment.IsDevelopment() && !environment.IsEnvironment("Testing");

    /// <summary>What is wrong, one sentence each. Empty if nothing is. HTTPS is checked too (TlsCertificateCheck).</summary>
    public static IReadOnlyList<string> Check(IConfiguration configuration, DateTimeOffset now)
    {
        var problems = new List<string>();
        void MustBeOff(string key, string reason)
        {
            if (IsOn(configuration[key]))
            {
                problems.Add($"{key} must be off: {reason}");
            }
        }

        MustBeOff("Seed:Enabled", "the demo seeder creates accounts with a published password.");
        MustBeOff("Simulator:Enabled", "the simulator writes as any customer.");
        MustBeOff("Security:AllowAntiforgeryOverHttp", "sign-in protection needs HTTPS.");
        MustBeOff("Storage:AllowHttpLinks", "photo links need HTTPS.");
        MustBeOff("Assistant:Anthropic:LiveAccess", "no live AI provider is approved.");

        if (!string.IsNullOrWhiteSpace(configuration["Assistant:Provider"]))
        {
            problems.Add(
                "Assistant:Provider must be empty: no assistant provider, scripted or live, may answer customers here.");
        }

        var hosts = configuration["AllowedHosts"];
        if (string.IsNullOrWhiteSpace(hosts) || hosts.Split(';').Any(host => host.Trim() is "*" or ""))
        {
            problems.Add("AllowedHosts must list the shop's host names, and not '*'.");
        }

        var keys = configuration[DataProtectionKeysPath];
        if (string.IsNullOrWhiteSpace(keys) || !Path.IsPathRooted(keys))
        {
            problems.Add($"{DataProtectionKeysPath} must be an absolute path on persistent storage, so that sign-ins survive a restart.");
        }

        if (configuration["Storage:AccountKey"] == PublishedAzuriteKey)
        {
            problems.Add("Storage:AccountKey must not be Azurite's published development key.");
        }

        problems.AddRange(TlsCertificateCheck.Check(configuration, now));
        return problems;
    }

    /// <summary>A value that is not a boolean counts as on: a typo must not turn a check off.</summary>
    private static bool IsOn(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !(bool.TryParse(value, out var on) && !on);
}
