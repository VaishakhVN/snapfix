using System.Linq.Expressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SnapFix.Api.Infrastructure.Tenancy;
using SnapFix.Api.Modules.Estimates.Domain;
using SnapFix.Api.Modules.Identity;
using SnapFix.Api.Modules.Inventory.Domain;
using SnapFix.Api.Modules.Shops.Domain;
using SnapFix.Api.Modules.WorkOrders.Domain;

namespace SnapFix.Api.Infrastructure.Persistence;

/// <summary>
/// The single EF Core context for the modular monolith. Modules contribute mappings through
/// <see cref="IEntityTypeConfiguration{TEntity}"/> classes. This is the one infrastructure type
/// allowed to know every module's entities: it is the persistence composition root.
/// </summary>
public class AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenantContext)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    /// <summary>Referenced by the tenant query filters; evaluated per context instance.</summary>
    internal Guid CurrentTenantId => tenantContext.IsSet ? tenantContext.TenantId : Guid.Empty;

    public DbSet<Tenant> Tenants => Set<Tenant>();

    public DbSet<ShopProfile> ShopProfiles => Set<ShopProfile>();

    public DbSet<ShopSchedule> ShopSchedules => Set<ShopSchedule>();

    public DbSet<OpeningPeriodRow> OpeningPeriods => Set<OpeningPeriodRow>();

    public DbSet<ShopClosure> ShopClosures => Set<ShopClosure>();

    public DbSet<ClosureChange> ClosureChanges => Set<ClosureChange>();

    public DbSet<ShopService> ShopServices => Set<ShopService>();

    public DbSet<Estimate> Estimates => Set<Estimate>();

    public DbSet<EstimateLine> EstimateLines => Set<EstimateLine>();

    public DbSet<EstimatePartDemand> EstimatePartDemands => Set<EstimatePartDemand>();

    public DbSet<PricingTerms> ShopPricingTerms => Set<PricingTerms>();

    public DbSet<PricingTermsChange> ShopPricingTermsChanges => Set<PricingTermsChange>();

    public DbSet<CounterApprovalSession> CounterApprovalSessions => Set<CounterApprovalSession>();

    public DbSet<EstimateDecision> EstimateDecisions => Set<EstimateDecision>();

    public DbSet<Part> Parts => Set<Part>();

    public DbSet<StockBalance> StockBalances => Set<StockBalance>();

    public DbSet<StockMovement> StockMovements => Set<StockMovement>();

    public static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history"))
            .UseSnakeCaseNamingConvention();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // Part references are wired here, the persistence composition root, so that no module's configuration names another module's
        // types (ArchitectureTests). A part line and an estimate demand name a part of their own shop (ADR 0027, decision 14).
        builder.Entity<EstimateLine>().HasOne<Part>().WithMany()
            .HasPrincipalKey(p => new { p.TenantId, p.Id })
            .HasForeignKey(l => new { l.TenantId, l.PartId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<EstimatePartDemand>().HasOne<Part>().WithMany()
            .HasPrincipalKey(p => new { p.TenantId, p.Id })
            .HasForeignKey(d => new { d.TenantId, d.PartId })
            .OnDelete(DeleteBehavior.Restrict);

        // A movement for a work order names that work order's own estimate, and a use names a line of that estimate (ADR 0027, F10).
        // A part event on the timeline names a movement of its own shop (D16).
        builder.Entity<StockMovement>().HasOne<Estimate>().WithMany()
            .HasPrincipalKey(e => new { e.TenantId, e.Id, e.WorkOrderId })
            .HasForeignKey(m => new { m.TenantId, m.EstimateId, m.WorkOrderId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<StockMovement>().HasOne<EstimateLine>().WithMany()
            .HasPrincipalKey(l => new { l.TenantId, l.Id, l.EstimateId })
            .HasForeignKey(m => new { m.TenantId, m.EstimateLineId, m.EstimateId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<WorkOrderEvent>().HasOne<StockMovement>().WithMany()
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .HasForeignKey(e => new { e.TenantId, e.PartMovementId })
            .OnDelete(DeleteBehavior.Restrict);

        // Users are platform-level rows (login happens before a tenant is known), but each one
        // belongs to exactly one shop.
        builder.Entity<ApplicationUser>(user =>
        {
            user.ToTable("users");
            user.HasOne<Tenant>().WithMany().HasForeignKey(u => u.TenantId).OnDelete(DeleteBehavior.Restrict);
            user.HasIndex(u => u.TenantId);
        });

        // Identity hard-codes PascalCase "AspNet*" table names; keep the schema consistently snake_case.
        builder.Entity<IdentityRole<Guid>>().ToTable("roles");
        builder.Entity<IdentityUserRole<Guid>>().ToTable("user_roles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("role_claims");

        ApplyTenantQueryFilters(builder);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceTenantOwnership();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceTenantOwnership();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void ApplyTenantQueryFilters(ModelBuilder builder)
    {
        foreach (var entityType in builder.Model.GetEntityTypes()
                     .Where(t => typeof(ITenantOwned).IsAssignableFrom(t.ClrType)))
        {
            // e => e.TenantId == this.CurrentTenantId
            var entity = Expression.Parameter(entityType.ClrType, "e");
            var filter = Expression.Lambda(
                Expression.Equal(
                    Expression.Property(entity, nameof(ITenantOwned.TenantId)),
                    Expression.Property(Expression.Constant(this), nameof(CurrentTenantId))),
                entity);
            builder.Entity(entityType.ClrType).HasQueryFilter(filter);
        }
    }

    /// <summary>
    /// Application-level guard that mirrors the database's WITH CHECK policy, so a bug surfaces
    /// as a clear exception rather than a PostgreSQL policy violation.
    /// </summary>
    private void EnforceTenantOwnership()
    {
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            switch (entry.State)
            {
                case EntityState.Added when entry.Entity.TenantId != tenantContext.TenantId:
                    throw new InvalidOperationException(
                        $"Cannot add {entry.Metadata.ClrType.Name} for a tenant other than the current one.");
                case EntityState.Modified when entry.Property(e => e.TenantId).IsModified:
                    throw new InvalidOperationException(
                        $"The tenant of an existing {entry.Metadata.ClrType.Name} cannot be changed.");
            }
        }
    }
}
