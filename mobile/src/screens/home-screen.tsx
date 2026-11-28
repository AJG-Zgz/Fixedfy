import { StyleSheet, Text, View } from 'react-native';
import React from 'react';
import { useTranslation } from 'react-i18next';

/**
 * Pantalla placeholder de la spec 001 (T8.1): marca la app y demuestra i18n
 * ES/EN vía expo-localization + i18next. No hay negocio, login ni health real
 * en esta spec (endpoints contractuales se consumen con el api-client generado
 * cuando exista backend; aquí solo se muestran las keys de estado).
 */
export function HomeScreen() {
  const { t } = useTranslation();
  return (
    <View style={styles.container} testID="home-screen">
      <Text style={styles.title} accessibilityRole="header">
        {t('app.title')}
      </Text>
      <Text style={styles.subtitle}>{t('common.loading')}</Text>
      <View style={styles.statusRow}>
        <Text style={styles.statusText}>{t('health.status.healthy')}</Text>
        <Text style={styles.statusText}>{t('health.status.degraded')}</Text>
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    alignItems: 'center',
    justifyContent: 'center',
    backgroundColor: '#0B1220',
    padding: 24,
  },
  title: {
    fontSize: 32,
    fontWeight: '700',
    color: '#FFFFFF',
  },
  subtitle: {
    marginTop: 12,
    fontSize: 16,
    color: '#94A3B8',
  },
  statusRow: {
    flexDirection: 'row',
    gap: 16,
    marginTop: 24,
  },
  statusText: {
    fontSize: 14,
    color: '#208AEF',
  },
});
