export interface paths {
    "/": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Endpoint informativo de servicio (sin auth) */
        get: operations["getRoot"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/health/live": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Liveness sin dependencias (probes anónimos) */
        get: operations["getHealthLive"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/health/ready": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Readiness con checks de base de datos y almacenamiento */
        get: operations["getHealthReady"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/auth/login": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Autentica email/password; con 2FA habilitada emite un desafio sin tokens (spec 004 US-2) */
        post: operations["authLogin"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/auth/refresh": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Rota la cookie refresh httpOnly y emite un nuevo access token */
        post: operations["authRefresh"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/auth/logout": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Revoca la sesion actual o todas las sesiones del usuario */
        post: operations["authLogout"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/auth/2fa/verify": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Verifica el desafio de 2FA del login y emite la sesion completa (spec 004 US-2) */
        post: operations["authTwoFactorVerify"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/users": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Lista los usuarios de la organizacion del token (permiso User:List) */
        get: operations["listUsers"];
        put?: never;
        /** Invita un usuario con rol y contrasena temporal (permiso User:Invite) */
        post: operations["inviteUser"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/users/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        /** Activa/desactiva y/o cambia el rol de un usuario (permiso User:Manage); al menos un campo */
        patch: operations["manageUser"];
        trace?: never;
    };
    "/api/v1/me/change-password": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Primer cambio de contraseña obligatorio (US-6); exento del gate, identidad solo del access token */
        post: operations["changeOwnPassword"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/me/2fa/setup": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Genera el enrolamiento pendiente: {secret, otpauth-uri} mostrados UNA sola vez (spec 004 US-1) */
        post: operations["twoFactorSetup"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/me/2fa/activate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Confirma el enrolamiento con un TOTP valido y emite 10 codigos de recuperacion UNA sola vez (spec 004 US-1) */
        post: operations["twoFactorActivate"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/me/2fa/recovery-codes/regenerate": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Emite un nuevo bloque de 10 codigos de recuperacion invalidando el anterior (spec 004 US-4) */
        post: operations["twoFactorRegenerateRecoveryCodes"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/me/2fa/disable": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Desactiva 2FA verificando password + segundo factor (spec 004 US-5); prohibida al TenantAdmin activo */
        post: operations["twoFactorDisable"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/me/export": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Exportación RGPD en JSON (spec 004 US-7, WEB-02): perfil, 2FA, memberships, sesiones y auditoría propia; exenta SOLO del gate de 2FA (matriz S-01) */
        get: operations["exportOwnData"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/me": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        /** Borrado de cuenta RGPD (spec 004 US-7, WEB-02): verificación fuerte con password + segundo factor si 2FA activo; exenta SOLO del gate de 2FA (matriz S-01), password-gate activo */
        delete: operations["deleteOwnAccount"];
        options?: never;
        head?: never;
        /** Actualiza el perfil PROPIO (spec 009 D5/T3): hoy el unico campo es preferred-language (allowlist es/en; la regla vive en Domain User.UpdatePreferredLanguage; el usuario sale SOLO del access token, sin parametro de usuario) */
        patch: operations["updateOwnProfile"];
        trace?: never;
    };
    "/api/v1/organizations": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Auto-provisioning anónimo de una organización con su TenantAdmin (spec 003 US-1; rate-limit 5/60 min por IP) */
        post: operations["provisionOrganization"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/incidents": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Lista paginada de las incidencias del tenant, orden DESC por created-at, items con assigned-to/assigned-to-email (permiso Incident:View; specs 006 US-2 y 007) */
        get: operations["listIncidents"];
        put?: never;
        /** Crea una incidencia del tenant con referencia única INC-NNNNNN (permiso Incident:Create; spec 006 US-1) */
        post: operations["createIncident"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/incidents/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Detalle read-only de la incidencia: descripción Markdown cruda + ciclo de vida (assigned-to/assigned-at), conversación y timeline (permiso Incident:View; specs 006 US-3 y 007 US-4) */
        get: operations["getIncident"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/incidents/{id}/transition": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Transición de estado de la incidencia (specs 007 US-1; gate member autenticado — la matriz de roles D2 la aplica Application: Reporter solo confirma cierre Resolved→Closed y reabre Resolved→Open) */
        post: operations["transitionIncident"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/incidents/{id}/assign": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Asignación de la incidencia: manual (assignee-id) o round-robin entre Agents activos (auto, D3); XOR obligatorio (permiso Incident:Assign; specs 007 US-2) */
        post: operations["assignIncident"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/incidents/{id}/comments": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Añade un comentario público o interno a la conversación (permiso Incident:Comment; la marca is-internal exige Incident:CommentInternal, D9; bloqueado en Closed, D8; specs 007 US-3) */
        post: operations["createIncidentComment"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/incidents/{id}/attachments": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Sube UN adjunto a la incidencia (multipart/form-data con EXACTAMENTE un part "file"; permiso Incident:Comment, D1; bloqueado en Closed, D2; allowlist D3 con magic bytes fail-closed y límite 10 MB; specs 008 US-1) */
        post: operations["createIncidentAttachment"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/incidents/{id}/attachments/{attachmentId}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Descarga el contenido del adjunto de la incidencia (permiso Incident:View resuelto sobre la incidencia propietaria; 404 uniforme sin oráculo; cabeceras D5: nosniff + CSP sandbox + Content-Disposition con filename saneado; inline SOLO imágenes seguras; specs 008 US-2, Enmienda 1) */
        get: operations["downloadAttachment"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/notifications": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Feed PROPIO de notificaciones in-app paginado, orden DESC por occurred-at (spec 009 US-4; ownership RecipientUserId == actor del JWT, aislamiento cross-tenant/cross-user US-5) */
        get: operations["listNotifications"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/notifications/unread-count": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Numero de notificaciones in-app NO LEIDAS del propio usuario (spec 009 US-4; base del badge de la campana) */
        get: operations["getUnreadNotificationsCount"];
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/notifications/{id}/read": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        /** Marca de lectura IDEMPOTENTE de una notificacion propia (spec 009 US-4; ya leida => 204 sin mutacion, regla MarkRead en Domain) */
        post: operations["markNotificationRead"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/categories": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Lista las categorias del tenant (incluidas inactivas); el primer GET de un tenant vacio siembra los defaults (spec 005 US-1/US-2) */
        get: operations["listCategories"];
        put?: never;
        /** Crea una categoria (permiso Tenant:Configure; spec 005 US-3) */
        post: operations["createCategory"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/categories/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        /** Edicion parcial: nombre/descripcion/estado (permiso Tenant:Configure; spec 005 US-4; sin borrado fisico) */
        patch: operations["updateCategory"];
        trace?: never;
    };
    "/api/v1/priorities": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        /** Lista las prioridades del tenant (incluidas inactivas); el primer GET de un tenant vacio siembra los defaults (spec 005 US-1/US-2) */
        get: operations["listPriorities"];
        put?: never;
        /** Crea una prioridad (permiso Tenant:Configure; spec 005 US-3) */
        post: operations["createPriority"];
        delete?: never;
        options?: never;
        head?: never;
        patch?: never;
        trace?: never;
    };
    "/api/v1/priorities/{id}": {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        get?: never;
        put?: never;
        post?: never;
        delete?: never;
        options?: never;
        head?: never;
        /** Edicion parcial: nombre/orden/estado (permiso Tenant:Configure; spec 005 US-4; sin borrado fisico) */
        patch: operations["updatePriority"];
        trace?: never;
    };
}
export type webhooks = Record<string, never>;
export interface components {
    schemas: {
        /** @enum {string} */
        HealthStatus: "healthy" | "degraded";
        RootResponse: {
            "service-name": string;
            "api-version": string;
            "docs-url": string;
            "health-url": string;
        };
        HealthLiveResponse: {
            status: components["schemas"]["HealthStatus"];
        };
        HealthChecks: {
            database?: components["schemas"]["HealthStatus"];
            storage?: components["schemas"]["HealthStatus"];
        };
        HealthReadyResponse: {
            status: components["schemas"]["HealthStatus"];
            checks?: components["schemas"]["HealthChecks"];
        };
        LoginRequest: {
            /** Format: email */
            email: string;
            /** Format: password */
            password: string;
        };
        AuthResponse: {
            "access-token": string;
            /** @description Vida del access token en segundos */
            "expires-in": number;
            /** @description US-6 (spec 003): mientras sea true, todo endpoint autenticado salvo me/change-password y auth/refresh|logout responde 403 PasswordChangeRequired */
            "password-change-required": boolean;
            /** @description US-2 (spec 004): SIEMPRE false en este cuerpo (con 2FA habilitada el login emite TwoFactorChallengeResponse sin tokens). Campo aditivo del contrato kebab-case */
            "two-factor-required": boolean;
        };
        /** @description US-2 (spec 004): cuerpo REDUCIDO del primer paso del login con 2FA habilitada. SIN access-token y SIN cookie refresh: la sesion la emite auth/2fa/verify */
        TwoFactorChallengeResponse: {
            /** @description Siempre true en este cuerpo: hay desafio de segundo factor pendiente */
            "two-factor-required": boolean;
            /** @description Challenge opaco de un solo proposito y una sola vista (TTL 300 s, maximo 1 activo; un login nuevo lo invalida). Nunca en logs, auditoria ni persistencia del cliente fuera del flujo */
            "two-factor-token": string;
            /** @description Vida del desafio en segundos */
            "expires-in": number;
        };
        /** @description Cuerpo nullable a proposito: un JSON incompleto produce 400 ValidationFailed, no un fallo de enlace. La identidad sale del challenge, jamas del cuerpo */
        TwoFactorVerifyRequest: {
            /** Format: password */
            "two-factor-token"?: string | null;
            /** @description TOTP de 6 digitos (RFC 6238) o codigo de recuperacion xxxxx-xxxxx */
            code?: string | null;
        };
        /** @description Cuerpo de me/2fa/activate y me/2fa/recovery-codes/regenerate (nullable a proposito, 400 antes que fallo de enlace) */
        TwoFactorCodeRequest: {
            /** @description TOTP de 6 digitos (o codigo de recuperacion donde el contrato lo admite) */
            code?: string | null;
        };
        /** @description Cuerpo de me/2fa/disable (US-5) y de DELETE /me (US-7, WEB-02): password + segundo factor */
        TwoFactorDisableRequest: {
            /** Format: password */
            password?: string | null;
            /** @description TOTP vigente o codigo de recuperacion no usado */
            code?: string | null;
        };
        /** @description US-1 (spec 004): secreto Base32 (160 bits) y URI otpauth para el QR. Se muestran UNA sola vez; el servidor solo persiste la cifra AES-256-GCM. Nunca en logs ni estado persistido del cliente */
        TwoFactorSetupResponse: {
            /** @description Secreto TOTP en Base32 (entrada manual en la app de autenticacion) */
            secret: string;
            /** @description URI otpauth://totp/… que el frontend renderiza como QR en memoria (libreria qrcode) */
            "otpauth-uri": string;
        };
        /** @description Bloque de 10 codigos de recuperacion en claro (formato xxxxx-xxxxx): se muestran UNA sola vez, en el servidor solo persisten hashes HMAC-SHA256 */
        RecoveryCodesResponse: {
            "recovery-codes": string[];
        };
        UserListItemResponse: {
            /** Format: uuid */
            id: string;
            /** @description Email visible SOLO al Admin de la propia organizacion (PII: nunca en logs) */
            email: string;
            /** @description Rol de la membership: TenantAdmin | Agent | Reporter */
            role: string;
            /** @description Estado de la membership en minusculas del contrato: invited | active | deactivated */
            status: string;
            /** Format: date-time */
            "created-at": string;
            /** Format: date-time */
            "activated-at"?: string | null;
        };
        /** @description Nullable a proposito: un JSON incompleto produce 400 ValidationFailed, no un fallo de enlace */
        InviteUserRequest: {
            /** Format: email */
            email?: string | null;
            role?: string | null;
            /** Format: password */
            "initial-password"?: string | null;
        };
        InviteUserResponse: {
            /** Format: uuid */
            id: string;
            email: string;
            role: string;
            /** @description Siempre 'invited' (minusculas del contrato) */
            status: string;
            /** @description Siempre true tras la invitacion (D2) */
            "password-change-required": boolean;
        };
        /** @description Cuerpo PARCIAL: exige al menos un campo (400 si viene vacio, H11) */
        ManageUserRequest: {
            /** @description 'active' | 'deactivated' (minusculas del contrato) */
            status?: string | null;
            /** @description TenantAdmin | Agent | Reporter (VO sensible a mayusculas) */
            role?: string | null;
        };
        ManageUserResponse: {
            /** Format: uuid */
            id: string;
            role: string;
            status: string;
            "password-change-required": boolean;
        };
        /** @description La identidad sale SOLO del access token (sub); el cuerpo nunca la lleva */
        ChangeOwnPasswordRequest: {
            /** Format: password */
            "current-password"?: string | null;
            /** Format: password */
            "new-password"?: string | null;
        };
        ProblemDetails: {
            type?: string;
            title?: string;
            status?: number;
            detail?: string;
            instance?: string;
            /** @description Codigo estable del contrato (p. ej. InvalidCredentials, EmailNotAvailable, SlugTaken, SelfManagement, LastActiveAdmin, PasswordChangeRequired, TwoFactorRequired, TwoFactorTokenInvalid, TwoFactorCodeInvalid, TwoFactorLocked, TwoFactorAlreadyEnabled, TwoFactorNotPending, TwoFactorNotEnabled, TwoFactorMandatory, CategoryDuplicateName, PriorityDuplicateName, TaxonomyLimitExceeded, CategoryNotFound, PriorityNotFound, QuotaExceeded, InvalidCategory, InvalidPriority, IncidentNotFound) */
            code: string;
            /** @description Segundos hasta poder reintentar (AccountLocked) */
            "retry-after-seconds"?: number;
            "trace-id"?: string;
            errors?: {
                [key: string]: string[];
            };
        };
        CategoryResponse: {
            /**
             * Format: uuid
             * @description Identificador de la categoria
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            id: string;
            /**
             * @description Nombre visible (dato del tenant, editable)
             * @example Hardware
             */
            name: string;
            /**
             * @description Descripcion opcional del tenant
             * @example Averias fisicas de equipos
             */
            description?: string | null;
            /** @description La lista incluye TAMBIEN las inactivas (sin borrado fisico; D2) */
            "is-active": boolean;
            /**
             * Format: date-time
             * @description Alta en la organizacion (UTC)
             */
            "created-at": string;
        };
        CreateCategoryRequest: {
            /**
             * @description Nombre visible de la categoria (1..100; trim; unico por organizacion, sin distinguir mayusculas)
             * @example Hardware
             */
            name?: string | null;
            /**
             * @description Descripcion opcional (<=500; cadena vacia significa sin descripcion)
             * @example Averias fisicas de equipos
             */
            description?: string | null;
        };
        UpdateCategoryRequest: {
            /**
             * @description Nuevo nombre (recalcula la unicidad: 409 si choca); omitido = sin cambio
             * @example Hardware
             */
            name?: string | null;
            /**
             * @description Descripcion a fijar (<=500); "" limpia; omitida = sin cambio
             * @example Averias fisicas de equipos
             */
            description?: string | null;
            /** @description Desactivar (false) o reactivar (true); omitido = sin cambio; nunca se borra */
            "is-active"?: boolean | null;
        };
        PriorityResponse: {
            /**
             * Format: uuid
             * @description Identificador de la prioridad
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            id: string;
            /**
             * @description Nombre visible (dato del tenant, editable)
             * @example Media
             */
            name: string;
            /**
             * Format: int32
             * @description Orden de presentacion 1..100 (empates se rompen por nombre)
             */
            "sort-order": number;
            /** @description La lista incluye TAMBIEN las inactivas (sin borrado fisico; D2) */
            "is-active": boolean;
            /**
             * Format: date-time
             * @description Alta en la organizacion (UTC)
             */
            "created-at": string;
        };
        CreatePriorityRequest: {
            /**
             * @description Nombre visible de la prioridad (1..100; unico por organizacion, sin distinguir mayusculas)
             * @example Media
             */
            name?: string | null;
            /**
             * Format: int32
             * @description Orden de presentacion 1..100 (empates se rompen por nombre)
             */
            "sort-order"?: number | null;
        };
        UpdatePriorityRequest: {
            /**
             * @description Nuevo nombre (recalcula la unicidad: 409 si choca); omitido = sin cambio
             * @example Media
             */
            name?: string | null;
            /**
             * Format: int32
             * @description Nuevo orden 1..100; omitido = sin cambio
             */
            "sort-order"?: number | null;
            /** @description Desactivar (false) o reactivar (true); omitido = sin cambio; nunca se borra */
            "is-active"?: boolean | null;
        };
        /** @description Cuerpo nullable a proposito: un JSON incompleto produce 400 ValidationFailed, no un fallo de enlace */
        ProvisionOrganizationRequest: {
            /** @description Nombre visible de la organizacion (1..150; trim) */
            "organization-name"?: string | null;
            /** @description Identificador de tenant para X-Tenant-Slug (patron kebab; unico global) */
            slug?: string | null;
            /**
             * Format: email
             * @description Email del TenantAdmin inicial (contacto, no secreto; nunca en logs)
             */
            "admin-email"?: string | null;
            /**
             * Format: password
             * @description Contrasena inicial del admin (politica de 002); Obligatorio primer cambio (password-change-required)
             */
            "admin-password"?: string | null;
        };
        ProvisionOrganizationResponse: {
            /**
             * Format: uuid
             * @description Identificador de la organizacion
             */
            id: string;
            /** @description Nombre visible de la organizacion */
            name: string;
            /** @description Identificador de tenant (X-Tenant-Slug) */
            slug: string;
            /**
             * Format: date-time
             * @description Alta de la organizacion (UTC)
             */
            "created-at": string;
        };
        CreateIncidentRequest: {
            /**
             * @description Titulo de la incidencia (1..150; trim)
             * @example Impresora atascada en recepcion
             */
            title?: string | null;
            /**
             * @description Descripcion en Markdown libre (1..10.000); se muestra como texto plano seguro
             * @example El equipo no imprime desde ayer; **probado** con otro cable.
             */
            description?: string | null;
            /**
             * Format: uuid
             * @description Categoria ACTIVA del propio tenant (005); inexistente/ajena/inactiva => 422 InvalidCategory
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "category-id"?: string | null;
            /**
             * Format: uuid
             * @description Prioridad ACTIVA del propio tenant (005); inexistente/ajena/inactiva => 422 InvalidPriority
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "priority-id"?: string | null;
        };
        IncidentResponse: {
            /**
             * Format: uuid
             * @description Identificador de la incidencia
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            id?: string;
            /**
             * @description Referencia humana unica por organizacion (D1)
             * @example INC-000001
             */
            reference?: string;
            /**
             * @description Titulo (1..150)
             * @example Impresora atascada en recepcion
             */
            title?: string;
            /**
             * @description Descripcion en Markdown CRUDA (solo en el detalle; el render seguro texto-plano es de presentacion)
             * @example El equipo no imprime desde ayer.
             */
            description?: string;
            /**
             * @description Estado del ciclo de vida (006 solo 'Open'; transiciones en 007)
             * @example Open
             */
            status?: string;
            /**
             * Format: uuid
             * @description Identificador de la categoria
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "category-id"?: string;
            /**
             * @description Nombre VIVO de la categoria (join en lectura; renombrar actualiza)
             * @example Hardware
             */
            "category-name"?: string;
            /**
             * Format: uuid
             * @description Identificador de la prioridad
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "priority-id"?: string;
            /**
             * @description Nombre VIVO de la prioridad (join en lectura)
             * @example Media
             */
            "priority-name"?: string;
            /**
             * Format: uuid
             * @description Id del creador (dato interno del tenant, D8)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "created-by"?: string;
            /**
             * @description Email del creador (join; cadena vacia si el id no se resuelve dentro del tenant)
             * @example reporter@fixedfy.test
             */
            "created-by-email"?: string;
            /**
             * Format: date-time
             * @description Alta (UTC)
             * @example 2026-12-16T10:00:00Z
             */
            "created-at"?: string;
            /**
             * Format: date-time
             * @description Ultima modificacion (UTC); null hasta la primera mutacion (007)
             */
            "updated-at"?: string | null;
        };
        /** @description Item de lista SIN description (el Markdown solo en el detalle, US-2) */
        IncidentListItemResponse: {
            /**
             * Format: uuid
             * @description Identificador de la incidencia
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            id?: string;
            /**
             * @description Referencia humana unica por organizacion (D1)
             * @example INC-000001
             */
            reference?: string;
            /**
             * @description Titulo (1..150)
             * @example Impresora atascada en recepcion
             */
            title?: string;
            /**
             * @description Estado del ciclo de vida (006 solo 'Open'; transiciones en 007)
             * @example Open
             */
            status?: string;
            /**
             * Format: uuid
             * @description Identificador de la categoria
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "category-id"?: string;
            /**
             * @description Nombre VIVO de la categoria (join en lectura)
             * @example Hardware
             */
            "category-name"?: string;
            /**
             * Format: uuid
             * @description Identificador de la prioridad
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "priority-id"?: string;
            /**
             * @description Nombre VIVO de la prioridad (join en lectura)
             * @example Media
             */
            "priority-name"?: string;
            /**
             * Format: uuid
             * @description Id del creador (dato interno del tenant, D8)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "created-by"?: string;
            /**
             * @description Email del creador (join; cadena vacia si el id no se resuelve dentro del tenant)
             * @example reporter@fixedfy.test
             */
            "created-by-email"?: string;
            /**
             * Format: date-time
             * @description Alta (UTC); la lista va en orden DESC por este campo
             * @example 2026-12-16T10:00:00Z
             */
            "created-at"?: string;
            /**
             * Format: uuid
             * @description Id del asignado (007; null sin asignar)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "assigned-to"?: string | null;
            /**
             * @description Email del asignado (join; cadena vacia sin asignar o si el id no se resuelve dentro del tenant)
             * @example agent@fixedfy.test
             */
            "assigned-to-email"?: string;
        };
        /** @description Envoltorio de paginacion: el total viaja SOLO en la cabecera X-Total-Count, no en el cuerpo */
        IncidentListResponse: {
            /** @description Pagina de incidencias SIN description (el Markdown solo en el detalle, US-2) */
            items?: components["schemas"]["IncidentListItemResponse"][];
            /**
             * Format: int32
             * @description Pagina solicitada (>=1; defecto 1)
             * @example 1
             */
            page?: number;
            /**
             * Format: int32
             * @description Tamano de pagina 1..100 (defecto 20)
             * @example 20
             */
            "page-size"?: number;
        };
        TransitionIncidentRequest: {
            /**
             * @description Estado destino kebab-case EXACTO: open | in-progress | resolved | closed (maquina D5; Closed es terminal)
             * @example in-progress
             */
            to?: string | null;
        };
        AssignIncidentRequest: {
            /**
             * Format: uuid
             * @description Id de un Agent o TenantAdmin ACTIVO del propio tenant (self-assignment permitido); XOR con auto => 400
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "assignee-id"?: string | null;
            /**
             * @description true = round-robin entre Agents activos del tenant (D3); XOR con assignee-id => 400
             * @example true
             */
            auto?: boolean | null;
        };
        AddIncidentCommentRequest: {
            /**
             * @description Comentario en texto (1..5.000 tras recortar; Markdown almacenado, texto plano seguro)
             * @example Revisado el equipo: cambiado el cable y funciona.
             */
            body?: string | null;
            /**
             * @description true = comentario interno (solo Agent/Admin con Incident:CommentInternal; Reporter => 403, D9); ausente = publico
             * @example true
             */
            "is-internal"?: boolean | null;
        };
        /** @description Cuerpo 200 de transition/assign: la incidencia YA mutada (sin comments/timeline: el detalle es la lectura canonica) */
        IncidentStateResponse: {
            /**
             * Format: uuid
             * @description Identificador de la incidencia
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            id?: string;
            /**
             * @description Referencia humana unica por organizacion (D1)
             * @example INC-000001
             */
            reference?: string;
            /**
             * @description Titulo (1..150)
             * @example Impresora atascada en recepcion
             */
            title?: string;
            /**
             * @description Descripcion en Markdown CRUDA (el render seguro texto-plano es de presentacion)
             * @example El equipo no imprime desde ayer.
             */
            description?: string;
            /**
             * @description Estado YA aplicado (maquina D5: Open/InProgress/Resolved/Closed)
             * @example InProgress
             */
            status?: string;
            /**
             * Format: uuid
             * @description Identificador de la categoria
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "category-id"?: string;
            /**
             * @description Nombre VIVO de la categoria (join en lectura; renombrar actualiza)
             * @example Hardware
             */
            "category-name"?: string;
            /**
             * Format: uuid
             * @description Identificador de la prioridad
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "priority-id"?: string;
            /**
             * @description Nombre VIVO de la prioridad (join en lectura)
             * @example Media
             */
            "priority-name"?: string;
            /**
             * Format: uuid
             * @description Id del asignado (null si la incidencia sigue sin asignar)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "assigned-to"?: string | null;
            /**
             * Format: date-time
             * @description Momento de la asignacion (UTC); null sin asignar
             * @example 2026-12-16T10:05:00Z
             */
            "assigned-at"?: string | null;
            /**
             * Format: uuid
             * @description Id del creador (dato interno del tenant, D8)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "created-by"?: string;
            /**
             * @description Email del creador (join; cadena vacia si el id no se resuelve dentro del tenant)
             * @example reporter@fixedfy.test
             */
            "created-by-email"?: string;
            /**
             * Format: date-time
             * @description Alta (UTC)
             * @example 2026-12-16T10:00:00Z
             */
            "created-at"?: string;
            /**
             * Format: date-time
             * @description Ultima modificacion (UTC); la mutacion lo actualiza
             * @example 2026-12-16T10:05:00Z
             */
            "updated-at"?: string | null;
        };
        /** @description Adjunto creado (201 de POST /api/v1/incidents/{id}/attachments); SIN clave de storage ni ruta física (D4 + Enmienda 1: la descarga usa el attachmentId con la propia incidencia) */
        UploadAttachmentResponse: {
            /**
             * Format: uuid
             * @description Identificador del adjunto (attachmentId): va en la cabecera Location y en la ruta de descarga
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            id?: string;
            /**
             * Format: uuid
             * @description Identificador de la incidencia receptora
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "incident-id"?: string;
            /**
             * @description Nombre del fichero SANEADO (D8: separadores/control/traversal eliminados y persistido tal cual)
             * @example informe-junio.pdf
             */
            "file-name"?: string;
            /**
             * @description Content-type CANÓNICO de la allowlist D3 (el que confirman las magic bytes, no el declarado por el cliente)
             * @example application/pdf
             */
            "content-type"?: string;
            /**
             * Format: int64
             * @description Tamaño real en bytes (> 0 y ≤ 10 MB, D3)
             * @example 2048
             */
            "size-bytes"?: number;
            /**
             * Format: uuid
             * @description Id del uploader (dato interno del tenant, D8)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "uploaded-by"?: string;
            /**
             * @description Email del uploader (join; cadena vacía si el id no se resuelve dentro del tenant)
             * @example reporter@fixedfy.test
             */
            "uploaded-by-email"?: string;
            /**
             * Format: date-time
             * @description Momento de la subida (UTC)
             * @example 2026-12-16T10:07:00Z
             */
            "created-at"?: string;
        };
        /** @description Adjunto de la incidencia en el detalle (specs 008 US-3); SIN clave de storage ni ruta física (D4 + Enmienda 1: la descarga usa GET /api/v1/incidents/{id}/attachments/{attachmentId}) */
        AttachmentItemResponse: {
            /**
             * Format: uuid
             * @description Identificador del adjunto (attachmentId): con la propia incidencia resuelve la descarga
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            id?: string;
            /**
             * @description Nombre del fichero SANEADO (D8: separadores/control/traversal eliminados y persistido tal cual)
             * @example informe-junio.pdf
             */
            "file-name"?: string;
            /**
             * @description Content-type CANÓNICO de la allowlist D3 (el que confirman las magic bytes, no el declarado por el cliente)
             * @example application/pdf
             */
            "content-type"?: string;
            /**
             * Format: int64
             * @description Tamaño real en bytes (> 0 y ≤ 10 MB, D3)
             * @example 2048
             */
            "size-bytes"?: number;
            /**
             * Format: uuid
             * @description Id del uploader (dato interno del tenant, D8)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "uploaded-by"?: string;
            /**
             * @description Email del uploader (join; cadena vacía si el id no se resuelve dentro del tenant)
             * @example reporter@fixedfy.test
             */
            "uploaded-by-email"?: string;
            /**
             * Format: date-time
             * @description Momento de la subida (UTC); el listado va en orden DESC por este campo
             * @example 2026-12-16T10:07:00Z
             */
            "created-at"?: string;
        };
        /** @description Detalle 200 de GET /api/v1/incidents/{id}: cuerpo completo + ciclo de vida + conversacion + timeline (internos filtrados por permiso, D9) */
        IncidentDetailResponse: {
            /**
             * Format: uuid
             * @description Identificador de la incidencia
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            id?: string;
            /**
             * @description Referencia humana unica por organizacion (D1)
             * @example INC-000001
             */
            reference?: string;
            /**
             * @description Titulo (1..150)
             * @example Impresora atascada en recepcion
             */
            title?: string;
            /**
             * @description Descripcion en Markdown CRUDA (solo en el detalle; el render seguro texto-plano es de presentacion)
             * @example El equipo no imprime desde ayer.
             */
            description?: string;
            /**
             * @description Estado del ciclo de vida (Open/InProgress/Resolved/Closed)
             * @example Open
             */
            status?: string;
            /**
             * Format: uuid
             * @description Identificador de la categoria
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "category-id"?: string;
            /**
             * @description Nombre VIVO de la categoria (join en lectura; renombrar actualiza)
             * @example Hardware
             */
            "category-name"?: string;
            /**
             * Format: uuid
             * @description Identificador de la prioridad
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "priority-id"?: string;
            /**
             * @description Nombre VIVO de la prioridad (join en lectura)
             * @example Media
             */
            "priority-name"?: string;
            /**
             * Format: uuid
             * @description Id del asignado (null sin asignar)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "assigned-to"?: string | null;
            /**
             * @description Email del asignado (join en lectura; null sin asignar, cadena vacia si el id no se resuelve dentro del tenant)
             * @example agent@fixedfy.test
             */
            "assigned-to-email"?: string | null;
            /**
             * Format: date-time
             * @description Momento de la asignacion (UTC); null sin asignar
             * @example 2026-12-16T10:05:00Z
             */
            "assigned-at"?: string | null;
            /** @description Conversacion del incidente; los comentarios INTERNOS solo aparecen para callers con Incident:CommentInternal (D9 en lectura, sin oraculo) */
            comments?: components["schemas"]["IncidentCommentItemResponse"][];
            /** @description Proyeccion read-only del AuditLog (<=50 entradas DESC, D4) */
            timeline?: components["schemas"]["IncidentTimelineEntryResponse"][];
            /**
             * Format: uuid
             * @description Id del creador (dato interno del tenant, D8)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "created-by"?: string;
            /**
             * @description Email del creador (join; cadena vacia si el id no se resuelve dentro del tenant)
             * @example reporter@fixedfy.test
             */
            "created-by-email"?: string;
            /**
             * Format: date-time
             * @description Alta (UTC)
             * @example 2026-12-16T10:00:00Z
             */
            "created-at"?: string;
            /**
             * Format: date-time
             * @description Ultima modificacion (UTC); null hasta la primera mutacion
             */
            "updated-at"?: string | null;
            /** @description Adjuntos de la incidencia (metadatos DESC por creación, specs 008 US-3; SIN clave de storage: la descarga va por /api/v1/incidents/{id}/attachments/{attachmentId}) */
            attachments?: components["schemas"]["AttachmentItemResponse"][];
        };
        /** @description Comentario de la conversacion en el detalle (internos ya filtrados por permiso, D9) */
        IncidentCommentItemResponse: {
            /**
             * Format: uuid
             * @description Identificador del comentario
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            id?: string;
            /**
             * Format: uuid
             * @description Id del autor (dato interno del tenant, D8)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "author-id"?: string;
            /**
             * @description Email del autor (join; cadena vacia si el id no se resuelve dentro del tenant)
             * @example reporter@fixedfy.test
             */
            "author-email"?: string;
            /**
             * @description Comentario en texto (Markdown almacenado; el render seguro texto-plano es de presentacion)
             * @example Revisado el equipo: cambiado el cable y funciona.
             */
            body?: string;
            /**
             * @description true = interno (visible solo para Agent/Admin, D9)
             * @example true
             */
            "is-internal"?: boolean;
            /**
             * Format: date-time
             * @description Momento del comentario (UTC)
             * @example 2026-12-16T10:06:00Z
             */
            "created-at"?: string;
        };
        /** @description Entrada del timeline del detalle (proyeccion del AuditLog, D4; sin PII mas alla del actor-email y sin cuerpo de comentarios) */
        IncidentTimelineEntryResponse: {
            /**
             * Format: date-time
             * @description Momento del evento (UTC)
             * @example 2026-12-16T10:05:00Z
             */
            at?: string;
            /**
             * @description Accion de auditoria proyectada (IncidentCreated/IncidentStateChanged/IncidentAssigned/IncidentCommented)
             * @example IncidentStateChanged
             */
            action?: string;
            /**
             * @description Email del actor (join tenant-scoped, US-4)
             * @example agent@fixedfy.test
             */
            "actor-email"?: string;
            /**
             * @description Resumen estructurado por la proyeccion (sin body de comentarios ni emails en los datos proyectados)
             * @example Estado: de Open a InProgress
             */
            summary?: string;
        };
        /** @description Comentario creado (201 de POST /api/v1/incidents/{id}/comments; el email del autor lo expone el DETALLE) */
        IncidentCommentResponse: {
            /**
             * Format: uuid
             * @description Identificador del comentario creado (va en la cabecera Location)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            id?: string;
            /**
             * Format: uuid
             * @description Identificador de la incidencia comentada
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "incident-id"?: string;
            /**
             * Format: uuid
             * @description Id del autor (dato interno del tenant, D8)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "author-id"?: string;
            /**
             * @description Comentario tal cual se almaceno (recortado)
             * @example Revisado el equipo: cambiado el cable y funciona.
             */
            body?: string;
            /**
             * @description true = interno (visible solo para Agent/Admin, D9)
             * @example true
             */
            "is-internal"?: boolean;
            /**
             * Format: date-time
             * @description Momento del comentario (UTC)
             * @example 2026-12-16T10:06:00Z
             */
            "created-at"?: string;
        };
        /** @description Item del feed de notificaciones (spec 009 §4/US-4). Sin PII: solo ids, tipo, reference (la lleva SOLO incident-created) y marcas de tiempo; el title de la spec no existe en el read model. Los enums de dominio viajan como STRINGS kebab de su nombre (incident-assigned / in-app / sent); los valores numericos jamas salen del backend */
        NotificationItemResponse: {
            /**
             * Format: uuid
             * @description Identificador de la notificacion (para POST .../read)
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            id?: string;
            /**
             * @description Tipo del evento origen (kebab del enum NotificationType): incident-created | incident-assigned | incident-state-resolved | incident-state-rejected | incident-commented | incident-attachment-added
             * @example incident-assigned
             * @enum {string}
             */
            type?: "incident-created" | "incident-assigned" | "incident-state-resolved" | "incident-state-rejected" | "incident-commented" | "incident-attachment-added";
            /**
             * @description Canal (kebab del enum NotificationChannel; el feed es SIEMPRE in-app)
             * @example in-app
             * @enum {string}
             */
            channel?: "in-app";
            /**
             * Format: uuid
             * @description Guid opaco del incidente origen, si aplica
             * @example 0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f
             */
            "incident-id"?: string | null;
            /**
             * @description Referencia humana del incidente cuando el evento la llevo (solo incident-created; el resto no la trae)
             * @example INC-000001
             */
            reference?: string | null;
            /**
             * @description Estado de entrega (kebab del enum NotificationStatus); el feed solo sirve sent
             * @example sent
             * @enum {string}
             */
            status?: "pending" | "sent" | "failed" | "dead";
            /**
             * Format: date-time
             * @description Marca de lectura (UTC); null = no leida (cuenta para el badge)
             * @example 2026-12-23T10:00:00Z
             */
            "read-at"?: string | null;
            /**
             * Format: date-time
             * @description Instante del evento origen (UTC); el feed va en orden DESC por este campo
             * @example 2026-12-23T09:30:00Z
             */
            "occurred-at"?: string;
        };
        /** @description Envoltorio de paginacion del feed (spec 009 §4): el total viaja SOLO en la cabecera X-Total-Count, no en el cuerpo */
        NotificationListResponse: {
            /** @description Pagina de notificaciones propias, orden DESC por occurred-at */
            items?: components["schemas"]["NotificationItemResponse"][];
            /**
             * Format: int32
             * @description Pagina solicitada (>=1; defecto 1)
             * @example 1
             */
            page?: number;
            /**
             * Format: int32
             * @description Tamano de pagina 1..100 (defecto 20)
             * @example 20
             */
            "page-size"?: number;
        };
        /** @description Cuerpo de GET /api/v1/notifications/unread-count (spec 009 US-4): base del badge de la campana */
        UnreadCountResponse: {
            /**
             * Format: int32
             * @description Notificaciones in-app propias con read-at null
             * @example 3
             */
            count?: number;
        };
        /** @description Cuerpo de PATCH /api/v1/me (spec 009 D5): hoy el unico campo es preferred-language (allowlist es/en; nullable a proposito - JSON incompleto => 400 ValidationFailed, no fallo de enlace) */
        UpdateOwnProfileRequest: {
            /**
             * @description Idioma preferido para plantillas de email (default es)
             * @example es
             * @enum {string|null}
             */
            "preferred-language"?: "es" | "en" | null;
        };
    };
    responses: never;
    parameters: never;
    requestBodies: never;
    headers: never;
    pathItems: never;
}
export type $defs = Record<string, never>;
export interface operations {
    getRoot: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Información del servicio en JSON kebab-case */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RootResponse"];
                };
            };
        };
    };
    getHealthLive: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Proceso vivo */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/health+json": components["schemas"]["HealthLiveResponse"];
                };
            };
        };
    };
    getHealthReady: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Todo operativo */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/health+json": components["schemas"]["HealthReadyResponse"];
                };
            };
            /** @description Servicio degradado, sin stack traces ni detalles internos */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/health+json": components["schemas"]["HealthReadyResponse"];
                };
            };
        };
    };
    authLogin: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["LoginRequest"];
            };
        };
        responses: {
            /** @description Credenciales validas; el refresh token viaja SOLO en la cookie. Con 2FA habilitada el cuerpo es TwoFactorChallengeResponse (sin access-token ni cookie) segun spec 004 US-2 */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AuthResponse"] | components["schemas"]["TwoFactorChallengeResponse"];
                };
            };
            /** @description Validacion fallida */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Credenciales invalidas */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Cuenta bloqueada o sin membership activa */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Rate limit excedido (cabecera Retry-After) */
            429: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Servicio de autenticacion no disponible */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    authRefresh: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Refresh valido; la cookie se rota */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AuthResponse"];
                };
            };
            /** @description Refresh ausente, expirado, invalido o reutilizado */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Contexto de tenant incoherente */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Servicio de autenticacion no disponible */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    authLogout: {
        parameters: {
            query?: {
                /** @description true revoca todos los refresh tokens del usuario */
                all?: boolean;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Sesion revocada */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Access token ausente o invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    authTwoFactorVerify: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TwoFactorVerifyRequest"];
            };
        };
        responses: {
            /** @description Desafio valido; mismo cuerpo que el login normal + cookie refresh httpOnly rotativa */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AuthResponse"];
                };
            };
            /** @description Validacion o codigo invalido (ValidationFailed/TwoFactorCodeInvalid; hasta 4 fallos por desafio) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Challenge usado, desconocido, expirado o re-validado en falso (TwoFactorTokenInvalid; respuesta UNIFORME sin oraculo, ARCH-01/H-06) */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Desafio bloqueado tras 5 codigos invalidos (TwoFactorLocked; se sale con un login nuevo) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Rate limit excedido (10/15min por usuario+IP mas techo grueso por IP, spec 004; cabecera Retry-After) */
            429: {
                headers: {
                    /** @description Segundos hasta poder reintentar */
                    "Retry-After"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Servicio de autenticacion no disponible */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    listUsers: {
        parameters: {
            query?: {
                /** @description Pagina 1-based (default 1); <1 o no numerico => 400 ValidationFailed */
                page?: number;
                /** @description Items por pagina (default 20); techo 100 con clamp (F-06); <1 o no numerico => 400 */
                pageSize?: number;
                /** @description Filtro por estado de membership (contrato en minusculas) */
                status?: "invited" | "active" | "deactivated";
                /** @description Filtro por rol de membership (VO sensible a mayusculas) */
                role?: "TenantAdmin" | "Agent" | "Reporter";
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Pagina del directorio; el total sin paginar viaja en X-Total-Count */
            200: {
                headers: {
                    /** @description Numero total de usuarios que cumplen los filtros */
                    "X-Total-Count"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UserListItemResponse"][];
                };
            };
            /** @description Paginacion o filtros invalidos */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin permiso User:List, sin membership activa o gate de contrasena pendiente (PasswordChangeRequired) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    inviteUser: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["InviteUserRequest"];
            };
        };
        responses: {
            /** @description Membership Invited con password-change-required=true; Location /api/v1/users/{id} */
            201: {
                headers: {
                    /** @description URI del usuario invitado */
                    Location?: string;
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["InviteUserResponse"];
                };
            };
            /** @description Validacion o politica de contrasena (WeakPassword/InvalidRole) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin access token Bearer valido (o caducado): problem+json */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin permiso User:Invite o sin membership activa */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Email no disponible (EmailNotAvailable; generico, no revela otras organizaciones, F-01) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    manageUser: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                /** @description Identificador del usuario (id de otra organizacion => 404 sin filtrar existencias) */
                id: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ManageUserRequest"];
            };
        };
        responses: {
            /** @description Usuario actualizado (combinacion rol+estado aplicada atomicamente, H11) */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ManageUserResponse"];
                };
            };
            /** @description Cuerpo vacio o campos invalidos (ValidationFailed/InvalidRole) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin access token Bearer valido (o caducado): problem+json */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin permiso User:Manage o sin membership activa */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Usuario inexistente o de otra organizacion (UserNotFound; no filtra existencias) */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Conflictos de estado (SelfManagement sobre si mismo, InvalidTransition) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Dejaria la organizacion sin TenantAdmin activo (LastActiveAdmin) */
            422: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    changeOwnPassword: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ChangeOwnPasswordRequest"];
            };
        };
        responses: {
            /** @description Contrasena cambiada: gate liberado, membership Invited pasa a Active y se revocan los demas refresh tokens */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Validacion o politica de contrasena nueva (WeakPassword) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Contrasena actual incorrecta (InvalidCredentials) o access token ausente/invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin membership activa (NoActiveMembership) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Cambio de contrasena no requerido (PasswordChangeNotRequired) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Rate limit excedido (5/min por usuario y por IP, F-07; cabecera Retry-After) */
            429: {
                headers: {
                    /** @description Segundos hasta poder reintentar */
                    "Retry-After"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Servicio no disponible */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    twoFactorSetup: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Enrolamiento pendiente; el secreto solo se entrega en esta respuesta (persiste cifrado, nunca en logs/auditoria) */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["TwoFactorSetupResponse"];
                };
            };
            /** @description Validacion fallida */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Access token ausente o invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin membership activa (NoActiveMembership); exento SOLO del gate de 2FA (matriz S-01): con password pendiente responde 403 PasswordChangeRequired */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description 2FA ya activada (TwoFactorAlreadyEnabled; para re-enrolar hay que desactivar primero) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Rate limit excedido (5/h por usuario+IP; cabecera Retry-After) */
            429: {
                headers: {
                    /** @description Segundos hasta poder reintentar */
                    "Retry-After"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Servicio no disponible */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    twoFactorActivate: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TwoFactorCodeRequest"];
            };
        };
        responses: {
            /** @description 2FA activada (TwoFactorEnabled=true); los codigos en claro solo viajan en esta respuesta */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RecoveryCodesResponse"];
                };
            };
            /** @description Codigo TOTP invalido o validacion (TwoFactorCodeInvalid/ValidationFailed) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Access token ausente o invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin membership activa (NoActiveMembership); exento SOLO del gate de 2FA (matriz S-01) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description No hay enrolamiento pendiente (TwoFactorNotPending; vuelve a ejecutar setup) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Rate limit excedido (10/15min por usuario+IP; cabecera Retry-After) */
            429: {
                headers: {
                    /** @description Segundos hasta poder reintentar */
                    "Retry-After"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Servicio no disponible */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    twoFactorRegenerateRecoveryCodes: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TwoFactorCodeRequest"];
            };
        };
        responses: {
            /** @description Nuevos codigos en claro (UNA sola vez); los anteriores quedan invalidos */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["RecoveryCodesResponse"];
                };
            };
            /** @description Codigo invalido o validacion (TwoFactorCodeInvalid/ValidationFailed) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Access token ausente o invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin membership activa (NoActiveMembership); exento SOLO del gate de 2FA (matriz S-01) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description 2FA no activada (TwoFactorNotEnabled) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Rate limit excedido (5/h por usuario+IP; cabecera Retry-After) */
            429: {
                headers: {
                    /** @description Segundos hasta poder reintentar */
                    "Retry-After"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Servicio no disponible */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    twoFactorDisable: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TwoFactorDisableRequest"];
            };
        };
        responses: {
            /** @description 2FA desactivada: secreto, codigos y desafios pendientes eliminados */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Codigo invalido (TwoFactorCodeInvalid) o validacion */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Contrasena incorrecta (InvalidCredentials) o access token ausente/invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin membership activa (NoActiveMembership); exento SOLO del gate de 2FA (matriz S-01) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Admin activo con organizacion activa (TwoFactorMandatory, regla de dominio H-11) o 2FA no activada (TwoFactorNotEnabled) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Rate limit excedido (5/h por usuario+IP; cabecera Retry-After) */
            429: {
                headers: {
                    /** @description Segundos hasta poder reintentar */
                    "Retry-After"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Servicio no disponible */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    exportOwnData: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Adjunto JSON descargable (Content-Disposition: attachment; filename=fixedfy-data-YYYYMMDD.json). El cliente lo trata como blob: no interpreta el contenido, solo lo guarda */
            200: {
                headers: {
                    /** @description attachment; filename=fixedfy-data-YYYYMMDD.json (nombre del fichero para la descarga) */
                    "Content-Disposition"?: string;
                    [name: string]: unknown;
                };
                content: {
                    "application/json": Record<string, never>;
                };
            };
            /** @description Access token ausente o invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Rate limit excedido (5/h por usuario+IP; cabecera Retry-After) */
            429: {
                headers: {
                    /** @description Segundos hasta poder reintentar */
                    "Retry-After"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    deleteOwnAccount: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TwoFactorDisableRequest"];
            };
        };
        responses: {
            /** @description Cuenta eliminada: perfil, credenciales, factores, sesiones y datos personales destruidos según retención; el cliente cierra la sesión local y muestra la pantalla 'cuenta eliminada' */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Codigo invalido o ausente con 2FA activo (TwoFactorCodeInvalid) o validacion (ValidationFailed) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Contrasena incorrecta (InvalidCredentials) o access token ausente/invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Ultimo TenantAdmin activo de la organizacion (LastActiveAdmin): debe transferir el rol antes de borrarse */
            422: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Rate limit excedido (3/h por usuario+IP; cabecera Retry-After) */
            429: {
                headers: {
                    /** @description Segundos hasta poder reintentar */
                    "Retry-After"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    updateOwnProfile: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateOwnProfileRequest"];
            };
        };
        responses: {
            /** @description Perfil actualizado; los emails futuros usan el nuevo idioma preferido */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description preferred-language fuera de la allowlist es/en o cuerpo invalido (ValidationFailed/User.InvalidPreferredLanguage) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Access token ausente/invalido o sub sin usuario en BD (defensa) */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    provisionOrganization: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["ProvisionOrganizationRequest"];
            };
        };
        responses: {
            /** @description Organización creada con admin provisionado; SIN Location por diseño (H10 de 003: no existe GET /organizations/{id} en el MVP) */
            201: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["ProvisionOrganizationResponse"];
                };
            };
            /** @description Validación de forma (ValidationFailed) o política de contrasena (WeakPassword) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Slug o email no disponibles (SlugTaken/EmailNotAvailable; 409 genérico, sin oráculo de existencias) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Rate limit de provisioning (5/60 min por IP; RateLimitExceeded con cabecera Retry-After) */
            429: {
                headers: {
                    /** @description Segundos hasta poder reintentar */
                    "Retry-After"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Rate limiter no disponible (RateLimiterUnavailable) */
            503: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    listIncidents: {
        parameters: {
            query?: {
                /** @description Página 1-based (default 1); <1 o no numérico => 400 ValidationFailed */
                page?: number;
                /** @description Items por página (default 20); techo 100; <1 o no numérico => 400 */
                pageSize?: number;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Página de incidencias SIN description (el Markdown solo en el detalle, US-2); el total viaja SOLO en la cabecera X-Total-Count */
            200: {
                headers: {
                    /** @description Total EXACTO de incidencias del tenant */
                    "X-Total-Count"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["IncidentListResponse"];
                };
            };
            /** @description Paginación inválida (ValidationFailed) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Access token ausente o inválido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin permiso Incident:View, sin membership activa o gate pendiente (PasswordChangeRequired/TwoFactorRequired) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    createIncident: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateIncidentRequest"];
            };
        };
        responses: {
            /** @description Incidencia creada con cuerpo completo; Location /api/v1/incidents/{id} */
            201: {
                headers: {
                    /** @description URI de la incidencia creada */
                    Location?: string;
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["IncidentResponse"];
                };
            };
            /** @description Validación de forma (ValidationFailed; defensivo Incident.Invalid* de dominio) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin access token Bearer válido (o caducado) */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin permiso Incident:Create, sin membership activa o cuota mensual superada (QuotaExceeded) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Taxonomía inválida (InvalidCategory/InvalidPriority: inexistente, de otro tenant o inactiva; respuesta idéntica, sin oráculo) */
            422: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    getIncident: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                /** @description Identificador de la incidencia (id de otra organización => 404 sin filtrar existencias) */
                id: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Detalle completo (la descripción Markdown cruda SOLO aquí; los comentarios internos solo aparecen para callers con Incident:CommentInternal, D9; timeline = proyección del AuditLog, D4) */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["IncidentDetailResponse"];
                };
            };
            /** @description Access token ausente o inválido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin permiso Incident:View o sin membership activa */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Incidencia inexistente o de otra organización (IncidentNotFound; idéntico en ambos casos, no filtra existencias) */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    transitionIncident: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                /** @description Identificador de la incidencia (id de otra organización => 404 sin filtrar existencias) */
                id: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["TransitionIncidentRequest"];
            };
        };
        responses: {
            /** @description Incidencia YA mutada (nuevo estado; cuerpo IncidentStateResponse sin comments/timeline — el detalle es la lectura canónica) */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["IncidentStateResponse"];
                };
            };
            /** @description Validación de forma (ValidationFailed; defensivo InvalidTargetStatus para target kebab fuera del catálogo) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin access token Bearer válido (o caducado) */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Matriz de roles D2 (TransitionForbidden: Reporter sobre una arista de operador), sin membership activa o gate pendiente */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Incidencia inexistente o de otra organización (IncidentNotFound; idéntico en ambos casos) */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Conflicto de estado (InvalidTransition: arista fuera de la máquina D5, Closed terminal, perdedora de una transición paralela o comentario en Closed, D8) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    assignIncident: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                /** @description Identificador de la incidencia (id de otra organización => 404 sin filtrar existencias) */
                id: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["AssignIncidentRequest"];
            };
        };
        responses: {
            /** @description Incidencia YA asignada (assigned-to/assigned-at; cuerpo IncidentStateResponse sin comments/timeline) */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["IncidentStateResponse"];
                };
            };
            /** @description Validación de forma (ValidationFailed: XOR violado — assignee-id y auto a la vez, o ninguno) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin access token Bearer válido (o caducado) */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin permiso Incident:Assign (Reporter), sin membership activa o gate pendiente */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Incidencia inexistente o de otra organización (IncidentNotFound; idéntico en ambos casos) */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Incidencia YA asignada (AlreadyAssigned, D7: sin desasignación/reasignación en MVP) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Regla de negocio uniforme, sin oráculo (InvalidAssignee: Reporter/inactivo/ajeno/Guid vacío; EmptyAgentPool: tenant sin Agents activos para round-robin) */
            422: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    createIncidentComment: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                /** @description Identificador de la incidencia (id de otra organización => 404 sin filtrar existencias) */
                id: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["AddIncidentCommentRequest"];
            };
        };
        responses: {
            /** @description Comentario creado; Location /api/v1/incidents/{id}/comments/{commentId} (el email del autor lo expone el DETALLE por join) */
            201: {
                headers: {
                    /** @description URI del comentario creado */
                    Location?: string;
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["IncidentCommentResponse"];
                };
            };
            /** @description Validación de forma (ValidationFailed: body vacío o >5.000 tras recortar; defensivo CommentBody.*) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin access token Bearer válido (o caducado) */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description is-internal sin el permiso Incident:CommentInternal (InternalCommentForbidden, D9), sin membership activa o gate pendiente */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Incidencia inexistente o de otra organización (IncidentNotFound; idéntico en ambos casos) */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Incidencia en Closed (InvalidTransition, D8: el historial queda congelado) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    createIncidentAttachment: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                /** @description Identificador de la incidencia receptora (id de otra organización => 404 sin filtrar existencias) */
                id: string;
            };
            cookie?: never;
        };
        /** @description multipart/form-data con EXACTAMENTE un part "file" (D8): el filename del part se sanea en Application (D8) y el MIME declarado debe pertenecer a la allowlist D3 (magic bytes fail-closed). */
        requestBody: {
            content: {
                "multipart/form-data": {
                    /**
                     * Format: binary
                     * @description El fichero (allowlist D3: pdf, png, jpeg, gif, webp, txt, csv, zip, docx, xlsx; ≤ 10 MB).
                     */
                    file: string;
                };
            };
        };
        responses: {
            /** @description Adjunto creado; Location /api/v1/incidents/{id}/attachments/{attachmentId} (el cliente SOLO conoce el attachmentId; la clave de storage JAMÁS sale del backend, Enmienda 1) */
            201: {
                headers: {
                    /** @description URI del adjunto creado */
                    Location?: string;
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UploadAttachmentResponse"];
                };
            };
            /** @description Validación de forma (ValidationFailed: sin un único part "file"; defensivo AttachmentFileName.*) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin access token Bearer válido (o caducado) */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin el permiso Incident:Comment (UploadForbidden) o cuota de storage agotada (QuotaExceeded, D6: con Billing off nunca ocurre) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Incidencia inexistente o de otra organización (IncidentNotFound; idéntico en ambos casos) */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Incidencia en Closed (InvalidTransition, D2: el historial queda congelado) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Fichero por encima de 10 MB (Attachment.TooLarge, D3: capado temprano por Content-Length y cap de buffer por sección) */
            413: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description MIME declarado fuera de la allowlist D3 o magic bytes que no lo confirman (Attachment.InvalidType, fail-closed) */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Fichero vacío de 0 bytes (Attachment.InvalidSize: el agregado exige SizeBytes > 0) */
            422: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    downloadAttachment: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                /** @description Identificador de la incidencia propietaria */
                id: string;
                /** @description Identificador del adjunto (el cliente SOLO conoce este id; la clave de storage JAMÁS sale del backend) */
                attachmentId: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Contenido del adjunto con el Content-type CANÓNICO de la allowlist D3 y las cabeceras seguras de la descarga (D5) */
            200: {
                headers: {
                    /** @description Fijo 'nosniff': el navegador jamás adivina el tipo por sniffing (D5). */
                    "X-Content-Type-Options"?: string;
                    /** @description Fijo 'sandbox': el contenido servido no puede ejecutar scripts del sitio (D5). */
                    "Content-Security-Policy"?: string;
                    /** @description 'inline' SOLO para imágenes seguras (png/jpeg/gif/webp); 'attachment' para el resto. El filename SIEMPRE es el SANEADO de la subida (D8) y viaja también en filename*=UTF-8'' (RFC 5987). */
                    "Content-Disposition"?: string;
                    [name: string]: unknown;
                };
                content: {
                    "application/octet-stream": string;
                };
            };
            /** @description Sin access token Bearer válido (o caducado) */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Incidencia o adjunto inexistente, de otra organización, ajeno a esta incidencia o caller sin Incident:View (IncidentNotFound; idéntico en todos los casos, sin oráculo) */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    listNotifications: {
        parameters: {
            query?: {
                /** @description Pagina 1-based (default 1); <1 o no numerico => 400 ValidationFailed */
                page?: number;
                /** @description Items por pagina (default 20); techo 100; <1 o no numerico => 400 */
                pageSize?: number;
                /** @description Filtro tri-estado: ausente/vacio => TODO el feed; true => solo no leidas (ReadAt null); false => solo leidas; otro valor => 400 ValidationFailed */
                unread?: boolean;
            };
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Pagina de notificaciones in-app del propio usuario (channel in-app, status sent; sin title ni PII - solo ids, tipo, reference y marcas de tiempo); el total EXACTO viaja SOLO en la cabecera X-Total-Count con el MISMO filtro unread */
            200: {
                headers: {
                    /** @description Total EXACTO de notificaciones propias del usuario (con el filtro unread aplicado) */
                    "X-Total-Count"?: number;
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["NotificationListResponse"];
                };
            };
            /** @description Paginacion o filtro unread invalido (ValidationFailed) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Access token ausente o invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin membership activa, gate pendiente o sin contexto de tenant (defensa en profundidad) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    getUnreadNotificationsCount: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Contador de no leidas */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["UnreadCountResponse"];
                };
            };
            /** @description Access token ausente o invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin membership activa, gate pendiente o sin contexto de tenant (defensa en profundidad) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    markNotificationRead: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                /** @description Identificador de la notificacion */
                id: string;
            };
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Notificacion marcada como leida (incluida la re-marca idempotente de una ya leida); el unread-count baja */
            204: {
                headers: {
                    [name: string]: unknown;
                };
                content?: never;
            };
            /** @description Forma invalida (ValidationFailed/BadRequest defensivo) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Access token ausente o invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin membership activa, gate pendiente o sin contexto de tenant (defensa en profundidad) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Notificacion inexistente, ajena al usuario o de otra organizacion (NotificationNotFound; identico en todos los casos, sin oraculo - US-4/US-5) */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Estado de entrega no marcable (NotificationInvalidTransition: canal email o estado no-Sent; defensa - el feed solo sirve in-app sent) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    listCategories: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Categorias completas ordenadas por nombre (NameKey); sin paginacion (techo 200 por organizacion) */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CategoryResponse"][];
                };
            };
            /** @description Access token ausente o invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin membership activa o gate pendiente (PasswordChangeRequired/TwoFactorRequired) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    createCategory: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreateCategoryRequest"];
            };
        };
        responses: {
            /** @description Categoria creada; Location /api/v1/categories/{id} */
            201: {
                headers: {
                    /** @description URI de la categoria creada */
                    Location?: string;
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CategoryResponse"];
                };
            };
            /** @description Validacion de forma (ValidationFailed): nombre ausente/vacio o descripcion >500 */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin permiso Tenant:Configure o sin membership activa */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Nombre ya existente en la organizacion (CategoryDuplicateName; sin distinguir mayusculas ni espacios) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Limite de taxonomia superado (TaxonomyLimitExceeded: maximo 200 categorias por organizacion, activas o no) */
            422: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    updateCategory: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                /** @description Identificador de la categoria (id de otra organizacion => 404 sin filtrar existencias) */
                id: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdateCategoryRequest"];
            };
        };
        responses: {
            /** @description Categoria actualizada (UpdatedAt fijado; los cambios de nombre re-validan la unicidad) */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["CategoryResponse"];
                };
            };
            /** @description Cuerpo sin campos aplicables o campos invalidos (ValidationFailed) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin permiso Tenant:Configure o sin membership activa */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Categoria inexistente o de otra organizacion (CategoryNotFound; identico en ambos casos, no filtra existencias) */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Nombre en conflicto con otra categoria del tenant (CategoryDuplicateName) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    listPriorities: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody?: never;
        responses: {
            /** @description Prioridades completas ordenadas por sort-order y luego nombre; sin paginacion (techo 200 por organizacion) */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PriorityResponse"][];
                };
            };
            /** @description Access token ausente o invalido */
            401: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin membership activa o gate pendiente (PasswordChangeRequired/TwoFactorRequired) */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    createPriority: {
        parameters: {
            query?: never;
            header?: never;
            path?: never;
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["CreatePriorityRequest"];
            };
        };
        responses: {
            /** @description Prioridad creada; Location /api/v1/priorities/{id} */
            201: {
                headers: {
                    /** @description URI de la prioridad creada */
                    Location?: string;
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PriorityResponse"];
                };
            };
            /** @description Validacion de forma (ValidationFailed): nombre ausente/vacio o sort-order fuera de 1..100 */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin permiso Tenant:Configure o sin membership activa */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Nombre ya existente en la organizacion (PriorityDuplicateName; sin distinguir mayusculas ni espacios) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Limite de taxonomia superado (TaxonomyLimitExceeded: maximo 200 prioridades por organizacion, activas o no) */
            422: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
    updatePriority: {
        parameters: {
            query?: never;
            header?: never;
            path: {
                /** @description Identificador de la prioridad (id de otra organizacion => 404 sin filtrar existencias) */
                id: string;
            };
            cookie?: never;
        };
        requestBody: {
            content: {
                "application/json": components["schemas"]["UpdatePriorityRequest"];
            };
        };
        responses: {
            /** @description Prioridad actualizada (UpdatedAt fijado; los cambios de nombre re-validan la unicidad) */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["PriorityResponse"];
                };
            };
            /** @description Cuerpo sin campos aplicables o campos invalidos (ValidationFailed; sort-order siempre 1..100 si viene) */
            400: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Sin permiso Tenant:Configure o sin membership activa */
            403: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Prioridad inexistente o de otra organizacion (PriorityNotFound; identico en ambos casos, no filtra existencias) */
            404: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Nombre en conflicto con otra prioridad del tenant (PriorityDuplicateName) */
            409: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
            /** @description Content-Type no soportado */
            415: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/problem+json": components["schemas"]["ProblemDetails"];
                };
            };
        };
    };
}
