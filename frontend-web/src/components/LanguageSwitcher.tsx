import { useTranslation } from 'react-i18next';
import { SUPPORTED_LANGUAGES, type SupportedLanguage } from '../i18n';
import { useUiStore } from '../stores/ui-store';

/**
 * Selector ES/EN visible en el layout (decisión P4). Cambia el idioma vía
 * Zustand + i18next sin recargar la página (T7.3). "ES"/"EN" son códigos
 * ISO 639-1 autoevidentes en cualquier idioma, no prosa traducible.
 */
export function LanguageSwitcher() {
  const { t } = useTranslation();
  const language = useUiStore((state) => state.language);
  const setLanguage = useUiStore((state) => state.setLanguage);

  return (
    <div className="language-switcher" role="group" aria-label={t('app.title')}>
      {SUPPORTED_LANGUAGES.map((code: SupportedLanguage) => (
        <button
          key={code}
          type="button"
          lang={code}
          className={language === code ? 'is-active' : undefined}
          aria-pressed={language === code}
          disabled={language === code}
          onClick={() => {
            setLanguage(code);
          }}
        >
          {code.toUpperCase()}
        </button>
      ))}
    </div>
  );
}
