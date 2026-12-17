import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  ActivityIndicator,
  Pressable,
  ScrollView,
  StyleSheet,
  Text,
  View,
} from 'react-native';

import { formatIncidentDate, ticketingErrorKey } from '@/features/ticketing';
import { incidentStatusLabelKey } from '@/features/ticketing/incident-status';
import { useIncidentDetail } from '@/features/ticketing/ticketing-queries';

import { RADIUS, SCREEN_COLORS, SPACING } from './theme';

/**
 * Detalle read-only de la incidencia (spec 006 US-3 / D7, tarea T6) en
 * `app/tickets/[id].tsx`. La descripción es Markdown CRUDO del contrato y se
 * pinta como <Text> de texto plano tal cual (D2): SIN WebView, SIN HTML, sin
 * parseo — el mismo requisito anti-XSS que la web T5, cubierto por test
 * (`__tests__/incident-detail-screen.test.tsx` y el guard estático
 * `ticketing-security.test.ts`).
 *
 * 404 → `incident.errors.IncidentNotFound` + volver (respuesta uniforme para
 * inexistente y cross-tenant, US-3: la app no puede revelar existencia). Los
 * demás errores se traducen por código estable; los 401 persistentes los
 * gestiona el `SessionGate`. `justCreated` (param de ruta `created=1` tras el
 * POST) muestra el aviso de éxito una sola vez, desechable (patrón web T5).
 */

export interface IncidentDetailScreenProps {
  readonly incidentId: string;
  /** true cuando la navegación vino del alta recién hecha (param `created`). */
  readonly justCreated?: boolean;
  readonly onBack?: () => void;
}

function DetailRow({
  labelKey,
  value,
  fallbackKey,
  testId,
}: {
  readonly labelKey: string;
  readonly value: string | null | undefined;
  readonly fallbackKey: string;
  readonly testId: string;
}) {
  const { t } = useTranslation();
  const shown = typeof value === 'string' && value.trim() !== '' ? value : t(fallbackKey);
  return (
    <View style={styles.row}>
      <Text style={styles.rowLabel}>{t(labelKey)}</Text>
      <Text style={styles.rowValue} testID={testId}>
        {shown}
      </Text>
    </View>
  );
}

export function IncidentDetailScreen({
  incidentId,
  justCreated = false,
  onBack,
}: IncidentDetailScreenProps) {
  const { t } = useTranslation();
  const { status, data, error } = useIncidentDetail(incidentId);
  const [noticeDismissed, setNoticeDismissed] = useState(false);

  const showNotice = justCreated && noticeDismissed === false;

  return (
    <ScrollView
      style={styles.container}
      contentContainerStyle={styles.content}
      testID="incident-detail-screen"
    >
      <Text style={styles.header} accessibilityRole="header">
        {t('incident.detail.heading')}
      </Text>

      {showNotice && (
        <View
          style={styles.notice}
          accessibilityRole="status"
          accessibilityLiveRegion="polite"
          testID="incident-created-banner"
        >
          <Text style={styles.noticeText}>{t('incident.created')}</Text>
          <Pressable
            testID="incident-created-dismiss"
            accessibilityRole="button"
            accessibilityLabel={t('incident.createdDismiss')}
            onPress={() => {
              setNoticeDismissed(true);
            }}
            hitSlop={8}
          >
            <Text style={styles.noticeDismiss}>{t('incident.createdDismiss')}</Text>
          </Pressable>
        </View>
      )}

      {status === 'loading' && data === null && (
        <View style={styles.loading} testID="incident-detail-loading">
          <ActivityIndicator color={SCREEN_COLORS.primary} />
          <Text style={styles.loadingText}>{t('common.loading')}</Text>
        </View>
      )}

      {status === 'error' && error !== null && (
        <View style={styles.alert} accessibilityRole="alert" testID="incident-detail-error">
          <Text style={styles.alertText}>{t(ticketingErrorKey(error.code))}</Text>
          <Pressable
            testID="incident-detail-back"
            accessibilityRole="button"
            accessibilityLabel={t('incident.detail.back')}
            onPress={() => {
              onBack?.();
            }}
            style={({ pressed }) => [styles.secondaryButton, pressed && styles.pressed]}
          >
            <Text style={styles.secondaryButtonText}>{t('incident.detail.back')}</Text>
          </Pressable>
        </View>
      )}

      {data !== null && (
        <>
          <Text style={styles.title} testID="incident-title">
            {data.title ?? t('incident.unknownTitle')}
          </Text>
          <DetailRow
            labelKey="incident.list.columns.reference"
            value={data.reference}
            fallbackKey="incident.unknownReference"
            testId="incident-reference"
          />
          <View style={styles.row}>
            <Text style={styles.rowLabel}>{t('incident.list.columns.status')}</Text>
            <Text style={styles.chip} testID="incident-status">
              {t(incidentStatusLabelKey(data.status))}
            </Text>
          </View>
          <DetailRow
            labelKey="incident.list.columns.category"
            value={data['category-name']}
            fallbackKey="incident.unknownCategory"
            testId="incident-category"
          />
          <DetailRow
            labelKey="incident.list.columns.priority"
            value={data['priority-name']}
            fallbackKey="incident.unknownPriority"
            testId="incident-priority"
          />
          <DetailRow
            labelKey="incident.detail.reporter"
            value={data['created-by-email']}
            fallbackKey="incident.unknownReporter"
            testId="incident-reporter"
          />
          <DetailRow
            labelKey="incident.list.columns.created"
            value={formatIncidentDate(data['created-at'])}
            fallbackKey="incident.unknownDate"
            testId="incident-created"
          />
          <DetailRow
            labelKey="incident.detail.updated"
            value={data['updated-at'] == null ? null : formatIncidentDate(data['updated-at'])}
            fallbackKey="incident.detail.notUpdated"
            testId="incident-updated"
          />

          <View style={styles.descriptionBlock}>
            <Text style={styles.rowLabel}>{t('incident.detail.description')}</Text>
            {/*
              D2 (anti-XSS): el Markdown crudo se renderiza como string plano de
              RN. `<Text>` no interpreta HTML ni ejecuta nada: un payload tipo
              `<script>alert(1)</script>` sale literal en pantalla. PROHIBIDO
              sustituir por WebView / dangerouslySetInnerHTML / render Markdown
              sin saneado (eso exige DOMPurify y se decide en 011).
            */}
            <Text style={styles.description} testID="incident-description">
              {data.description ?? ''}
            </Text>
          </View>
        </>
      )}

      <Pressable
        testID="incident-detail-return"
        accessibilityRole="button"
        accessibilityLabel={t('incident.detail.back')}
        onPress={() => {
          onBack?.();
        }}
        style={({ pressed }) => [styles.secondaryButton, pressed && styles.pressed]}
      >
        <Text style={styles.secondaryButtonText}>{t('incident.detail.back')}</Text>
      </Pressable>
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    backgroundColor: SCREEN_COLORS.background,
  },
  content: {
    padding: SPACING.xl,
    gap: SPACING.md,
  },
  header: {
    fontSize: 22,
    fontWeight: '700',
    color: SCREEN_COLORS.textPrimary,
  },
  title: {
    fontSize: 18,
    fontWeight: '600',
    color: SCREEN_COLORS.textPrimary,
  },
  notice: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    backgroundColor: SCREEN_COLORS.successBackground,
    borderRadius: RADIUS,
    padding: SPACING.md,
    gap: SPACING.xs,
  },
  noticeText: {
    color: SCREEN_COLORS.successText,
    fontSize: 14,
    fontWeight: '600',
  },
  noticeDismiss: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 13,
  },
  loading: {
    alignItems: 'center',
    gap: SPACING.sm,
    paddingVertical: SPACING.xl,
  },
  loadingText: {
    color: SCREEN_COLORS.textMuted,
    fontSize: 14,
  },
  alert: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.dangerBorder,
    backgroundColor: SCREEN_COLORS.dangerBackground,
    borderRadius: RADIUS,
    padding: SPACING.md,
    gap: SPACING.sm,
  },
  alertText: {
    color: SCREEN_COLORS.dangerText,
    fontSize: 14,
  },
  row: {
    flexDirection: 'row',
    justifyContent: 'space-between',
    alignItems: 'center',
    gap: SPACING.md,
    paddingVertical: SPACING.xs,
  },
  rowLabel: {
    color: SCREEN_COLORS.textMuted,
    fontSize: 13,
    fontWeight: '600',
  },
  rowValue: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 15,
    flexShrink: 1,
    textAlign: 'right',
  },
  chip: {
    backgroundColor: SCREEN_COLORS.chipBackground,
    color: SCREEN_COLORS.chipText,
    fontSize: 13,
    fontWeight: '600',
    borderRadius: RADIUS,
    paddingHorizontal: SPACING.sm,
    paddingVertical: 2,
    overflow: 'hidden',
  },
  descriptionBlock: {
    gap: SPACING.sm,
    marginTop: SPACING.sm,
    borderTopWidth: 1,
    borderTopColor: SCREEN_COLORS.border,
    paddingTop: SPACING.md,
  },
  description: {
    color: SCREEN_COLORS.textPrimary,
    fontSize: 15,
    lineHeight: 22,
  },
  secondaryButton: {
    marginTop: SPACING.md,
    borderRadius: RADIUS,
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    paddingVertical: 12,
    alignItems: 'center',
    minHeight: 48,
    justifyContent: 'center',
  },
  secondaryButtonText: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 15,
    fontWeight: '600',
  },
  pressed: {
    opacity: 0.9,
  },
});
