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
        /** Autentica email/password y devuelve un access token (cookie refresh httpOnly) */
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
            /** @description Codigo estable del contrato (p. ej. InvalidCredentials, EmailNotAvailable, SelfManagement, LastActiveAdmin, PasswordChangeRequired) */
            code: string;
            /** @description Segundos hasta poder reintentar (AccountLocked) */
            "retry-after-seconds"?: number;
            "trace-id"?: string;
            errors?: {
                [key: string]: string[];
            };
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
            /** @description Credenciales validas; el refresh token viaja SOLO en la cookie */
            200: {
                headers: {
                    [name: string]: unknown;
                };
                content: {
                    "application/json": components["schemas"]["AuthResponse"];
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
}
