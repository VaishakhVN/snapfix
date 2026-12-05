import { useId, useState, type FormEvent } from "react";
import { ApiError, type Account } from "../../api/client";
import { PageLayout } from "../../app/PageLayout";
import { useIsOwner } from "../auth/session";
import { useAccounts, useCreateAccount, useResetAccountPassword, useSetAccountDisabled } from "./accounts";

const ROLE_LABELS: Record<string, string> = { Staff: "Staff member", Counter: "Counter device" };

/**
 * The owner's staff and counter device accounts (ADR 0019). Owners themselves are managed only on the shop's computer, so
 * they are never listed here. What is shown decides nothing: the server checks every change.
 */
export function AccountsPage() {
  const isOwner = useIsOwner();
  const accounts = useAccounts(isOwner);

  return (
    <PageLayout>
      <section className="card" aria-labelledby="accounts-title">
        <h1 id="accounts-title">Accounts</h1>
        {!isOwner ? (
          <p className="hint">Only the shop owner can manage accounts.</p>
        ) : (
          <>
            <p className="hint">
              Staff members and counter devices of this shop. A staff member chooses their own password at the first
              sign-in; a counter device keeps the one you set. Disabling an account signs it out everywhere at once.
            </p>
            {accounts.isPending && <p role="status">Loading accounts…</p>}
            {accounts.isError && !accounts.data && <p role="alert">Could not load the accounts.</p>}
            {accounts.data && <AccountList accounts={accounts.data} />}
            <CreateAccountForm />
          </>
        )}
      </section>
    </PageLayout>
  );
}

function AccountList({ accounts }: { accounts: readonly Account[] }) {
  const setDisabled = useSetAccountDisabled();
  const [resetting, setResetting] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);

  if (accounts.length === 0) return <p>No staff or counter devices yet.</p>;

  function toggle(account: Account) {
    setMessage(null);
    setDisabled.mutate(
      { id: account.id, disabled: !account.disabled },
      {
        onSuccess: (saved) =>
          setMessage(
            saved.disabled
              ? `${saved.email} is disabled and was signed out everywhere.`
              : `${saved.email} can sign in again.`,
          ),
      },
    );
  }

  return (
    <>
      <ul className="review" aria-label="Accounts">
        {accounts.map((account) => (
          <li key={account.id} className="closure">
            <div>
              <div>
                <strong>{account.email}</strong>{" "}
                <span className="tag">{ROLE_LABELS[account.role] ?? account.role}</span>
              </div>
              <div className="hint">{describeStatus(account)}</div>
              {resetting === account.id && (
                <ResetPasswordForm
                  account={account}
                  onDone={(text) => {
                    setResetting(null);
                    setMessage(text);
                  }}
                  onCancel={() => setResetting(null)}
                />
              )}
            </div>
            <div className="actions">
              <button
                type="button"
                className="secondary"
                onClick={() => toggle(account)}
                disabled={setDisabled.isPending}
                aria-label={`${account.disabled ? "Enable" : "Disable"} ${account.email}`}
              >
                {account.disabled ? "Enable" : "Disable"}
              </button>
              {resetting !== account.id && (
                <button
                  type="button"
                  className="secondary"
                  onClick={() => {
                    setMessage(null);
                    setResetting(account.id);
                  }}
                  aria-label={`Reset the password of ${account.email}`}
                >
                  Reset password
                </button>
              )}
            </div>
          </li>
        ))}
      </ul>
      {setDisabled.error && (
        <p role="alert" className="form-error">
          {failure(setDisabled.error, "The account could not be changed. Please try again.")}
        </p>
      )}
      {message && <p role="status">{message}</p>}
    </>
  );
}

function describeStatus(account: Account): string {
  const parts = [account.disabled ? "Disabled: cannot sign in" : "Active"];
  if (account.lockedOut) parts.push("locked out for now after failed sign-ins");
  if (account.mustChangePassword) parts.push("must choose a new password at the next sign-in");
  return parts.join("; ");
}

function failure(error: Error, fallback: string): string {
  return error instanceof ApiError ? error.title : fallback;
}

/** The password's rule, as the server words it, or the problem's title. */
function passwordFailure(error: Error | null): { field?: string; form?: string } {
  if (!error) return {};
  if (error instanceof ApiError && error.errors.password) return { field: error.errors.password.join(" ") };
  return { form: failure(error, "The password could not be set. Please try again.") };
}

function ResetPasswordForm(props: { account: Account; onDone: (message: string) => void; onCancel: () => void }) {
  const reset = useResetAccountPassword();
  const [password, setPassword] = useState("");
  const [again, setAgain] = useState("");
  const [mismatch, setMismatch] = useState(false);
  const id = useId();
  const { field, form } = passwordFailure(reset.error);

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setMismatch(password !== again);
    if (password !== again) return;
    reset.mutate(
      { id: props.account.id, password },
      {
        onSuccess: (saved) =>
          props.onDone(
            saved.role === "Staff"
              ? `${saved.email} was signed out everywhere and must choose a new password at the next sign-in.`
              : `${saved.email} was signed out everywhere. Sign the device in again with the new password.`,
          ),
      },
    );
  }

  return (
    <form onSubmit={handleSubmit} noValidate aria-label={`New password for ${props.account.email}`}>
      <PasswordField
        id={`${id}-password`}
        label="New password (at least 12 characters)"
        value={password}
        onChange={setPassword}
        error={field}
      />
      <PasswordField
        id={`${id}-again`}
        label="New password again"
        value={again}
        onChange={setAgain}
        error={mismatch ? "The two passwords differ." : undefined}
      />
      {form && (
        <p role="alert" className="form-error">
          {form}
        </p>
      )}
      <div className="actions">
        <button type="submit" disabled={reset.isPending}>
          {reset.isPending ? "Setting…" : "Set password"}
        </button>
        <button type="button" className="secondary" onClick={props.onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}

function CreateAccountForm() {
  const create = useCreateAccount();
  const [email, setEmail] = useState("");
  const [role, setRole] = useState("Staff");
  const [password, setPassword] = useState("");
  const [again, setAgain] = useState("");
  const [mismatch, setMismatch] = useState(false);
  const [created, setCreated] = useState<string | null>(null);
  const errors = create.error instanceof ApiError ? create.error.errors : {};
  const formError =
    create.error && !errors.email && !errors.role && !errors.password
      ? failure(create.error, "The account could not be created. Please try again.")
      : null;

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setCreated(null);
    setMismatch(password !== again);
    if (password !== again) return;
    create.mutate(
      { email: email.trim(), role, password },
      {
        onSuccess: (account) => {
          setEmail("");
          setPassword("");
          setAgain("");
          setCreated(account.email);
        },
      },
    );
  }

  return (
    <form onSubmit={handleSubmit} noValidate aria-labelledby="create-account-title">
      <h2 id="create-account-title">New account</h2>
      <label htmlFor="account-email">Email</label>
      <input
        id="account-email"
        type="email"
        autoComplete="off"
        value={email}
        onChange={(e) => setEmail(e.target.value)}
        aria-invalid={errors.email ? true : undefined}
        aria-describedby={errors.email ? "account-email-error" : undefined}
      />
      {errors.email && (
        <p id="account-email-error" className="field-error">
          {errors.email.join(" ")}
        </p>
      )}
      <label htmlFor="account-role">Kind</label>
      <select id="account-role" value={role} onChange={(e) => setRole(e.target.value)}>
        <option value="Staff">{ROLE_LABELS.Staff}</option>
        <option value="Counter">{ROLE_LABELS.Counter}</option>
      </select>
      {errors.role && <p className="field-error">{errors.role.join(" ")}</p>}
      <PasswordField
        id="account-password"
        label="First password (at least 12 characters)"
        value={password}
        onChange={setPassword}
        error={errors.password?.join(" ")}
      />
      <PasswordField
        id="account-password-again"
        label="First password again"
        value={again}
        onChange={setAgain}
        error={mismatch ? "The two passwords differ." : undefined}
      />
      {formError && (
        <p role="alert" className="form-error">
          {formError}
        </p>
      )}
      {created && <p role="status">{created} was created.</p>}
      <button type="submit" disabled={create.isPending}>
        {create.isPending ? "Creating…" : "Create account"}
      </button>
    </form>
  );
}

function PasswordField(props: {
  id: string;
  label: string;
  value: string;
  onChange: (value: string) => void;
  error: string | undefined;
}) {
  const errorId = `${props.id}-error`;
  return (
    <>
      <label htmlFor={props.id}>{props.label}</label>
      <input
        id={props.id}
        type="password"
        autoComplete="new-password"
        value={props.value}
        onChange={(e) => props.onChange(e.target.value)}
        aria-invalid={props.error ? true : undefined}
        aria-describedby={props.error ? errorId : undefined}
      />
      {props.error && (
        <p id={errorId} className="field-error">
          {props.error}
        </p>
      )}
    </>
  );
}
