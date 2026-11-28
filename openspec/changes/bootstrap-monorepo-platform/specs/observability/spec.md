# Spec Delta

## Purpose

Define lo que el sistema debe registrar y correlacionar de cada peticiÃ³n: logs estructurados JSON con identificadores tÃ©cnicos, sin informaciÃ³n personal ni secretos, como base del diagnÃ³stico y de la futura auditorÃ­a.

## ADDED Requirements

### Requirement: Logs estructurados con correlaciÃ³n
La API SHALL emitir logs en JSON (Serilog) enriquecidos con `traceId`, `tenantId` y `userId` cuando estÃ©n disponibles, y propagar el identificador de correlaciÃ³n request-response.

#### Scenario: PeticiÃ³n trazable de extremo a extremo
- **GIVEN** una peticiÃ³n procesada por la API
- **WHEN** se inspeccionan los logs generados
- **THEN** todas sus entradas comparten el mismo `traceId` e incluyen `tenantId` y `userId` si el contexto los provee

### Requirement: ProhibiciÃ³n de PII y secretos en logs
El sistema NO SHALL registrar direcciones de email, contenido de tickets, tokens, cabeceras de autorizaciÃ³n, cookies ni cuerpos HTTP en ningÃºn sink de log.

#### Scenario: PeticiÃ³n con datos sensibles
- **GIVEN** una peticiÃ³n cuyo payload contiene email, cuerpo de incidencia y un bearer token
- **WHEN** la request queda registrada en el sink de prueba
- **THEN** ninguna de esas cadenas aparece en las entradas de log del sink

#### Scenario: ExcepciÃ³n no controlada
- **GIVEN** un fallo interno durante una peticiÃ³n autenticada
- **WHEN** el middleware de excepciones registra el error
- **THEN** el log incluye traza tÃ©cnica y `traceId`, pero no PII ni el token usado
