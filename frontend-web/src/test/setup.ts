import '@testing-library/jest-dom/vitest';
import { cleanup } from '@testing-library/react';
import { afterEach } from 'vitest';
import i18n from '../i18n';
import { useUiStore } from '../stores/ui-store';

// Aislamiento entre tests: desmontar RTL y volver al idioma por defecto (ES),
// porque i18next y el store de UI son singletons por módulo de test-file.
// El auth-store NO se importa aquí: cargarlo antes de los `vi.mock` de cada
// suite dejaría el store enlazado a la implementación real de auth-api.
// Cada suite de auth resetea su estado en `beforeEach`.
afterEach(async () => {
  cleanup();
  await i18n.changeLanguage('es');
  useUiStore.setState({ language: 'es' });
});
