namespace SnapFix.Api.Modules.Identity.Contracts;

/// <summary>Who this shop's people are.</summary>
public interface IStaffDirectory
{
    /// <summary>Email addresses by user. Leaves out whoever is not one of this shop's users.</summary>
    Task<IReadOnlyDictionary<Guid, string>> ReadEmailsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}
