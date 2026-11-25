using Npgsql;
using SnapFix.IntegrationTests.Fixtures;

namespace SnapFix.IntegrationTests.Database;

/// <summary>
/// Exercises the PostgreSQL policies directly as <c>snapfix_app</c>, bypassing every application
/// safeguard (EF query filters, SaveChanges guard). This is the "what if the app has a bug" layer.
/// </summary>
public sealed class RowLevelSecurityTests(IntegrationFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_tenant_context_no_rows_are_visible()
    {
        await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await TestShop.CreateAsync(fixture.Api.Services, Ct);

        await using var connection = await OpenAppConnectionAsync();

        Assert.Equal(0L, await ScalarAsync<long>(connection, null, "SELECT count(*) FROM shop_profiles"));
    }

    [Fact]
    public async Task With_tenant_context_only_that_tenants_rows_are_visible()
    {
        var shopA = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        await TestShop.CreateAsync(fixture.Api.Services, Ct);

        await using var connection = await OpenAppConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await SetTenantAsync(connection, transaction, shopA.TenantId);

        await using var command = new NpgsqlCommand("SELECT DISTINCT tenant_id FROM shop_profiles", connection, transaction);
        var visibleTenants = new List<Guid>();
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                visibleTenants.Add(reader.GetGuid(0));
            }
        }

        Assert.Equal([shopA.TenantId], visibleTenants);
    }

    [Fact]
    public async Task Insert_for_another_tenant_is_rejected_by_policy()
    {
        var shopA = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var shopB = await TestShop.CreateAsync(fixture.Api.Services, Ct);

        await using var connection = await OpenAppConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await SetTenantAsync(connection, transaction, shopA.TenantId);

        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO shop_profiles (id, tenant_id, name, time_zone, currency, locale)
            VALUES (@id, @tenant, 'Intruder', 'UTC', 'EUR', 'en')
            """, connection, transaction);
        insert.Parameters.AddWithValue("id", Guid.NewGuid());
        insert.Parameters.AddWithValue("tenant", shopB.TenantId);

        var error = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task Update_cannot_move_a_row_to_another_tenant()
    {
        var shopA = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var shopB = await TestShop.CreateAsync(fixture.Api.Services, Ct);

        await using var connection = await OpenAppConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await SetTenantAsync(connection, transaction, shopA.TenantId);

        await using var update = new NpgsqlCommand("UPDATE shop_profiles SET tenant_id = @other", connection, transaction);
        update.Parameters.AddWithValue("other", shopB.TenantId);

        var error = await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task Tenant_setting_does_not_leak_through_a_pooled_connection()
    {
        var shopA = await TestShop.CreateAsync(fixture.Api.Services, Ct);
        var shopB = await TestShop.CreateAsync(fixture.Api.Services, Ct);

        // A pool of exactly one connection guarantees every step below reuses the same backend.
        await using var dataSource = NpgsqlDataSource.Create(fixture.AppConnectionString(maxPoolSize: 1));

        int backendPid;
        await using (var connection = await dataSource.OpenConnectionAsync(Ct))
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await SetTenantAsync(connection, transaction, shopA.TenantId);
            backendPid = await ScalarAsync<int>(connection, transaction, "SELECT pg_backend_pid()");
            Assert.Equal(1L, await ScalarAsync<long>(connection, transaction, "SELECT count(*) FROM shop_profiles"));
            await transaction.CommitAsync(Ct);
        }

        await using (var connection = await dataSource.OpenConnectionAsync(Ct))
        {
            Assert.Equal(backendPid, await ScalarAsync<int>(connection, null, "SELECT pg_backend_pid()"));
            Assert.Equal(0L, await ScalarAsync<long>(connection, null, "SELECT count(*) FROM shop_profiles"));
        }

        await using (var connection = await dataSource.OpenConnectionAsync(Ct))
        await using (var transaction = await connection.BeginTransactionAsync(Ct))
        {
            await SetTenantAsync(connection, transaction, shopB.TenantId);
            Assert.Equal(backendPid, await ScalarAsync<int>(connection, transaction, "SELECT pg_backend_pid()"));
            Assert.Equal(
                shopB.TenantId,
                await ScalarAsync<Guid>(connection, transaction, "SELECT tenant_id FROM shop_profiles"));
        }
    }

    private Task<NpgsqlConnection> OpenAppConnectionAsync() =>
        OpenAsync(fixture.AppConnectionString());

    private static async Task<NpgsqlConnection> OpenAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    /// <summary>The same statement <c>TenantUnitOfWork</c> issues: transaction-local tenant setting.</summary>
    private static async Task SetTenantAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId)
    {
        await using var command = new NpgsqlCommand(
            "SELECT set_config('app.tenant_id', @tenant, true)", connection, transaction);
        command.Parameters.AddWithValue("tenant", tenantId.ToString());
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }
}
