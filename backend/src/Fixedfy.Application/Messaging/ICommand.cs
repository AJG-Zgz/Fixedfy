using MediatR;

namespace Fixedfy.Application.Messaging;

/// <summary>
/// Marcador de COMANDO CQRS (tarea 4.4, AGENTS §2 CQRS / plan §D1): un <see cref="IRequest{TResponse}"/>
/// que MUTA estado. No añade miembros a propósito: su valor es semántico (lectura vs. escritura) y
/// arquitectónico (los guards pueden ramificar por marcador sin paquetes extra). La mediación y el
/// pipeline (validación, futura auditoría/cuotas) viven sobre MediatR 12.x.
/// </summary>
/// <typeparam name="TResponse">Resultado del caso de uso.</typeparam>
public interface ICommand<out TResponse> : IRequest<TResponse>;

/// <summary>
/// Marcador de QUERY CQRS (tarea 4.4): lectura que no muta. Está sujeta al MISMO
/// <c>ValidationBehavior</c> que los comandos (delta/AGENTS §13: autorización y validación también
/// en Queries), y la nomenclatura deja claro en cada handler qué clase de operación es.
/// </summary>
/// <typeparam name="TResponse">Resultado de la lectura.</typeparam>
public interface IQuery<out TResponse> : IRequest<TResponse>;
