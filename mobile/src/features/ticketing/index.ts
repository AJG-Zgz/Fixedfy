/** Barrel público del feature ticketing (patrón `features/auth/index.ts`). */
export {
  createTicketingApi,
  ticketingApi,
  type CreateIncidentInput,
  type CreateIncidentResult,
  type IncidentDetail,
  type IncidentListItem,
  type IncidentsListFilters,
  type IncidentsPage,
  type TicketingApi,
} from './ticketing-api';
export {
  IDLE_SNAPSHOT,
  serializeQueryKey,
  TicketingQueryCache,
  TICKETING_STALE_TIME_MS,
  type QueryEntrySnapshot,
  type QueryEntryStatus,
  type QueryKey,
  type QueryKeyPart,
} from './ticketing-cache';
export {
  deriveTicketingSessionId,
  TicketingProvider,
  useTicketing,
  type TicketingContextValue,
} from './ticketing-context';
export {
  DEFAULT_PAGE,
  DEFAULT_PAGE_SIZE,
  MAX_PAGE_SIZE,
  MIN_PAGE,
  clampPage,
  clampPageSize,
  formatIncidentDate,
  hasNextIncidentPage,
  incidentTotalPages,
  parseTotalCount,
  type NextPageArgs,
} from './pagination';
export {
  incidentStatusLabelKey,
  INCIDENT_STATUSES,
  type IncidentStatusValue,
} from './incident-status';
export {
  createIncidentSchema,
  INCIDENT_DESCRIPTION_MAX_LENGTH,
  INCIDENT_TITLE_MAX_LENGTH,
  INCIDENT_TEXT_FIELDS,
  incidentDescriptionField,
  incidentTitleField,
  type IncidentFormValues,
  type IncidentTextField,
} from './incident-form';
export {
  isQuotaExceededError,
  incidentFieldForErrorCode,
  incidentFieldForServerKey,
  rejectedFieldsFromError,
  ticketingErrorFromResponse,
  ticketingErrorKey,
  TICKETING_ERROR_CODES,
  TicketingApiError,
  toTicketingError,
  type IncidentField,
  type TicketingErrorCode,
} from './ticketing-errors';
export {
  activeCategoryOptions,
  activePriorityOptions,
  type TaxonomyOption,
} from './taxonomy';
export {
  categoriesQueryKey,
  incidentQueryKey,
  incidentsListPrefixKey,
  incidentsQueryKey,
  prioritiesQueryKey,
} from './query-keys';
export {
  useActiveTaxonomy,
  useCreateIncident,
  useIncidentDetail,
  useIncidentsPage,
  type CreateIncidentState,
  type IncidentDetailState,
  type IncidentsPageState,
  type ObservableQuery,
  type TaxonomyState,
  type TicketingQueryState,
  type TicketingQueryStatus,
} from './ticketing-queries';
