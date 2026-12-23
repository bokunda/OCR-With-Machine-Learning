import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import bitcraftaLogo from '../assets/bitcrafta-logo.webp';
import review1600 from '../assets/review-1600.webp';
import review800 from '../assets/review-800.webp';
import search1600 from '../assets/search-1600.webp';
import search800 from '../assets/search-800.webp';
import studio1600 from '../assets/document-studio-1600.webp';
import studio800 from '../assets/document-studio-800.webp';
import { Wordmark } from '../components/common/Wordmark';
import { messages, setLanguage, type Language } from '../i18n';

const REPOSITORY = 'https://github.com/bokunda/glyphledger';
/** The query tells Bitcrafta's analytics where the visit came from, as on its other projects. */
const BITCRAFTA =
  'https://bitcrafta.com/projects/glyphledger/?utm_source=glyphledger&utm_medium=referral&utm_campaign=powered_by';

function Feature({ title, children, image }: { title: string; children: ReactNode; image: ReactNode }) {
  return (
    <section className="border-t-2 border-ink py-12 sm:py-16">
      <div className="grid gap-x-12 gap-y-3 lg:grid-cols-[1fr_1.2fr] lg:items-end">
        <h2 className="heading text-5xl sm:text-6xl">{title}</h2>
        <p className="max-w-[60ch] text-lg text-soft">{children}</p>
      </div>
      <div className="mt-8 border-2 border-ink">{image}</div>
    </section>
  );
}

/**
 * The public page, English at "/" and Serbian at "/sr/". It is also rendered to HTML during the build (src/prerender.tsx), so search engines and
 * link previews can read it without running the app. Keep it free of anything that needs a browser.
 */
export function LandingPage({ language }: { language: Language }) {
  const t = messages[language].landing;
  const other =
    language === 'sr'
      ? { language: 'en' as const, href: '/', name: 'English' }
      : { language: 'sr' as const, href: '/sr/', name: 'Srpski' };
  // The app goes on in the language of the page the visitor came from.
  const keepLanguage = () => setLanguage(language);

  return (
    <div className="mx-auto max-w-[1300px] px-4 sm:px-8">
      <header className="flex items-center justify-between gap-4 py-5">
        <Wordmark className="text-3xl" />
        <nav className="flex items-center gap-5">
          <a
            href={other.href}
            hrefLang={other.language}
            lang={other.language}
            onClick={() => setLanguage(other.language)}
            className="link"
          >
            {other.name}
          </a>
          <a href={REPOSITORY} className="link hidden sm:inline">
            {t.sourceCode}
          </a>
          <Link to="/auth" onClick={keepLanguage} className="link">
            {t.signIn}
          </Link>
        </nav>
      </header>

      <main>
        <section className="pt-8 pb-12 sm:pt-14 sm:pb-16">
          <h1 className="heading max-w-[13ch] text-[clamp(3.25rem,10vw,8.5rem)]">{t.title}</h1>
          <p className="mt-6 max-w-[56ch] text-xl text-soft">{t.intro}</p>
          <div className="mt-8 flex flex-wrap items-center gap-4">
            <Link to="/auth" onClick={keepLanguage} className="btn btn-solid text-lg">
              {t.demo}
            </Link>
            <span className="text-soft">{t.demoNote}</span>
          </div>
          <div className="mt-10 border-2 border-ink">
            <img
              src={review1600}
              srcSet={`${review800} 800w, ${review1600} 1600w`}
              sizes="(min-width: 1300px) 1236px, 100vw"
              width={1600}
              height={1000}
              fetchPriority="high"
              className="block h-auto w-full"
              alt={t.reviewAlt}
            />
          </div>
        </section>

        <Feature
          title={t.checkTitle}
          image={
            <img
              src={studio1600}
              srcSet={`${studio800} 800w, ${studio1600} 1600w`}
              sizes="(min-width: 1300px) 1236px, 100vw"
              width={1600}
              height={1000}
              loading="lazy"
              className="block h-auto w-full"
              alt={t.studioAlt}
            />
          }
        >
          {t.checkText}
        </Feature>

        <Feature
          title={t.searchTitle}
          image={
            <img
              src={search1600}
              srcSet={`${search800} 800w, ${search1600} 1600w`}
              sizes="(min-width: 1300px) 1236px, 100vw"
              width={1600}
              height={467}
              loading="lazy"
              className="block h-auto w-full"
              alt={t.searchAlt}
            />
          }
        >
          {t.searchText}
        </Feature>

        <section className="border-t-2 border-ink py-12 sm:py-16">
          <h2 className="heading text-5xl sm:text-6xl">{t.factsTitle}</h2>
          <dl className="mt-8 border-t border-rule">
            {t.facts.map(([term, detail]) => (
              <div key={term} className="grid gap-x-6 border-b border-rule py-3 sm:grid-cols-[10rem_1fr]">
                <dt className="font-bold">{term}</dt>
                <dd className="text-soft">{detail}</dd>
              </div>
            ))}
          </dl>
          <div className="mt-10 flex flex-wrap gap-4">
            <Link to="/auth" onClick={keepLanguage} className="btn btn-solid text-lg">
              {t.demo}
            </Link>
            <a href={`${REPOSITORY}#readme`} className="btn text-lg">
              {t.selfHost}
            </a>
          </div>
        </section>
      </main>

      <footer className="flex flex-wrap items-center justify-between gap-x-8 gap-y-3 border-t-2 border-ink py-6 text-soft">
        <span>{t.footer}</span>
        <a href={REPOSITORY} className="link">
          github.com/bokunda/glyphledger
        </a>
        <a href={BITCRAFTA} className="inline-flex items-center gap-2 hover:text-ink">
          {t.poweredBy}
          <img src={bitcraftaLogo} width={123} height={16} loading="lazy" alt="Bitcrafta" />
        </a>
      </footer>
    </div>
  );
}
