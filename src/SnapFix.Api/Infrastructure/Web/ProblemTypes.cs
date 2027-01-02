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

    /// <summary>The estimate is not in a state that allows this change (ADR 0026, sections 6 and 8).</summary>
    public const string EstimateNotOpen = "urn:snapfix:problem:estimate-not-open";

    /// <summary>The estimate has passed its validity and can no longer be approved (ADR 0026, section 7).</summary>
    public const string EstimateExpired = "urn:snapfix:problem:estimate-expired";

    /// <summary>The shop's pricing terms changed after the estimate was confirmed, so it cannot be approved (ADR 0026, section 8).</summary>
    public const string EstimateTermsChanged = "urn:snapfix:problem:estimate-terms-changed";

    /// <summary>What the device showed no longer matches the stored estimate's digest (ADR 0026, section 11).</summary>
    public const string EstimateChanged = "urn:snapfix:problem:estimate-changed";

    /// <summary>The work order needs an approved estimate before this change (ADR 0026, section 12).</summary>
    public const string EstimateApprovalRequired = "urn:snapfix:problem:estimate-approval-required";

    /// <summary>The work order is not Diagnosing or InRepair, so the estimate cannot change (ADR 0026, section 6).</summary>
    public const string EstimateWorkOrderClosed = "urn:snapfix:problem:estimate-work-order-closed";

    /// <summary>The shop has not recorded its pricing terms, so no estimate can be confirmed (ADR 0026, section 3).</summary>
    public const string PricingTermsRequired = "urn:snapfix:problem:pricing-terms-required";

    /// <summary>The estimate has no lines, or a line lacks valid amounts, or its charge does not match its total (ADR 0026, AC2).</summary>
    public const string EstimateIncomplete = "urn:snapfix:problem:estimate-incomplete";

    /// <summary>The pilot flags that allow confirmation outside development and testing are not set (ADR 0026, section 14).</summary>
    public const string EstimatesNotEnabled = "urn:snapfix:problem:estimates-not-enabled";

    /// <summary>The counter device is unknown, or belongs to another shop (ADR 0026, section 10).</summary>
    public const string CounterDeviceNotFound = "urn:snapfix:problem:counter-device-not-found";

    /// <summary>The work order already has an open draft. Edit that draft instead of starting another (ADR 0026, section 6).</summary>
    public const string EstimateDraftExists = "urn:snapfix:problem:estimate-draft-exists";

    /// <summary>The work order has an open draft or confirmed estimate, so it cannot be ready for collection until staff discard or withdraw it (ADR 0026, section 6).</summary>
    public const string EstimateOpen = "urn:snapfix:problem:estimate-open";

    /// <summary>The estimate's version is not the one the request was based on, so nothing was written (ADR 0026, section 6).</summary>
    public const string StaleEstimate = "urn:snapfix:problem:stale-estimate";

    /// <summary>The SKU is already used by another part of this shop, ignoring case (ADR 0027, decision 1).</summary>
    public const string SkuTaken = "urn:snapfix:problem:sku-taken";

    /// <summary>The part is archived, so it takes no new stock (ADR 0027, R8).</summary>
    public const string PartArchived = "urn:snapfix:problem:part-archived";

    /// <summary>The quantity is more than the stock that can leave: on hand less what is reserved (ADR 0027, AC-C).</summary>
    public const string InsufficientStock = "urn:snapfix:problem:insufficient-stock";

    /// <summary>The stock change's one-time ID was already used for a different change, so nothing was written (ADR 0027, C1).</summary>
    public const string SubmissionReused = "urn:snapfix:problem:submission-reused";

    /// <summary>
    /// Approved parts are missing. The repair cannot start until each is reserved, used or waived, and a part can be used only once it is
    /// reserved (ADR 0027, decisions 6 and 12).
    /// </summary>
    public const string PartsNotReserved = "urn:snapfix:problem:parts-not-reserved";

    /// <summary>The part is not on the work order's approved estimate. Revise the estimate first (ADR 0027, decision 6).</summary>
    public const string PartNotApproved = "urn:snapfix:problem:part-not-approved";

    /// <summary>More would be used than the customer approved. Revise the estimate first (ADR 0027, decision 6).</summary>
    public const string PartsExceedApproval = "urn:snapfix:problem:parts-exceed-approval";

    /// <summary>The estimate lists less of a part than was already used on the work order (ADR 0027, R4).</summary>
    public const string EstimateOmitsConsumedPart = "urn:snapfix:problem:estimate-omits-consumed-part";

    /// <summary>Parts are used only while the work order is InRepair (ADR 0027, decision 6).</summary>
    public const string WorkOrderNotInRepair = "urn:snapfix:problem:work-order-not-in-repair";

    /// <summary>More would come back than is still out from that use (ADR 0027, R10 and F14).</summary>
    public const string ReturnExceedsUse = "urn:snapfix:problem:return-exceeds-use";

    /// <summary>More would be waived than is missing (ADR 0027, D16).</summary>
    public const string WaiverExceedsShortfall = "urn:snapfix:problem:waiver-exceeds-shortfall";
}
