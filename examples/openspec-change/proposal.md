# Propuesta: autorización por permisos y aislamiento por empresa

## Problema

La aplicación debe garantizar que los usuarios solo ejecuten operaciones autorizadas y que los datos de una empresa no sean accesibles desde otra.

## Objetivos

- Formalizar roles/permisos y su aplicación en backend.
- Evitar acceso horizontal/vertical no autorizado.
- Reforzar aislamiento tenant en consultas y operaciones de escritura.
- Exponer al frontend únicamente la información necesaria para adaptar la interfaz, sin delegar la autorización al cliente.

## Fuera de alcance

- Sustituir el proveedor de identidad sin decisión arquitectónica específica.
- Rediseñar todos los módulos de negocio.
- Incorporar controles anti-tampering móvil no justificados por threat model.

## Componentes afectados

Por descubrir: backend, modelo persistente, web, móvil, cachés y procesos asíncronos.

## Seguridad

Prioridad máxima: BOLA/IDOR, escalada horizontal/vertical, tenant spoofing, fuga de datos y operaciones administrativas.
