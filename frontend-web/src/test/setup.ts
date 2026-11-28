import '@testing-library/jest-dom/vitest';
import { cleanup } from '@testing-library/react';
import { afterEach } from 'vitest';
import i18n from '../i18n';
import { useUiStore } from '../stores/ui-store';

// Aislamiento entre tests: desmontar RTL y volver al idioma por defecto (ES),
// porque i18next y el store Zustand son singletons por módulo de test-file.
afterEach(async () => {
  cleanup();
  await i18n.changeLanguage('es');
  useUiStore.setState({ language: 'es' });
});
