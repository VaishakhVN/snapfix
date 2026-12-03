using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SnapFix.Api.Infrastructure.Jobs;
using SnapFix.Api.Modules.Conversations;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Security;

/// <summary>
/// Background work must not receive <c>HttpContext</c>, however deep in its constructors (ADR 0005, section 6). Uses the
/// API's real registrations. Factories cannot be inspected, so an interface made by one counts as every implementation.
/// </summary>
public sealed class HandlerDependencyTests(IntegrationFixture fixture)
{
    [Fact]
    public async Task Handlers_and_ingestion_receive_nothing_from_HTTP()
    {
        var services = await RegisteredServicesAsync();
        var handlers = services.Select(d => d.ImplementationInstance).OfType<JobHandlerRegistration>()
            .Select(r => r.HandlerType).ToList();

        Assert.NotEmpty(handlers);
        Assert.Empty(handlers.Append(typeof(IngestInboundMessage)).SelectMany(h => Violations(h, services)));
    }

    [Theory]
    [InlineData(typeof(Clean), false)]
    [InlineData(typeof(Direct), true)]
    [InlineData(typeof(ThroughClass), true)]
    [InlineData(typeof(ThroughInterface), true)]
    [InlineData(typeof(ThroughFactory), true)]
    [InlineData(typeof(ThroughMany), true)]
    [InlineData(typeof(Locator), true)]
    public async Task The_rule_catches_each_way_of_receiving_it_and_nothing_else(Type type, bool isViolation)
    {
        IServiceCollection services = new ServiceCollection();
        foreach (var descriptor in await RegisteredServicesAsync())
        {
            services.Add(descriptor);
        }

        services.AddScoped<Direct>().AddScoped<IRegistered, Registered>().AddScoped<IMade>(_ => new Made(null!));

        Assert.Equal(isViolation, Violations(type, services).Count > 0);
    }

    private async Task<IReadOnlyList<ServiceDescriptor>> RegisteredServicesAsync()
    {
        ServiceDescriptor[] captured = [];
        await using var api = new SnapFixApiFactory(fixture.AppConnectionString());
        await using var capturing = api.WithWebHostBuilder(b => b.ConfigureTestServices(s => captured = [.. s]));
        _ = capturing.Services;
        return captured;
    }

    private static List<string> Violations(Type root, IEnumerable<ServiceDescriptor> services)
    {
        var lookup = services.Where(d => !d.IsKeyedService).ToLookup(d => d.ServiceType);
        var seen = new HashSet<Type>();
        var violations = new List<string>();
        Visit(root, root.Name);
        return violations;

        void Visit(Type type, string path)
        {
            if (!seen.Add(type))
            {
                return;
            }

            foreach (var argument in type.GetGenericArguments())
            {
                Visit(argument, $"{path}<{argument.Name}>");
            }

            // A locator could hand out anything, unseen.
            if (type.Namespace?.StartsWith("Microsoft.AspNetCore.Http", StringComparison.Ordinal) == true
                || type == typeof(IServiceProvider)
                || type == typeof(IServiceScopeFactory))
            {
                violations.Add(path);
                return;
            }

            if (type.Assembly != typeof(IJobHandler).Assembly && type.Assembly != typeof(HandlerDependencyTests).Assembly)
            {
                return;
            }

            var implementations = lookup[type].Select(d => d.ImplementationType ?? d.ImplementationInstance?.GetType()).ToList();
            if (type.IsInterface && (implementations.Count == 0 || implementations.Contains(null)))
            {
                implementations.AddRange(type.Assembly.GetTypes().Where(t => t.IsClass && type.IsAssignableFrom(t)));
            }

            foreach (var implementation in implementations.OfType<Type>())
            {
                Visit(implementation, $"{path} > {implementation.Name}");
            }

            foreach (var parameter in type.GetConstructors().SelectMany(c => c.GetParameters()))
            {
                Visit(parameter.ParameterType, $"{path} > {parameter.ParameterType.Name}");
            }
        }
    }

    public interface IRegistered;

    public interface IMade;

    public sealed class Registered(IHttpContextAccessor accessor) : IRegistered
    {
        public object Value => accessor;
    }

    public sealed class Made(IHttpContextAccessor accessor) : IMade
    {
        public object Value => accessor;
    }

    public sealed class Clean(JobEnqueuer jobs)
    {
        public object Value => jobs;
    }

    public sealed class Direct(IHttpContextAccessor accessor)
    {
        public object Value => accessor;
    }

    public sealed class ThroughClass(Direct direct)
    {
        public object Value => direct;
    }

    public sealed class ThroughInterface(IRegistered registered)
    {
        public object Value => registered;
    }

    public sealed class ThroughFactory(IMade made)
    {
        public object Value => made;
    }

    public sealed class ThroughMany(IEnumerable<IRegistered> all)
    {
        public object Value => all;
    }

    public sealed class Locator(IServiceProvider services)
    {
        public object Value => services;
    }
}
