namespace SnapFix.Api.Modules.Identity.Contracts;

/// <summary>Who this shop's people are.</summary>
public interface IStaffDirectory
{
    /// <summary>Email addresses by user. Leaves out whoever is not one of this shop's users.</summary>
    Task<IReadOnlyDictionary<Guid, string>> ReadEmailsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    /// <summary>
    /// The shop's owner and staff accounts that may be given work: not disabled, not on a temporary password (ADR 0019), and
    /// never a counter device (ADR 0013). Ordered by email.
    /// </summary>
    Task<IReadOnlyList<AssignableStaff>> ReadAssignableAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Whether the account may be given work, and if so, holds its row shared until the transaction ends. A concurrent disable
    /// waits for, or is waited for by, the assignment (ADR 0025, decision 5).
    /// </summary>
    Task<bool> TryLockAssignableAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>A person who may be given work: an owner or staff account of this shop.</summary>
/// <param name="Id">The account.</param>
/// <param name="Email">Its email address, which is how staff tell accounts apart.</param>
/// <param name="Role">Owner or Staff.</param>
public sealed record AssignableStaff(Guid Id, string Email, string Role);
