import { useTranslation } from 'react-i18next';
import type { IncidentCommentItem } from '../api/incidents-api';
import { formatIncidentDateTime } from '../lib/incident-form';

/**
 * Conversación de la incidencia (spec 007 §6, US-3; body del detalle, ya
 * filtrada por permiso en lectura — D9: los internos NO llegan al Reporter ni
 * siquiera como presencia, sin oráculo).
 *
 * Anti-XSS (patrón 006 D2/AGENTS §3): el `body` es Markdown ALMACENADO y se
 * pinta como TEXTO PLANO SEGURO — interpolación JSX (React escapa), cero
 * `dangerouslySetInnerHTML`, cero parseo. El badge «Interno» transmite la marca
 * TAMBIÉN por texto (WCAG 1.4.1: la señal no viaja solo en color).
 */

interface IncidentCommentsSectionProps {
  readonly comments: readonly IncidentCommentItem[] | undefined;
}

export function IncidentCommentsSection({ comments }: IncidentCommentsSectionProps) {
  const { t, i18n } = useTranslation();
  const entries = comments ?? [];

  return (
    <section
      className="incident-section incident-comments"
      aria-labelledby="incident-comments-heading"
      data-testid="incident-comments"
    >
      <h3 id="incident-comments-heading">{t('incident.comment.heading')}</h3>

      {entries.length === 0 ? (
        <p className="incident-comments__empty" data-testid="incident-comments-empty">
          {t('incident.comment.empty')}
        </p>
      ) : (
        <ul className="incident-comment-list" data-testid="incident-comment-list">
          {entries.map((comment, index) => {
            const author = comment['author-email']?.trim() ?? '';
            const createdAt = formatIncidentDateTime(comment['created-at'], i18n.language);
            return (
              <li
                key={comment.id ?? `comment-${String(index)}`}
                className={comment['is-internal'] ? 'incident-comment incident-comment--internal' : 'incident-comment'}
                data-testid={
                  comment.id !== undefined && comment.id !== ''
                    ? `incident-comment-${comment.id}`
                    : undefined
                }
                data-internal={comment['is-internal'] === true ? 'true' : 'false'}
              >
                <p className="incident-comment__meta">
                  <span>{author !== '' ? author : t('incident.comment.unknownAuthor')}</span>
                  <span> · {createdAt ?? t('incident.unknownDate')}</span>
                  {comment['is-internal'] === true && (
                    <span className="status-badge incident-comment__badge" data-status="internal">
                      {t('incident.comment.internal')}
                    </span>
                  )}
                </p>
                {/* Texto plano seguro: el body nunca es HTML. */}
                <p className="incident-comment__body">{comment.body ?? ''}</p>
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
