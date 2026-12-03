/**
 * Setup global de Jest (spec 002 T6.2).
 *
 * `expo-secure-store` requiere el módulo nativo (Keychain/Keystore); en Jest no
 * existe. Se mockea aquí una vez para todas las suites con un almacén en
 * memoria, de modo que el `sessionStore` singleton funcione sin dispositivo.
 * Los tests que necesiten aislamiento inyectan su propio adaptador
 * (`createMemorySecureStorage` / `createInMemorySessionStore`).
 */
jest.mock('expo-secure-store', () => {
  const values = new Map<string, string>();
  return {
    __esModule: true,
    getItemAsync: jest.fn(async (key: string) => values.get(key) ?? null),
    setItemAsync: jest.fn(async (key: string, value: string) => {
      values.set(key, value);
    }),
    deleteItemAsync: jest.fn(async (key: string) => {
      values.delete(key);
    }),
    isAvailableAsync: jest.fn(async () => true),
  };
});
