using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using NetArchTest.Rules;
using SnapFix.Api.Development;
using SnapFix.Api.Infrastructure.Persistence;
using SnapFix.Api.Modules.Conversations;
using SnapFix.Api.Modules.Conversations.Domain;
using SnapFix.Api.Modules.Conversations.Persistence;

namespace SnapFix.UnitTests.Architecture;

/// <summary>Rules for inbound messages (ADR 0005, sections 2 and 6).</summary>
public sealed class InboundMessageArchitectureTests
{
    private const string Http = "Microsoft.AspNetCore.Http";
    private static readonly Assembly Api = typeof(AppDbContext).Assembly;

    [Fact]
    public void Ingestion_does_not_reference_HttpContext() =>
        Assert.DoesNotContain(typeof(IngestInboundMessage), Users(Api, Http));

    [Fact]
    public void The_HttpContext_rule_catches_each_way_of_reaching_it_and_nothing_else()
    {
        var users = Users(typeof(InboundMessageArchitectureTests).Assembly, Http);

        Assert.Contains(typeof(InField), users);
        Assert.Contains(typeof(InAsyncBody), users);
        Assert.Contains(typeof(InLambda), users);
        Assert.DoesNotContain(typeof(Clean), users);
    }

    /// <summary>Nothing else may use the table, so nothing else can choose a tenant with it.</summary>
    [Fact]
    public void Only_the_directory_and_provisioning_use_channel_endpoints()
    {
        Type[] allowed =
        [
            typeof(ChannelEndpoint),
            typeof(ChannelEndpointDirectory),
            typeof(ChannelEndpointConfiguration),
            typeof(ConversationTenantConfiguration),
            typeof(ShopProvisioner), // adds a new shop's endpoint
        ];

        var users = Users(Api, typeof(ChannelEndpoint).FullName!).Select(Outermost).ToHashSet();

        Assert.Empty(users.Except(allowed));
        Assert.Contains(typeof(ShopProvisioner), users); // proves that an async body is seen
    }

    [Fact]
    public void No_SQL_outside_the_migrations_names_channel_endpoints()
    {
        var root = SourceDirectory();
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("obj/", StringComparison.Ordinal)
                && !f.StartsWith("bin/", StringComparison.Ordinal)
                && !f.StartsWith("Infrastructure/Persistence/Migrations/", StringComparison.Ordinal)
                && File.ReadLines(Path.Combine(root, f)).Any(l =>
                    l.Contains("channel_endpoints", StringComparison.OrdinalIgnoreCase)
                    && !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        Assert.Equal(["Modules/Conversations/Persistence/ConversationsEntityConfigurations.cs"], files);
    }

    private static Type Outermost(Type type) => type.DeclaringType is { } outer ? Outermost(outer) : type;

    private static IReadOnlyList<Type> Users(Assembly assembly, string dependency) =>
        Types.InAssembly(assembly).ShouldNot().HaveDependencyOn(dependency).GetResult().FailingTypes ?? [];

    private static string SourceDirectory([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "../../../src/SnapFix.Api"));

    internal sealed class Clean;

    internal sealed class InField(IHttpContextAccessor accessor)
    {
        public object Value => accessor;
    }

    internal sealed class InAsyncBody
    {
        public static async Task<object> RunAsync()
        {
            await Task.Yield();
            return new DefaultHttpContext();
        }
    }

    internal sealed class InLambda
    {
        public static Func<object> Create() => static () => new DefaultHttpContext();
    }
}
