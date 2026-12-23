import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { apiClient, ApiError, saveStoredSession } from '../../api/client';
import { AuthProvider } from '../../context/AuthContext';
import { AccountPage } from '../AccountPage';

function openAccount(isDemo: boolean) {
  saveStoredSession({
    accessToken: 'a',
    refreshToken: 'r',
    expiresAtUtc: new Date(Date.now() + 900_000).toISOString(),
    user: { id: 'u1', username: 'ana', email: 'ana@example.test', firstName: 'Ana', lastName: 'A', isDemo },
  });
  render(
    <AuthProvider>
      <MemoryRouter>
        <AccountPage />
      </MemoryRouter>
    </AuthProvider>,
  );
}

describe('AccountPage', () => {
  beforeEach(() => localStorage.clear());
  afterEach(() => {
    vi.restoreAllMocks();
    localStorage.clear();
  });

  it('changes the password and shows why it could not', async () => {
    const change = vi
      .spyOn(apiClient, 'changePassword')
      .mockRejectedValueOnce(new ApiError('The current password is not correct.', 400))
      .mockResolvedValue();
    openAccount(false);

    fireEvent.change(screen.getByLabelText('Current password'), { target: { value: 'old' } });
    fireEvent.change(screen.getByLabelText(/^New password/), { target: { value: 'new-password' } });
    fireEvent.click(screen.getByRole('button', { name: 'Change password' }));
    expect(await screen.findByText('The current password is not correct.')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Change password' }));
    expect(await screen.findByText('The password was changed.')).toBeInTheDocument();
    expect(change).toHaveBeenLastCalledWith('old', 'new-password');
  });

  it('deletes the account only after a second step with the password', async () => {
    const remove = vi.spyOn(apiClient, 'deleteAccount').mockResolvedValue();
    openAccount(false);

    fireEvent.click(screen.getByRole('button', { name: 'Delete account…' }));
    expect(remove).not.toHaveBeenCalled();
    fireEvent.change(screen.getByLabelText('Your password'), { target: { value: 'secret' } });
    fireEvent.click(screen.getByRole('button', { name: 'Delete my account and documents' }));
    await waitFor(() => expect(remove).toHaveBeenCalledWith('secret'));
  });

  it('offers neither in the shared demo account', () => {
    openAccount(true);
    expect(screen.getByText(/shared by everyone/)).toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });
});
