import { useEffect, useState, type FormEvent } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { apiClient, ApiError } from '../api/client';
import type { SearchResultDto } from '../types/api';

export function SearchPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const query = searchParams.get('q') ?? '';
  const [input, setInput] = useState(query);
  const [results, setResults] = useState<SearchResultDto[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setInput(query);
    setResults(null);
    setError(null);
    if (!query) return;
    let cancelled = false;
    apiClient
      .search(query)
      .then((found) => !cancelled && setResults(found))
      .catch(
        (err) => !cancelled && setError(err instanceof ApiError ? err.message : 'The search failed. Try again.'),
      );
    return () => {
      cancelled = true;
    };
  }, [query]);

  const handleSubmit = (e: FormEvent) => {
    e.preventDefault();
    const next = input.trim();
    setSearchParams(next ? { q: next } : {});
  };

  return (
    <div className="mx-auto w-full max-w-[1500px] px-4 pt-6 pb-16 sm:px-8">
      <form role="search" onSubmit={handleSubmit} className="flex max-w-4xl items-end gap-4">
        <input
          type="search"
          aria-label="Search the text of all documents"
          autoFocus
          maxLength={200}
          value={input}
          onChange={(e) => setInput(e.target.value)}
          placeholder="Search all documents"
          className="field heading min-w-0 flex-1 text-4xl sm:text-6xl"
        />
        <button type="submit" className="btn btn-solid text-lg">
          Search
        </button>
      </form>
      <p className="mt-3 text-soft">
        Finds words in the text and in file names. Capitals, accents and Cyrillic or Latin script make no
        difference.
      </p>

      {error && (
        <p role="alert" className="notice notice-error mt-8">
          {error}
        </p>
      )}

      {query && !results && !error && <p className="mt-10 text-soft">Searching…</p>}

      {results?.length === 0 && <p className="heading mt-12 text-4xl">No document mentions “{query}”</p>}

      {results && results.length > 0 && (
        <ol className="mt-10 border-t-2 border-ink">
          {results.map((result) => (
            <li
              key={result.documentId}
              className="grid gap-x-8 gap-y-2 border-b-2 border-ink py-5 md:grid-cols-[18rem_1fr]"
            >
              <div className="min-w-0">
                <Link to={`/documents/${result.documentId}`} className="text-xl font-bold break-all hover:underline">
                  {result.documentName}
                </Link>
                <p className="text-sm text-soft">{result.folderName}</p>
              </div>
              {result.matches.length === 0 ? (
                <p className="text-soft">The file name matches.</p>
              ) : (
                <ul className="min-w-0 border-t border-rule md:border-t-0">
                  {result.matches.map((match) => (
                    <li key={match.lineId} className="border-b border-rule last:border-b-0">
                      <Link
                        to={`/documents/${result.documentId}?line=${match.pageNumber}-${match.lineIndex}`}
                        className="flex items-baseline gap-4 py-2 hover:bg-marker/35"
                      >
                        <span className="min-w-0 flex-1 font-mono text-sm break-words">
                          <span className="bg-marker px-1">{match.text}</span>
                        </span>
                        <span className="shrink-0 text-sm text-soft">page {match.pageNumber}</span>
                      </Link>
                    </li>
                  ))}
                </ul>
              )}
            </li>
          ))}
        </ol>
      )}
    </div>
  );
}
