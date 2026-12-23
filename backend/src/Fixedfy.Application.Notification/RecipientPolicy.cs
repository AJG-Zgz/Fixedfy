namespace Fixedfy.Application.Notification;

/// <summary>
/// Política de DESTINATARIOS (D2, spec 009 §5) como funciones PURAS e internal: los handlers
/// de eventos resuelven la lista de destinatarios aquí y los tests la asertan directamente
/// (testabilidad que pide el plan §2). Reglas D2 materializadas:
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Assigned</b>: el asignado, SIEMPRE que no sea el propio actor (excluido el actor
/// causal — self-assignment no se notifica ni in-app ni email). Guid.Empty/assignee vacío →
/// sin destinatarios (defensa; el evento nunca lo trae).</item>
/// <item><b>StateChanged (Resolved/Rejected)</b>: creador + asignado ACTUAL, excluido el actor;
/// deduplicados (creador == asignado → UNA notificación). Sin asignado → solo el creador.</item>
/// <item><b>Commented</b>: creador + asignado, excluido el AUTOR; deduplicados. (La marca
/// is-internal NO cambia el destinatario en v1: decisión literal de D2, documentada en el
/// handler.)</item>
/// <item><b>Created / AttachmentAdded</b>: SOLO el asignado si existe; sin asignado → lista
/// vacía (SKIP: no se crea nada ni se commitea). El actor (creador/uploader) queda excluido por
/// construcción cuando es él mismo el asignado (self-asignación).</item>
/// </list>
/// Guid.Empty se trata como "sin candidato" (los eventos de 006-008 jamás traen Guids vacíos:
/// defensa en profundidad).
/// </remarks>
internal static class RecipientPolicy
{
    /// <summary>D2 Assigned: el asignado, excluido el actor causal (US-1).</summary>
    public static IReadOnlyList<Guid> ForAssigned(Guid actorId, Guid assigneeId)
    {
        if (assigneeId == Guid.Empty || assigneeId == actorId)
        {
            return [];
        }

        return [assigneeId];
    }

    /// <summary>
    /// D2 StateChanged/Commented: candidatos {creador, asignado} deduplicados y excluido el
    /// actor causal (US-2).
    /// </summary>
    public static IReadOnlyList<Guid> ForParticipants(Guid actorId, Guid? creatorId, Guid? assigneeId)
    {
        var recipients = new List<Guid>(2);

        foreach (var candidate in new[] { creatorId, assigneeId })
        {
            if (candidate is not { } value || value == Guid.Empty
                || value == actorId || recipients.Contains(value))
            {
                continue;
            }

            recipients.Add(value);
        }

        return recipients;
    }

    /// <summary>D2 Created/AttachmentAdded: SOLO el asignado si existe y no es el actor (si no, SKIP).</summary>
    public static IReadOnlyList<Guid> ForAssigneeOnly(Guid actorId, Guid? assigneeId)
    {
        if (assigneeId is not { } value || value == Guid.Empty || value == actorId)
        {
            return [];
        }

        return [value];
    }
}
