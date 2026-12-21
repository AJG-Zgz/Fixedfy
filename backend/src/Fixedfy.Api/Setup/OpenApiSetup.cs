using System.Globalization;
using System.Text.Json;
using Fixedfy.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Fixedfy.Api.Setup;

/// <summary>
/// Contrato OpenAPI (Swashbuckle 6.x). Solo se expone en Development: en producción la UI y el
/// documento no se mapean y devuelven 404 (spec 001 §4, capability <c>api-foundation</c>).
/// </summary>
public static class OpenApiSetup
{
    /// <summary>Ruta del documento v1, usada también por el api-client generado (web/móvil).</summary>
    public const string DocumentPath = "/swagger/" + ApiVersions.V1 + "/swagger.json";

    /// <summary>Identificador del esquema de seguridad Bearer (JWT) en el documento.</summary>
    public const string BearerSchemeName = "Bearer";

    /// <summary>
    /// Registra el explorador de endpoints y el documento <c>v1</c>.
    /// </summary>
    /// <remarks>
    /// El documento declara <c>info.version = "v1"</c>. La convención de prefijo <c>/api/v1</c>
    /// queda documentada en la descripción y en <see cref="ApiVersions.V1RoutePrefix"/>: en spec
    /// 001 (decisión P1) todavía no existen endpoints de negocio que versionar, así que no se
    /// inventan rutas.
    /// </remarks>
    public static IServiceCollection AddFixedfyOpenApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(Configure);

        // H-01 (spec 005, informe de T5): el documento OpenAPI debe declarar los nombres de
        // propiedad EXACTOS que el runtime serializa (convención kebab de <see cref="JsonSetup"/>).
        // Swashbuckle 6.6.2 resuelve su propio ISerializerDataContractResolver prefiriendo
        // Mvc.JsonOptions, que esta API minimal NO configura: con ese defecto el documento quedaba
        // en camelCase (<c>is-active</c> → <c>isActive</c>) mientras el JSON servido es kebab-case,
        // así que el api-client generado contra /swagger/v1/swagger.json era incompatible con el
        // runtime y los ejemplos de taxonomía no anclaban. Se sustituye (AddSingleton, la última
        // gana) por un resolver que usa las opciones del runtime real (IOptions de Http.Json,
        // registradas por AddFixedfyJson): documento y JSON servido derivan del MISMO objeto.
        services.AddSingleton<ISerializerDataContractResolver>(serviceProvider =>
            new JsonSerializerDataContractResolver(
                serviceProvider.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions));
        return services;
    }

    /// <summary>Documento y UI de Swagger. Llamar solo en Development.</summary>
    public static WebApplication UseFixedfyOpenApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseSwagger();
        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint(DocumentPath, $"Fixedfy API {ApiVersions.V1}");
            options.DocumentTitle = "Fixedfy API";
        });

        return app;
    }

    private static void Configure(SwaggerGenOptions options)
    {
        options.SwaggerDoc(ApiVersions.V1, new OpenApiInfo
        {
            Title = "Fixedfy API",
            Version = ApiVersions.V1,
            Description =
                "API de Fixedfy. Convenciones: versionado por URL /" + ApiVersions.V1RoutePrefix +
                ", JSON kebab-case y errores RFC 7807 (application/problem+json). " +
                "Los endpoints operativos (GET /, /health/live, /health/ready) son anónimos. " +
                "Los endpoints protegidos usan Bearer JWT; login y refresh son anónimos.",
        });

        // Esquema Bearer para el api-client generado (web/móvil). El requisito se añade por
        // operación EXCEPTO a las marcadas AllowAnonymous (login/refresh y GET /), de modo que la
        // documentación no exija token donde el contrato no lo pide (tarea 3.2).
        options.AddSecurityDefinition(BearerSchemeName, new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Name = "Authorization",
            Description = "Access token RS256 obtenido en POST /api/v1/auth/login o /refresh.",
        });

        options.OperationFilter<BearerSecurityOperationFilter>();
        options.SchemaFilter<TwoFactorSingleUseSchemaFilter>();
        // Spec 005 (§5): ejemplos de los cuerpos y respuestas de la taxonomía. Con el resolver de
        // arriba el documento declara EXACTAMENTE las claves kebab del runtime, así que el filtro
        // ancla solo en esa forma (sin cabalgata Pascal/camel).
        options.SchemaFilter<TaxonomyExamplesSchemaFilter>();
        // Spec 006 (§5): ejemplos de los cuerpos y respuestas de incidencias, MISMO patrón y
        // ancla kebab que el filtro de taxonomía. Spec 008: incluye los contratos de adjuntos
        // (UploadAttachmentResponse/AttachmentItemResponse — sin storageKey, D4 + Enmienda 1).
        options.SchemaFilter<IncidentExamplesSchemaFilter>();
        // Spec 005 (H-01) + spec 006 T8 (H-05b): cabecera Location de los 201 con recurso creado
        // y 401 de las mutaciones autenticadas, que .Produces de minimal APIs no puede declarar.
        // Cobertura: taxonomía, incidents y POST/PATCH de /users (003). El provisioning de
        // organizaciones queda fuera: anónimo (401 no aplica) y 201 sin Location (H10).
        options.OperationFilter<TaxonomyResponsesOperationFilter>();
    }

    /// <summary>
    /// Spec 005 (T4, §5): documenta en el documento OpenAPI la forma de los cuerpos de la
    /// taxonomía: <c>sort-order</c> válido 1..100, <c>description</c> opcional ("" limpia), PATCH
    /// parcial con <c>null</c> = campo no presente y listas completas (activas incluidas).
    /// Ejemplos con los defaults semilla de D5 como referencia de datos (son datos del tenant,
    /// no etiquetas de UI). Ancla SOLO en las claves kebab: desde la resolución de
    /// <see cref="ISerializerDataContractResolver"/> en <see cref="AddFixedfyOpenApi"/> el
    /// documento declara exactamente la forma que serializa el runtime (la forma Pascal del
    /// miembro C# ya no existe en el documento).
    /// </summary>
    private sealed class TaxonomyExamplesSchemaFilter : ISchemaFilter
    {
        public void Apply(OpenApiSchema schema, SchemaFilterContext context)
        {
            ArgumentNullException.ThrowIfNull(schema);
            ArgumentNullException.ThrowIfNull(context);

            switch (context.Type.Name)
            {
                case nameof(CreateCategoryRequest):
                    Annotate(schema, "Name", "Nombre visible de la categoría (1..100; trim; único por organización, sin distinguir mayúsculas)", "Hardware");
                    Annotate(schema, "Description", "Descripción opcional (≤500; cadena vacía significa sin descripción)", "Averías físicas de equipos");
                    break;
                case nameof(UpdateCategoryRequest):
                    Annotate(schema, "Name", "Nuevo nombre (recalcula la unicidad: 409 si choca); omitido = sin cambio", "Hardware");
                    Annotate(schema, "Description", "Descripción a fijar (≤500); \"\" limpia; omitida = sin cambio", "Averías físicas de equipos");
                    Annotate(schema, "IsActive", "Desactivar (false) o reactivar (true); omitido = sin cambio; nunca se borra", "true");
                    break;
                case nameof(CreatePriorityRequest):
                    Annotate(schema, "Name", "Nombre visible de la prioridad (1..100; único por organización, sin distinguir mayúsculas)", "Media");
                    Annotate(schema, "SortOrder", "Orden de presentación 1..100 (empates se rompen por nombre)", "2");
                    break;
                case nameof(UpdatePriorityRequest):
                    Annotate(schema, "Name", "Nuevo nombre (recalcula la unicidad: 409 si choca); omitido = sin cambio", "Media");
                    Annotate(schema, "SortOrder", "Nuevo orden 1..100; omitido = sin cambio", "2");
                    Annotate(schema, "IsActive", "Desactivar (false) o reactivar (true); omitido = sin cambio; nunca se borra", "true");
                    break;
                case nameof(CategoryResponse):
                    Annotate(schema, "Id", "Identificador de la categoría", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "Name", "Nombre visible (dato del tenant, editable)", "Hardware");
                    Annotate(schema, "Description", "Descripción opcional del tenant", "Averías físicas de equipos");
                    Annotate(schema, "IsActive", "La lista incluye TAMBIÉN las inactivas (sin borrado físico)", "true");
                    Annotate(schema, "CreatedAt", "Alta en la organización (UTC)", "2026-12-16T10:00:00Z");
                    break;
                case nameof(PriorityResponse):
                    Annotate(schema, "Id", "Identificador de la prioridad", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "Name", "Nombre visible (dato del tenant, editable)", "Media");
                    Annotate(schema, "SortOrder", "Orden de presentación 1..100", "2");
                    Annotate(schema, "IsActive", "La lista incluye TAMBIÉN las inactivas (sin borrado físico)", "true");
                    Annotate(schema, "CreatedAt", "Alta en la organización (UTC)", "2026-12-16T10:00:00Z");
                    break;
            }
        }

        private static void Annotate(OpenApiSchema schema, string propertyName, string description, string example)
        {
            // El documento declara las claves kebab de la convención JSON global (ver
            // AddFixedfyOpenApi): el ancla es EXACTAMENTE esa forma, sin cubrir PascalCase.
            if (schema.Properties.TryGetValue(JsonSetup.Naming.ConvertName(propertyName), out var property))
            {
                property.Description = description;
                property.Example = new OpenApiString(example);
            }
        }
    }

    /// <summary>
    /// Spec 006 (T4, §5): documenta en el documento OpenAPI la forma de los cuerpos y respuestas
    /// de INCIDENCIAS con el MISMO patrón y ancla kebab del filtro de taxonomía: cuerpo de
    /// creación (category-id/priority-id Guids del tenant), respuesta de detalle (description
    /// Markdown CRUDA — el render seguro texto-plano es de presentación, D2 — y created-by-email
    /// resuelto por join, D8), item de lista SIN description (US-2) y envoltorio de paginación
    /// (el total viaja SOLO en la cabecera X-Total-Count, no en el cuerpo). Ejemplos con datos de
    /// referencia del tenant (son datos, no etiquetas de UI).
    /// </summary>
    private sealed class IncidentExamplesSchemaFilter : ISchemaFilter
    {
        public void Apply(OpenApiSchema schema, SchemaFilterContext context)
        {
            ArgumentNullException.ThrowIfNull(schema);
            ArgumentNullException.ThrowIfNull(context);

            switch (context.Type.Name)
            {
                case nameof(CreateIncidentRequest):
                    Annotate(schema, "Title", "Título de la incidencia (1..150; trim)", "Impresora atascada en recepción");
                    Annotate(schema, "Description", "Descripción en Markdown libre (1..10.000); se muestra como texto plano seguro", "El equipo no imprime desde ayer; **probado** con otro cable.");
                    Annotate(schema, "CategoryId", "Categoría ACTIVA del propio tenant (005); inexistente/ajena/inactiva → 422 InvalidCategory", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "PriorityId", "Prioridad ACTIVA del propio tenant (005); inexistente/ajena/inactiva → 422 InvalidPriority", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    break;
                case nameof(IncidentResponse):
                    Annotate(schema, "Id", "Identificador de la incidencia", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "Reference", "Referencia humana única por organización (D1)", "INC-000001");
                    Annotate(schema, "Title", "Título (1..150)", "Impresora atascada en recepción");
                    Annotate(schema, "Description", "Descripción en Markdown CRUDA (detalle solamente; el render seguro texto-plano es de presentación)", "El equipo no imprime desde ayer.");
                    Annotate(schema, "Status", "Estado del ciclo de vida (006 solo 'Open'; transiciones en 007)", "Open");
                    Annotate(schema, "CategoryId", "Identificador de la categoría", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "CategoryName", "Nombre VIVO de la categoría (join en lectura; renombrar actualiza)", "Hardware");
                    Annotate(schema, "PriorityId", "Identificador de la prioridad", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "PriorityName", "Nombre VIVO de la prioridad (join en lectura)", "Media");
                    Annotate(schema, "CreatedBy", "Id del creador (dato interno del tenant, D8)", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "CreatedByEmail", "Email del creador (join; cadena vacía si el id no se resuelve dentro del tenant)", "reporter@fixedfy.test");
                    Annotate(schema, "CreatedAt", "Alta (UTC)", "2026-12-16T10:00:00Z");
                    Annotate(schema, "UpdatedAt", "Última modificación (UTC); null hasta la primera mutación (007)", null);
                    break;
                case nameof(IncidentListItemResponse):
                    Annotate(schema, "Id", "Identificador de la incidencia", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "Reference", "Referencia humana única por organización (D1)", "INC-000001");
                    Annotate(schema, "Title", "Título (1..150)", "Impresora atascada en recepción");
                    Annotate(schema, "Status", "Estado del ciclo de vida (006 solo 'Open'; transiciones en 007)", "Open");
                    Annotate(schema, "CategoryId", "Identificador de la categoría", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "CategoryName", "Nombre VIVO de la categoría (join en lectura)", "Hardware");
                    Annotate(schema, "PriorityId", "Identificador de la prioridad", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "PriorityName", "Nombre VIVO de la prioridad (join en lectura)", "Media");
                    Annotate(schema, "CreatedBy", "Id del creador (dato interno del tenant, D8)", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "CreatedByEmail", "Email del creador (join; cadena vacía si el id no se resuelve dentro del tenant)", "reporter@fixedfy.test");
                    Annotate(schema, "CreatedAt", "Alta (UTC); la lista va en orden DESC por este campo", "2026-12-16T10:00:00Z");
                    break;
                case nameof(IncidentListResponse):
                    Annotate(schema, "Items", "Página de incidencias SIN description (el Markdown solo en el detalle, US-2)", null);
                    Annotate(schema, "Page", "Página solicitada (≥1; defecto 1)", "1");
                    Annotate(schema, "PageSize", "Tamaño de página 1..100 (defecto 20); el total va SOLO en la cabecera X-Total-Count", "20");
                    break;
                // Spec 007 (T4a, §5): cuerpos y respuestas del ciclo de vida, MISMO patrón y ancla
                // kebab. transition (to kebab exacto), assign (XOR assignee-id/auto), comments
                // (1..5.000 tras recortar; is-internal exige Incident:CommentInternal, D9) y las
                // respuestas de estado (200 mutada) y detalle (200 con comments/timeline).
                case nameof(TransitionIncidentRequest):
                    Annotate(schema, "To", "Estado destino kebab-case EXACTO: open | in-progress | resolved | closed (máquina D5; Closed es terminal)", "in-progress");
                    break;
                case nameof(AssignIncidentRequest):
                    Annotate(schema, "AssigneeId", "Id de un Agent o TenantAdmin ACTIVO del propio tenant (self-assignment permitido); XOR con auto → 400", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "Auto", "true = round-robin entre Agents activos del tenant (D3); XOR con assignee-id → 400", "true");
                    break;
                case nameof(AddIncidentCommentRequest):
                    Annotate(schema, "Body", "Comentario en texto (1..5.000 tras recortar; Markdown almacenado, texto plano seguro)", "Revisado el equipo: cambiado el cable y funciona.");
                    Annotate(schema, "IsInternal", "true = comentario interno (solo Agent/Admin con Incident:CommentInternal; Reporter → 403, D9); ausente = público", "true");
                    break;
                case nameof(IncidentStateResponse):
                    Annotate(schema, "Id", "Identificador de la incidencia", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "Reference", "Referencia humana única por organización (D1)", "INC-000001");
                    Annotate(schema, "Status", "Estado YA aplicado (máquina D5: Open/InProgress/Resolved/Closed)", "InProgress");
                    Annotate(schema, "AssignedTo", "Id del asignado (null si la incidencia sigue sin asignar)", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "AssignedAt", "Momento de la asignación (UTC); null sin asignar", "2026-12-16T10:05:00Z");
                    Annotate(schema, "UpdatedAt", "Última modificación (UTC); la mutación lo actualiza", "2026-12-16T10:05:00Z");
                    break;
                case nameof(IncidentDetailResponse):
                    Annotate(schema, "AssignedTo", "Id del asignado (null sin asignar)", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "AssignedToEmail", "Email del asignado (join en lectura; null sin asignar, cadena vacía si el id no se resuelve dentro del tenant)", "agent@fixedfy.test");
                    Annotate(schema, "AssignedAt", "Momento de la asignación (UTC); null sin asignar", "2026-12-16T10:05:00Z");
                    Annotate(schema, "Comments", "Conversación del incidente; los comentarios INTERNOS solo aparecen para callers con Incident:CommentInternal (D9 en lectura, sin oráculo)", null);
                    Annotate(schema, "Timeline", "Proyección read-only del AuditLog (≤50 entradas DESC, D4)", null);
                    break;
                case nameof(IncidentCommentItemResponse):
                    Annotate(schema, "Id", "Identificador del comentario", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "AuthorEmail", "Email del autor (join en lectura; cadena vacía si el id no se resuelve dentro del tenant)", "reporter@fixedfy.test");
                    Annotate(schema, "Body", "Comentario en texto (Markdown almacenado; el render seguro texto-plano es de presentación)", "Revisado el equipo: cambiado el cable y funciona.");
                    Annotate(schema, "IsInternal", "true = interno (visible solo para Agent/Admin, D9)", "true");
                    Annotate(schema, "CreatedAt", "Momento del comentario (UTC)", "2026-12-16T10:06:00Z");
                    break;
                case nameof(IncidentTimelineEntryResponse):
                    Annotate(schema, "At", "Momento del evento (UTC)", "2026-12-16T10:05:00Z");
                    Annotate(schema, "Action", "Acción de auditoría proyectada (IncidentCreated/IncidentStateChanged/IncidentAssigned/IncidentCommented)", "IncidentStateChanged");
                    Annotate(schema, "ActorEmail", "Email del actor (join tenant-scoped, US-4)", "agent@fixedfy.test");
                    Annotate(schema, "Summary", "Resumen estructurado SIN PII más allá del actor-email y SIN el cuerpo de los comentarios (D4/plan §8)", "Estado: de Open a InProgress");
                    break;
                case nameof(IncidentCommentResponse):
                    Annotate(schema, "Id", "Identificador del comentario creado (va en la cabecera Location)", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "IncidentId", "Identificador de la incidencia comentada", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "AuthorId", "Id del autor (dato interno del tenant, D8; el email lo expone el DETALLE por join)", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "Body", "Comentario tal cual se almacenó (recortado)", "Revisado el equipo: cambiado el cable y funciona.");
                    Annotate(schema, "IsInternal", "true = interno (visible solo para Agent/Admin, D9)", "true");
                    Annotate(schema, "CreatedAt", "Momento del comentario (UTC)", "2026-12-16T10:06:00Z");
                    break;
                // Spec 008 (T4, §5 + Enmienda 1): cuerpos y respuestas de ADJUNTOS, mismo ancla
                // kebab. SIN clave de storage en NINGÚN campo (D4): la descarga va por
                // /incidents/{id}/attachments/{attachmentId} y el cliente solo conoce el id.
                case nameof(UploadAttachmentResponse):
                    Annotate(schema, "Id", "Identificador del adjunto (attachmentId): va en la cabecera Location y en la ruta de descarga", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "IncidentId", "Identificador de la incidencia receptora", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "FileName", "Nombre del fichero SANEADO (D8: separadores/control/traversal eliminados y persistido tal cual)", "informe-junio.pdf");
                    Annotate(schema, "ContentType", "Content-type CANÓNICO de la allowlist D3 (el que confirman las magic bytes, no el declarado por el cliente)", "application/pdf");
                    Annotate(schema, "SizeBytes", "Tamaño real en bytes (> 0 y ≤ 10 MB, D3)", "2048");
                    Annotate(schema, "UploadedBy", "Id del uploader (dato interno del tenant, D8)", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "UploadedByEmail", "Email del uploader (join; cadena vacía si el id no se resuelve dentro del tenant)", "reporter@fixedfy.test");
                    Annotate(schema, "CreatedAt", "Momento de la subida (UTC)", "2026-12-16T10:07:00Z");
                    break;
                case nameof(AttachmentItemResponse):
                    Annotate(schema, "Id", "Identificador del adjunto (attachmentId): con la propia incidencia resuelve la descarga", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "FileName", "Nombre del fichero SANEADO (D8: separadores/control/traversal eliminados y persistido tal cual)", "informe-junio.pdf");
                    Annotate(schema, "ContentType", "Content-type CANÓNICO de la allowlist D3 (el que confirman las magic bytes)", "application/pdf");
                    Annotate(schema, "SizeBytes", "Tamaño real en bytes (> 0 y ≤ 10 MB, D3)", "2048");
                    Annotate(schema, "UploadedBy", "Id del uploader (dato interno del tenant, D8)", "0f3b1c2a-9d4e-4f5a-8b7c-1a2b3c4d5e6f");
                    Annotate(schema, "UploadedByEmail", "Email del uploader (join; cadena vacía si el id no se resuelve dentro del tenant)", "reporter@fixedfy.test");
                    Annotate(schema, "CreatedAt", "Momento de la subida (UTC); el listado va en orden DESC por este campo", "2026-12-16T10:07:00Z");
                    break;
            }
        }

        private static void Annotate(OpenApiSchema schema, string propertyName, string description, string? example)
        {
            // El documento declara las claves kebab de la convención JSON global (ver
            // AddFixedfyOpenApi): el ancla es EXACTAMENTE esa forma, sin cubrir PascalCase.
            if (schema.Properties.TryGetValue(JsonSetup.Naming.ConvertName(propertyName), out var property))
            {
                property.Description = description;
                if (example is not null)
                {
                    property.Example = new OpenApiString(example);
                }
            }
        }
    }

    /// <summary>
    /// Spec 005 (hallazgo H-01 de T5) + spec 006 (T8, deuda H-05b de 005) + spec 007 (T4a) +
    /// spec 008 (T4): declara en el documento los elementos del contrato que <c>.Produces</c> de
    /// minimal APIs no puede expresar: la cabecera <c>Location</c> de los 201 con recurso creado
    /// (create incident, el comentario con ruta <c>/&#123;id&#125;/comments/&#123;commentId&#125;</c>
    /// y, desde 008, el adjunto con ruta <c>/&#123;id&#125;/attachments/&#123;attachmentId&#125;</c>),
    /// el 401 de las mutaciones autenticadas (sin Bearer válido el host responde 401 antes del
    /// 403), el requestBody multipart/form-data de la subida (UN part "file", D8) y el 200
    /// BINARIO con cabeceras D5 de la descarga.
    /// Cobertura: taxonomía (005), <c>POST /api/v1/incidents</c> (006), los 3 POST sub-recurso de
    /// <c>/incidents/&#123;id&#125;</c> (007: transition/assign → 401; comments → 201+Location+401),
    /// los 2 endpoints de adjuntos (008: POST → 201+Location+401+multipart; GET → 200 binario+D5)
    /// y <c>POST/PATCH</c> de /users (003).
    /// <c>POST /api/v1/organizations</c> queda FUERA por diseño: es anónimo (401 no aplica) y su 201
    /// NO lleva <c>Location</c> (H10 de 003: no existe GET <c>/organizations/&#123;id&#125;</c> en el MVP).
    /// Se ancla en ruta+verbo del <see cref="ApiDescription"/>, no en el operationId, para no
    /// acoplarse al naming de <c>WithName</c>.
    /// </summary>
    private sealed class TaxonomyResponsesOperationFilter : IOperationFilter
    {
        // ApiExplorer expone el template SIN normalizar: segmento vacío final ("api/v1/categories/")
        // y constraints visibles ("{id:guid}"). El documento los declara normalizados ("/api/v1/categories",
        // "{id}"): se aplica la MISMA normalización antes de comparar.
        private static readonly System.Text.RegularExpressions.Regex RouteConstraint =
            new(@"\{([a-zA-Z]+):[^{}]+\}", System.Text.RegularExpressions.RegexOptions.Compiled);

        public void Apply(OpenApiOperation operation, OperationFilterContext context)
        {
            ArgumentNullException.ThrowIfNull(operation);
            ArgumentNullException.ThrowIfNull(context);

            var path = RouteConstraint.Replace(
                "/" + (context.ApiDescription.RelativePath ?? string.Empty).TrimEnd('/'),
                "{$1}");
            var method = context.ApiDescription.HttpMethod;
            var responses = operation.Responses;

            if (method is "POST" && path is "/api/v1/categories" or "/api/v1/priorities" or "/api/v1/incidents" or "/api/v1/users")
            {
                AddLocationHeader(
                    responses[StatusCodes.Status201Created.ToString(CultureInfo.InvariantCulture)],
                    path + "/{id}");
                EnsureUnauthorized(responses);
            }
            else if (method is "POST" && path is "/api/v1/incidents/{id}/comments")
            {
                // Spec 007 (US-3): 201 con Location …/comments/{commentId} (el comentario es el
                // recurso creado) + 401 de mutación autenticada.
                AddLocationHeader(
                    responses[StatusCodes.Status201Created.ToString(CultureInfo.InvariantCulture)],
                    path + "/{commentId}");
                EnsureUnauthorized(responses);
            }
            else if (method is "POST" && path is "/api/v1/incidents/{id}/attachments")
            {
                // Spec 008 (T4, US-1 + Enmienda 1): 201 con Location …/attachments/{attachmentId}
                // (el adjunto es el recurso creado; el cliente SOLO conoce el attachmentId) +
                // 401 de mutación autenticada + requestBody multipart/form-data (UN part "file",
                // D8) que ApiExplorer no puede declarar para un handler sin cuerpo tipado.
                AddLocationHeader(
                    responses[StatusCodes.Status201Created.ToString(CultureInfo.InvariantCulture)],
                    path + "/{attachmentId}");
                EnsureUnauthorized(responses);
                AddMultipartRequestBody(operation);
            }
            else if (method is "GET" && path is "/api/v1/incidents/{id}/attachments/{attachmentId}")
            {
                // Spec 008 (T4, US-2/D5): 200 BINARIO con las cabeceras seguras de la descarga
                // (nosniff + CSP sandbox + Content-Disposition construida a mano) que .Produces
                // no puede declarar.
                AddBinaryDownloadResponse(responses);
            }
            else if (method is "POST" && path is "/api/v1/incidents/{id}/transition" or "/api/v1/incidents/{id}/assign")
            {
                // Spec 007 (US-1/US-2): 200 sin recurso creado (sin Location); solo 401 declarativo.
                EnsureUnauthorized(responses);
            }
            else if (method is "PATCH" && path is "/api/v1/categories/{id}" or "/api/v1/priorities/{id}" or "/api/v1/users/{id}")
            {
                EnsureUnauthorized(responses);
            }
        }

        private static void AddMultipartRequestBody(OpenApiOperation operation)
        {
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Description = "multipart/form-data con EXACTAMENTE un part 'file' (D8): el filename del part se SANEa en Application (D8) y el MIME declarado debe pertenecer a la allowlist D3 (magic bytes fail-closed).",
                Content =
                {
                    ["multipart/form-data"] = new OpenApiMediaType
                    {
                        Schema = new OpenApiSchema
                        {
                            Type = "object",
                            Required = { "file" },
                            Properties =
                            {
                                ["file"] = new OpenApiSchema
                                {
                                    Type = "string",
                                    Format = "binary",
                                    Description = "El fichero (pdf, png, jpeg, gif, webp, txt, csv, zip, docx, xlsx; ≤ 10 MB, D3).",
                                },
                            },
                        },
                    },
                },
            };
        }

        private static void AddBinaryDownloadResponse(IDictionary<string, OpenApiResponse> responses)
        {
            var responseKey = StatusCodes.Status200OK.ToString(CultureInfo.InvariantCulture);
            if (!responses.TryGetValue(responseKey, out var ok) || ok is null)
            {
                ok = new OpenApiResponse();
                responses[responseKey] = ok;
            }

            if (ok.Content is null)
            {
                ok.Content = new Dictionary<string, OpenApiMediaType>();
            }

            if (ok.Content.Count == 0)
            {
                ok.Content["application/octet-stream"] = new OpenApiMediaType
                {
                    Schema = new OpenApiSchema { Type = "string", Format = "binary" },
                };
            }

            ok.Description = "Contenido del adjunto con el Content-type CANÓNICO de la allowlist D3 y las cabeceras seguras de la descarga (D5).";

            if (ok.Headers is null)
            {
                ok.Headers = new Dictionary<string, OpenApiHeader>();
            }

            ok.Headers["X-Content-Type-Options"] = new OpenApiHeader
            {
                Description = "Fijo 'nosniff': el navegador jamás adivina el tipo por sniffing (D5).",
                Schema = new OpenApiSchema { Type = "string" },
            };
            ok.Headers["Content-Security-Policy"] = new OpenApiHeader
            {
                Description = "Fijo 'sandbox': el contenido servido no puede ejecutar scripts del sitio (D5).",
                Schema = new OpenApiSchema { Type = "string" },
            };
            ok.Headers["Content-Disposition"] = new OpenApiHeader
            {
                Description = "'inline' SOLO para imágenes seguras (png/jpeg/gif/webp); 'attachment' para el resto. El filename SIEMPRE es el SANEADO de la subida (D8), escapado (\" y \\) y con filename*=UTF-8'' RFC 5987.",
                Schema = new OpenApiSchema { Type = "string" },
            };
        }

        private static void AddLocationHeader(OpenApiResponse created, string locationPath)
        {
            created.Headers["Location"] = new OpenApiHeader
            {
                Description = "URL del recurso creado: " + locationPath,
                Schema = new OpenApiSchema { Type = "string", Format = "uri-reference" },
            };
        }

        private static void EnsureUnauthorized(IDictionary<string, OpenApiResponse> responses)
        {
            if (responses.ContainsKey(StatusCodes.Status401Unauthorized.ToString(CultureInfo.InvariantCulture)))
            {
                return;
            }

            responses["401"] = new OpenApiResponse
            {
                Description = "Sin access token Bearer válido (o caducado): problem+json.",
                Content =
                {
                    ["application/problem+json"] = new OpenApiMediaType
                    {
                        Schema = new OpenApiSchema
                        {
                            Reference = new OpenApiReference { Type = ReferenceType.Schema, Id = "ProblemDetails" },
                        },
                    },
                },
            };
        }
    }

    /// <summary>
    /// Spec 004 (US-1/US-2, §5): documenta en el documento OpenAPI los valores de UN SOLO USO/MOSTRAR.
    /// El <c>secret</c> Base32 y la URI <c>otpauth</c> (que lo contiene) se muestran una única vez al
    /// enrolar y jamás vuelven al servidor (H-14); el <c>two-factor-token</c> es un challenge opaco de
    /// un solo propósito con TTL (la sesión real la emite <c>POST /auth/2fa/verify</c>). Las claves de
    /// recuperación (<c>recovery-codes</c>) también se muestran una sola vez: solo persisten hashes.
    /// </summary>
    private sealed class TwoFactorSingleUseSchemaFilter : ISchemaFilter
    {
        public void Apply(OpenApiSchema schema, SchemaFilterContext context)
        {
            ArgumentNullException.ThrowIfNull(schema);
            ArgumentNullException.ThrowIfNull(context);

            var typeName = context.Type.Name;
            if (typeName != nameof(TwoFactorSetupResponse)
                && typeName != nameof(TwoFactorChallengeResponse)
                && typeName != nameof(RecoveryCodesResponse))
            {
                return;
            }

            // Swashbuckle genera las claves de propiedad con la política de naming de MVC (Pascal
            // aquí: la convención kebab vive en las opciones de HTTP); se cubren ambas formas.
            Annotate(schema, ["Secret", "secret"],
                "Secreto Base32 de 160 bits. Se muestra UNA VEZ: nunca vuelve al servidor ni se vuelve a mostrar.",
                "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP");
            Annotate(schema, ["OtpauthUri", "otpauth-uri"],
                "URI otpauth://totp para generar el QR. Contiene el secreto: de un solo uso/mostrar.",
                "otpauth://totp/Fixedfy:admin%40fixedfy.test?secret=JBSWY3DP...&issuer=Fixedfy&algorithm=SHA1&digits=6&period=30");
            Annotate(schema, ["TwoFactorToken", "two-factor-token"],
                "Challenge opaco de UN solo propósito (invalida un login nuevo) y vida limitada (expires-in). Se muestra una sola vez; jamás se registra en logs.",
                "bXktb3BhcXVlLWNoYWxsZW5nZS10b2tlbg");
            Annotate(schema, ["RecoveryCodes", "recovery-codes"],
                "Códigos de recuperación en claro: se muestran UNA VEZ y un solo uso; en el servidor solo persisten hashes.",
                "AB3DE-9KLM2, FG6HI-4NOP7, ...");
        }

        private static void Annotate(OpenApiSchema schema, string[] propertyNames, string description, string example)
        {
            foreach (var propertyName in propertyNames)
            {
                var property = schema.Properties
                    .FirstOrDefault(pair => string.Equals(pair.Key, propertyName, StringComparison.OrdinalIgnoreCase))
                    .Value;
                if (property is null)
                {
                    continue;
                }

                property.Description = description;
                property.Example = new OpenApiString(example);
            }
        }
    }

    /// <summary>
    /// Marca con el requisito Bearer SOLO las operaciones que declaran autorización. En minimal APIs
    /// <c>.RequireAuthorization()</c> deja un <see cref="IAuthorizeData"/> en los metadatos y
    /// <c>.AllowAnonymous()</c> un <see cref="IAllowAnonymous"/>: ambos se consultan aquí, sin
    /// replicar una lista de rutas (health, metadatos y login/refresh quedan fuera del requisito).
    /// </summary>
    private sealed class BearerSecurityOperationFilter : IOperationFilter
    {
        public void Apply(OpenApiOperation operation, OperationFilterContext context)
        {
            ArgumentNullException.ThrowIfNull(operation);
            ArgumentNullException.ThrowIfNull(context);

            var metadata = context.ApiDescription.ActionDescriptor.EndpointMetadata;
            if (metadata.OfType<IAllowAnonymous>().Any() || !metadata.OfType<IAuthorizeData>().Any())
            {
                return;
            }

            operation.Security =
            [
                new OpenApiSecurityRequirement
                {
                    [new OpenApiSecurityScheme
                    {
                        Reference = new OpenApiReference
                        {
                            Type = ReferenceType.SecurityScheme,
                            Id = BearerSchemeName,
                        },
                    }] = Array.Empty<string>(),
                },
            ];
        }
    }
}
