using Npgsql;

namespace SnapFix.Api.Modules.Shops.Persistence;

/// <summary>
/// The composite foreign key that keeps every service price in the shop's currency. It is created with
/// SQL in the Services migration, because EF Core treats a referenced key as immutable.
/// </summary>
internal static class ShopCurrencyConstraint
{
    public const string Name = "fk_services_shop_currency";

    public static bool IsViolatedBy(Exception? error) =>
        error is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation, ConstraintName: Name };
}
