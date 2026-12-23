import { BarChart3, FileScan, FolderKanban, LogOut } from 'lucide-react';
import { Link, NavLink, Outlet, useNavigate } from 'react-router-dom';
import { useAuth } from '../../context/AuthContext';

export function AppLayout() {
  const { user, logout } = useAuth();
  const navigate = useNavigate();

  const handleLogout = async () => {
    await logout();
    navigate('/auth');
  };

  return (
    <div className="flex min-h-screen flex-col bg-slate-950 text-slate-100">
      <header className="sticky top-0 z-30 border-b border-slate-800/90 bg-slate-950/90 backdrop-blur-md">
        <div className="mx-auto flex h-14 max-w-[1600px] items-center justify-between gap-4 px-4 sm:px-6">
          <div className="flex items-center gap-6">
            <Link to="/workspace" className="flex items-center gap-2.5">
              <div className="flex h-8 w-8 items-center justify-center rounded-lg bg-gradient-to-br from-indigo-500 to-sky-500 text-white shadow-md shadow-indigo-500/20">
                <FileScan className="h-4.5 w-4.5" />
              </div>
              <div className="leading-tight">
                <span className="block text-sm font-bold tracking-tight text-white">
                  DocuMind Studio
                </span>
                <span className="block text-[10px] font-medium uppercase tracking-wider text-indigo-300/80">
                  OCR &bull; Vision &bull; Active ML
                </span>
              </div>
            </Link>

            <nav className="flex items-center gap-1">
              <NavLink
                to="/workspace"
                className={({ isActive }) =>
                  `inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-xs font-medium transition ${
                    isActive
                      ? 'bg-indigo-500/15 text-indigo-200 ring-1 ring-indigo-500/30'
                      : 'text-slate-400 hover:bg-slate-900 hover:text-slate-200'
                  }`
                }
              >
                <FolderKanban className="h-3.5 w-3.5" />
                <span>Workspace</span>
              </NavLink>
              <NavLink
                to="/analytics"
                className={({ isActive }) =>
                  `inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-xs font-medium transition ${
                    isActive
                      ? 'bg-indigo-500/15 text-indigo-200 ring-1 ring-indigo-500/30'
                      : 'text-slate-400 hover:bg-slate-900 hover:text-slate-200'
                  }`
                }
              >
                <BarChart3 className="h-3.5 w-3.5" />
                <span>ML Analytics</span>
              </NavLink>
            </nav>
          </div>

          <div className="flex items-center gap-3">
            {user && (
              <div className="hidden items-center gap-2 rounded-full border border-slate-800 bg-slate-900/90 px-3 py-1 sm:flex">
                <span className="flex h-5 w-5 items-center justify-center rounded-full bg-indigo-500/25 text-[11px] font-semibold text-indigo-200">
                  {(user.firstName?.[0] ?? user.username[0] ?? 'U').toUpperCase()}
                </span>
                <span className="text-xs font-medium text-slate-200">
                  {user.firstName || user.lastName
                    ? `${user.firstName} ${user.lastName}`.trim()
                    : user.username}
                </span>
                <span className="font-mono text-[11px] text-slate-400">@{user.username}</span>
              </div>
            )}

            <button
              type="button"
              onClick={() => void handleLogout()}
              className="inline-flex items-center gap-1.5 rounded-lg border border-slate-800 bg-slate-900 px-2.5 py-1.5 text-xs font-medium text-slate-300 transition hover:border-slate-700 hover:bg-slate-800 hover:text-white"
            >
              <LogOut className="h-3.5 w-3.5" />
              <span className="hidden sm:inline">Sign Out</span>
            </button>
          </div>
        </div>
      </header>

      <main className="flex-1">
        <Outlet />
      </main>
    </div>
  );
}
