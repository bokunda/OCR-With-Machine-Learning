import { useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { apiClient, ApiError } from '../api/client';
import { TextField } from '../components/common/TextField';
import { useAuth } from '../context/AuthContext';

export function AccountPage() {
  const { user } = useAuth();

  return (
    <div className="mx-auto w-full max-w-[1500px] px-4 pt-6 pb-16 sm:px-8">
      <h1 className="heading text-6xl sm:text-7xl">Account</h1>
      <p className="mt-3 text-soft">
        Signed in as <strong className="text-ink">{user?.username}</strong>, {user?.email}
      </p>

      {user?.isDemo ? (
        <p className="notice mt-10 max-w-2xl">
          The demo account is shared by everyone, so its password cannot be changed and it cannot be deleted.
          Create your own account to use these settings.
        </p>
      ) : (
        <div className="mt-10 grid max-w-5xl gap-12 border-t-2 border-ink pt-8 lg:grid-cols-2">
          <ChangePassword />
          <DeleteAccount />
        </div>
      )}
    </div>
  );
}

function ChangePassword() {
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState(false);

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault();
    setSaving(true);
    setError(null);
    setDone(false);
    try {
      await apiClient.changePassword(current, next);
      setCurrent('');
      setNext('');
      setDone(true);
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'The password was not changed. Try again.');
    } finally {
      setSaving(false);
    }
  };

  return (
    <section aria-labelledby="password-title">
      <h2 id="password-title" className="heading text-4xl">
        Change password
      </h2>
      <p className="mt-2 text-soft">Other devices will have to sign in again.</p>
      <form onSubmit={(e) => void handleSubmit(e)} className="mt-6 max-w-md space-y-5">
        <TextField
          id="current-password"
          label="Current password"
          type="password"
          autoComplete="current-password"
          value={current}
          onValue={setCurrent}
        />
        <TextField
          id="new-password"
          label="New password, at least 8 characters"
          type="password"
          autoComplete="new-password"
          minLength={8}
          value={next}
          onValue={setNext}
        />
        {error && (
          <p role="alert" className="notice notice-error">
            {error}
          </p>
        )}
        {done && (
          <p role="status" className="notice">
            The password was changed.
          </p>
        )}
        <button type="submit" disabled={saving} className="btn btn-solid">
          {saving ? 'Changing…' : 'Change password'}
        </button>
      </form>
    </section>
  );
}

function DeleteAccount() {
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const [password, setPassword] = useState('');
  const [deleting, setDeleting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault();
    setDeleting(true);
    setError(null);
    try {
      await apiClient.deleteAccount(password);
      navigate('/');
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'The account was not deleted. Try again.');
      setDeleting(false);
    }
  };

  return (
    <section aria-labelledby="delete-title">
      <h2 id="delete-title" className="heading text-4xl">
        Delete account
      </h2>
      <p className="mt-2 max-w-[52ch] text-soft">
        Deletes your folders with every document in them, also for people you share them with, and what your
        confirmations taught the model. Documents you added to other people’s folders stay there. This cannot be
        undone.
      </p>
      {open ? (
        <form onSubmit={(e) => void handleSubmit(e)} className="mt-6 max-w-md space-y-5">
          <TextField
            id="delete-password"
            label="Your password"
            type="password"
            autoComplete="current-password"
            autoFocus
            value={password}
            onValue={setPassword}
          />
          {error && (
            <p role="alert" className="notice notice-error">
              {error}
            </p>
          )}
          <div className="flex items-center gap-5">
            <button type="submit" disabled={deleting} className="btn border-poor text-poor">
              {deleting ? 'Deleting…' : 'Delete my account and documents'}
            </button>
            <button
              type="button"
              disabled={deleting}
              onClick={() => {
                setOpen(false);
                setPassword('');
                setError(null);
              }}
              className="link text-soft"
            >
              Cancel
            </button>
          </div>
        </form>
      ) : (
        <button type="button" onClick={() => setOpen(true)} className="btn mt-6">
          Delete account…
        </button>
      )}
    </section>
  );
}
