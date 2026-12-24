import { Link, NavLink, Outlet, useNavigate } from 'react-router-dom';
import { useAuth } from '../../context/AuthContext';
import { Wordmark } from '../common/Wordmark';
import { useT } from '../../i18n';
import { LanguageSwitch } from '../common/LanguageSwitch';

const navClass = ({ isActive }: { isActive: boolean }) =>
  `border-b-[6px] border-double pt-1.5 text-lg font-bold ${
    isActive ? 'border-ink' : 'border-transparent text-soft hover:text-ink'
  }`;

export function AppLayout() {
  const t = useT();
  const { user, logout } = useAuth();
  const navigate = useNavigate();

  const handleLogout = async () => {
    await logout();
    navigate('/auth');
  };

  const displayName = user ? `${user.firstName} ${user.lastName}`.trim() || user.username : '';

  return (
    <div className="flex min-h-screen flex-col lg:h-dvh">
      <header className="mx-auto flex shrink-0 w-full max-w-[1500px] flex-wrap items-center gap-x-4 gap-y-3 sm:gap-x-8 px-4 py-4 sm:px-8">
        <Link to="/review" aria-label="GlyphLedger">
          <Wordmark className="text-2xl sm:text-3xl" />
        </Link>
        {/* On a phone the pages get a row of their own under the name. */}
        <nav className="order-last flex w-full gap-5 sm:order-none sm:w-auto sm:gap-6">
          <NavLink to="/review" className={navClass}>
            {t.layout.review}
          </NavLink>
          <NavLink to="/workspace" className={navClass}>
            {t.layout.documents}
          </NavLink>
          <NavLink to="/analytics" className={navClass}>
            {t.layout.model}
          </NavLink>
          <NavLink to="/search" className={navClass}>
            {t.layout.search}
          </NavLink>
        </nav>
        <div className="ml-auto flex items-baseline gap-4">
          <LanguageSwitch />
          <Link to="/account" className="link text-soft">
            <span className="hidden sm:inline">{displayName}</span>
            <span className="sm:hidden">{t.layout.account}</span>
          </Link>
          <button type="button" onClick={() => void handleLogout()} className="link">
            {t.layout.signOut}
          </button>
        </div>
      </header>

      <main className="flex flex-1 flex-col lg:min-h-0 lg:overflow-y-auto">
        <Outlet />
      </main>
    </div>
  );
}
