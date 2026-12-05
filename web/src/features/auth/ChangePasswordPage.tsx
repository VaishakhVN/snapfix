import { useState, type FormEvent } from "react";
import { ApiError } from "../../api/client";
import { PageLayout } from "../../app/PageLayout";
import { useChangePassword, useSession } from "./session";

interface FieldErrors {
  currentPassword?: string;
  newPassword?: string;
  confirmPassword?: string;
}

/** The signed-in person's own password. The server checks the rules and the current password. */
export function ChangePasswordPage() {
  const change = useChangePassword();
  const mustChange = useSession().data?.mustChangePassword ?? false;
  const [currentPassword, setCurrentPassword] = useState("");
  const [newPassword, setNewPassword] = useState("");
  const [confirmPassword, setConfirmPassword] = useState("");
  const [fieldErrors, setFieldErrors] = useState<FieldErrors>({});
  const [done, setDone] = useState(false);

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const errors: FieldErrors = {};
    if (!currentPassword) errors.currentPassword = "Enter your current password.";
    if (!newPassword) errors.newPassword = "Enter a new password.";
    else if (newPassword !== confirmPassword) errors.confirmPassword = "The two new passwords differ.";
    setFieldErrors(errors);
    setDone(false);
    if (errors.currentPassword || errors.newPassword || errors.confirmPassword) return;

    change.mutate(
      { currentPassword, newPassword },
      {
        onSuccess: () => {
          setCurrentPassword("");
          setNewPassword("");
          setConfirmPassword("");
          setDone(true);
        },
        onError: (error) => {
          const message = error instanceof ApiError ? error.errors.newPassword?.join(" ") : undefined;
          if (message) setFieldErrors({ newPassword: message });
        },
      },
    );
  }

  const serverError =
    change.error instanceof ApiError
      ? change.error.errors.newPassword
        ? null
        : change.error.status === 429
          ? "Too many attempts. Try again in a few minutes."
          : change.error.title
      : change.error
        ? "The password could not be changed. Please try again."
        : null;

  return (
    <PageLayout>
      <form className="card" onSubmit={handleSubmit} noValidate aria-labelledby="password-title">
        <h1 id="password-title">Change password</h1>
        {mustChange ? (
          <p role="note">
            The shop owner set a temporary password for you. Choose your own before you continue: the current password
            is the temporary one.
          </p>
        ) : (
          <p>Changing it signs you out everywhere else. You stay signed in here.</p>
        )}

        <PasswordField
          id="current-password"
          label="Current password"
          autoComplete="current-password"
          value={currentPassword}
          onChange={setCurrentPassword}
          error={fieldErrors.currentPassword}
        />
        <PasswordField
          id="new-password"
          label="New password (at least 12 characters)"
          autoComplete="new-password"
          value={newPassword}
          onChange={setNewPassword}
          error={fieldErrors.newPassword}
        />
        <PasswordField
          id="confirm-password"
          label="New password again"
          autoComplete="new-password"
          value={confirmPassword}
          onChange={setConfirmPassword}
          error={fieldErrors.confirmPassword}
        />

        {serverError && (
          <p role="alert" className="form-error">
            {serverError}
          </p>
        )}
        {done && <p role="status">Your password was changed. You were signed out everywhere else.</p>}

        <button type="submit" disabled={change.isPending}>
          {change.isPending ? "Changing…" : "Change password"}
        </button>
      </form>
    </PageLayout>
  );
}

function PasswordField(props: {
  id: string;
  label: string;
  autoComplete: string;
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
        autoComplete={props.autoComplete}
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
