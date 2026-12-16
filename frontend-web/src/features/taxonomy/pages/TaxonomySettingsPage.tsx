import { useCallback, useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate } from 'react-router-dom';
import { toAuthApiError, type AuthApiError } from '../../auth/api/auth-errors';
import { useAuthStore } from '../../auth/auth-store';
import type { CategoryEntry, PriorityEntry } from '../api/taxonomy-api';
import { taxonomyErrorKey } from '../api/taxonomy-errors';
import { CategoryCreateForm } from '../components/CategoryCreateForm';
import { CategoryEditModal } from '../components/CategoryEditModal';
import { PriorityCreateForm } from '../components/PriorityCreateForm';
import { PriorityEditModal } from '../components/PriorityEditModal';
import { TaxonomyTable } from '../components/TaxonomyTable';
import { ToggleActiveModal } from '../components/ToggleActiveModal';
import {
  useCategoriesQuery,
  usePrioritiesQuery,
  useTaxonomyAdminProbe,
  useUpdateCategory,
  useUpdatePriority,
} from '../hooks/use-taxonomy';

/**
 * Página `/settings/taxonomy` (Configuración → Taxonomía; spec 005 §6, T5).
 *
 * Gate de UI «solo TenantAdmin» (D-T5-1, ver `useTaxonomyAdminProbe`): el JWT no
 * expone rol (D5 de 003) y no existe endpoint `/me` con permisos en el MVP, así
 * que la pantalla sondea `GET /users` —permiso `User:List`, exclusivo de
 * TenantAdmin en el catálogo de 003— y SOLO con 200 renderiza la administración;
 * con 403 muestra el panel «sin permiso» SIN consultar la taxonomía. Es UX
 * (igual que el enlace `/users` de 003): la autoridad es `Tenant:Configure` en
 * cada mutación del backend. Anónimos → `/login`, como `UsersPage`.
 *
 * Dos pestañas accesibles (tablist/tab/tabpanel, flechas ←/→, `aria-selected`):
 * Categorías y Prioridades. Las listas incluyen las INACTIVAS con estilo
 * diferenciado (US-2) en el orden que entrega el backend (la UI no reordena).
 * Crear/editar con RHF + zod; desactivar/reactivar con modal de confirmación
 * (`ModalDialog` de 004). React Query `['categories', sessionId]` /
 * `['priorities', sessionId]` con invalidación tras cada mutación.
 */

type TabValue = 'categories' | 'priorities';

/** Estado del modal de edición: unión DISCRIMINADA (narrowing sin aserciones). */
type EditingState =
  | { readonly kind: 'category'; readonly entry: CategoryEntry }
  | { readonly kind: 'priority'; readonly entry: PriorityEntry };

interface ToggleState {
  readonly kind: 'category' | 'priority';
  readonly id: string;
  readonly name: string;
  readonly nextActive: boolean;
}

interface PageFeedback {
  readonly kind: 'success' | 'error';
  readonly messageKey: string;
}

export function TaxonomySettingsPage() {
  const { t, i18n } = useTranslation();
  const status = useAuthStore((state) => state.status);
  const isAuthenticated = status === 'authenticated';
  const probe = useTaxonomyAdminProbe(isAuthenticated);

  const [tab, setTab] = useState<TabValue>('categories');
  const [feedback, setFeedback] = useState<PageFeedback | null>(null);
  const [editing, setEditing] = useState<EditingState | null>(null);
  const [toggle, setToggle] = useState<ToggleState | null>(null);
  const feedbackRef = useRef<HTMLDivElement>(null);

  const canManage = isAuthenticated && probe.isSuccess;
  const categoriesQuery = useCategoriesQuery(canManage);
  const prioritiesQuery = usePrioritiesQuery(canManage);
  const updateCategory = useUpdateCategory();
  const updatePriority = useUpdatePriority();
  const toggleBusy = updateCategory.isPending || updatePriority.isPending;

  useEffect(() => {
    if (feedback !== null) {
      feedbackRef.current?.focus();
    }
  }, [feedback]);

  const handleTabKeyDown = useCallback((event: KeyboardEvent<HTMLButtonElement>): void => {
    if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') {
      return;
    }
    event.preventDefault();
    setTab((current) => (current === 'categories' ? 'priorities' : 'categories'));
  }, []);

  const confirmToggle = useCallback(async (): Promise<void> => {
    if (toggle === null) {
      return;
    }
    try {
      if (toggle.kind === 'category') {
        await updateCategory.mutateAsync({ id: toggle.id, patch: { isActive: toggle.nextActive } });
      } else {
        await updatePriority.mutateAsync({ id: toggle.id, patch: { isActive: toggle.nextActive } });
      }
      setFeedback({
        kind: 'success',
        messageKey: toggle.nextActive ? 'taxonomy.reactivate.success' : 'taxonomy.deactivate.success',
      });
      setToggle(null);
    } catch (cause) {
      const error: AuthApiError = toAuthApiError(cause);
      setToggle(null);
      setFeedback({ kind: 'error', messageKey: taxonomyErrorKey(error.code) });
    }
  }, [toggle, updateCategory, updatePriority]);

  const handleEditSaved = useCallback((): void => {
    setEditing(null);
    setFeedback({ kind: 'success', messageKey: 'taxonomy.edit.success' });
  }, []);

  if (status !== 'authenticated') {
    return <Navigate to="/login" replace />;
  }

  const header = (
    <>
      <h2 id="taxonomy-title">{t('taxonomy.title')}</h2>
      <p className="taxonomy-subtitle">{t('taxonomy.subtitle')}</p>
    </>
  );

  if (probe.isPending) {
    return (
      <section className="taxonomy-page" aria-labelledby="taxonomy-title">
        {header}
        <p className="taxonomy-loading">{t('common.loading')}</p>
      </section>
    );
  }

  if (probe.isError) {
    const probeError = toAuthApiError(probe.error);
    const denied = probeError.code === 'Forbidden' || probeError.code === 'NoActiveMembership';
    if (denied) {
      // No-admin: la administración NO se renderiza (gate UX de §6) y ni siquiera
      // se consultan las listas (la lectura sí estaría permitida a Agent/Reporter
      // por spec §2, pero la pantalla es de administración).
      return (
        <section className="taxonomy-page" aria-labelledby="taxonomy-title">
          {header}
          <div className="alert alert--warning" role="alert">
            <p>{t('taxonomy.accessDenied')}</p>
          </div>
        </section>
      );
    }
    return (
      <section className="taxonomy-page" aria-labelledby="taxonomy-title">
        {header}
        <div className="alert alert--danger" role="alert">
          <p>{t(taxonomyErrorKey(probeError.code))}</p>
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => {
              void probe.refetch();
            }}
          >
            {t('common.retry')}
          </button>
        </div>
      </section>
    );
  }

  const listError = (error: unknown) => {
    const normalized = toAuthApiError(error);
    return (
      <div className="alert alert--danger" role="alert">
        <p>{t(taxonomyErrorKey(normalized.code))}</p>
        <button
          type="button"
          className="btn btn-secondary"
          onClick={() => {
            void categoriesQuery.refetch();
            void prioritiesQuery.refetch();
          }}
        >
          {t('common.retry')}
        </button>
      </div>
    );
  };

  return (
    <section className="taxonomy-page" aria-labelledby="taxonomy-title">
      {header}

      {feedback !== null && (
        <div
          ref={feedbackRef}
          tabIndex={-1}
          className={feedback.kind === 'error' ? 'alert alert--danger' : 'alert alert--success'}
          role={feedback.kind === 'error' ? 'alert' : 'status'}
        >
          <p>{t(feedback.messageKey)}</p>
        </div>
      )}

      <div role="tablist" aria-label={t('taxonomy.tabs.label')} className="taxonomy-tabs">
        <button
          type="button"
          role="tab"
          id="taxonomy-tab-categories"
          aria-selected={tab === 'categories'}
          aria-controls="taxonomy-panel-categories"
          tabIndex={tab === 'categories' ? 0 : -1}
          className={tab === 'categories' ? 'taxonomy-tab is-selected' : 'taxonomy-tab'}
          onClick={() => {
            setTab('categories');
          }}
          onKeyDown={handleTabKeyDown}
        >
          {t('taxonomy.tabs.categories')}
        </button>
        <button
          type="button"
          role="tab"
          id="taxonomy-tab-priorities"
          aria-selected={tab === 'priorities'}
          aria-controls="taxonomy-panel-priorities"
          tabIndex={tab === 'priorities' ? 0 : -1}
          className={tab === 'priorities' ? 'taxonomy-tab is-selected' : 'taxonomy-tab'}
          onClick={() => {
            setTab('priorities');
          }}
          onKeyDown={handleTabKeyDown}
        >
          {t('taxonomy.tabs.priorities')}
        </button>
      </div>

      <div
        role="tabpanel"
        data-testid="taxonomy-panel-categories"
        id="taxonomy-panel-categories"
        aria-labelledby="taxonomy-tab-categories"
        hidden={tab !== 'categories'}
        tabIndex={0}
        className="taxonomy-panel"
      >
        {categoriesQuery.isPending && <p className="taxonomy-loading">{t('common.loading')}</p>}
        {categoriesQuery.isError && listError(categoriesQuery.error)}
        {categoriesQuery.data !== undefined && !categoriesQuery.isError && (
          <>
            <TaxonomyTable
              kind="category"
              entries={categoriesQuery.data}
              busy={toggleBusy}
              language={i18n.language}
              emptyKey="taxonomy.emptyCategories"
              onEdit={(entry) => {
                setEditing({ kind: 'category', entry });
              }}
              onToggleActive={(entry, nextActive) => {
                setToggle({ kind: 'category', id: entry.id, name: entry.name, nextActive });
              }}
            />
            <CategoryCreateForm />
          </>
        )}
      </div>

      <div
        role="tabpanel"
        data-testid="taxonomy-panel-priorities"
        id="taxonomy-panel-priorities"
        aria-labelledby="taxonomy-tab-priorities"
        hidden={tab !== 'priorities'}
        tabIndex={0}
        className="taxonomy-panel"
      >
        {prioritiesQuery.isPending && <p className="taxonomy-loading">{t('common.loading')}</p>}
        {prioritiesQuery.isError && listError(prioritiesQuery.error)}
        {prioritiesQuery.data !== undefined && !prioritiesQuery.isError && (
          <>
            <TaxonomyTable
              kind="priority"
              entries={prioritiesQuery.data}
              busy={toggleBusy}
              language={i18n.language}
              emptyKey="taxonomy.emptyPriorities"
              onEdit={(entry) => {
                setEditing({ kind: 'priority', entry });
              }}
              onToggleActive={(entry, nextActive) => {
                setToggle({ kind: 'priority', id: entry.id, name: entry.name, nextActive });
              }}
            />
            <PriorityCreateForm />
          </>
        )}
      </div>

      {editing !== null &&
        (editing.kind === 'category' ? (
          <CategoryEditModal
            entry={editing.entry}
            onClose={() => {
              setEditing(null);
            }}
            onSaved={handleEditSaved}
          />
        ) : (
          <PriorityEditModal
            entry={editing.entry}
            onClose={() => {
              setEditing(null);
            }}
            onSaved={handleEditSaved}
          />
        ))}

      {toggle !== null && (
        <ToggleActiveModal
          entryName={toggle.name}
          nextActive={toggle.nextActive}
          busy={toggleBusy}
          onClose={() => {
            setToggle(null);
          }}
          onConfirm={() => {
            void confirmToggle();
          }}
        />
      )}
    </section>
  );
}
