import * as SecureStore from 'expo-secure-store';

import type { SecureStorageAdapter } from './types';

/**
 * Adaptador real sobre `expo-secure-store` (Keychain / Keystore).
 *
 * IMPORTANTE (MOB-S10): este fichero vive dentro de `src/session-store/**`, el
 * único path autorizado a importar `expo-secure-store` (ver eslint.config.js).
 * Requiere build nativo: no funciona en Expo Go web.
 */
export const nativeSecureStorage: SecureStorageAdapter = {
  getItemAsync: (key) => SecureStore.getItemAsync(key),
  setItemAsync: (key, value) => SecureStore.setItemAsync(key, value),
  deleteItemAsync: (key) => SecureStore.deleteItemAsync(key),
};
