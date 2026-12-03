using Npgsql;

namespace SnapFix.IntegrationTests.Fixtures;

/// <summary>Reads and writes past the API, as the app role inside a tenant's transaction.</summary>
internal static class TenantDatabase
{
    /// <summary>A connection with an open transaction for the tenant. Disposing it rolls back.</summary>
    public static async Task<NpgsqlConnection> OpenTenantTransactionAsync(
        this IntegrationFixture fixture, Guid tenantId, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(cancellationToken);
        await connection.ExecuteAsync("BEGIN", cancellationToken);
        await using var command = new NpgsqlCommand("SELECT set_config('app.tenant_id', @tenant, true)", connection);
        command.Parameters.AddWithValue("tenant", tenantId.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken);
        return connection;
    }

    public static async Task<string> ReadAsTenantAsync(
        this IntegrationFixture fixture, Guid tenantId, string sql, CancellationToken cancellationToken)
    {
        await using var connection = await fixture.OpenTenantTransactionAsync(tenantId, cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    public static async Task ExecuteAsync(
        this NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Waits until PostgreSQL reports a session blocked by this one, so a race is not left to timing.</summary>
    public static async Task WaitUntilBlockedByAsync(
        this IntegrationFixture fixture, NpgsqlConnection blocker, Task request, CancellationToken cancellationToken)
    {
        await using var observer = new NpgsqlConnection(fixture.AppConnectionString());
        await observer.OpenAsync(cancellationToken);
        for (var attempt = 0; attempt < 200; attempt++)
        {
            await using var command = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE @pid = ANY (pg_blocking_pids(pid)))", observer);
            command.Parameters.AddWithValue("pid", blocker.ProcessID);
            if ((bool)(await command.ExecuteScalarAsync(cancellationToken))!)
            {
                return;
            }

            Assert.False(request.IsCompleted, "The request finished without waiting for the row lock.");
            await Task.Delay(25, cancellationToken);
        }

        Assert.Fail("The request never waited for the row lock.");
    }
}
