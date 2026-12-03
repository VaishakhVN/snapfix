import { useState, type FormEvent } from "react";
import { PageLayout } from "../../app/PageLayout";
import { ApiError, type WeeklyHours } from "../../api/client";
import { STALE_EDIT } from "../../api/problemTypes";
import { useIsOwner } from "../auth/session";
import { useShop } from "../shop/shop";
import { useFetchLatestHours, useHours, useUpdateHours } from "./hours";
import {
  dayText,
  draftSummary,
  isChanged,
  MAX_PERIODS,
  resolve,
  review,
  savedRanges,
  toDraft,
  toPeriods,
  validate,
  WEEKDAYS,
  type Choice,
  type DayErrors,
  type DayReview,
  type HoursEdit,
  type PeriodDraft,
} from "./hoursDraft";

export function HoursPage() {
  const isOwner = useIsOwner();
  const shop = useShop();
  const hours = useHours();
  const locale = shop.data?.locale ?? "en";

  return (
    <PageLayout>
      {hours.isPending && <p role="status">Loading hours…</p>}
      {/* Never shown as "closed": a failed load says so. A failed refetch must not remove a draft. */}
      {hours.isError && !hours.data && <p role="alert">Could not load your weekly hours.</p>}
      {hours.data && (
        <section className="card" aria-labelledby="hours-title">
          <h1 id="hours-title">Weekly hours</h1>
          {shop.data && <p className="hint">Times are in the shop’s time zone, {shop.data.timeZone}.</p>}
          {isOwner ? (
            <HoursEditor hours={hours.data} locale={locale} />
          ) : (
            <HoursDetails hours={hours.data} locale={locale} />
          )}
        </section>
      )}
    </PageLayout>
  );
}

function HoursDetails({ hours, locale }: { hours: WeeklyHours; locale: string }) {
  return (
    <>
      <p className="hint">Only the shop owner can change these hours.</p>
      <dl className="settings">
        {WEEKDAYS.map(({ weekday, name }) => {
          const ranges = savedRanges(hours.periods, weekday);
          return (
            <div key={weekday} className="settings-row">
              <dt>{name}</dt>
              <dd>{ranges.length === 0 ? <span className="closed">Closed</span> : dayText(ranges, locale)}</dd>
            </div>
          );
        })}
      </dl>
    </>
  );
}

type Notice =
  | { kind: "saved" | "already-saved" | "nothing-left" | "reviewed" }
  | { kind: "stale"; latest: WeeklyHours | null }
  | { kind: "error"; messages: readonly string[] };

let nextId = 0;

function HoursEditor({ hours, locale }: { hours: WeeklyHours; locale: string }) {
  const update = useUpdateHours();
  const fetchLatest = useFetchLatestHours();
  // Null until the first change. From then on it holds the week it was based on, so a background refetch
  // can update `hours` without moving the draft's version.
  const [edit, setEdit] = useState<HoursEdit | null>(null);
  const [errors, setErrors] = useState<DayErrors>({});
  const [notice, setNotice] = useState<Notice | null>(null);

  const current: HoursEdit = edit ?? { baseline: hours, draft: toDraft(hours) };
  const { baseline, draft } = current;
  const changed = isChanged(current);
  const isStale = notice?.kind === "stale";

  function setDay(weekday: number, periods: readonly PeriodDraft[]) {
    setEdit({ baseline, draft: { ...draft, [weekday]: periods } });
    setErrors((previous) => Object.fromEntries(Object.entries(previous).filter(([day]) => Number(day) !== weekday)));
    setNotice(null);
  }

  function discard() {
    setEdit(null);
    setErrors({});
    setNotice(null);
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const found = validate(draft, locale);
    setErrors(found);
    if (Object.keys(found).length > 0) {
      setNotice({ kind: "error", messages: ["Nothing was saved. Fix the days marked below."] });
      return;
    }

    setNotice(null);
    try {
      await update.mutateAsync({ version: baseline.version, periods: toPeriods(draft) });
      setEdit(null);
      setNotice({ kind: "saved" });
    } catch (error) {
      await handleFailure(error);
    }
  }

  async function handleFailure(error: unknown) {
    if (!(error instanceof ApiError)) {
      setNotice({ kind: "error", messages: ["Could not save. Please try again."] });
    } else if (error.type === STALE_EDIT) {
      // Pin the draft to what it was based on before the latest week arrives.
      setEdit(current);
      await loadLatest();
    } else {
      setNotice({ kind: "error", messages: [error.title, ...(error.errors.periods ?? [])] });
    }
  }

  async function loadLatest() {
    let latest: WeeklyHours;
    try {
      latest = await fetchLatest();
    } catch {
      setNotice({ kind: "stale", latest: null });
      return;
    }

    if (isChanged({ baseline: latest, draft })) {
      setNotice({ kind: "stale", latest });
    } else {
      // For example, the save succeeded but its response was lost.
      setEdit(null);
      setNotice({ kind: "already-saved" });
    }
  }

  function applyReview(reviewed: HoursEdit) {
    if (isChanged(reviewed)) {
      setEdit(reviewed);
      setNotice({ kind: "reviewed" });
    } else {
      setEdit(null);
      setNotice({ kind: "nothing-left" });
    }
  }

  return (
    <form onSubmit={(event) => void handleSubmit(event)} noValidate aria-labelledby="hours-title">
      {notice?.kind === "error" && (
        <div role="alert" className="notice">
          {notice.messages.map((message) => (
            <p key={message}>{message}</p>
          ))}
        </div>
      )}
      {notice?.kind === "stale" && (
        <StaleWeek
          edit={current}
          latest={notice.latest}
          locale={locale}
          onRetry={() => void loadLatest()}
          onApply={applyReview}
          onDiscard={discard}
        />
      )}
      {notice?.kind === "reviewed" && (
        <p role="status">Nothing is saved yet. Check the week below, then save it.</p>
      )}
      {notice?.kind === "nothing-left" && <p role="status">The saved schedule is shown. There is nothing left to save.</p>}
      {notice?.kind === "saved" && <p role="status">Weekly hours saved.</p>}
      {notice?.kind === "already-saved" && (
        <p role="status">Your changes are already reflected in the saved schedule.</p>
      )}

      {!isStale && (
        <>
          <fieldset className="stack" disabled={update.isPending}>
            {WEEKDAYS.map(({ weekday, name }) => (
              <DayEditor
                key={weekday}
                name={name}
                summary={draftSummary(draft[weekday] ?? [], locale)}
                periods={draft[weekday] ?? []}
                errors={errors[weekday] ?? []}
                onChange={(periods) => setDay(weekday, periods)}
              />
            ))}
          </fieldset>
          <div className="actions">
            <button type="submit" disabled={update.isPending || !changed}>
              {update.isPending ? "Saving…" : "Save week"}
            </button>
            {changed && (
              <button type="button" className="secondary" onClick={discard} disabled={update.isPending}>
                Discard changes
              </button>
            )}
          </div>
        </>
      )}
    </form>
  );
}

interface DayEditorProps {
  name: string;
  /** The day as the shop's locale writes it. Time inputs follow the browser's format instead. */
  summary: string | null;
  periods: readonly PeriodDraft[];
  errors: readonly string[];
  onChange: (periods: readonly PeriodDraft[]) => void;
}

function DayEditor({ name, summary, periods, errors, onChange }: DayEditorProps) {
  const errorId = `${name}-errors`;

  function setPeriod(id: string, values: Partial<PeriodDraft>) {
    onChange(periods.map((period) => (period.id === id ? { ...period, ...values } : period)));
  }

  function add() {
    onChange([...periods, { id: `new-${nextId++}`, opens: "", closes: "", untilMidnight: false }]);
  }

  return (
    <fieldset className="day" aria-describedby={errors.length > 0 ? errorId : undefined}>
      <legend>{name}</legend>
      {periods.length === 0 && <p className="closed">Closed</p>}
      {summary && <p className="summary">{summary}</p>}
      {periods.map((period, index) => {
        const label = `${name} period ${index + 1}`;
        return (
          <div key={period.id} className="period">
            <label>
              Opens
              <input
                type="time"
                aria-label={`Opens, ${label}`}
                value={period.opens}
                onChange={(event) => setPeriod(period.id, { opens: event.target.value })}
              />
            </label>
            <label>
              Closes
              {period.untilMidnight ? (
                <span className="fixed-time">midnight</span>
              ) : (
                <input
                  type="time"
                  aria-label={`Closes, ${label}`}
                  value={period.closes}
                  onChange={(event) => setPeriod(period.id, { closes: event.target.value })}
                />
              )}
            </label>
            <label className="check">
              <input
                type="checkbox"
                aria-label={`Closes at midnight, ${label}`}
                checked={period.untilMidnight}
                onChange={(event) => setPeriod(period.id, { untilMidnight: event.target.checked })}
              />
              Closes at midnight
            </label>
            <button
              type="button"
              className="secondary"
              aria-label={`Remove ${label}`}
              onClick={() => onChange(periods.filter((other) => other.id !== period.id))}
            >
              Remove
            </button>
          </div>
        );
      })}
      {errors.length > 0 && (
        <ul id={errorId} className="field-error">
          {errors.map((error) => (
            <li key={error}>{error}</li>
          ))}
        </ul>
      )}
      {periods.length < MAX_PERIODS && (
        <button
          type="button"
          className="secondary"
          aria-label={periods.length === 0 ? `Add hours on ${name}` : `Add another period on ${name}`}
          onClick={add}
        >
          {periods.length === 0 ? "Add hours" : "Add another period"}
        </button>
      )}
    </fieldset>
  );
}

interface StaleWeekProps {
  edit: HoursEdit;
  latest: WeeklyHours | null;
  locale: string;
  onRetry: () => void;
  onApply: (reviewed: HoursEdit) => void;
  onDiscard: () => void;
}

function StaleWeek({ edit, latest, locale, onRetry, onApply, onDiscard }: StaleWeekProps) {
  const [choices, setChoices] = useState<Readonly<Record<number, Choice>>>({});

  if (!latest) {
    return (
      <div role="alert" className="notice">
        <h2>The weekly hours were changed since you opened them</h2>
        <p>Nothing was saved, and your draft is kept. The latest schedule could not be loaded.</p>
        <div className="actions">
          <button type="button" onClick={onRetry}>
            Load the latest schedule
          </button>
        </div>
      </div>
    );
  }

  const days = review(edit, latest);
  const undecided = days.filter((day) => day.outcome === "conflict" && !choices[day.weekday]);
  return (
    <div className="notice">
      <div role="alert">
        <h2>The weekly hours were changed since you opened them</h2>
        <p>Nothing was saved, and your draft is kept. Review each day below.</p>
      </div>
      <ul className="review">
        {days.map((day) => (
          <li key={day.weekday}>
            {day.outcome === "conflict" ? (
              <ConflictChoice
                day={day}
                locale={locale}
                choice={choices[day.weekday]}
                onChoose={(choice) => setChoices({ ...choices, [day.weekday]: choice })}
              />
            ) : (
              <>
                <strong>{day.name}</strong> {dayText(day.outcome === "draft" ? day.mine : day.latest, locale)}{" "}
                {day.outcome === "draft" && <span className="tag">your change</span>}
                {day.outcome === "latest" && <span className="tag">changed elsewhere</span>}
                {day.outcome === "same" && <span className="tag">changed the same way by both</span>}
              </>
            )}
          </li>
        ))}
      </ul>
      {undecided.length > 0 && (
        <p>Choose which hours to use for {undecided.map((day) => day.name).join(", ")}.</p>
      )}
      <div className="actions">
        <button type="button" disabled={undecided.length > 0} onClick={() => onApply(resolve(days, choices, latest))}>
          Use this week
        </button>
        <button type="button" className="secondary" onClick={onDiscard}>
          Discard my changes
        </button>
      </div>
      <p className="hint">This does not save. You can still edit the week before saving it.</p>
    </div>
  );
}

interface ConflictChoiceProps {
  day: DayReview;
  locale: string;
  choice: Choice | undefined;
  onChoose: (choice: Choice) => void;
}

/** Both versions, with neither selected until the owner decides. */
function ConflictChoice({ day, locale, choice, onChoose }: ConflictChoiceProps) {
  return (
    <fieldset className="conflict">
      <legend>{day.name}: changed in both places</legend>
      <label className="check">
        <input
          type="radio"
          name={`choice-${day.weekday}`}
          checked={choice === "mine"}
          onChange={() => onChoose("mine")}
        />
        Yours: {dayText(day.mine, locale)}
      </label>
      <label className="check">
        <input
          type="radio"
          name={`choice-${day.weekday}`}
          checked={choice === "latest"}
          onChange={() => onChoose("latest")}
        />
        Saved now: {dayText(day.latest, locale)}
      </label>
    </fieldset>
  );
}
