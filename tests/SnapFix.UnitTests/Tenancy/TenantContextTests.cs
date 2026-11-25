using SnapFix.Api.Infrastructure.Tenancy;

namespace SnapFix.UnitTests.Tenancy;

public sealed class TenantContextTests
{
    [Fact]
    public void Reading_the_tenant_before_it_is_set_throws()
    {
        var context = new TenantContext();

        Assert.False(context.IsSet);
        Assert.Throws<InvalidOperationException>(() => context.TenantId);
    }

    [Fact]
    public void Tenant_can_be_set_once()
    {
        var context = new TenantContext();
        var tenantId = Guid.NewGuid();

        context.Set(tenantId);

        Assert.True(context.IsSet);
        Assert.Equal(tenantId, context.TenantId);
    }

    [Fact]
    public void Tenant_cannot_be_changed_once_set()
    {
        var context = new TenantContext();
        context.Set(Guid.NewGuid());

        Assert.Throws<InvalidOperationException>(() => context.Set(Guid.NewGuid()));
    }

    [Fact]
    public void Empty_tenant_id_is_rejected()
    {
        var context = new TenantContext();

        Assert.Throws<ArgumentException>(() => context.Set(Guid.Empty));
        Assert.False(context.IsSet);
    }
}
