import { setLanguage, useLanguage } from '../../i18n';

/** Offers the other language, by its own name. */
export function LanguageSwitch() {
  const other = useLanguage() === 'sr' ? 'en' : 'sr';
  return (
    <button type="button" lang={other} onClick={() => setLanguage(other)} className="link text-soft">
      {other === 'sr' ? 'Srpski' : 'English'}
    </button>
  );
}
