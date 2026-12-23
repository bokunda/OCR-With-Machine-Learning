import { StrictMode } from 'react';
import { createRoot, hydrateRoot } from 'react-dom/client';
import { loadStoredSession } from './api/client';
import App from './App';
import { storedLanguage } from './i18n';
import './index.css';

const root = document.getElementById('root')!;
const app = (
  <StrictMode>
    <App />
  </StrictMode>
);

const signedOut = !loadStoredSession();

if (signedOut && window.location.pathname === '/' && storedLanguage() === 'sr') {
  // Someone who picked Serbian before should not have to pick it again.
  window.location.replace('/sr/');
} else if (root.hasChildNodes() && signedOut) {
  // The built "/" and "/sr/" already hold the landing page. Signed-in people go to the app instead, so nothing
  // matches it.
  hydrateRoot(root, app);
} else {
  createRoot(root).render(app);
}
