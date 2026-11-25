using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Api;

/// <summary>
/// Keeps <c>web/openapi/snapfix.v1.json</c> (the input for the generated TypeScript types) in
/// sync with the real API. If this fails after an intended API change, regenerate with:
/// <c>UPDATE_OPENAPI_SNAPSHOT=1 dotnet test --filter OpenApiContractTests</c>, then
/// <c>npm run gen:api</c> in <c>web/</c>.
/// </summary>
public sealed class OpenApiContractTests(IntegrationFixture fixture)
{
    private static readonly string SnapshotPath = IntegrationFixture.RepoPath("web/openapi/snapfix.v1.json");

    [Fact]
    public async Task Committed_openapi_document_matches_the_api()
    {
        using var client = fixture.Api.CreateClient();
        var actual = Normalize(await client.GetStringAsync("/openapi/v1.json", TestContext.Current.CancellationToken));

        if (Environment.GetEnvironmentVariable("UPDATE_OPENAPI_SNAPSHOT") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SnapshotPath)!);
            await File.WriteAllTextAsync(SnapshotPath, actual, TestContext.Current.CancellationToken);
            return;
        }

        Assert.True(File.Exists(SnapshotPath), $"Missing {SnapshotPath}. Run with UPDATE_OPENAPI_SNAPSHOT=1 to create it.");
        var expected = Normalize(await File.ReadAllTextAsync(SnapshotPath, TestContext.Current.CancellationToken));
        Assert.Equal(expected, actual);
    }

    private static string Normalize(string json) => json.ReplaceLineEndings("\n").TrimEnd() + "\n";
}
