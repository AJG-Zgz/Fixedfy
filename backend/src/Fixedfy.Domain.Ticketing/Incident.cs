using Fixedfy.Domain.Abstractions;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Ticketing.Events;
using Fixedfy.Domain.Ticketing.ValueObjects;

namespace Fixedfy.Domain.Ticketing;

/// <summary>
/// Raíz del agregado <c>Incident</c> (specs 006 §3 y 007 §3). En 006 nació con la creación
/// (siempre <see cref="IncidentStatus.Open"/>); 007 añade el ciclo de vida: transiciones
/// (máquina D5 vía <see cref="IncidentStatus.CanTransitionTo"/> + matriz de roles D2
/// codificada como flags que Application resuelve — Domain no conoce roles), asignación
/// (D7: sin desasignación ni reasignación en MVP), comentarios como entidad hija
/// <see cref="IncidentComment"/> (solo vía raíz; bloqueados en Closed, D8-007) y adjuntos
/// como entidad hija <see cref="Attachment"/> (solo vía raíz; bloqueados en Closed,
/// D2-008 — mismo código <c>Incident.InvalidTransition</c>: el historial queda congelado).
/// La unicidad de <see cref="Reference"/> por tenant la arbitran el contador atómico de
/// Infrastructure y el índice único <c>(OrganizationId, Reference)</c> de BD (D1): Domain
/// solo valida la forma y genera la siguiente desde el contador con
/// <see cref="Reference.Next"/>. La validez de <see cref="CategoryId"/>/<see cref="PriorityId"/>
/// (existentes, activas y del propio tenant) y del asignado (miembro Agent/Admin activo del
/// tenant) la valida Application contra los repos/puertos (regla 3 — errores sin oráculo);
/// aquí solo se comprueba la forma de los VOs de contenido.
/// </summary>
public sealed class Incident : AggregateRoot<IncidentId>
{
    public OrganizationId OrganizationId { get; private set; } = null!;

    public Reference Reference { get; private set; } = null!;

    public IncidentTitle Title { get; private set; } = null!;

    /// <summary>Descripción en Markdown libre (D2); se persiste tal cual, sin sanitizar.</summary>
    public IncidentDescription DescriptionMarkdown { get; private set; } = null!;

    /// <summary>Referencia a la categoría de la taxonomía 005 del propio tenant (validada en Application).</summary>
    public CategoryId CategoryId { get; private set; } = null!;

    /// <summary>Referencia a la prioridad de la taxonomía 005 del propio tenant (validada en Application).</summary>
    public PriorityId PriorityId { get; private set; } = null!;

    public IncidentStatus Status { get; private set; } = null!;

    /// <summary>
    /// Asignado (D7): Guid opaco; null = sin asignar. Que sea un miembro Agent/Admin activo
    /// del propio tenant lo valida Application con el puerto de membresías (igual que la
    /// validez de la taxonomía); Domain solo valida la forma y la exclusividad (sin
    /// desasignación ni reasignación en MVP). Self-assignment permitido (D7).
    /// </summary>
    public ActorId? AssignedTo { get; private set; }

    /// <summary>Momento de la asignación (clock); null mientras no haya asignado.</summary>
    public DateTimeOffset? AssignedAt { get; private set; }

    /// <summary>Actor creador (Guid opaco; D8: el email se resuelve por join en lectura).</summary>
    public ActorId CreatedBy { get; private set; } = null!;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? UpdatedAt { get; private set; }

    private readonly List<IncidentComment> _comments = [];

    private readonly List<Attachment> _attachments = [];

    /// <summary>
    /// Comentarios de la conversación (entidad hija, spec 007 §3). Solo lectura hacia fuera:
    /// el crecimiento es exclusivamente vía raíz (<see cref="AddComment"/>); Infrastructure
    /// configura el acceso por campo para EF Core.
    /// </summary>
    public IReadOnlyCollection<IncidentComment> Comments => _comments.AsReadOnly();

    /// <summary>
    /// Adjuntos de la incidencia (entidad hija, spec 008 §3). Solo lectura hacia fuera: el
    /// crecimiento es exclusivamente vía raíz (<see cref="AddAttachment"/>); Infrastructure
    /// hidrata por el campo privado con la misma mecánica de comentarios (integridad
    /// lógica, sin relación EF).
    /// </summary>
    public IReadOnlyCollection<Attachment> Attachments => _attachments.AsReadOnly();

    private Incident() { } // EF Core

    private Incident(IncidentId id, OrganizationId organizationId, Reference reference, IncidentTitle title,
        IncidentDescription descriptionMarkdown, CategoryId categoryId, PriorityId priorityId,
        ActorId createdBy, IDateTimeProvider clock)
        : base(id)
    {
        OrganizationId = organizationId;
        Reference = reference;
        Title = title;
        DescriptionMarkdown = descriptionMarkdown;
        CategoryId = categoryId;
        PriorityId = priorityId;
        Status = IncidentStatus.Open; // regla 1: todo incidente nace Open (D5)
        CreatedBy = createdBy;
        CreatedAt = clock.UtcNow;
    }

    /// <summary>
    /// Crea la incidencia en estado <see cref="IncidentStatus.Open"/> y emite
    /// <see cref="IncidentCreated"/>. Solo invariantes de forma: la unicidad de referencia
    /// (contador atómico + índice único) y la validez de la taxonomía son de
    /// Application/Infrastructure (reglas 2 y 3). <paramref name="reference"/> llega ya
    /// generada por <see cref="Reference.Next"/> (Application puede pasar su
    /// <see cref="Reference.Value"/>); se revalida la forma como invariante del agregado.
    /// </summary>
    public static Result<Incident> Create(
        OrganizationId organizationId,
        string reference,
        string title,
        string descriptionMarkdown,
        CategoryId categoryId,
        PriorityId priorityId,
        ActorId actorId,
        IDateTimeProvider clock)
    {
        var referenceResult = Reference.Create(reference);
        if (referenceResult.IsFailure)
            return Result.Failure<Incident>(new Error("Incident.InvalidReference", referenceResult.Error.Description));

        var titleResult = IncidentTitle.Create(title);
        if (titleResult.IsFailure)
            return Result.Failure<Incident>(new Error("Incident.InvalidTitle", titleResult.Error.Description));

        var descriptionResult = IncidentDescription.Create(descriptionMarkdown);
        if (descriptionResult.IsFailure)
            return Result.Failure<Incident>(new Error("Incident.InvalidDescription", descriptionResult.Error.Description));

        var incident = new Incident(
            IncidentId.Create(),
            organizationId,
            referenceResult.Value,
            titleResult.Value,
            descriptionResult.Value,
            categoryId,
            priorityId,
            actorId,
            clock);

        incident.AddDomainEvent(new IncidentCreated(
            incident.Id,
            organizationId,
            incident.Reference,
            incident.Title,
            categoryId,
            priorityId,
            actorId,
            clock.UtcNow));

        return Result.Success(incident);
    }

    /// <summary>
    /// Transición de estado (spec 007, US-1; D5 + D2). Valida primero la máquina de estados
    /// (matriz D5 vía <see cref="IncidentStatus.CanTransitionTo"/>, incluido el carácter
    /// terminal de <see cref="IncidentStatus.Closed"/>) y después el perfil de permisos que
    /// Application resuelve (D2): Domain NO conoce roles (la pertenencia de rol no es
    /// conocimiento de Ticketing), recibe el perfil ya evaluado como dos flags —
    /// <paramref name="canConfirmClose"/> (permite <c>Resolved→Closed</c>) y
    /// <paramref name="canReopen"/> (permite <c>Resolved→Open</c>). Semántica:
    /// <list type="bullet">
    /// <item>Perfil completo (Agent/Admin: ambos flags <c>true</c>) ⇒ rige solo la matriz D5 (todas las aristas válidas).</item>
    /// <item>Cualquier otro perfil (Reporter) ⇒ las únicas aristas posibles son las dos declaradas a D2, cada una condicionada a su flag.</item>
    /// </list>
    /// Con la codificación por petición de Application (T2), un Reporter sobre una arista de
    /// operador (<c>Open→InProgress</c>) llega con flags no completos ⇒ falla aquí con el
    /// MISMO código <c>Incident.InvalidTransition</c> que la máquina: sin oráculo de rol, no
    /// se distingue fallo de máquina de fallo de perfil. También falla (mismo código) con
    /// target null/desconocido y con auto-transiciones; no muta nada ni emite evento en
    /// fallo. Emite exactamente un <see cref="IncidentStateChanged"/> (From/To/actor/clock).
    /// La asignación no forma parte de la transición (ver <see cref="Assign"/>: la
    /// asignación no cambia el estado y es posible sobre Open/InProgress).
    /// </summary>
    public Result TransitionTo(
        IncidentStatus? target,
        bool canConfirmClose,
        bool canReopen,
        ActorId actorId,
        IDateTimeProvider clock)
    {
        const string invalidTransitionDescription = "The requested transition is not allowed for the current status";

        // Fail-closed: target null o arista no declarada en la máquina D5 (incluye Closed→*
        // y auto-transiciones).
        if (target is null || !Status.CanTransitionTo(target))
            return Result.Failure(new Error("Incident.InvalidTransition", invalidTransitionDescription));

        var fullProfile = canConfirmClose && canReopen; // D2: Agent/Admin reciben ambos true

        var profileAllowed = fullProfile
            || (Status == IncidentStatus.Resolved && target == IncidentStatus.Closed && canConfirmClose)
            || (Status == IncidentStatus.Resolved && target == IncidentStatus.Open && canReopen);

        if (!profileAllowed)
            return Result.Failure(new Error("Incident.InvalidTransition", invalidTransitionDescription));

        var from = Status;
        Status = target;
        UpdatedAt = clock.UtcNow;

        AddDomainEvent(new IncidentStateChanged(Id, OrganizationId, from, target, actorId, clock.UtcNow));

        return Result.Success();
    }

    /// <summary>
    /// Asignación manual o round-robin (spec 007, US-2; D7). Domain solo valida la forma:
    /// el Guid del asignado no puede ser vacío (fail-closed) y la incidencia no puede estar
    /// ya asignada (<c>Incident.AlreadyAssigned</c> — sin desasignación ni reasignación en
    /// MVP). La validez del asignado como miembro Agent/Admin activo del tenant y el pool
    /// del round-robin (<c>InvalidAssignee</c> de membresía / <c>EmptyAgentPool</c>) los
    /// resuelve Application con sus puertos (T2), igual que la validez de la taxonomía en
    /// 006; el mismo código <c>Incident.InvalidAssignee</c> sirve para el vacío aquí. La
    /// asignación NO cambia el estado y la spec no declara restricción de estado de origen
    /// (se permite sobre Open/InProgress y en cualquier otro estado sin asignar: los errores
    /// declarados del endpoint son solo 409 <c>AlreadyAssigned</c>/422 de pool/membership).
    /// Emite exactamente un <see cref="IncidentAssigned"/>.
    /// </summary>
    public Result Assign(ActorId assigneeId, ActorId actorId, IDateTimeProvider clock)
    {
        if (assigneeId.Value == Guid.Empty)
            return Result.Failure(new Error("Incident.InvalidAssignee", "Assignee is required"));

        if (AssignedTo is not null)
            return Result.Failure(new Error("Incident.AlreadyAssigned", "The incident already has an assignee"));

        AssignedTo = assigneeId;
        AssignedAt = clock.UtcNow;
        UpdatedAt = clock.UtcNow;

        AddDomainEvent(new IncidentAssigned(Id, OrganizationId, actorId, assigneeId, clock.UtcNow));

        return Result.Success();
    }

    /// <summary>
    /// Añade un comentario a la conversación (spec 007, US-3), público o interno. La entidad
    /// hija se crea SOLO vía la raíz (AGENTS §2) y la colección se expone de solo lectura.
    /// Reglas: bloqueado en <see cref="IncidentStatus.Closed"/> (D8 — mismo código
    /// <c>Incident.InvalidTransition</c> que la máquina: el historial queda congelado); la
    /// forma del cuerpo la valida el VO <see cref="CommentBody"/> y se PROPAGA su propio
    /// error (<c>CommentBody.Empty</c>/<c>CommentBody.TooLong</c> — FluentValidation de
    /// Application replica los límites para el 400); que el autor pueda marcar interno (D9)
    /// lo autoriza Application con el permiso <c>Incident:CommentInternal</c> — Domain no
    /// conoce roles. Emite exactamente un <see cref="IncidentCommented"/> SIN el cuerpo (sin
    /// PII: el diff de auditoría tampoco lo incluye — solo longitud/hash-resumen, §10).
    /// </summary>
    public Result<IncidentComment> AddComment(ActorId authorId, string body, bool isInternal, IDateTimeProvider clock)
    {
        if (Status == IncidentStatus.Closed)
            return Result.Failure<IncidentComment>(new Error("Incident.InvalidTransition", "Comments are not allowed on a closed incident"));

        var bodyResult = CommentBody.Create(body);
        if (bodyResult.IsFailure)
            return Result.Failure<IncidentComment>(bodyResult.Error);

        var comment = new IncidentComment(authorId, bodyResult.Value, isInternal, clock);
        _comments.Add(comment);
        UpdatedAt = clock.UtcNow;

        AddDomainEvent(new IncidentCommented(Id, OrganizationId, comment.Id, authorId, isInternal, clock.UtcNow));

        return Result.Success(comment);
    }

    /// <summary>
    /// Añade un adjunto a la incidencia (spec 008, US-1; D2/D3/D4/D9). La entidad hija se
    /// crea SOLO vía la raíz (AGENTS §2) y la colección se expone de solo lectura.
    /// Reglas: bloqueado en <see cref="IncidentStatus.Closed"/> (D2-008 — MISMO código
    /// <c>Incident.InvalidTransition</c> que la máquina y los comentarios de 007: el
    /// historial queda congelado); la FORMA la validan los VOs y se PROPAGA su propio error
    /// (<c>StorageKey.*</c>/<c>AttachmentFileName.*</c>/<c>StoredContentType.*</c>); el
    /// tamaño se valida aquí como invariante del agregado (&gt; 0 →
    /// <c>Attachment.InvalidSize</c>; ≤ <see cref="Attachment.MaxSizeBytes"/>, 10 MB exactos
    /// permitidos → <c>Attachment.TooLarge</c>, el MISMO código que el 413 de D3 en API —
    /// Application además lo capta antes con el stream real; aquí es la barrera de forma).
    /// La validación de contenido real (allowlist + magic bytes), la cuota (D6) y la
    /// persistencia por <c>IFileStorage</c> son de Application — Domain recibe la clave ya
    /// generada por el puerto y solo valida forma. Emite exactamente un
    /// <see cref="IncidentAttachmentAdded"/> SIN nombre ni content-type (D9, sin PII).
    /// </summary>
    public Result<Attachment> AddAttachment(string storageKey, string fileName, string contentType,
        long sizeBytes, ActorId uploadedBy, IDateTimeProvider clock)
    {
        if (Status == IncidentStatus.Closed)
            return Result.Failure<Attachment>(new Error("Incident.InvalidTransition", "Attachments are not allowed on a closed incident"));

        var storageKeyResult = StorageKey.Create(storageKey);
        if (storageKeyResult.IsFailure)
            return Result.Failure<Attachment>(storageKeyResult.Error);

        var fileNameResult = AttachmentFileName.Create(fileName);
        if (fileNameResult.IsFailure)
            return Result.Failure<Attachment>(fileNameResult.Error);

        var contentTypeResult = StoredContentType.Create(contentType);
        if (contentTypeResult.IsFailure)
            return Result.Failure<Attachment>(contentTypeResult.Error);

        if (sizeBytes <= 0)
            return Result.Failure<Attachment>(new Error("Attachment.InvalidSize", "Attachment size must be greater than zero"));

        if (sizeBytes > Attachment.MaxSizeBytes)
            return Result.Failure<Attachment>(new Error("Attachment.TooLarge", $"Attachment size cannot exceed {Attachment.MaxSizeBytes} bytes"));

        var attachment = new Attachment(
            storageKeyResult.Value,
            fileNameResult.Value,
            contentTypeResult.Value,
            sizeBytes,
            uploadedBy,
            clock);

        _attachments.Add(attachment);
        UpdatedAt = clock.UtcNow;

        AddDomainEvent(new IncidentAttachmentAdded(Id, OrganizationId, attachment.Id, sizeBytes, uploadedBy, clock.UtcNow));

        return Result.Success(attachment);
    }
}
