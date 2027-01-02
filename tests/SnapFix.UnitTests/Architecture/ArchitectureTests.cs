using System.Reflection;
using NetArchTest.Rules;
using SnapFix.Api.Infrastructure.Persistence;

namespace SnapFix.UnitTests.Architecture;

/// <summary>
/// Enforces the modular-monolith boundaries. Modules live in one project for simplicity, so
/// these tests stand in for the compile-time checks that separate projects would give.
/// </summary>
public sealed class ArchitectureTests
{
    private const string Root = "SnapFix.Api";
    private const string ModulesNamespace = Root + ".Modules";
    private static readonly Assembly Api = typeof(AppDbContext).Assembly;

    public static TheoryData<string, string> ModulePairs()
    {
        var modules = ModuleNames();
        var data = new TheoryData<string, string>();
        foreach (var from in modules)
        {
            foreach (var to in modules.Where(m => m != from))
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    [Fact]
    public void Expected_modules_exist() =>
        Assert.Equal(["Assistant", "Conversations", "Estimates", "Identity", "Inventory", "Scheduling", "Shops", "WorkOrders"], ModuleNames());

    [Theory]
    [MemberData(nameof(ModulePairs))]
    public void Modules_only_use_other_modules_through_their_contracts(string from, string to)
    {
        // Full names of the target module's internal types (everything outside its Contracts namespace).
        var internals = Api.GetTypes()
            .Where(t => t.Namespace is { } ns
                        && (ns == $"{ModulesNamespace}.{to}" || ns.StartsWith($"{ModulesNamespace}.{to}.", StringComparison.Ordinal))
                        && !ns.StartsWith($"{ModulesNamespace}.{to}.Contracts", StringComparison.Ordinal))
            .Select(t => t.FullName!)
            .ToArray();

        var result = Types.InAssembly(Api)
            .That().ResideInNamespace($"{ModulesNamespace}.{from}")
            .ShouldNot().HaveDependencyOnAny(internals)
            .GetResult();

        Assert.True(result.IsSuccessful, Describe($"{from} must only use {to}.Contracts", result));
    }

    [Fact]
    public void Infrastructure_does_not_depend_on_modules_except_the_persistence_composition_root()
    {
        var result = Types.InAssembly(Api)
            .That().ResideInNamespace($"{Root}.Infrastructure")
            .And().DoNotResideInNamespace($"{Root}.Infrastructure.Persistence")
            .ShouldNot().HaveDependencyOn(ModulesNamespace)
            .GetResult();

        Assert.True(result.IsSuccessful, Describe("Infrastructure must not depend on modules", result));
    }

    [Fact]
    public void Domain_types_do_not_depend_on_web_or_persistence_frameworks()
    {
        var result = Types.InAssembly(Api)
            .That().ResideInNamespaceMatching(@"^SnapFix\.Api\.Modules\.\w+\.Domain")
            .ShouldNot().HaveDependencyOnAny("Microsoft.AspNetCore", "Microsoft.EntityFrameworkCore", "Npgsql")
            .GetResult();

        Assert.True(result.IsSuccessful, Describe("Domain types must be framework-free", result));
    }

    private static string[] ModuleNames() => Api.GetTypes()
        .Select(t => t.Namespace)
        .OfType<string>()
        .Where(ns => ns.StartsWith(ModulesNamespace + ".", StringComparison.Ordinal))
        .Select(ns => ns[(ModulesNamespace.Length + 1)..].Split('.')[0])
        .Distinct()
        .Order(StringComparer.Ordinal)
        .ToArray();

    private static string Describe(string rule, NetArchTest.Rules.TestResult result) =>
        $"{rule}. Violations: {string.Join(", ", result.FailingTypeNames ?? [])}";
}
