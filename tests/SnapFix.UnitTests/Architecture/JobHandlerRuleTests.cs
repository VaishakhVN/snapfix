using System.Reflection;
using Microsoft.AspNetCore.Http;
using NetArchTest.Rules;
using SnapFix.Api.Infrastructure.Jobs;

namespace SnapFix.UnitTests.Architecture;

/// <summary>
/// Background work must not depend on <c>HttpContext</c>, so that it can move to a separate worker host
/// (ADR 0001; deferred from Milestone 1 as deviation D3).
/// </summary>
public sealed class JobHandlerRuleTests
{
    [Fact]
    public void Job_handlers_do_not_reference_HttpContext() =>
        Assert.Empty(HandlerViolations(typeof(IJobHandler).Assembly));

    [Fact]
    public void The_job_infrastructure_does_not_reference_HttpContext()
    {
        var result = Types.InAssembly(typeof(IJobHandler).Assembly)
            .That().ResideInNamespace("SnapFix.Api.Infrastructure.Jobs")
            .ShouldNot().HaveDependencyOn("Microsoft.AspNetCore.Http")
            .GetResult();

        Assert.True(result.IsSuccessful, string.Join(", ", result.FailingTypeNames ?? []));
    }

    /// <summary>The API has no handlers until the next steps, so the rule is proved on deliberate ones.</summary>
    [Fact]
    public void The_rule_catches_each_way_of_reaching_HttpContext_and_nothing_else()
    {
        var violations = HandlerViolations(typeof(JobHandlerRuleTests).Assembly);

        Assert.Equal(
            [nameof(AccessorHandler), nameof(AsyncBodyHandler), nameof(InheritedHandler), nameof(LambdaHandler)],
            violations.Select(v => v.Split('.', '+', '/')[^1]).Order(StringComparer.Ordinal));
    }

    private static List<string> HandlerViolations(Assembly assembly)
    {
        // By reflection: NetArchTest's ImplementInterface misses a handler that inherits the interface.
        var handlers = assembly.GetTypes().Where(t => typeof(IJobHandler).IsAssignableFrom(t)).ToHashSet();
        var violations = Types.InAssembly(assembly)
            .ShouldNot().HaveDependencyOn("Microsoft.AspNetCore.Http")
            .GetResult().FailingTypes ?? [];
        return [.. violations.Where(handlers.Contains).Select(t => t.FullName!)];
    }

    internal abstract class HandlerBase : IJobHandler
    {
        public virtual Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken) =>
            Task.FromResult<JobCompletion>(_ => Task.CompletedTask);

        public Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken) =>
            Task.FromResult<JobCompletion>(_ => Task.CompletedTask);
    }

    internal sealed class CleanHandler : HandlerBase;

    internal sealed class AccessorHandler(IHttpContextAccessor accessor) : IJobHandler
    {
        public Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken) =>
            Task.FromResult<JobCompletion>(_ => Task.FromResult(accessor));

        public Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken) =>
            HandleAsync(job, cancellationToken);
    }

    internal sealed class AsyncBodyHandler : IJobHandler
    {
        public async Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken)
        {
            await Task.Yield();
            var context = new DefaultHttpContext();
            return _ => Task.FromResult(context.TraceIdentifier);
        }

        public Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken) =>
            HandleAsync(job, cancellationToken);
    }

    internal sealed class LambdaHandler : IJobHandler
    {
        public Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken) =>
            Task.FromResult<JobCompletion>(_ => Task.FromResult(new DefaultHttpContext()));

        public Task<JobCompletion> DeadLetterAsync(JobContext job, CancellationToken cancellationToken) =>
            HandleAsync(job, cancellationToken);
    }

    internal sealed class InheritedHandler : HandlerBase
    {
        public override Task<JobCompletion> HandleAsync(JobContext job, CancellationToken cancellationToken) =>
            Task.FromResult<JobCompletion>(_ => Task.FromResult(new DefaultHttpContext()));
    }
}
