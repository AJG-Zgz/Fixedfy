# Registro de modelos y costes de agentes (Fixedfy)

- **Actualizado:** 2026-12-11 (migración de `minimax-m3.1-flash` y `hy4-flash` fuera de uso; `owasp-mobile-auditor` reasignado a `glm-5.3-flash#high`; **`owasp-web-auditor` reasignado de `qwen3.8-flash#xhigh` a `glm-5.3-flash#high` para recuperar el cruce de §4**, aplicando la mitigación que el propio documento preveía; previamente 2026-12-04: migración a modelos flash compatibles con UE y zero-retention)
- **Fuente de precios y variantes:** catálogo del proveedor `opencode-go` consultado en runtime.
- **Fuente de región y política de entrenamiento:** `opencode.ai/v2/docs/console/go` (§Privacy y
  §Enable restricted models), consultada el 2026-12-04.
- **Fuente de asignaciones:** campo `model:` del frontmatter de `.opencode/agents/*.md`.

> Los precios y las listas de región/retención los fija el proveedor y cambian. Antes de usar este
> fichero para presupuestar o para un compromiso de cumplimiento, **reconsultar catálogo y docs**: si
> discrepan, prevalece lo publicado y se corrige aquí.

## 1. Restricciones del workspace (por qué no vale cualquier modelo)

| Restricción | Estado | Consecuencia |
|---|---|---|
| Región | **Europe & United States** | `DeepSeek V4.1 Flash`, `DeepSeek V4 Pro` y `LongCat 2.5` exigen **Global** → fallan con *"This OpenCode Go model is hosted outside Europe and the United States"* |
| Entrenamiento | Bloqueo por defecto de endpoints que entrenan | **No** activar "Allow paid endpoints that train on request data". Descarta `Muse Spark 1.2/1.3 Contributor`, `Beam Contributor`, `Iceman Contributor Free` |
| Retención | Zero-day exigida | Descarta `Grok 4.7`, `GPT-6 Luna`, `GPT-5.6 Luna`, `Claude Haiku 5.5` (30 días) y `Gemini 4 Argon` (55 días) |

Acciones obligatorias:

1. **Settings › Privacy: guardar explícitamente** Europe & United States. Un workspace *sin ajustes
   de privacidad guardados* también permite Global para peticiones desde China, así que la zona
   europea no es un control mientras no se guarde.
2. **No** activar Global para recuperar DeepSeek. Su acuerdo ZDR **se renueva mensualmente y caduca
   el 2026-12-31**: la línea de auditoría de un producto con RGPD no puede depender de eso.
3. El error de región **no es un resultado de prueba**: ver §5.

## 2. Precio por modelo (USD / 1M de tokens)

| Modelo | Entrada | Salida | Caché lect. | Caché escr. | Variantes válidas | Límite mensual Go | Retención | Región |
|---|---:|---:|---:|---:|---|---:|---|---|
| `glm-5.3-flash` | 0.15 | 0.50 | 0.03 | — | `low` `high` `max` | $60 | 0 días | UE/US ✅ |
| **`glm-5.3`** | 1.40 | 4.40 | 0.26 | — | `low` `high` `max` | **$200** | 0 días | UE/US ✅ |
| `qwen3.8-flash` | 0.15 | 0.47 | 0.016 | 0.20 | `none` `low` `medium` `xhigh` | $30 | 0 días | UE/US ✅ |
| ~~`minimax-m3.1-flash`~~ | 0.15 | 0.60 | 0.015 | — | `low` `medium` `high` `xhigh` `max` | **$20** | 0 días | UE/US ✅ (retirado 2026-12-11: migrado a `qwen3.8-flash`) |
| `mimo-v2.6-flash` | 0.14 | 0.28 | 0.0028 | — | **ninguna** | $60 | 0 días | UE/US ✅ (retirado: sin calibrar) |
| ~~`hy4-flash`~~ | **0.07** | **0.281** | 0.003 | — | `none` `high` | **$100** | 0 días | UE/US ✅ (retirado 2026-12-11: su puesto pasó a `glm-5.3-flash#high`, nunca llegó a calibrarse) |
| `step-5` | 1.00 | 2.70 | 0.10 | — | **ninguna** | $15 | 0 días | UE/US ✅ |
| ~~`deepseek-v4-pro`~~ | 0.66 | 1.98 | 0.022 | — | `high` `max` | $15 | 0 días* | ❌ requiere Global |
| ~~`deepseek-v4.1-flash`~~ | 0.15 | 0.60 | 0.003 | — | `low` `high` `max` | $100 | 0 días* | ❌ requiere Global |

\* ZDR de DeepSeek renovado mensualmente; vigente solo hasta 2026-12-31.

**Trampa de variantes:** `mimo-v2.6-flash` y `step-5` no exponen variantes. Escribirles `#high`
produce un error de resolución de modelo, no un degradado silencioso.

**Trampa de límites Go:** el cupo mensual es compartido y se consume en función del *límite del
modelo*, no del gasto bruto. `$1` en un modelo de límite $15 gasta **4× más plan** que `$1` en uno
de $60. Por eso `claude-haiku-5.5` (más barato por token que `glm-5.3-flash`) resulta caro en
práctica: su límite es $15.

## 3. Agente → modelo → coste

| Agente | Rol | Modelo | Variante | `steps` | USD/paso¹ | USD máx. ejecución² | % plan |
|---|---|---|---|---:|---:|---:|---:|
| `development-orchestrator` | primary | `glm-5.3-flash` | `#high` | 40 | 0.0017 | 0.068 | 0.11 % |
| `owasp-security-coordinator` | subagent | `glm-5.3-flash` | `#high` | 40 | 0.0017 | 0.068 | 0.11 % |
| `technical-architect` | subagent | `glm-5.3-flash` | `#high` | 20 | 0.0017 | 0.034 | 0.06 % |
| `security-architect` | subagent | `glm-5.3-flash` | `#high` | 20 | 0.0017 | 0.034 | 0.06 % |
| `backend-implementer` | subagent | `glm-5.3-flash` | normal | 80 | 0.0012 | 0.094 | 0.16 % |
| `database-implementer` | subagent | `glm-5.3-flash` | normal | 80 | 0.0012 | 0.094 | 0.16 % |
| `web-implementer` | subagent | `qwen3.8-flash` | normal | 80 | 0.0009 | 0.070 | 0.23 % |
| `mobile-implementer` | subagent | `qwen3.8-flash` | normal | 80 | 0.0009 | 0.070 | 0.23 % |
| `owasp-backend-auditor` | subagent | **`glm-5.3`** | `#high` | 40 | 0.0150 | 0.600 | 0.30 % |
| ↳ 2ª pasada de tenant (override del mismo agente) | | `qwen3.8-flash` | `#xhigh` | 25 | 0.0014 | 0.034 | 0.11 % |
| `owasp-database-auditor` | subagent | `qwen3.8-flash` | `#xhigh` | 40 | 0.0014 | 0.055 | 0.18 % |
| `owasp-web-auditor` | subagent | `glm-5.3-flash` | `#high` | 35 | 0.0017 | 0.060 | 0.10 % |
| `owasp-mobile-auditor` | subagent | `glm-5.3-flash` | `#high` | 40 | 0.0017 | 0.068 | 0.11 % |
| | | | | | **Total pasada completa** | **≈ 1.35 USD · 1.92 % del plan Go** | |

Comparado con la configuración anterior (`step-5` + 4× `deepseek-v4-pro` + `deepseek-v4.1-flash`):

| | USD/pasada | % plan Go/pasada | Pasadas/mes | Ejecutable en UE |
|---|---:|---:|---:|---|
| Antes | 1.23 | 6.72 % | ~14 | ❌ fallaba el bloque completo |
| Ahora | **1.35** | **1.92 %** | **~52** | ✅ |

**Lectura honesta: en dólares sube un 9 %.** El objetivo nunca fue abaratar la auditoría, sino (a) que
**funcione** en Europa y (b) gastar **3× menos cupo** cambiando precio nominal por capacidad real y
redundancia. La métrica que limita un suscriptor de Go es el cupo compartido, no el USD.

¹ y ² **Estimación, no medición.** Supuestos por paso: 20 000 tokens cache-read + 1 500 de entrada
nueva + 700 de salida; salida ×2.5 en `#high`/`#xhigh`, ×4 en `#max`. "USD máx." agota los `steps`;
las ejecuciones reales terminan antes. El `#high`/`#max` **no cambia el precio unitario**, solo los
tokens de salida (el razonamiento se factura como salida).

Consumo de plan por modelo: `glm-5.3-flash` 0.87 % · `qwen3.8-flash` 0.77 % · `glm-5.3` 0.30 %.
(Desde 2026-12-11 `minimax-m3.1-flash` y `hy4-flash` quedan fuera de uso.)

**Cuello de botella a vigilar:** tras la migración y el cruce de Web, `qwen3.8-flash` concentra 4 de los
13 asientos con límite $30 (~0.77 %/pasada, ~129 pasadas/mes antes de agotarlo); el antiguo cuello
minimax ($20) desaparece. La mitigación documentada (mover `owasp-web-auditor` a `glm-5.3-flash#high`)
**ya está aplicada** en Web y móvil desde 2026-12-11; si Qwen volviera a saturarse, el siguiente
asiento candidato es `owasp-database-auditor` (no usar `#high` en Qwen: no es variante válida).

```
coste = (in_tok/1e6 · P_in) + (cache_read/1e6 · P_cr) + (cache_write/1e6 · P_cw) + (out_tok/1e6 · P_out)
```

## 4. Criterio de asignación

### Regla de los auditores: no optimizar por precio

El bloque de 4 auditores consume **0.69 %–0.80 % del plan mensual** (sin y con la 2ª pasada de tenant),
es decir ~125–144 pasadas completas al mes. **No hay restricción de cupo que justifique ahorrar en
auditoría.**
Un falso negativo en aislamiento de tenant cuesta órdenes de magnitud más que el 0.4 % de cupo
ahorrado, y su coste real (revisión humana, triage del coordinador, un informe que no defiende un
ASVS L2) no aparece en la factura de tokens.

**Prioridad al comprar capacidad: redundancia entre familias antes que tamaño de modelo.** Dos familias
independientes sobre el mismo control se equivocan por separado; un modelo más grande sigue teniendo
un único ángulo muerto. Por eso el `owasp-backend-auditor` corre doble pasada de tenant con `qwen3.8-flash`
(su coste marginal: 0.11 % del plan).

### GLM-5.3 (completo) es el modelo más potente con más cupo de Go

Contraintuitivo pero verificado: su límite mensual es **$200** (3.3× el de `glm-5.3-flash`, que es $60).
Su precio por token es ~9× mayor, pero en consumo real de plan cuesta 0.30 %/pasada frente a 0.15 % — y
**3× menos plan por dólar que `claude-haiku-5.5`**, que parece barato por token y tiene límite $15.
Cumple las tres restricciones: UE/US, 0 días de retención, fuera de la lista de modelos que requieren
Global. Es la mejor relación capacidad/cupo disponible en zona.

### Modelo del auditor ≠ modelo del implementador de esa pila

Si quien escribe y quien auditan comparten modelo, comparten ángulo muerto, y cuatro informes del mismo
modelo simulan un consenso que es un único punto de fallo. De ahí el cruce actual:

| Ámbito | Implementador | Auditor | Cumple cruce |
|---|---|---|---|
| Backend | `glm-5.3-flash` | **`glm-5.3#high`** + 2ª pasada `qwen3.8-flash#xhigh` | Familia GLM distinta (completo vs flash) y Qwen independiente |
| Base de datos | `glm-5.3-flash` | `qwen3.8-flash#xhigh` | ✅ |
| Web | `qwen3.8-flash` | **`glm-5.3-flash#high`** | ✅ (cruce recuperado 2026-12-11; comparte familia con los implementadores backend/database, no con el de su pila) |
| Móvil | `qwen3.8-flash` | `glm-5.3-flash#high` | ✅ (cruce recuperado 2026-12-11) |

**Aviso (2026-12-11, actualizado el mismo día):** al retirar `minimax-m3.1-flash` y `hy4-flash` en favor
de `qwen3.8-flash`, Web perdió la redundancia entre familias (`web-implementer` y `owasp-web-auditor`
compartían ángulo muerto). Se revirtió el mismo día moviendo `owasp-web-auditor` a
`glm-5.3-flash#high`: **el cruce queda recuperado**, pero el coste es que ese auditor comparte familia
con `backend-implementer`/`database-implementer`/`security-architect` (todos GLM-flash). El coordinador
debe tratar su coincidencia con `web-implementer` como observación independiente, y **no** como
independiente de los hallazgos de las pilas backend/database. Móvil ya había recuperado el cruce con la
misma asignación.

**Contrapartida honesta:** modelos heterogéneos hacen que las severidades de los informes sean menos
comparables; el coordinador consolida por evidencia y referencia de estándar (ASVS/MAS/CIS), no por
acuerdo numérico entre auditores.

### Estado de calibración

- **Probadas en este repo:** `glm-5.3-flash` (arquitectos, implementadores; desde 2026-12-11 también
  en rol auditor con `owasp-mobile-auditor` y `owasp-web-auditor`, **pendiente de revalidar en ese
  rol**), `qwen3.8-flash` (`web-implementer`, más el asiento asignado el 2026-12-11:
  `mobile-implementer`, **pendiente de revalidar en ese rol**; `owasp-database-auditor` ya actuó como
  especialista de BD en el ciclo 003 y produjo hallazgos propios verificables).
- **Sin calibrar:** `glm-5.3` completo (único puesto: `owasp-backend-auditor`). Plan: asignarle un
  cambio pequeño con hallazgos conocidos de antemano y medir tasa de detección antes de fiarte de un
  informe vacío. **Un cero de un modelo no calibrado no es un PASS.**
- Retirados del uso: `mimo-v2.6-flash` (sin calibrar), `minimax-m3.1-flash` (migrado a
  `qwen3.8-flash`) y `hy4-flash` (nunca calibrado; su puesto pasó a `glm-5.3-flash#high`), el 2026-12-11.
- El orden "GLM-5.3 > GLM-5.3-flash" en razonamiento de seguridad es **inferencia de tamaño de
  familia, no medición**: el catálogo no publica benchmarks por tarea.
- Alternativa de proveedor no chino para el backend: `claude-haiku-5.5` (no entrena, pero **retiene 30
  días** y límite $15). Solo si el riesgo de proveedor pesa más que el de retención.

## 5. Regla de error de proveedor (bloqueo de SDD)

Un agente que termina con error de proveedor/región **no produce verificación**. Conforme a
AGENTS.md §11 ("lo no verificable no se registra como PASS"):

1. No marcar la tarea como completa ni como fallida por el producto: marcarla **bloqueada por
   entorno**.
2. Registrar el mensaje exacto y qué pruebas **no se iniciaron**.
3. No dar por buena una auditoría OWASP que no llegó a ejecutarse: el hallazgo simplemente no existe.

Este error ya ocurrió en `identity-auth` con `backend-implementer` y los 4 auditores: las pruebas
dual-BD, regresión offline, format, license-check, i18n y smoke 7.3 **nunca se ejecutaron** siguen
pendientes.

## 6. Reglas de mantenimiento

1. Cambiar el modelo de un agente ⇒ actualizar su frontmatter **y** su fila aquí, en el mismo commit.
2. No fijar precios nuevos sin reconsultar el catálogo en runtime.
3. Antes de **añadir** un modelo: comprobar las tres cosas (región, retención/entrenamiento, variantes
   válidas). La lista de exclusión de §1 es la puerta de entrada.
4. Toda cifra estimada se marca como estimación con sus supuestos; nunca se presenta como coste
   realmente medido.
