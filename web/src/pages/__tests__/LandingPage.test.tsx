import { act, render, screen } from '@testing-library/react';
import { hydrateRoot } from 'react-dom/client';
import { afterEach, describe, expect, it, vi } from 'vitest';
import App from '../../App';
import { STORAGE_KEY } from '../../api/client';
import { renderLanding } from '../../prerender';

afterEach(() => {
  localStorage.clear();
  window.history.replaceState(null, '', '/');
});

describe('landing page', () => {
  it.each([
    ['en', '/', 'OCR that marks every doubt'],
    ['sr', '/sr/', 'OCR koji označi svaku sumnju'],
  ] as const)(
    'is complete in the HTML that search engines get, and the app takes it over unchanged (%s)',
    async (language, path, title) => {
      window.history.replaceState(null, '', path);
      const container = document.createElement('div');
      container.innerHTML = renderLanding(language);
      const heading = container.querySelector('h1');
      expect(heading).toHaveTextContent(title);
      container.querySelectorAll('img').forEach((img) => expect(img.alt).not.toBe(''));

      const onRecoverableError = vi.fn();
      await act(async () => {
        hydrateRoot(container, <App />, { onRecoverableError });
      });
      expect(onRecoverableError).not.toHaveBeenCalled();
      expect(container.querySelector('h1')).toBe(heading);
    },
  );

  it('sends signed-in people to the app', () => {
    localStorage.setItem(
      STORAGE_KEY,
      JSON.stringify({
        accessToken: 'a',
        refreshToken: 'r',
        expiresAtUtc: new Date(Date.now() + 3_600_000).toISOString(),
        user: { id: '1', username: 'demo', firstName: 'Demo', lastName: 'Reviewer' },
      }),
    );
    vi.stubGlobal(
      'fetch',
      vi.fn(() => new Promise(() => {})),
    );
    render(<App />);
    expect(window.location.pathname).toBe('/review');
    expect(screen.queryByText('OCR that marks every doubt')).toBeNull();
    vi.unstubAllGlobals();
  });
});
