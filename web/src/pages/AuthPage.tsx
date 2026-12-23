import { useState, type ComponentProps, type FormEvent } from 'react';
import { Loader2 } from 'lucide-react';
import { Link, useNavigate } from 'react-router-dom';
import { ApiError } from '../api/client';
import { Confidence } from '../components/common/CategoryBadge';
import { Wordmark } from '../components/common/Wordmark';
import { useAuth } from '../context/AuthContext';

// Actual readings of sample-documents/, produced by the bundled OCR engine.
const SPECIMEN = [
  { text: 'Ponovo uživajte u hrani!', confidence: 1 },
  { text: 'učestvuju u razgradnji i', confidence: 0.997 },
  { text: 'Expires 08/31/2021', confidence: 0.993 },
  { text: 'MICHAEL, M', confidence: 0.968 },
];

function Field({
  id,
  label,
  onValue,
  ...input
}: {
  id: string;
  label: string;
  onValue: (value: string) => void;
} & Omit<ComponentProps<'input'>, 'id' | 'onChange'>) {
  return (
    <div>
      <label htmlFor={id} className="block text-sm font-semibold text-soft">
        {label}
      </label>
      <input id={id} required onChange={(e) => onValue(e.target.value)} className="field" {...input} />
    </div>
  );
}

export function AuthPage() {
  const { login, register } = useAuth();
  const navigate = useNavigate();

  const [mode, setMode] = useState<'login' | 'register'>('login');
  const [usernameOrEmail, setUsernameOrEmail] = useState('');
  const [username, setUsername] = useState('');
  const [email, setEmail] = useState('');
  const [firstName, setFirstName] = useState('');
  const [lastName, setLastName] = useState('');
  const [password, setPassword] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [demoLoading, setDemoLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault();
    setSubmitting(true);
    setError(null);

    try {
      if (mode === 'login') {
        await login({ usernameOrEmail, password });
      } else {
        await register({ username, email, firstName, lastName, password });
      }
      navigate('/review');
    } catch (err) {
      setError(err instanceof ApiError ? err.message : 'Authentication failed.');
    } finally {
      setSubmitting(false);
    }
  };

  const handleDemoAccount = async () => {
    setDemoLoading(true);
    setError(null);
    try {
      await login({ usernameOrEmail: 'demo@glyphledger.local', password: 'Demo1234!' });
      navigate('/review');
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) {
        try {
          await register({
            username: 'demo',
            email: 'demo@glyphledger.local',
            firstName: 'Demo',
            lastName: 'Reviewer',
            password: 'Demo1234!',
          });
          navigate('/review');
          return;
        } catch (regErr) {
          setError(
            regErr instanceof ApiError
              ? regErr.message
              : 'Could not initialize demo account.',
          );
          return;
        }
      }
      setError(err instanceof ApiError ? err.message : 'Demo login failed.');
    } finally {
      setDemoLoading(false);
    }
  };

  const busy = submitting || demoLoading;

  const switchMode = (next: 'login' | 'register') => {
    setMode(next);
    setError(null);
  };

  return (
    <div className="grid min-h-screen lg:grid-cols-[1.35fr_1fr]">
      <section className="flex min-w-0 flex-col px-4 py-6 sm:px-10 lg:py-10">
        <Link to="/" aria-label="GlyphLedger" className="self-start">
          <Wordmark className="text-4xl" />
        </Link>

        <h1 className="heading mt-12 text-[clamp(2.75rem,6.6vw,7.5rem)] lg:mt-auto">
          Every line read.
          <br />
          Every doubt marked.
        </h1>
        <p className="mt-5 max-w-[46ch] text-xl text-soft">
          Upload a scan or a PDF. GlyphLedger reads the text, shows how sure it is of each line, and
          learns from your corrections.
        </p>

        <ol className="mt-10 mb-4 max-w-3xl border-t-2 border-ink lg:mb-auto" aria-label="Sample readings">
          {SPECIMEN.map((line, idx) => (
            <li
              key={line.text}
              className="flex items-center gap-4 border-b border-rule py-2"
            >
              <span className="w-6 shrink-0 text-right font-mono text-xs text-soft">{idx + 1}</span>
              <span className="min-w-0 flex-1 border-l-[5px] border-double border-margin pl-4">
                <span
                  className="read-line inline-block max-w-full truncate bg-marker px-1.5 font-mono text-sm sm:text-base"
                  style={{ animationDelay: `${200 + idx * 260}ms` }}
                >
                  {line.text}
                </span>
              </span>
              <Confidence value={line.confidence} />
            </li>
          ))}
        </ol>
      </section>

      <section className="flex flex-col justify-center border-t-2 border-ink bg-sheet px-4 py-10 sm:px-12 lg:border-t-0 lg:border-l-2">
        <div className="mx-auto w-full max-w-md">
          <h2 className="heading text-5xl">{mode === 'login' ? 'Sign in' : 'Create an account'}</h2>

          <form onSubmit={(e) => void handleSubmit(e)} className="mt-8 space-y-5">
            {mode === 'login' ? (
              <Field
                id="login-identifier"
                label="Username or email"
                autoComplete="username"
                value={usernameOrEmail}
                onValue={setUsernameOrEmail}
              />
            ) : (
              <>
                <div className="grid grid-cols-2 gap-5">
                  <Field
                    id="reg-first"
                    label="First name"
                    autoComplete="given-name"
                    value={firstName}
                    onValue={setFirstName}
                  />
                  <Field
                    id="reg-last"
                    label="Last name"
                    autoComplete="family-name"
                    value={lastName}
                    onValue={setLastName}
                  />
                </div>
                <Field
                  id="reg-username"
                  label="Username"
                  autoComplete="username"
                  minLength={3}
                  maxLength={40}
                  value={username}
                  onValue={setUsername}
                />
                <Field
                  id="reg-email"
                  label="Email"
                  type="email"
                  autoComplete="email"
                  value={email}
                  onValue={setEmail}
                />
              </>
            )}
            <Field
              id="auth-password"
              label={mode === 'register' ? 'Password, at least 8 characters' : 'Password'}
              type="password"
              autoComplete={mode === 'register' ? 'new-password' : 'current-password'}
              minLength={mode === 'register' ? 8 : 1}
              value={password}
              onValue={setPassword}
            />

            {error && (
              <div role="alert" className="notice notice-error">
                {error}
              </div>
            )}

            <button type="submit" disabled={busy} className="btn btn-solid w-full text-lg">
              {submitting && <Loader2 className="h-4 w-4 animate-spin" />}
              {mode === 'login' ? 'Sign in' : 'Create account'}
            </button>
          </form>

          <p className="mt-4 text-soft">
            {mode === 'login' ? 'No account yet? ' : 'Already have an account? '}
            <button
              type="button"
              onClick={() => switchMode(mode === 'login' ? 'register' : 'login')}
              className="link text-ink"
            >
              {mode === 'login' ? 'Create one' : 'Sign in'}
            </button>
          </p>

          <div className="mt-10 border-t border-rule pt-6">
            <button
              type="button"
              onClick={() => void handleDemoAccount()}
              disabled={busy}
              className="btn w-full text-lg"
            >
              {demoLoading && <Loader2 className="h-4 w-4 animate-spin" />}
              Open the demo account
            </button>
            <p className="mt-2 text-sm text-soft">
              Four sample documents, already read. The demo is shared, so don’t upload anything private.
            </p>
          </div>
        </div>
      </section>
    </div>
  );
}
