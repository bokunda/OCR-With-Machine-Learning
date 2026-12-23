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

const REPOSITORY = 'https://github.com/bokunda/glyphledger';
/** The query tells Bitcrafta's analytics where the visit came from, as on its other projects. */
const BITCRAFTA =
  'https://bitcrafta.com/projects/glyphledger/?utm_source=glyphledger&utm_medium=referral&utm_campaign=powered_by';

const FACTS = [
  ['Reads', 'PNG, JPEG, WebP and TIFF images, and PDFs with many pages, up to 20 MB each'],
  ['Languages', 'English and Serbian, in Latin and Cyrillic script'],
  ['Picks out', 'Document numbers, dates and other fields, faces, and the type: ID card, form or document'],
  ['Exports', 'Searchable PDF, text, Markdown and JSON for a document, CSV and Excel for a folder'],
  ['Runs on', 'Your own server with Docker. No graphics card and no paid API needed'],
  ['Price', 'Free and open source, under the MIT license'],
];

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
 * The public page at "/". It is also rendered to HTML during the build (src/prerender.tsx), so search engines and
 * link previews can read it without running the app. Keep it free of anything that needs a browser.
 */
export function LandingPage() {
  return (
    <div className="mx-auto max-w-[1300px] px-4 sm:px-8">
      <header className="flex items-center justify-between gap-4 py-5">
        <Wordmark className="text-3xl" />
        <nav className="flex items-center gap-5">
          <a href={REPOSITORY} className="link">
            Source code
          </a>
          <Link to="/auth" className="link">
            Sign in
          </Link>
        </nav>
      </header>

      <main>
        <section className="pt-8 pb-12 sm:pt-14 sm:pb-16">
          <h1 className="heading max-w-[13ch] text-[clamp(3.25rem,10vw,8.5rem)]">OCR that marks every doubt</h1>
          <p className="mt-6 max-w-[56ch] text-xl text-soft">
            GlyphLedger turns scans and PDFs into text, shows how sure it is of each line, and learns from your
            corrections.
          </p>
          <div className="mt-8 flex flex-wrap items-center gap-4">
            <Link to="/auth" className="btn btn-solid text-lg">
              Try the demo
            </Link>
            <span className="text-soft">No sign-up. Four sample documents, already read.</span>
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
              alt="Review queue: a misread signature highlighted on a scanned driver license, next to 19 lines to check with their confidence"
            />
          </div>
        </section>

        <Feature
          title="Check only what needs checking"
          image={
            <img
              src={studio1600}
              srcSet={`${studio800} 800w, ${studio1600} 1600w`}
              sizes="(min-width: 1300px) 1236px, 100vw"
              width={1600}
              height={1000}
              loading="lazy"
              className="block h-auto w-full"
              alt="A scanned driver license with a box around every recognized line, beside the text and its confidence"
            />
          }
        >
          Lines the reader was unsure about wait in one queue, the least certain first, each next to its place on the
          scan. In a document, every line of text is linked to its box on the page. When you confirm or change a
          document’s type, the model that recognizes types learns from it.
        </Feature>

        <Feature
          title="Find a word in either script"
          image={
            <img
              src={search1600}
              srcSet={`${search800} 800w, ${search1600} 1600w`}
              sizes="(min-width: 1300px) 1236px, 100vw"
              width={1600}
              height={467}
              loading="lazy"
              className="block h-auto w-full"
              alt="Search for a word typed in Cyrillic that finds a line printed in Latin script"
            />
          }
        >
          Search the text of all your documents at once. A Serbian word typed in Cyrillic also finds the lines printed
          in Latin script, and the other way round.
        </Feature>

        <section className="border-t-2 border-ink py-12 sm:py-16">
          <h2 className="heading text-5xl sm:text-6xl">What it does</h2>
          <dl className="mt-8 border-t border-rule">
            {FACTS.map(([term, detail]) => (
              <div key={term} className="grid gap-x-6 border-b border-rule py-3 sm:grid-cols-[10rem_1fr]">
                <dt className="font-bold">{term}</dt>
                <dd className="text-soft">{detail}</dd>
              </div>
            ))}
          </dl>
          <div className="mt-10 flex flex-wrap gap-4">
            <Link to="/auth" className="btn btn-solid text-lg">
              Try the demo
            </Link>
            <a href={`${REPOSITORY}#readme`} className="btn text-lg">
              Run it yourself
            </a>
          </div>
        </section>
      </main>

      <footer className="flex flex-wrap items-center justify-between gap-x-8 gap-y-3 border-t-2 border-ink py-6 text-soft">
        <span>GlyphLedger, OCR with machine learning</span>
        <a href={REPOSITORY} className="link">
          github.com/bokunda/glyphledger
        </a>
        <a href={BITCRAFTA} className="inline-flex items-center gap-2 hover:text-ink">
          Powered by
          <img src={bitcraftaLogo} width={123} height={16} loading="lazy" alt="Bitcrafta" />
        </a>
      </footer>
    </div>
  );
}
