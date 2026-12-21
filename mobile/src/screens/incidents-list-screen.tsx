import { useCallback, useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  ActivityIndicator,
  FlatList,
  Pressable,
  RefreshControl,
  StyleSheet,
  Text,
  View,
} from 'react-native';

import {
  DEFAULT_PAGE,
  DEFAULT_PAGE_SIZE,
  assignedEmailOfList,
  formatIncidentDate,
  hasNextIncidentPage,
  incidentTotalPages,
  ticketingErrorKey,
} from '@/features/ticketing';
import { incidentStatusLabelKey } from '@/features/ticketing/incident-status';
import type { IncidentListItem } from '@/features/ticketing/ticketing-api';
import { useIncidentsPage } from '@/features/ticketing/ticketing-queries';

import { RADIUS, SCREEN_COLORS, SPACING } from './theme';

/**
 * Lista paginada del board compartido (spec 006 US-2 / D3, tarea T6). Muestra
 * SOLO los campos del item de lista del contrato (`reference`, `title`,
 * `status`, `category-name`, `priority-name`, `created-by-email`, `created-at`
 * — la descripción viaja solo en el detalle, US-2). El total viene de la
 * cabecera `X-Total-Count`; sin cabecera la paginación degrada a heurística
 * «página llena ⇒ hay siguiente» sin inventar un total (`pagination.ts`).
 *
 * Online-only (D4): errores de red se traducen por código estable y hay
 * reintento; el pull-to-refresh fuerza la red saltándose el TTL. La navegación
 * (abrir incidencia / crear) llega por props desde la ruta tipada — igual que
 * el patrón de 002/004, la pantalla no importa `expo-router` y es testeable
 * sin el runtime de rutas.
 */

export interface IncidentsListScreenProps {
  readonly onOpenIncident?: (incidentId: string) => void;
  readonly onCreateNew?: () => void;
}

export function IncidentsListScreen({ onOpenIncident, onCreateNew }: IncidentsListScreenProps) {
  const { t } = useTranslation();
  const [page, setPage] = useState<number>(DEFAULT_PAGE);
  const pageSize = DEFAULT_PAGE_SIZE;
  const { status, data, error, refreshing, refetch } = useIncidentsPage(page, pageSize);

  const items: readonly IncidentListItem[] = data?.items ?? [];
  const totalCount = data?.totalCount ?? null;
  const pages = incidentTotalPages(totalCount, pageSize);
  const canNext =
    data !== null &&
    hasNextIncidentPage({ page, pageSize, itemCount: items.length, totalCount });
  const canPrev = page > DEFAULT_PAGE;

  const openIncident = useCallback(
    (item: IncidentListItem) => {
      const id = item.id ?? '';
      if (id !== '' && onOpenIncident !== undefined) {
        onOpenIncident(id);
      }
    },
    [onOpenIncident],
  );

  const renderItem = useCallback(
    ({ item, index }: { readonly item: IncidentListItem; readonly index: number }) => {
      const reference = item.reference ?? '';
      const title = item.title ?? '';
      return (
        <Pressable
          testID={`incident-row-${item.id ?? String(index)}`}
          accessibilityRole="button"
          accessibilityLabel={`${reference !== '' ? reference : t('incident.unknownReference')}: ${
            title !== '' ? title : t('incident.unknownTitle')
          }`}
          onPress={() => {
            openIncident(item);
          }}
          style={({ pressed }) => [styles.row, pressed && styles.rowPressed]}
        >
          <View style={styles.rowTop}>
            <Text style={styles.reference} testID={`incident-row-reference-${index}`}>
              {reference !== '' ? reference : t('incident.unknownReference')}
            </Text>
            <Text
              style={styles.chip}
              accessibilityLabel={t('incident.list.columns.status')}
              testID={`incident-row-status-${index}`}
            >
              {t(incidentStatusLabelKey(item.status))}
            </Text>
          </View>
          <Text style={styles.rowTitle} numberOfLines={2} testID={`incident-row-title-${index}`}>
            {title !== '' ? title : t('incident.unknownTitle')}
          </Text>
          <View style={styles.metaRow}>
            <Text style={styles.meta} testID={`incident-row-category-${index}`}>
              {item['category-name'] ?? t('incident.unknownCategory')}
            </Text>
            <Text style={styles.meta} testID={`incident-row-priority-${index}`}>
              {item['priority-name'] ?? t('incident.unknownPriority')}
            </Text>
          </View>
          <View style={styles.metaRow}>
            <Text style={styles.metaMuted} numberOfLines={1} testID={`incident-row-reporter-${index}`}>
              {item['created-by-email'] ?? t('incident.unknownReporter')}
            </Text>
            <Text style={styles.metaMuted} testID={`incident-row-created-${index}`}>
              {formatIncidentDate(item['created-at']) ?? t('incident.unknownDate')}
            </Text>
          </View>
          {/* Asignado (spec 007): la LISTA serializa `""` sin asignar (a diferencia
              del detalle, que usa `null`). `assignedEmailOfList` normaliza ambos. */}
          <Text
            style={styles.metaMuted}
            numberOfLines={1}
            accessibilityLabel={t('incident.assign.assignedTo')}
            testID={`incident-row-assignee-${index}`}
          >
            {assignedEmailOfList(item['assigned-to-email']) ?? t('incident.assign.unassigned')}
          </Text>
        </Pressable>
      );
    },
    [openIncident, t],
  );

  const keyExtractor = useCallback(
    (item: IncidentListItem, index: number) => item.id ?? `incident-index-${String(index)}`,
    [],
  );

  return (
    <View style={styles.container} testID="incidents-list-screen">
      <View style={styles.header}>
        <Text style={styles.title} accessibilityRole="header">
          {t('incident.list.title')}
        </Text>
        <Text style={styles.subtitle}>{t('incident.list.subtitle')}</Text>
        <Pressable
          testID="incidents-new-button"
          accessibilityRole="button"
          accessibilityLabel={t('incident.list.new')}
          onPress={() => {
            onCreateNew?.();
          }}
          style={({ pressed }) => [styles.newButton, pressed && styles.pressed]}
        >
          <Text style={styles.newButtonText}>{t('incident.list.new')}</Text>
        </Pressable>
      </View>

      {status === 'error' && error !== null && (
        <View
          style={styles.alert}
          accessibilityRole="alert"
          accessibilityLiveRegion="polite"
          testID="incidents-error"
        >
          <Text style={styles.alertText}>{t(ticketingErrorKey(error.code))}</Text>
          <Pressable
            testID="incidents-retry"
            accessibilityRole="button"
            accessibilityLabel={t('common.retry')}
            onPress={refetch}
            style={({ pressed }) => [styles.retryButton, pressed && styles.pressed]}
          >
            <Text style={styles.retryText}>{t('common.retry')}</Text>
          </Pressable>
        </View>
      )}

      {status === 'loading' && data === null && (
        <View style={styles.loading} testID="incidents-loading">
          <ActivityIndicator color={SCREEN_COLORS.primary} />
          <Text style={styles.loadingText}>{t('common.loading')}</Text>
        </View>
      )}

      {status === 'success' && items.length === 0 && (
        <Text style={styles.empty} testID="incidents-empty">
          {t('incident.list.empty')}
        </Text>
      )}

      <FlatList
        testID="incidents-flatlist"
        data={[...items]}
        renderItem={renderItem}
        keyExtractor={keyExtractor}
        refreshControl={
          <RefreshControl refreshing={refreshing} onRefresh={refetch} tintColor={SCREEN_COLORS.primary} />
        }
      />

      <View style={styles.pagination} testID="incidents-pagination">
        <Text style={styles.paginationSummary} testID="incidents-pagination-summary">
          {totalCount !== null
            ? t('incident.list.paginationSummary', {
                page,
                pageCount: pages ?? page,
                total: totalCount,
              })
            : t('incident.list.paginationSummaryNoTotal', { page })}
        </Text>
        <View style={styles.paginationButtons}>
          <Pressable
            testID="incidents-page-prev"
            accessibilityRole="button"
            accessibilityLabel={t('incident.list.previousPage')}
            accessibilityState={{ disabled: !canPrev }}
            disabled={!canPrev}
            onPress={() => {
              setPage((current) => Math.max(DEFAULT_PAGE, current - 1));
            }}
            style={({ pressed }) => [
              styles.pageButton,
              !canPrev && styles.pageButtonDisabled,
              pressed && canPrev && styles.pressed,
            ]}
          >
            <Text style={styles.pageButtonText}>‹ {t('incident.list.previousPage')}</Text>
          </Pressable>
          <Pressable
            testID="incidents-page-next"
            accessibilityRole="button"
            accessibilityLabel={t('incident.list.nextPage')}
            accessibilityState={{ disabled: !canNext }}
            disabled={!canNext}
            onPress={() => {
              setPage((current) => current + 1);
            }}
            style={({ pressed }) => [
              styles.pageButton,
              !canNext && styles.pageButtonDisabled,
              pressed && canNext && styles.pressed,
            ]}
          >
            <Text style={styles.pageButtonText}>{t('incident.list.nextPage')} ›</Text>
          </Pressable>
        </View>
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  container: {
    flex: 1,
    backgroundColor: SCREEN_COLORS.background,
    paddingHorizontal: SPACING.lg,
  },
  header: {
    paddingTop: SPACING.xl,
    paddingBottom: SPACING.md,
    gap: SPACING.xs,
  },
  title: {
    fontSize: 26,
    fontWeight: '700',
    color: SCREEN_COLORS.textPrimary,
  },
  subtitle: {
    fontSize: 14,
    color: SCREEN_COLORS.textMuted,
    marginBottom: SPACING.sm,
  },
  newButton: {
    alignSelf: 'flex-start',
    backgroundColor: SCREEN_COLORS.primary,
    borderRadius: RADIUS,
    paddingHorizontal: SPACING.lg,
    paddingVertical: SPACING.md,
    minHeight: 48,
    justifyContent: 'center',
  },
  newButtonText: {
    color: SCREEN_COLORS.onPrimary,
    fontSize: 16,
    fontWeight: '700',
  },
  pressed: {
    opacity: 0.9,
  },
  alert: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.dangerBorder,
    backgroundColor: SCREEN_COLORS.dangerBackground,
    borderRadius: RADIUS,
    padding: SPACING.md,
    gap: SPACING.sm,
    marginBottom: SPACING.sm,
  },
  alertText: {
    color: SCREEN_COLORS.dangerText,
    fontSize: 14,
  },
  retryButton: {
    alignSelf: 'flex-start',
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    borderRadius: RADIUS,
    paddingHorizontal: SPACING.md,
    paddingVertical: SPACING.sm,
  },
  retryText: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 14,
    fontWeight: '600',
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
  empty: {
    color: SCREEN_COLORS.textMuted,
    fontSize: 15,
    paddingVertical: SPACING.xl,
    textAlign: 'center',
  },
  row: {
    borderBottomWidth: 1,
    borderBottomColor: SCREEN_COLORS.border,
    paddingVertical: SPACING.md,
    gap: SPACING.xs,
  },
  rowPressed: {
    opacity: 0.85,
  },
  rowTop: {
    flexDirection: 'row',
    justifyContent: 'space-between',
    alignItems: 'center',
    gap: SPACING.sm,
  },
  reference: {
    color: SCREEN_COLORS.chipText,
    fontSize: 13,
    fontWeight: '700',
    letterSpacing: 0.5,
  },
  chip: {
    backgroundColor: SCREEN_COLORS.chipBackground,
    color: SCREEN_COLORS.chipText,
    fontSize: 12,
    fontWeight: '600',
    borderRadius: RADIUS,
    paddingHorizontal: SPACING.sm,
    paddingVertical: 2,
    overflow: 'hidden',
  },
  rowTitle: {
    color: SCREEN_COLORS.textPrimary,
    fontSize: 16,
    fontWeight: '600',
  },
  metaRow: {
    flexDirection: 'row',
    justifyContent: 'space-between',
    gap: SPACING.sm,
  },
  meta: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 13,
    flexShrink: 1,
  },
  metaMuted: {
    color: SCREEN_COLORS.textMuted,
    fontSize: 12,
    flexShrink: 1,
  },
  pagination: {
    borderTopWidth: 1,
    borderTopColor: SCREEN_COLORS.border,
    paddingVertical: SPACING.md,
    gap: SPACING.sm,
  },
  paginationSummary: {
    color: SCREEN_COLORS.textMuted,
    fontSize: 13,
    textAlign: 'center',
  },
  paginationButtons: {
    flexDirection: 'row',
    justifyContent: 'space-between',
    gap: SPACING.sm,
  },
  pageButton: {
    flex: 1,
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    borderRadius: RADIUS,
    paddingVertical: SPACING.md,
    alignItems: 'center',
    minHeight: 48,
    justifyContent: 'center',
  },
  pageButtonDisabled: {
    opacity: 0.4,
  },
  pageButtonText: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 14,
    fontWeight: '600',
  },
});
