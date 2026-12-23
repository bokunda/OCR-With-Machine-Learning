import { Link, NavLink, Outlet, useNavigate } from 'react-router-dom';
import { useAuth } from '../../context/AuthContext';
import { Wordmark } from '../common/Wordmark';

const navClass = ({ isActive }: { isActive: boolean }) =>
  `border-b-[6px] border-double pt-1.5 text-lg font-bold ${
    isActive ? 'border-ink' : 'border-transparent text-soft hover:text-ink'
  }`;

export function AppLayout() {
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
        <Link to="/workspace" aria-label="GlyphLedger">
          <Wordmark className="text-2xl sm:text-3xl" />
        </Link>
        <nav className="flex gap-4 sm:gap-6">
          <NavLink to="/workspace" className={navClass}>
            Documents
          </NavLink>
          <NavLink to="/analytics" className={navClass}>
            Model
          </NavLink>
        </nav>
        <div className="ml-auto flex items-baseline gap-4">
          <span className="hidden text-soft sm:inline">{displayName}</span>
          <button type="button" onClick={() => void handleLogout()} className="link">
            Sign out
          </button>
        </div>
      </header>

      <main className="flex flex-1 flex-col lg:min-h-0 lg:overflow-y-auto">
        <Outlet />
      </main>
    </div>
  );
}
