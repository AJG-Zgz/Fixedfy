import { Tabs } from 'expo-router';
import React from 'react';
import { useTranslation } from 'react-i18next';

/**
 * Pestañas raíz (spec 001 T8.1). En 001 solo existe la pantalla placeholder;
 * tickets/notificaciones llegarán con las specs de ticketing y notificaciones
 * (ahí se añadirán iconos reales, p. ej. @expo/vector-icons vía `expo install`).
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
    </Tabs>
  );
}
