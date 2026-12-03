namespace SnapFix.Api.Infrastructure.Tenancy;

/// <summary>
/// Endpoint filter that wraps a tenant-scoped endpoint in a <see cref="TenantUnitOfWork"/>.
/// Commits on success; rolls back on an error result or an exception. A GET gets one read-only snapshot.
/// </summary>
/// <remarks>
/// Dependencies are resolved from <c>RequestServices</c> on purpose: endpoint filters are
/// created once per endpoint, so constructor-injected scoped services would be captured from
/// the root provider.
/// </remarks>
public sealed class TenantUnitOfWorkFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var tenant = http.RequestServices.GetRequiredService<ITenantContext>();
        if (!tenant.IsSet)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "This account is not associated with a shop.");
        }

        var unitOfWork = http.RequestServices.GetRequiredService<TenantUnitOfWork>();
        await using var transaction = HttpMethods.IsGet(http.Request.Method)
            ? await unitOfWork.BeginReadOnlyAsync(http.RequestAborted)
            : await unitOfWork.BeginAsync(http.RequestAborted);

        var result = await next(context);

        if (IsFailure(result))
        {
            await transaction.RollbackAsync(http.RequestAborted);
        }
        else
        {
            await transaction.CommitAsync(http.RequestAborted);
        }

        return result;
    }

    private static bool IsFailure(object? result) => result switch
    {
        INestedHttpResult nested => IsFailure(nested.Result),
        IStatusCodeHttpResult { StatusCode: >= 400 } => true,
        _ => false,
    };
}
