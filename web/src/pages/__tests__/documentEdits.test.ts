import { describe, expect, it } from 'vitest';
import type { DocumentDetailDto } from '../../types/api';
import { mergeUnsavedEdits } from '../documentEdits';

const docWith = (texts: Record<string, string>) =>
  ({
    pages: [{ lines: Object.entries(texts).map(([id, text]) => ({ id, text })) }],
  }) as unknown as DocumentDetailDto;

describe('mergeUnsavedEdits', () => {
  it('keeps unsaved local edits and takes remote text for untouched lines', () => {
    const merged = mergeUnsavedEdits(
      docWith({ a: 'A', b: 'B' }),
      docWith({ a: 'A remote', b: 'B remote' }),
      { a: 'A', b: 'B mine' },
    );
    expect(merged).toEqual({ a: 'A remote', b: 'B mine' });
  });

  it('drops edits for lines replaced by a re-run of OCR', () => {
    expect(mergeUnsavedEdits(docWith({ a: 'A' }), docWith({ z: 'Z' }), { a: 'mine' })).toEqual({
      z: 'Z',
    });
  });
});
