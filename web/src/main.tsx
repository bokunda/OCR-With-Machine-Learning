import { StrictMode } from 'react';
import { createRoot, hydrateRoot } from 'react-dom/client';
import { loadStoredSession } from './api/client';
import App from './App';
import './index.css';

const root = document.getElementById('root')!;
const app = (
  <StrictMode>
    <App />
  </StrictMode>
);

// The built "/" already holds the landing page. Signed-in people go to the app instead, so nothing matches it.
if (root.hasChildNodes() && !loadStoredSession()) {
  hydrateRoot(root, app);
} else {
  createRoot(root).render(app);
}
