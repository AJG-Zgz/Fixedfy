# observability Specification

## Purpose

Define lo que el sistema debe registrar y correlacionar de cada petición: logs estructurados JSON con identificadores técnicos, sin información personal ni secretos, como base del diagnóstico y de la futura auditoría.

## Requirements

### Requirement: Logs estructurados con correlación
La API SHALL emitir logs en JSON (Serilog) enriquecidos con `traceId`, `tenantId` y `userId` cuando estén disponibles, y propagar el identificador de correlación request-response.

#### Scenario: Petición trazable de extremo a extremo
- **GIVEN** una petición procesada por la API
- **WHEN** se inspeccionan los logs generados
- **THEN** todas sus entradas comparten el mismo `traceId` e incluyen `tenantId` y `userId` si el contexto los provee

### Requirement: Prohibición de PII y secretos en logs
El sistema NO SHALL registrar direcciones de email, contenido de tickets, tokens, cabeceras de autorización, cookies ni cuerpos HTTP en ningún sink de log.

#### Scenario: Petición con datos sensibles
- **GIVEN** una petición cuyo payload contiene email, cuerpo de incidencia y un bearer token
- **WHEN** la request queda registrada en el sink de prueba
- **THEN** ninguna de esas cadenas aparece en las entradas de log del sink

#### Scenario: Excepción no controlada
- **GIVEN** un fallo interno durante una petición autenticada
- **WHEN** el middleware de excepciones registra el error
- **THEN** el log incluye traza técnica y `traceId`, pero no PII ni el token usado
