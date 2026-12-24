import { useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { apiClient } from '../api/client';
import { ApiKeys } from '../components/account/ApiKeys';
import { Webhooks } from '../components/account/Webhooks';
import { TextField } from '../components/common/TextField';
import { useAuth } from '../context/AuthContext';
import { errorText, useT } from '../i18n';

export function AccountPage() {
  const t = useT();
  const { user } = useAuth();

  return (
    <div className="mx-auto w-full max-w-[1500px] px-4 pt-6 pb-16 sm:px-8">
      <h1 className="heading text-6xl sm:text-7xl">{t.account.title}</h1>
      <p className="mt-3 text-soft">
        {t.account.signedInAs} <strong className="text-ink">{user?.username}</strong>, {user?.email}
      </p>

      {user?.isDemo ? (
        <p className="notice mt-10 max-w-2xl">
          {t.account.demo}
        </p>
      ) : (
        <div className="mt-10 grid max-w-5xl gap-12 border-t-2 border-ink pt-8 lg:grid-cols-2">
          <ApiKeys />
          <Webhooks />
          <ChangePassword />
          <DeleteAccount />
        </div>
      )}
    </div>
  );
}

function ChangePassword() {
  const t = useT();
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
      setError(errorText(err, (t) => t.account.passwordFailed));
    } finally {
      setSaving(false);
    }
  };

  return (
    <section aria-labelledby="password-title">
      <h2 id="password-title" className="heading text-4xl">
        {t.account.changePassword}
      </h2>
      <p className="mt-2 text-soft">{t.account.otherDevices}</p>
      <form onSubmit={(e) => void handleSubmit(e)} className="mt-6 max-w-md space-y-5">
        <TextField
          id="current-password"
          label={t.account.currentPassword}
          type="password"
          autoComplete="current-password"
          value={current}
          onValue={setCurrent}
        />
        <TextField
          id="new-password"
          label={t.account.newPassword}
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
            {t.account.passwordChanged}
          </p>
        )}
        <button type="submit" disabled={saving} className="btn btn-solid">
          {saving ? t.account.changing : t.account.changePassword}
        </button>
      </form>
    </section>
  );
}

function DeleteAccount() {
  const t = useT();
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
      setError(errorText(err, (t) => t.account.deleteFailed));
      setDeleting(false);
    }
  };

  return (
    <section aria-labelledby="delete-title">
      <h2 id="delete-title" className="heading text-4xl">
        {t.account.deleteTitle}
      </h2>
      <p className="mt-2 max-w-[52ch] text-soft">{t.account.deleteIntro}</p>
      {open ? (
        <form onSubmit={(e) => void handleSubmit(e)} className="mt-6 max-w-md space-y-5">
          <TextField
            id="delete-password"
            label={t.account.yourPassword}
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
              {deleting ? t.account.deleting : t.account.deleteConfirm}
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
              {t.common.cancel}
            </button>
          </div>
        </form>
      ) : (
        <button type="button" onClick={() => setOpen(true)} className="btn mt-6">
          {t.account.deleteOpen}
        </button>
      )}
    </section>
  );
}
