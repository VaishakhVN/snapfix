using System.Net;
using System.Net.Http.Json;
using Npgsql;
using SnapFix.Api.Infrastructure.Web;
using SnapFix.Api.Modules.Estimates.Contracts;
using SnapFix.Api.Modules.WorkOrders.Contracts;
using SnapFix.IntegrationTests.Fixtures;
using SnapFix.IntegrationTests.Scheduling;
using static SnapFix.IntegrationTests.WorkOrders.RepairScenario;

namespace SnapFix.IntegrationTests.Estimates;

/// <summary>
/// Estimates (ADR 0026): the pricing terms, drafts and their edits, confirmation and re-quotes, withdrawal, the gate on ready for
/// collection, and the database's refusals. Each test starts its own shop.
/// </summary>
public sealed class EstimateTests(IntegrationFixture fixture)
{
    private static readonly string[] Statuses =
        ["Draft", "Confirmed", "Approved", "Declined", "Superseded", "Withdrawn", "Discarded", "Completed"];

    private static readonly string[] DraftThenChanged = ["EstimateDrafted", "EstimateChanged"];

    /// <summary>Newest first: the list is ordered by number, so the superseded estimate follows its replacement.</summary>
    private static readonly string[] ConfirmedThenSuperseded = ["Confirmed", "Superseded"];

    /// <summary>The status changes the database permits (ADR 0026, section 6). Every other pair is refused by its trigger.</summary>
    private static readonly HashSet<(string From, string To)> PermittedChanges =
    [
        ("Draft", "Confirmed"), ("Draft", "Discarded"),
        ("Confirmed", "Approved"), ("Confirmed", "Declined"), ("Confirmed", "Withdrawn"), ("Confirmed", "Superseded"),
        ("Approved", "Superseded"), ("Approved", "Withdrawn"), ("Approved", "Completed"),
    ];

    [Fact]
    public async Task The_pricing_terms_are_read_by_staff_and_changed_only_by_an_owner_against_their_version()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        using var staff = await shop.SignInAsync(await shop.Account.AddStaffAsync(fixture.Api.Services));
        await staff.RefreshAntiforgeryTokenAsync(Ct);

        var unset = await owner.Http.GetFromJsonAsync<PricingTermsResponse>("/api/shop/pricing-terms", Ct);
        Assert.False(unset!.Configured);
        Assert.Equal(HttpStatusCode.OK, (await staff.Http.GetAsync("/api/shop/pricing-terms", Ct)).StatusCode);

        var refused = await staff.Http.PutAsJsonAsync("/api/shop/pricing-terms", new PricingTermsRequest(0, "Exclusive", 2000, "VAT"), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        var saved = await owner.Http.PutAsJsonAsync("/api/shop/pricing-terms", new PricingTermsRequest(0, "Exclusive", 2000, "VAT"), Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(1, (await saved.Content.ReadFromJsonAsync<PricingTermsResponse>(Ct))!.PricingVersion);

        // The owner saw version 0 before the first save. A write that still names it is stale, and writes nothing.
        var stale = await owner.Http.PutAsJsonAsync("/api/shop/pricing-terms", new PricingTermsRequest(0, "None", 0, "None"), Ct);
        await ExpectRefusalAsync(stale, HttpStatusCode.Conflict, ProblemTypes.StaleEdit);

        Assert.Equal("1", await fixture.ReadAsTenantAsync(shop.TenantId, "SELECT count(*)::text FROM shop_pricing_terms_changes", Ct));
    }

    [Fact]
    public async Task A_draft_belongs_to_the_assignee_and_an_owner_and_only_one_is_open()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        using var stranger = await shop.SignInAsync(await shop.Account.AddStaffAsync(fixture.Api.Services));
        await stranger.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);

        var refused = await stranger.Http.PostAsJsonAsync($"/api/work-orders/{work.Id}/estimates", new DraftRequest(work.Version), Ct);
        await ExpectRefusalAsync(refused, HttpStatusCode.Forbidden, ProblemTypes.NotTheTechnician);

        var draft = await DraftAsync(technician, work.Id, work.Version);
        Assert.Equal((1, 1L, "Draft"), (draft.Number, draft.Version, draft.Status));

        var second = await owner.Http.PostAsJsonAsync(
            $"/api/work-orders/{work.Id}/estimates", new DraftRequest(await VersionAsync(owner, work.Id)), Ct);
        await ExpectRefusalAsync(second, HttpStatusCode.Conflict, ProblemTypes.EstimateDraftExists);

        // The two refusals wrote nothing: the work order moved once, for the draft.
        var detail = await DetailAsync(owner, work.Id);
        Assert.Equal(work.Version + 1, detail.Version);
        Assert.Contains(detail.Events, e => e.Kind == "EstimateDrafted" && e.EstimateNumber == 1 && e.EstimateVersion == 1);
    }

    [Fact]
    public async Task Each_edit_is_one_timeline_event_and_a_stale_version_writes_nothing()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);

        var draft = await DraftAsync(technician, work.Id, work.Version);
        var before = await VersionAsync(owner, work.Id);
        var edited = await ExpectOkAsync<EstimateResponse>(await EditAsync(technician, draft, before, [Screen(40m, "Replacement screen")]));
        Assert.Equal(2L, edited.Version);
        Assert.Equal(before + 1, await VersionAsync(owner, work.Id));

        // The draft's first version is stale now, and so is the work order's version from before the edit.
        var staleEstimate = await EditAsync(technician, draft, await VersionAsync(owner, work.Id), [Screen(45m, "Replacement screen")]);
        await ExpectRefusalAsync(staleEstimate, HttpStatusCode.Conflict, ProblemTypes.StaleEstimate);
        var staleWork = await EditAsync(technician, edited, before, [Screen(45m, "Replacement screen")]);
        await ExpectRefusalAsync(staleWork, HttpStatusCode.Conflict, ProblemTypes.StaleWorkOrder);
        Assert.Equal(before + 1, await VersionAsync(owner, work.Id));

        var detail = await DetailAsync(owner, work.Id);
        Assert.Equal(
            DraftThenChanged,
            detail.Events.Where(e => e.Kind.StartsWith("Estimate", StringComparison.Ordinal)).Select(e => e.Kind));
        var changed = detail.Events.Single(e => e.Kind == "EstimateChanged");
        Assert.Equal(1, changed.EstimateNumber);
        Assert.Equal(2L, changed.EstimateVersion);

        // The timeline never carries a line's words (ADR 0026, section 15).
        Assert.DoesNotContain("Replacement screen", await owner.Http.GetStringAsync($"/api/work-orders/{work.Id}", Ct));
    }

    [Fact]
    public async Task Any_staff_may_discard_a_draft_numbers_are_never_reused_and_no_draft_starts_before_diagnosis()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        using var stranger = await shop.SignInAsync(await shop.Account.AddStaffAsync(fixture.Api.Services));
        await stranger.RefreshAntiforgeryTokenAsync(Ct);

        var intake = await CheckedInAsync(shop, owner);
        var early = await owner.Http.PostAsJsonAsync($"/api/work-orders/{intake.Id}/estimates", new DraftRequest(intake.Version), Ct);
        await ExpectRefusalAsync(early, HttpStatusCode.Conflict, ProblemTypes.EstimateWorkOrderClosed);
        Assert.Equal(intake.Version, await VersionAsync(owner, intake.Id));

        var assigned = await ExpectChangedAsync(
            await AssignAsync(owner, intake.Id, await AccountIdAsync(owner, technicianEmail), intake.Version));
        var diagnosing = await ExpectChangedAsync(await TransitionAsync(technician, intake.Id, "Diagnosing", assigned.Version));
        var first = await DraftAsync(technician, intake.Id, diagnosing.Version);

        // Any staff account may discard it, the assignee or not.
        var discarded = await ExpectOkAsync<EstimateResponse>(
            await DiscardAsync(stranger, first, await VersionAsync(owner, intake.Id)));
        Assert.Equal("Discarded", discarded.Status);

        // The number is not reused, so the next draft is number 2.
        var second = await DraftAsync(owner, intake.Id, await VersionAsync(owner, intake.Id));
        Assert.Equal(2, second.Number);

        var detail = await DetailAsync(owner, intake.Id);
        Assert.Contains(detail.Events, e => e.Kind == "EstimateDiscarded" && e.EstimateNumber == 1 && e.EstimateVersion == 1);
    }

    [Fact]
    public async Task Confirmation_needs_pricing_terms_and_a_complete_estimate_and_then_quotes_the_customer()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        var draft = await DraftAsync(technician, work.Id, work.Version);

        var withoutTerms = await ConfirmAsync(owner, draft, await VersionAsync(owner, work.Id));
        await ExpectRefusalAsync(withoutTerms, HttpStatusCode.Conflict, ProblemTypes.PricingTermsRequired);

        await SetTermsAsync(owner);
        var withoutLines = await ConfirmAsync(owner, draft, await VersionAsync(owner, work.Id));
        await ExpectRefusalAsync(withoutLines, HttpStatusCode.UnprocessableEntity, ProblemTypes.EstimateIncomplete);

        var edited = await ExpectOkAsync<EstimateResponse>(await EditAsync(technician, draft, await VersionAsync(owner, work.Id), [Screen(40m, "Screen")]));
        var confirmed = await ExpectOkAsync<EstimateResponse>(await ConfirmAsync(owner, edited, await VersionAsync(owner, work.Id)));

        Assert.Equal("Confirmed", confirmed.Status);
        Assert.Equal(64, confirmed.Digest!.Length);
        Assert.NotNull(confirmed.Currency);
        Assert.Equal(8m, confirmed.TaxMax);
        Assert.Equal(48m, confirmed.PayableMax);
        Assert.True(confirmed.ValidUntil > DateTimeOffset.UtcNow);

        var confirmedEvent = (await DetailAsync(owner, work.Id)).Events.Single(e => e.Kind == "EstimateConfirmed");
        Assert.Equal(1, confirmedEvent.EstimateNumber);
        Assert.Equal(2L, confirmedEvent.EstimateVersion);
        Assert.Equal(48m, confirmedEvent.EstimatePayableMax);
        Assert.Null(confirmedEvent.EstimateSupersededNumber);
    }

    [Fact]
    public async Task A_re_quote_supersedes_the_confirmed_estimate_and_its_event_names_it()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        await SetTermsAsync(owner);

        await QuoteAsync(owner, work.Id);
        var requote = await QuoteAsync(owner, work.Id);
        Assert.Equal(2, requote.Number);

        var list = await owner.Http.GetFromJsonAsync<EstimateList>($"/api/work-orders/{work.Id}/estimates", Ct);
        Assert.Equal(ConfirmedThenSuperseded, list!.Items.Select(e => e.Status));
        Assert.Equal(requote.Id, list.Items[1].SupersededByEstimateId);

        var confirmations = (await DetailAsync(owner, work.Id)).Events.Where(e => e.Kind == "EstimateConfirmed").ToList();
        Assert.Equal(2, confirmations.Count);
        Assert.Null(confirmations[0].EstimateSupersededNumber);
        Assert.Equal(1, confirmations[1].EstimateSupersededNumber);
    }

    [Fact]
    public async Task A_confirmed_estimate_is_not_edited_and_the_database_refuses_a_direct_change()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        await SetTermsAsync(owner);
        var quoted = await QuoteAsync(owner, work.Id);

        var edit = await EditAsync(owner, quoted, await VersionAsync(owner, work.Id), [Screen(99m, "Screen")]);
        await ExpectRefusalAsync(edit, HttpStatusCode.Conflict, ProblemTypes.EstimateNotOpen);

        // Written past the API, the same changes are refused by the database for the app role (ADR 0026, section 13).
        var currency = await Assert.ThrowsAsync<PostgresException>(
            () => shop.SqlAsync($"UPDATE estimates SET currency = 'XXX' WHERE id = '{quoted.Id}'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, currency.SqlState);
        var deleted = await Assert.ThrowsAsync<PostgresException>(() => shop.SqlAsync($"DELETE FROM estimates WHERE id = '{quoted.Id}'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, deleted.SqlState);
        var line = await Assert.ThrowsAsync<PostgresException>(
            () => shop.SqlAsync($"UPDATE estimate_lines SET description = 'Changed' WHERE estimate_id = '{quoted.Id}'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, line.SqlState);

        // The version of the digest is bound too, also by a change of status that would be allowed without it (ADR 0027, R6).
        foreach (var change in new[] { "", "status = 'Withdrawn', withdrawn_reason = 'x', ended_at = now(), " })
        {
            var version = await Assert.ThrowsAsync<PostgresException>(
                () => shop.SqlAsync($"UPDATE estimates SET {change}digest_version = 1 WHERE id = '{quoted.Id}'"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, version.SqlState);
            Assert.Contains("digest version", version.MessageText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Ready_for_collection_waits_while_a_draft_or_a_confirmed_estimate_is_open_and_a_withdrawal_is_recorded()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        await SetTermsAsync(owner);

        // The repair starts only under an approved estimate (ADR 0026, section 12).
        var approved = await QuoteAsync(owner, work.Id);
        await ApprovalScenario.ApproveAsync(fixture, shop, owner, work.Id, approved);

        var diagnosis = await WrittenNoteAsync(technician, work.Id, "Diagnosis", "Port is loose.", (await DetailAsync(owner, work.Id)).Version);
        var inRepair = await ExpectChangedAsync(await TransitionAsync(technician, work.Id, "InRepair", diagnosis.Version));
        await WrittenNoteAsync(technician, work.Id, "Repair", "Replaced the port.", inRepair.Version);

        // A draft is open: ready for collection is refused, and nothing moves.
        var draft = await DraftAsync(owner, work.Id, await VersionAsync(owner, work.Id));
        var blocked = await TransitionAsync(owner, work.Id, "ReadyForCollection", await VersionAsync(owner, work.Id), outcome: "Repaired");
        await ExpectRefusalAsync(blocked, HttpStatusCode.Conflict, ProblemTypes.EstimateOpen);
        Assert.Equal("InRepair", (await DetailAsync(owner, work.Id)).Status);

        // Staff discard the draft as a recorded action, then a confirmed estimate blocks the same way.
        await ExpectOkAsync<EstimateResponse>(await DiscardAsync(owner, draft, await VersionAsync(owner, work.Id)));
        var quoted = await QuoteAsync(owner, work.Id);
        var blockedAgain = await TransitionAsync(owner, work.Id, "ReadyForCollection", await VersionAsync(owner, work.Id), outcome: "Repaired");
        await ExpectRefusalAsync(blockedAgain, HttpStatusCode.Conflict, ProblemTypes.EstimateOpen);

        var withdrawn = await ExpectOkAsync<EstimateResponse>(
            await WithdrawAsync(owner, quoted, await VersionAsync(owner, work.Id), "Customer declined the parts"));
        Assert.Equal("Withdrawn", withdrawn.Status);
        Assert.Equal("Customer declined the parts", withdrawn.WithdrawnReason);

        var ready = await ExpectChangedAsync(
            await TransitionAsync(owner, work.Id, "ReadyForCollection", await VersionAsync(owner, work.Id), outcome: "Repaired"));
        Assert.Equal("ReadyForCollection", ready.Status);

        var kinds = (await DetailAsync(owner, work.Id)).Events.Select(e => e.Kind).ToList();
        Assert.Contains("EstimateDiscarded", kinds);
        Assert.Contains("EstimateWithdrawn", kinds);
        Assert.Contains("EstimateApproved", kinds);
    }

    [Fact]
    public async Task A_line_total_above_the_cap_is_incomplete_and_nothing_is_written()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        var draft = await DraftAsync(technician, work.Id, work.Version);

        // Two units at the column's largest amount total more than the cap, so the line cannot be stored (ADR 0026, section 3).
        var before = await VersionAsync(owner, work.Id);
        var over = new EstimateLineRequest("Other", null, "Screen", 2, 999999999999.99m, 999999999999.99m);
        var refused = await EditAsync(technician, draft, before, [over]);
        await ExpectRefusalAsync(refused, HttpStatusCode.UnprocessableEntity, ProblemTypes.EstimateIncomplete);

        Assert.Equal(before, await VersionAsync(owner, work.Id));
        var stored = await owner.Http.GetFromJsonAsync<EstimateList>($"/api/work-orders/{work.Id}/estimates", Ct);
        Assert.Equal(1L, stored!.Items.Single().Version);
        Assert.Empty(stored.Items.Single().Lines);
    }

    [Fact]
    public async Task A_later_change_to_a_service_price_changes_no_estimate()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        await SetTermsAsync(owner);

        var service = await shop.AddServiceAsync(60, 40, 60);
        var draft = await DraftAsync(technician, work.Id, work.Version);
        var copied = await ExpectOkAsync<EstimateResponse>(
            await EditAsync(technician, draft, await VersionAsync(owner, work.Id), [new EstimateLineRequest("Labour", service, null, 1, null, null)]));
        Assert.Equal(40m, copied.Lines[0].UnitMin);
        Assert.Equal(60m, copied.Lines[0].UnitMax);

        await shop.ChangePriceAsync(55, 75, "EUR");

        var confirmed = await ExpectOkAsync<EstimateResponse>(await ConfirmAsync(owner, copied, await VersionAsync(owner, work.Id)));
        Assert.Equal(40m, confirmed.Lines[0].UnitMin);
        Assert.Equal(60m, confirmed.Lines[0].UnitMax);
        Assert.Equal(72m, confirmed.PayableMax);
    }

    /// <summary>
    /// Every pair of the eight statuses is tried against the database, inside savepoints that are rolled back. The nine permitted
    /// changes are not refused by their trigger. Each of the other sixty-five pairs, including the same status again, is refused
    /// by the trigger with insufficient_privilege. The trigger runs before the check constraints, so that refusal does not depend on
    /// the other columns (ADR 0026, section 6).
    /// </summary>
    [Fact]
    public async Task The_database_permits_the_nine_status_changes_and_refuses_every_other_pair()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        await SetTermsAsync(owner);

        // One work order with a confirmed estimate (c) and a draft (d). The matrix moves them between statuses inside a transaction.
        var confirmed = await QuoteAsync(owner, work.Id);
        var draft = await DraftAsync(owner, work.Id, await VersionAsync(owner, work.Id));
        var c = confirmed.Id.ToString();
        var d = draft.Id.ToString();

        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        var mismatches = new List<string>();
        var attempts = 0;
        for (var fromIndex = 0; fromIndex < Statuses.Length; fromIndex++)
        {
            var from = Statuses[fromIndex];
            var row = from is "Draft" or "Discarded" ? d : c;
            await connection.ExecuteAsync($"SAVEPOINT from_{fromIndex}", Ct);
            foreach (var step in SetupFor(from, c, d))
            {
                await connection.ExecuteAsync(step, Ct);
            }

            foreach (var to in Statuses)
            {
                attempts++;
                var savepoint = $"to_{attempts}";
                await connection.ExecuteAsync($"SAVEPOINT {savepoint}", Ct);
                string state;
                try
                {
                    await connection.ExecuteAsync(Attempt(from, to, row, d), Ct);
                    state = "ok";
                }
                catch (PostgresException error)
                {
                    state = error.SqlState;
                }

                await connection.ExecuteAsync($"ROLLBACK TO SAVEPOINT {savepoint}", Ct);
                var refused = state == PostgresErrorCodes.InsufficientPrivilege;
                if (refused == PermittedChanges.Contains((from, to)))
                {
                    mismatches.Add($"{from} -> {to}: {state}");
                }
            }

            await connection.ExecuteAsync($"ROLLBACK TO SAVEPOINT from_{fromIndex}", Ct);
        }

        Assert.Equal(64, attempts);
        Assert.Empty(mismatches);
    }

    /// <summary>The estimate statuses that may each be held once per work order, by a partial unique index (ADR 0026, section 6).</summary>
    private static readonly string[] OneOpenPerWorkOrder = ["Draft", "Confirmed", "Approved"];

    [Fact]
    public async Task The_database_holds_the_three_partial_unique_indexes_on_the_same_columns_with_their_filters()
    {
        var indexes = new Dictionary<string, string>();
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT indexname, indexdef FROM pg_indexes WHERE tablename = 'estimates' AND indexname LIKE 'ux_estimates_one_%'",
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            indexes[reader.GetString(0)] = reader.GetString(1);
        }

        Assert.Equal(OneOpenPerWorkOrder.Length, indexes.Count);
        foreach (var status in OneOpenPerWorkOrder)
        {
            var name = $"ux_estimates_one_{status.ToLowerInvariant()}";
            Assert.True(indexes.TryGetValue(name, out var definition), $"{name} is missing.");
            Assert.Contains($"UNIQUE INDEX {name} ON ", definition, StringComparison.Ordinal);
            Assert.Contains("USING btree (tenant_id, work_order_id)", definition, StringComparison.Ordinal);
            Assert.Contains($"'{status}'", definition, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Raw_sql_cannot_add_a_second_draft_for_one_work_order()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        var draft = await DraftAsync(technician, work.Id, work.Version);

        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(
            $"""
            INSERT INTO estimates (id, tenant_id, work_order_id, number, status, version, charge_mode, created_by_user_id, created_at)
            SELECT gen_random_uuid(), tenant_id, work_order_id, 99, 'Draft', 1, 'Charge', created_by_user_id, now()
            FROM estimates WHERE id = '{draft.Id}'
            """,
            Ct));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, refused.SqlState);
        Assert.Equal("ux_estimates_one_draft", refused.ConstraintName);
    }

    [Fact]
    public async Task Raw_sql_cannot_confirm_a_second_estimate_while_one_is_confirmed()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        await SetTermsAsync(owner);
        var confirmed = await QuoteAsync(owner, work.Id);
        var draft = await DraftAsync(owner, work.Id, await VersionAsync(owner, work.Id));

        // The draft takes the confirmed estimate's terms, so only the index can refuse it.
        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(ConfirmFrom(draft.Id, confirmed.Id), Ct));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, refused.SqlState);
        Assert.Equal("ux_estimates_one_confirmed", refused.ConstraintName);
    }

    [Fact]
    public async Task Raw_sql_cannot_approve_a_second_estimate_while_one_is_approved()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        await SetTermsAsync(owner);
        var confirmed = await QuoteAsync(owner, work.Id);
        var draft = await DraftAsync(owner, work.Id, await VersionAsync(owner, work.Id));

        // The first estimate is approved, which frees the confirmed index for the draft; the draft's approval then collides.
        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        await connection.ExecuteAsync($"UPDATE estimates SET status = 'Approved' WHERE id = '{confirmed.Id}'", Ct);
        await connection.ExecuteAsync(ConfirmFrom(draft.Id, confirmed.Id), Ct);
        var refused = await Assert.ThrowsAsync<PostgresException>(
            () => connection.ExecuteAsync($"UPDATE estimates SET status = 'Approved' WHERE id = '{draft.Id}'", Ct));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, refused.SqlState);
        Assert.Equal("ux_estimates_one_approved", refused.ConstraintName);
    }

    [Fact]
    public async Task A_raw_insert_of_a_confirmed_estimate_is_refused_by_the_trigger_before_the_index()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        var draft = await DraftAsync(technician, work.Id, work.Version);

        // An estimate begins as a draft at version 1, so the trigger refuses any other insert before the index is reached.
        await using var connection = await fixture.OpenTenantTransactionAsync(shop.TenantId, Ct);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(
            $"""
            INSERT INTO estimates (id, tenant_id, work_order_id, number, status, version, charge_mode, created_by_user_id, created_at)
            SELECT gen_random_uuid(), tenant_id, work_order_id, 99, 'Confirmed', 1, 'Charge', created_by_user_id, now()
            FROM estimates WHERE id = '{draft.Id}'
            """,
            Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task Each_re_quote_leaves_exactly_one_confirmed_estimate_with_the_index_in_place()
    {
        await using var shop = await BookingTests.StartAsync(fixture);
        using var owner = await shop.SignInAsync();
        await owner.RefreshAntiforgeryTokenAsync(Ct);
        var technicianEmail = await shop.Account.AddStaffAsync(fixture.Api.Services);
        using var technician = await shop.SignInAsync(technicianEmail);
        await technician.RefreshAntiforgeryTokenAsync(Ct);
        var work = await DiagnosingAsync(shop, owner, technician, technicianEmail);
        await SetTermsAsync(owner);

        // Each re-quote supersedes the confirmed estimate before confirming its replacement, so the index never sees two.
        for (var quote = 1; quote <= 3; quote++)
        {
            var confirmed = await QuoteAsync(owner, work.Id);
            var list = await owner.Http.GetFromJsonAsync<EstimateList>($"/api/work-orders/{work.Id}/estimates", Ct);
            Assert.Equal(quote, list!.Items.Count);
            Assert.Equal(confirmed.Id, list.Items.Single(e => e.Status == "Confirmed").Id);
            Assert.Equal(quote - 1, list.Items.Count(e => e.Status == "Superseded"));
        }
    }

    /// <summary>Gives a draft the confirmed terms of another estimate of the same work order, as confirmation does.</summary>
    private static string ConfirmFrom(Guid draft, Guid source) =>
        $"""
        UPDATE estimates AS d
        SET status = 'Confirmed', currency = c.currency, pricing_version = c.pricing_version, tax_mode = c.tax_mode,
            tax_rate_basis_points = c.tax_rate_basis_points, tax_label = c.tax_label, subtotal_min = c.subtotal_min,
            subtotal_max = c.subtotal_max, tax_min = c.tax_min, tax_max = c.tax_max, payable_min = c.payable_min,
            payable_max = c.payable_max, valid_until = c.valid_until, digest = c.digest,
            confirmed_by_user_id = c.confirmed_by_user_id, confirmed_at = c.confirmed_at
        FROM estimates AS c
        WHERE d.id = '{draft}' AND c.id = '{source}'
        """;

    private static string[] SetupFor(string status, string c, string d) => status switch
    {
        "Draft" or "Confirmed" => [],
        "Approved" => [$"UPDATE estimates SET status = 'Approved' WHERE id = '{c}'"],
        "Declined" => [$"UPDATE estimates SET status = 'Declined', ended_at = now() WHERE id = '{c}'"],
        "Withdrawn" => [$"UPDATE estimates SET status = 'Withdrawn', ended_at = now(), withdrawn_reason = 'Test' WHERE id = '{c}'"],
        "Superseded" => [$"UPDATE estimates SET status = 'Superseded', ended_at = now(), superseded_by_estimate_id = '{d}' WHERE id = '{c}'"],
        "Discarded" => [$"UPDATE estimates SET status = 'Discarded', ended_at = now() WHERE id = '{d}'"],
        "Completed" =>
        [
            $"UPDATE estimates SET status = 'Approved' WHERE id = '{c}'",
            $"UPDATE estimates SET status = 'Completed', ended_at = now() WHERE id = '{c}'",
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "An unknown status."),
    };

    /// <summary>
    /// A status change with the columns its end state needs. A same-status change also ends, and uses clock_timestamp(): now() is the
    /// transaction's start, so the setup and the attempt would otherwise write the same value and change nothing.
    /// </summary>
    private static string Attempt(string from, string to, string row, string superseder)
    {
        var assignments = new List<string> { $"status = '{to}'" };
        if (from == to || EndsAt(to))
        {
            assignments.Add("ended_at = clock_timestamp()");
        }

        if (to == "Withdrawn")
        {
            assignments.Add("withdrawn_reason = 'Test'");
        }

        if (to == "Superseded")
        {
            assignments.Add($"superseded_by_estimate_id = '{superseder}'");
        }

        return $"UPDATE estimates SET {string.Join(", ", assignments)} WHERE id = '{row}'";
    }

    private static bool EndsAt(string status) => status is "Declined" or "Superseded" or "Withdrawn" or "Discarded" or "Completed";

    /// <summary>A work order checked in, assigned to a technician and diagnosing: the state in which estimates may change.</summary>
    private static async Task<WorkOrderState> DiagnosingAsync(
        BookingTests.BookingShop shop, ApiClient owner, ApiClient technician, string technicianEmail)
    {
        var work = await CheckedInAsync(shop, owner);
        var assigned = await ExpectChangedAsync(await AssignAsync(owner, work.Id, await AccountIdAsync(owner, technicianEmail), work.Version));
        return await ExpectChangedAsync(await TransitionAsync(technician, work.Id, "Diagnosing", assigned.Version));
    }

    private static async Task<EstimateResponse> DraftAsync(ApiClient client, Guid workOrder, long version)
    {
        var response = await client.Http.PostAsJsonAsync($"/api/work-orders/{workOrder}/estimates", new DraftRequest(version), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<EstimateResponse>(Ct))!;
    }

    private static Task<HttpResponseMessage> EditAsync(
        ApiClient client, EstimateResponse estimate, long workVersion, IReadOnlyList<EstimateLineRequest> lines) =>
        client.Http.PutAsJsonAsync(
            $"/api/estimates/{estimate.Id}",
            new EditDraftRequest(workVersion, estimate.Version, "Charge", null, null, lines),
            Ct);

    private static Task<HttpResponseMessage> ConfirmAsync(ApiClient client, EstimateResponse estimate, long workVersion) =>
        client.Http.PostAsJsonAsync(
            $"/api/estimates/{estimate.Id}/confirm",
            new ConfirmRequest(workVersion, estimate.Version, DateTimeOffset.UtcNow.AddDays(7)),
            Ct);

    private static Task<HttpResponseMessage> DiscardAsync(ApiClient client, EstimateResponse estimate, long workVersion) =>
        client.Http.PostAsJsonAsync($"/api/estimates/{estimate.Id}/discard", new VersionRequest(workVersion, estimate.Version), Ct);

    private static Task<HttpResponseMessage> WithdrawAsync(ApiClient client, EstimateResponse estimate, long workVersion, string reason) =>
        client.Http.PostAsJsonAsync(
            $"/api/estimates/{estimate.Id}/withdraw", new WithdrawRequest(workVersion, estimate.Version, reason), Ct);

    /// <summary>A draft with one priced line, confirmed. The owner does each step, so the work order's assignee does not matter.</summary>
    private static async Task<EstimateResponse> QuoteAsync(ApiClient owner, Guid workOrder)
    {
        var draft = await DraftAsync(owner, workOrder, await VersionAsync(owner, workOrder));
        var edited = await ExpectOkAsync<EstimateResponse>(
            await EditAsync(owner, draft, await VersionAsync(owner, workOrder), [Screen(40m, "Screen")]));
        return await ExpectOkAsync<EstimateResponse>(await ConfirmAsync(owner, edited, await VersionAsync(owner, workOrder)));
    }

    private static async Task SetTermsAsync(ApiClient owner)
    {
        var response = await owner.Http.PutAsJsonAsync("/api/shop/pricing-terms", new PricingTermsRequest(0, "Exclusive", 2000, "VAT"), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<long> VersionAsync(ApiClient client, Guid workOrder) => (await DetailAsync(client, workOrder)).Version;

    private static EstimateLineRequest Screen(decimal price, string description) =>
        new("Other", null, description, 1, price, price);

    private static async Task<T> ExpectOkAsync<T>(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new Xunit.Sdk.XunitException(
                $"Expected 200, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        }

        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }
}
