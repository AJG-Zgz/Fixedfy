import { Tabs } from 'expo-router';
import React from 'react';
import { Text } from 'react-native';
import { useTranslation } from 'react-i18next';

/**
 * Pestañas raíz (spec 001 T8.1; spec 006 T6 añade «Incidencias»). El icono es
 * un glifo de texto deliberadamente (cero dependencias nuevas, plan 006 §6:
 * `@expo/vector-icons` no está instalado): se sustituirá cuando el design
 * system de móvil tenga iconos propios (roadmap). La pantalla vive en
 * `src/screens/incidents-list-screen` (las rutas no llevan lógica).
 */
export default function TabsLayout() {
  const { t } = useTranslation();
  return (
    <Tabs
      screenOptions={{
        tabBarActiveTintColor: '#208AEF',
      }}
    >
      <Tabs.Screen
        name="index"
        options={{
          title: t('app.title'),
          headerShown: false,
        }}
      />
      <Tabs.Screen
        name="tickets"
        options={{
          title: t('incident.tab'),
          headerShown: false,
          tabBarIcon: ({ color }) => (
            <Text
              accessibilityRole="image"
              accessibilityLabel={t('incident.tab')}
              style={{ color, fontSize: 20, lineHeight: 22 }}
            >
              ≡
            </Text>
          ),
        }}
      />
    </Tabs>
  );
}
