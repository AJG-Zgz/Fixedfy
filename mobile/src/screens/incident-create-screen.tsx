import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { Controller, useForm, type FieldErrors } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import {
  AccessibilityInfo,
  ActivityIndicator,
  Pressable,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  View,
} from 'react-native';

import {
  createIncidentSchema,
  INCIDENT_TITLE_MAX_LENGTH,
  type IncidentFormValues,
} from '@/features/ticketing/incident-form';
import {
  incidentFieldForErrorCode,
  rejectedFieldsFromError,
  isQuotaExceededError,
  ticketingErrorKey,
  toTicketingError,
  type IncidentField,
  type TicketingApiError,
} from '@/features/ticketing/ticketing-errors';
import type { TaxonomyOption } from '@/features/ticketing/taxonomy';
import {
  useActiveTaxonomy,
  useCreateIncident,
} from '@/features/ticketing/ticketing-queries';

import { RADIUS, SCREEN_COLORS, SPACING } from './theme';

/**
 * Pantalla de alta (spec 006 US-1 / §7, tarea T6). Navegación (spec §7 «crear,
 * modal o pantalla»): el modal vive en la ruta raíz `app/tickets/new.tsx`
 * (`presentation: 'modal'` en el Stack raíz); tras el 201 la ruta hace
 * `router.replace('/tickets/[id]', { created: '1' })` — decisión ratificada en
 * web T5 y replicada aquí: detalle con aviso de éxito desechable, y `replace`
 * saca el modal del back-stack para que «atrás» devuelva a la lista. Si el
 * 201 no permitiera resolver el id (cuerpo y `Location` vacíos — contrato
 * defensivo), la ruta vuelve a la lista, que ya quedó invalidada.
 *
 * Validación: zod local (UX) + backend (autoridad). Mapeo de errores del
 * contrato: 422 `InvalidCategory`/`InvalidPriority` → mensaje en el selector
 * correspondiente (uniforme sin oráculo, D6); 403 `QuotaExceeded` → banner de
 * cuota (warning); resto de 403 → `Forbidden`; 400 → banner + campos rechazados
 * subrayados (las claves del ProblemDetails solo marcan, nunca se pintan);
 * 401 → el `SessionGate` (002/004) redirige a `/login`. Sin WebView ni HTML
 * (D2): esto solo captura texto plano.
 */

export interface IncidentCreateScreenProps {
  readonly onCancel?: () => void;
  /** `incidentId` vacío = el 201 no resolvió id (fallback: volver a la lista). */
  readonly onCreated?: (incidentId: string) => void;
}

interface SelectorErrors {
  readonly category: string | null;
  readonly priority: string | null;
}

const NO_SELECTOR_ERRORS: SelectorErrors = { category: null, priority: null };

function TaxonomyChips({
  label,
  options,
  selectedId,
  testIdPrefix,
  emptyKey,
  onSelect,
  invalid,
}: {
  readonly label: string;
  readonly options: readonly TaxonomyOption[];
  readonly selectedId: string;
  readonly testIdPrefix: string;
  readonly emptyKey: string;
  readonly onSelect: (id: string) => void;
  readonly invalid: boolean;
}) {
  const { t } = useTranslation();
  if (options.length === 0) {
    return (
      <Text testID={`${testIdPrefix}-empty`} style={styles.selectorEmpty}>
        {t(emptyKey)}
      </Text>
    );
  }
  return (
    <ScrollView
      horizontal
      showsHorizontalScrollIndicator={false}
      accessibilityLabel={label}
      testID={testIdPrefix}
      style={styles.chipsScroll}
      contentContainerStyle={styles.chipsRow}
    >
      {options.map((option) => {
        const selected = option.id === selectedId;
        return (
          <Pressable
            key={option.id}
            testID={`${testIdPrefix}-option-${option.id}`}
            accessibilityRole="button"
            accessibilityLabel={option.name}
            accessibilityState={{ selected }}
            onPress={() => {
              onSelect(option.id);
            }}
            style={({ pressed }) => [
              styles.chip,
              selected && styles.chipSelected,
              invalid && !selected && styles.chipInvalid,
              pressed && styles.chipPressed,
            ]}
          >
            <Text style={[styles.chipText, selected && styles.chipTextSelected]}>
              {option.name}
            </Text>
          </Pressable>
        );
      })}
    </ScrollView>
  );
}

export function IncidentCreateScreen({ onCancel, onCreated }: IncidentCreateScreenProps) {
  const { t } = useTranslation();
  const taxonomy = useActiveTaxonomy();
  const { submitting, submit } = useCreateIncident();

  const [categoryId, setCategoryId] = useState('');
  const [priorityId, setPriorityId] = useState('');
  const [selectorErrors, setSelectorErrors] = useState<SelectorErrors>(NO_SELECTOR_ERRORS);
  const [serverError, setServerError] = useState<TicketingApiError | null>(null);
  const [rejectedTextFields, setRejectedTextFields] = useState<Set<IncidentField>>(new Set());

  const {
    control,
    handleSubmit,
    setFocus,
    formState: { isSubmitting },
  } = useForm<IncidentFormValues>({
    resolver: zodResolver(createIncidentSchema),
    defaultValues: { title: '', description: '' },
  });

  const isQuota = serverError !== null && isQuotaExceededError(serverError);
  const busy = submitting || isSubmitting;

  const onValid = async (values: IncidentFormValues) => {
    setServerError(null);
    setRejectedTextFields(new Set());

    const missingCategory = categoryId === '';
    const missingPriority = priorityId === '';
    setSelectorErrors({
      category: missingCategory ? 'incident.validation.categoryRequired' : null,
      priority: missingPriority ? 'incident.validation.priorityRequired' : null,
    });
    if (missingCategory || missingPriority) {
      return;
    }

    try {
      const result = await submit({
        title: values.title,
        description: values.description,
        categoryId,
        priorityId,
      });
      onCreated?.(result.incidentId);
    } catch (cause) {
      const error = toTicketingError(cause);
      const selectorField = incidentFieldForErrorCode(error.code);
      if (selectorField === 'category' || selectorField === 'priority') {
        // 422 uniforme (inexistente/ajena/inactiva, D6): SOLO el selector — sin
        // banner duplicado (paridad con web T5, que reporta el error EN campo).
        setSelectorErrors(
          selectorField === 'category'
            ? { category: ticketingErrorKey(error.code), priority: null }
            : { category: null, priority: ticketingErrorKey(error.code) },
        );
      } else {
        setServerError(error);
        if (error.status === 400) {
          const rejected = new Set<IncidentField>(rejectedFieldsFromError(error));
          setRejectedTextFields(rejected);
          setSelectorErrors({
            category: rejected.has('category') ? ticketingErrorKey('ValidationFailed') : null,
            priority: rejected.has('priority') ? ticketingErrorKey('ValidationFailed') : null,
          });
        }
      }
      void AccessibilityInfo.announceForAccessibility(t(ticketingErrorKey(error.code)));
    }
  };

  const onInvalid = (formErrors: FieldErrors<IncidentFormValues>) => {
    setServerError(null);
    setSelectorErrors(NO_SELECTOR_ERRORS);
    if (formErrors.title !== undefined) {
      setFocus('title');
    } else if (formErrors.description !== undefined) {
      setFocus('description');
    }
  };

  const send = handleSubmit(onValid, onInvalid);

  return (
    <ScrollView
      style={styles.container}
      contentContainerStyle={styles.content}
      keyboardShouldPersistTaps="handled"
    >
      <View style={styles.screen} testID="incident-create-screen">
        <Text style={styles.title} accessibilityRole="header">
          {t('incident.form.heading')}
        </Text>
        <Text style={styles.subtitle}>{t('incident.form.subtitle')}</Text>

        {serverError !== null && (
          <View
            style={isQuota ? styles.warning : styles.alert}
            accessibilityRole="alert"
            accessibilityLiveRegion="polite"
            testID={isQuota ? 'create-quota-banner' : 'create-error'}
          >
            <Text style={isQuota ? styles.warningText : styles.alertText}>
              {t(ticketingErrorKey(serverError.code))}
            </Text>
          </View>
        )}

        {taxonomy.status === 'error' && (
          <View
            style={styles.alert}
            accessibilityRole="alert"
            testID="create-taxonomy-error"
          >
            <Text style={styles.alertText}>
              {t(ticketingErrorKey(taxonomy.error?.code ?? 'Unknown'))}
            </Text>
            <Pressable
              testID="create-taxonomy-retry"
              accessibilityRole="button"
              accessibilityLabel={t('common.retry')}
              onPress={taxonomy.refetch}
              style={({ pressed }) => [styles.retryButton, pressed && styles.pressed]}
            >
              <Text style={styles.retryText}>{t('common.retry')}</Text>
            </Pressable>
          </View>
        )}

        <View style={styles.field}>
          <Text style={styles.label}>{t('incident.form.fieldTitle')}</Text>
          <Controller
            control={control}
            name="title"
            render={({ field: { onChange, onBlur, value }, fieldState }) => (
              <>
                <TextInput
                  testID="create-title"
                  accessibilityLabel={t('incident.form.fieldTitle')}
                  value={value}
                  onChangeText={onChange}
                  onBlur={onBlur}
                  editable={!busy}
                  maxLength={INCIDENT_TITLE_MAX_LENGTH}
                  style={[
                    styles.input,
                    (fieldState.error !== undefined || rejectedTextFields.has('title')) &&
                      styles.inputError,
                  ]}
                />
                {fieldState.error !== undefined && (
                  <Text style={styles.fieldError} accessibilityRole="alert" testID="create-title-error">
                    {t(fieldState.error.message ?? 'incident.validation.titleRequired')}
                  </Text>
                )}
              </>
            )}
          />
        </View>

        <View style={styles.field}>
          <Text style={styles.label}>{t('incident.form.fieldDescription')}</Text>
          <Text style={styles.hint}>{t('incident.form.fieldDescriptionHint')}</Text>
          <Controller
            control={control}
            name="description"
            render={({ field: { onChange, onBlur, value }, fieldState }) => (
              <>
                <TextInput
                  testID="create-description"
                  accessibilityLabel={t('incident.form.fieldDescription')}
                  value={value}
                  onChangeText={onChange}
                  onBlur={onBlur}
                  editable={!busy}
                  multiline
                  textAlignVertical="top"
                  style={[
                    styles.input,
                    styles.textArea,
                    (fieldState.error !== undefined || rejectedTextFields.has('description')) &&
                      styles.inputError,
                  ]}
                />
                {fieldState.error !== undefined && (
                  <Text style={styles.fieldError} accessibilityRole="alert" testID="create-description-error">
                    {t(fieldState.error.message ?? 'incident.validation.descriptionRequired')}
                  </Text>
                )}
              </>
            )}
          />
        </View>

        <View style={styles.field} testID="create-category-field">
          <Text style={styles.label}>{t('incident.form.fieldCategory')}</Text>
          {taxonomy.status === 'loading' ? (
            <ActivityIndicator
              testID="create-taxonomy-loading"
              color={SCREEN_COLORS.primary}
            />
          ) : (
            <TaxonomyChips
              label={t('incident.form.fieldCategory')}
              options={taxonomy.categories}
              selectedId={categoryId}
              testIdPrefix="create-category"
              emptyKey="incident.form.noCategories"
              invalid={selectorErrors.category !== null}
              onSelect={(id) => {
                setCategoryId(id);
                setSelectorErrors((current) => ({ ...current, category: null }));
              }}
            />
          )}
          {selectorErrors.category !== null && (
            <Text style={styles.fieldError} accessibilityRole="alert" testID="create-category-error">
              {t(selectorErrors.category)}
            </Text>
          )}
        </View>

        <View style={styles.field} testID="create-priority-field">
          <Text style={styles.label}>{t('incident.form.fieldPriority')}</Text>
          {taxonomy.status === 'loading' ? (
            <ActivityIndicator
              testID="create-taxonomy-loading"
              color={SCREEN_COLORS.primary}
            />
          ) : (
            <TaxonomyChips
              label={t('incident.form.fieldPriority')}
              options={taxonomy.priorities}
              selectedId={priorityId}
              testIdPrefix="create-priority"
              emptyKey="incident.form.noPriorities"
              invalid={selectorErrors.priority !== null}
              onSelect={(id) => {
                setPriorityId(id);
                setSelectorErrors((current) => ({ ...current, priority: null }));
              }}
            />
          )}
          {selectorErrors.priority !== null && (
            <Text style={styles.fieldError} accessibilityRole="alert" testID="create-priority-error">
              {t(selectorErrors.priority)}
            </Text>
          )}
        </View>

        <Pressable
          testID="create-submit"
          accessibilityRole="button"
          accessibilityLabel={busy ? t('incident.form.submitting') : t('incident.form.submit')}
          accessibilityState={{ disabled: busy || taxonomy.status !== 'success', busy }}
          disabled={busy || taxonomy.status !== 'success'}
          onPress={() => {
            void send();
          }}
          style={({ pressed }) => [
            styles.submit,
            (busy || taxonomy.status !== 'success') && styles.submitDisabled,
            pressed && !busy && styles.pressed,
          ]}
        >
          {busy ? (
            <ActivityIndicator color={SCREEN_COLORS.onPrimary} />
          ) : (
            <Text style={styles.submitText}>{t('incident.form.submit')}</Text>
          )}
        </Pressable>

        <Pressable
          testID="create-cancel"
          accessibilityRole="button"
          accessibilityLabel={t('incident.form.cancel')}
          onPress={() => {
            onCancel?.();
          }}
          style={({ pressed }) => [styles.cancel, pressed && styles.pressed]}
        >
          <Text style={styles.cancelText}>{t('incident.form.cancel')}</Text>
        </Pressable>
      </View>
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
  },
  screen: {
    gap: SPACING.md,
  },
  title: {
    fontSize: 26,
    fontWeight: '700',
    color: SCREEN_COLORS.textPrimary,
  },
  subtitle: {
    fontSize: 14,
    color: SCREEN_COLORS.textMuted,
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
  warning: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.warningBorder,
    backgroundColor: SCREEN_COLORS.warningBackground,
    borderRadius: RADIUS,
    padding: SPACING.md,
  },
  warningText: {
    color: SCREEN_COLORS.warningText,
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
  field: {
    gap: 6,
  },
  label: {
    fontSize: 14,
    fontWeight: '600',
    color: SCREEN_COLORS.textSecondary,
  },
  hint: {
    fontSize: 12,
    color: SCREEN_COLORS.textMuted,
  },
  input: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    borderRadius: RADIUS,
    paddingHorizontal: SPACING.md,
    paddingVertical: 10,
    fontSize: 16,
    color: SCREEN_COLORS.textPrimary,
    backgroundColor: SCREEN_COLORS.surface,
  },
  textArea: {
    minHeight: 120,
    paddingTop: SPACING.md,
    paddingBottom: SPACING.md,
  },
  inputError: {
    borderColor: SCREEN_COLORS.dangerBorder,
  },
  fieldError: {
    fontSize: 13,
    color: SCREEN_COLORS.dangerTextSoft,
  },
  chipsScroll: {
    flexGrow: 0,
  },
  chipsRow: {
    gap: SPACING.sm,
    paddingVertical: SPACING.xs,
  },
  chip: {
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    borderRadius: RADIUS,
    paddingHorizontal: SPACING.md,
    paddingVertical: SPACING.sm,
    backgroundColor: SCREEN_COLORS.surface,
  },
  chipSelected: {
    borderColor: SCREEN_COLORS.primary,
    backgroundColor: SCREEN_COLORS.chipBackground,
  },
  chipInvalid: {
    borderColor: SCREEN_COLORS.dangerBorder,
  },
  chipPressed: {
    opacity: 0.9,
  },
  chipText: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 14,
  },
  chipTextSelected: {
    color: SCREEN_COLORS.chipText,
    fontWeight: '700',
  },
  selectorEmpty: {
    fontSize: 13,
    color: SCREEN_COLORS.textMuted,
  },
  submit: {
    marginTop: SPACING.sm,
    borderRadius: RADIUS,
    paddingVertical: 14,
    alignItems: 'center',
    backgroundColor: SCREEN_COLORS.primary,
    minHeight: 48,
    justifyContent: 'center',
  },
  submitDisabled: {
    backgroundColor: SCREEN_COLORS.primaryDisabled,
  },
  pressed: {
    opacity: 0.9,
  },
  submitText: {
    color: SCREEN_COLORS.onPrimary,
    fontSize: 16,
    fontWeight: '700',
  },
  cancel: {
    borderRadius: RADIUS,
    borderWidth: 1,
    borderColor: SCREEN_COLORS.border,
    paddingVertical: 12,
    alignItems: 'center',
    minHeight: 48,
    justifyContent: 'center',
  },
  cancelText: {
    color: SCREEN_COLORS.textSecondary,
    fontSize: 15,
    fontWeight: '600',
  },
});
