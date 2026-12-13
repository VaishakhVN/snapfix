namespace SnapFix.Api.Modules.Identity.Contracts;

/// <summary>Whether an account is one of the shop's counter devices (ADR 0013, section 1). Estimates asks before it names a device.</summary>
public interface ICounterDevices
{
    /// <summary>True when the account belongs to the caller's shop, is enabled, and its only role is Counter.</summary>
    Task<bool> IsCounterDeviceAsync(Guid userId, CancellationToken cancellationToken);
}
