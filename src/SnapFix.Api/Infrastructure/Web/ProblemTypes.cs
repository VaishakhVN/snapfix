namespace SnapFix.Api.Infrastructure.Web;

/// <summary>Stable problem types that clients use to choose a recovery.</summary>
public static class ProblemTypes
{
    /// <summary>The edit was based on an older version of an existing resource.</summary>
    public const string StaleEdit = "urn:snapfix:problem:stale-edit";

    /// <summary>The shop's currency cannot change while a service has a price.</summary>
    public const string CurrencyInUse = "urn:snapfix:problem:currency-in-use";

    /// <summary>A price was entered in a currency that is not the shop's current one.</summary>
    public const string CurrencyChanged = "urn:snapfix:problem:currency-changed";

    /// <summary>The customer opted out, so the shop may not reply.</summary>
    public const string ContactOptedOut = "urn:snapfix:problem:contact-opted-out";

    /// <summary>The client's ID for a reply was used for a different one.</summary>
    public const string ReplyIdReused = "urn:snapfix:problem:reply-id-reused";

    /// <summary>The proposal was already decided another way.</summary>
    public const string ProposalDecided = "urn:snapfix:problem:proposal-decided";

    /// <summary>The selected service is archived or unknown. Select another.</summary>
    public const string ServiceUnavailable = "urn:snapfix:problem:service-unavailable";

    /// <summary>The selected interval is not available now. Select another.</summary>
    public const string SlotUnavailable = "urn:snapfix:problem:slot-unavailable";

    /// <summary>The service is no longer as staff saw it. <c>currentTerms</c> has what it is.</summary>
    public const string TermsChanged = "urn:snapfix:problem:terms-changed";

    /// <summary>The selection differs from what the customer saw and needs explicit acceptance.</summary>
    public const string ChangesNotAccepted = "urn:snapfix:problem:changes-not-accepted";

    /// <summary>The shop's stored configuration is faulty. A server-side data problem, never "closed".</summary>
    public const string ShopConfiguration = "urn:snapfix:problem:shop-configuration";

    /// <summary>The counter session is not at a stage that allows this, or its request was already submitted (ADR 0013).</summary>
    public const string CounterStage = "urn:snapfix:problem:counter-stage";

    /// <summary>The appointment was cancelled, so it cannot be checked in (ADR 0024).</summary>
    public const string AppointmentCancelled = "urn:snapfix:problem:appointment-cancelled";

    /// <summary>The intake changed after staff reviewed it; the review must be made again (ADR 0024).</summary>
    public const string IntakeChanged = "urn:snapfix:problem:intake-changed";

    /// <summary>No device is recorded, so the work order cannot be made (ADR 0024).</summary>
    public const string DeviceMissing = "urn:snapfix:problem:device-missing";

    /// <summary>The appointment already has a work order from another review (ADR 0024).</summary>
    public const string AlreadyCheckedIn = "urn:snapfix:problem:already-checked-in";

    /// <summary>The change was made from an older version of the work order. Nothing was written (ADR 0025).</summary>
    public const string StaleWorkOrder = "urn:snapfix:problem:stale-work-order";

    /// <summary>The status has no such transition.</summary>
    public const string TransitionNotAllowed = "urn:snapfix:problem:transition-not-allowed";

    /// <summary>The work order needs a note of this phase, or an assignee, before this change.</summary>
    public const string PrerequisiteMissing = "urn:snapfix:problem:prerequisite-missing";

    /// <summary>A technician's action by someone who is neither the assignee nor an owner.</summary>
    public const string NotTheTechnician = "urn:snapfix:problem:not-the-technician";

    /// <summary>A staff account may not assign, reassign or unassign a technician, itself included (ADR 0025, decision 5).</summary>
    public const string AssignmentRequiresOwner = "urn:snapfix:problem:assignment-requires-owner";

    /// <summary>The account may not be given work: it is not an active owner or staff account of this shop (ADR 0025).</summary>
    public const string TechnicianNotAssignable = "urn:snapfix:problem:technician-not-assignable";

    /// <summary>The device has been collected, so the work order takes no more assignments.</summary>
    public const string WorkOrderFinished = "urn:snapfix:problem:work-order-finished";

    /// <summary>The work order is closed and takes no more changes.</summary>
    public const string WorkOrderClosed = "urn:snapfix:problem:work-order-closed";

    /// <summary>The kind of note does not belong to the work order's status.</summary>
    public const string NoteNotAllowed = "urn:snapfix:problem:note-not-allowed";
}
