import { useRouter, useSegments } from 'expo-router';
import { useEffect, type ReactNode } from 'react';
import { ActivityIndicator, StyleSheet, View } from 'react-native';

import { useSession } from './session-context';

/**
 * Guard de navegación (spec 002 T6.3):
 * - sin sesión y fuera de `/login` → redirige a `/login`;
 * - con sesión en `/login` → redirige a `/(tabs)`;
 * - mientras el refresh silencioso de arranque está en curso, muestra carga.
 *
 * La navegación vive aquí (no en el api-client): el middleware solo notifica la
 * expiración a través de `subscribeSessionExpired`.
 */
export function SessionGate({ children }: { readonly children: ReactNode }) {
  const { ready, authenticated } = useSession();
  const segments = useSegments();
  const router = useRouter();

  useEffect(() => {
    if (!ready) {
      return;
    }
    const onLoginRoute = segments[0] === 'login';
    if (!authenticated && !onLoginRoute) {
      router.replace('/login');
    } else if (authenticated && onLoginRoute) {
      router.replace('/(tabs)');
    }
  }, [ready, authenticated, segments, router]);

  if (!ready) {
    return (
      <View style={styles.loading} testID="session-loading">
        <ActivityIndicator size="large" color="#208AEF" />
      </View>
    );
  }

  return <>{children}</>;
}

const styles = StyleSheet.create({
  loading: {
    flex: 1,
    alignItems: 'center',
    justifyContent: 'center',
    backgroundColor: '#0B1220',
  },
});
