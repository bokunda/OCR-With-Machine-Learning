import { act, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { ApiError } from '../../api/client';
import { Confidence } from '../../components/common/CategoryBadge';
import { LanguageSwitch } from '../../components/common/LanguageSwitch';
import { errorText, LANGUAGE_KEY, setLanguage } from '../index';
import { sr } from '../sr';
import apiErrors from '../../../../services/core-api/src/GlyphLedger.Application/DTOs/ApiErrors.cs?raw';
import documentProcessor from '../../../../services/core-api/src/GlyphLedger.Infrastructure/Documents/DocumentProcessor.cs?raw';

afterEach(() => act(() => setLanguage('en')));

describe('Serbian texts', () => {
  it('cover every error the API explains', () => {
    const codes = [...apiErrors.matchAll(/new\(\s*"([a-z_]+)"/g)].map((m) => m[1]);
    expect(codes.length).toBeGreaterThan(40);
    expect(Object.keys(sr.errors).sort()).toEqual([...new Set(codes)].sort());
  });

  it('cover every reason a document could not be read', () => {
    const reasons =
      documentProcessor.slice(documentProcessor.indexOf('string DescribeFailure')).match(/"[A-Z][^"]+\."/g) ?? [];
    expect(reasons.map((r) => r.slice(1, -1)).sort()).toEqual(Object.keys(sr.readingErrors).sort());
  });

  it('use the right plural', () => {
    expect([1, 3, 5, 11, 21, 22].map(sr.review.title)).toEqual([
      '1 linija za proveru',
      '3 linije za proveru',
      '5 linija za proveru',
      '11 linija za proveru',
      '21 linija za proveru',
      '22 linije za proveru',
    ]);
  });
});

describe('language choice', () => {
  it('switches the page at once and is remembered', () => {
    render(
      <>
        <LanguageSwitch />
        <Confidence value={0.915} />
      </>,
    );
    expect(screen.getByText('91.5%')).toBeInTheDocument();
    act(() => screen.getByRole('button', { name: 'Srpski' }).click());
    expect(screen.getByText('91,5%')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'English' })).toBeInTheDocument();
    expect(localStorage.getItem(LANGUAGE_KEY)).toBe('sr');
  });

  it('explains errors in the chosen language, with the details from the server', () => {
    const error = new ApiError('Type at least 2 characters to search.', 400);
    error.code = 'search_too_short';
    error.args = { min: '2' };
    expect(errorText(error, (t) => t.search.failed)).toBe('Type at least 2 characters to search.');
    act(() => setLanguage('sr'));
    expect(errorText(error, (t) => t.search.failed)).toBe('Za pretragu upišite bar 2 znaka.');
    expect(errorText(new TypeError('offline'), (t) => t.search.failed)).toBe('Pretraga nije uspela. Pokušajte ponovo.');
  });
});
