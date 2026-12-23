export type Language = 'en' | 'sr';

const rules = { en: new Intl.PluralRules('en'), sr: new Intl.PluralRules('sr') };

/** The form of a word that goes with a number, such as "1 linija", "3 linije", "5 linija". */
export function pluralIn(
  language: Language,
  count: number,
  forms: { one: string; few?: string; other: string },
): string {
  const rule = rules[language].select(count);
  return rule === 'one' ? forms.one : rule === 'few' ? (forms.few ?? forms.other) : forms.other;
}
