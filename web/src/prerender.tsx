import { renderToString } from 'react-dom/server';
import { StaticRouter } from 'react-router-dom';
import { messages, type Language } from './i18n';
import { LandingPage } from './pages/LandingPage';

/** Used only by scripts/prerender.mjs during the build. */
export function renderLanding(language: Language): string {
  return renderToString(
    <StaticRouter location={language === 'sr' ? '/sr/' : '/'}>
      <LandingPage language={language} />
    </StaticRouter>,
  );
}

export const landingHead = (language: Language) => messages[language].landing.head;
