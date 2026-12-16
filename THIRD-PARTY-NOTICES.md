# Terceros — NOTICES de Fixedfy

Lista maestra de dependencias del producto y sus licencias SPDX (AGENTS.md §9).
Se actualiza en cada PR que añada dependencias; CI license-check es la puerta real.

## Backend .NET (previstas en spec 001 §9; versiones exactas al congelar lockfiles)

| Paquete | Licencia |
|---|---|
| Microsoft.EntityFrameworkCore (+ Providers SqlServer, Npgsql, Design) | MIT |
| MediatR | Apache-2.0 |
| FluentValidation (+ DependencyInjectionExtensions) | Apache-2.0 |
| Serilog (+ AspNetCore, Sinks.Console) | Apache-2.0 |
| Swashbuckle.AspNetCore | MIT |
| xUnit | Apache-2.0 |
| FluentAssertions (fijar 7.x; v8+ requiere aprobación OSS) | Apache-2.0 |
| Testcontainers (+ .Postgres, .MsSql) | MIT |
| Konscious.Security.Cryptography.Argon2 | MIT |
| System.IdentityModel.Tokens.Jwt (+ Microsoft.IdentityModel.*) | MIT |
| Microsoft.AspNetCore.Authentication.JwtBearer | MIT |

## Web / Móvil (previstas)

| Paquete | Licencia |
|---|---|
| React, Vite, TypeScript, React Router, React Query, Zustand, i18next, zod, react-hook-form | MIT |
| openapi-typescript, openapi-fetch | MIT |
| Vitest, @testing-library/react | MIT |
| Expo SDK, expo-router, expo-localization | MIT |
| qrcode (1.5.4, frontend-web — renderizado cliente del QR de enrolamiento TOTP, spec 004; npm `qrcode` © soldair y contribuidores) | MIT |

## Herramientas (fuera del license-check de producto — decisión P6)

| Herramienta | Nota |
|---|---|
| Docker Desktop | Licencia comercial para uso corporativo grande; aceptada como tooling local. Alternativa OSS: Podman (Apache-2.0). |
| Ollama | MIT (tooling local de desarrollo) |
| Git for Windows | GPL-2.0 (tooling) |

> Los paquetes NuGet/npm instalados de forma transitiva los verifica CI (dotnet-project-licenses, 
pm license-checker); este fichero cubre attribution donde la licencia lo exija.

## Excepciones nominales de transitivas (auditoría 10.2 — 30-nov-2026; registro: `scripts/licenses-exceptions.json`)

AGENTS §9 admite solo licencias OSI. Estas familias **permissivas sin copyleft** aparecen como transitivas
inevitables del runtime Expo/react-native y quedaron aprobadas nominalmente (paquete+licencia concretos;
cualquier licencia nueva no listada sigue rompiendo el gate CI), con su obligación de atribución satisfecha aquí:

| Paquete | Licencia | Atribución / tratamiento |
|---|---|---|
| caniuse-lite | CC-BY-4.0 | Contiene datos de "caniuse-lite" © Alexis Deveria y contribuidores (https://github.com/browserslist/caniuse-lite), bajo CC-BY-4.0. |
| glob, graceful-fs, jackspeak, lru-cache, minimatch, minipass, package-json-from-dist, path-scurry, sax | BlueOak-1.0.0 | Condición única: retener el aviso LICENSE de cada paquete en redistribución (se conserva vía el propio paquete npm). |
| big-integer, stream-buffers | Unlicense | Dedicación a dominio público declarada por sus autores. |
