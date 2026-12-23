import type { DocumentDetailDto } from '../types/api';

export function buildLineTextMap(doc: DocumentDetailDto): Record<string, string> {
  const map: Record<string, string> = {};
  for (const page of doc.pages) {
    for (const line of page.lines) {
      map[line.id] = line.text;
    }
  }
  return map;
}

/** Applies a newer document version while keeping lines the user has edited but not saved. */
export function mergeUnsavedEdits(
  previous: DocumentDetailDto | null,
  next: DocumentDetailDto,
  editedTexts: Record<string, string>,
): Record<string, string> {
  const merged = buildLineTextMap(next);
  if (!previous) return merged;

  const previousTexts = buildLineTextMap(previous);
  for (const id of Object.keys(merged)) {
    const edited = editedTexts[id];
    if (edited !== undefined && id in previousTexts && edited !== previousTexts[id]) {
      merged[id] = edited;
    }
  }
  return merged;
}
