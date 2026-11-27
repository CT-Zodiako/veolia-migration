# Feature: superadmin-panel (tablero de uso para superusuarios)

Dashboard page for superadmins on branch `seguridad`: KPI cards and a yearly day-by-day usage heatmap, built from the access log (`AUGE_LOGACCESO`, VEOLIA_SEG via synonyms) and the audit table (`AUGE_AUDITORIA`). Mockup first, then implementation.
No DDL/DML against any Oracle database; read-only queries over existing tables.

## Specs

- **S1** — Location (user choice, verbatim): "Página nueva \"Panel\" en Superadministrador" — a new entry in the Superadministrador sidebar section, landing page of that section, superadmin-only (server guard `ISuperAdminAuthorization`, frontend `SuperAdminGuard`).
- **S2** — Cards (user choices, verbatim): "Ingresos hoy / últimos 7 días", "Intentos fallidos", "Usuarios activos únicos", "Cambios auditados". Option descriptions shown to the user: logins exitosos con variación contra el período anterior; fallidos del período y motivo principal; cuántas personas distintas entraron en el período; cantidad de cambios en auditoría del período.
- **S3** — Heatmap (user choice, verbatim): "Año por días (estilo calendario)" — grid of 53 weeks × 7 days, color by number of daily logins. User request: "una grafica de cuadrícula estilo mapa de calor por días como la que está en alma en uso del sistema" (reference "alma" not available to the agent; original design, no copy).
- **S4** — Process (user choice, verbatim): "Mockup primero" — 2-3 visual directions on the gentle-design canvas, the user picks one, then implementation with the Veolia design system (tokens, dark mode).

- **S5** — Chosen artboard (user handoff, 2026-11-26): design/superadmin-panel/03-tablero-referencia.html — "03 · Tablero con pestañas (sigue la referencia v2 \"Control de accesos\")": consulta con fechas, horas y rangos rápidos Hoy / 7 días / 30 días / Este mes (sin Horario laboral), sección Actividad reciente siempre visible (accesos + cambios auditados), pestañas Uso por día / Sistemas / Usuarios / Lista de accesos / Cambios auditados, chips y paginador. Visual spec only; implement with the project stack and design/system.md tokens.

## Tasks

| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S1-S4 | Design system sync (design/system.md outdated) + 2-3 artboards in design/superadmin-panel/ | worker | |
| T2 | S1-S3, S5 | API: superadmin-only panel endpoints (period summary with previous-period comparison, calendar daily counts, hourly counts for a day, systems table, users ranking, failure reasons, recent activity mixing log + audit) reusing the existing logsAcceso/auditoria list endpoints; tests | worker | |
| T3 | S1-S3, S5 | Frontend: Panel page per artboard 03 (consulta, 4 cards, Actividad reciente, tabs, chips, pager, empty/error states, dark mode), route + Superadministrador sidebar entry, tests | worker | |

## Log

- **L1** — User request (verbatim, 2026-11-26): "podpmsm ahcer par la parte super usuairos esto tarjeticas estilo dash board y una grafica de cuadrícula estilo mapa de calor por días como la que está en alma en uso del sistema". Answers: S1-S4 above.
- **L2** — User reference (verbatim): "SI PUEDES TOAMR DE REFENRECIAS COSAS ADE AQUI TAMBIEN /Users/zodiako/Downloads/control-de-accesos.html" (title "Control de accesos", KPI cards + "Mapa de calor"); copied to the session TMPDIR and passed to the T1 design writer as untrusted reference data.
- **L3** — T1 (writer): design/system.md and design/system.html re-synced (11 --shell-* tokens added, --color-bg-book-page removed); design/superadmin-panel/ with 01-compacto.html, 02-mapa-protagonista.html, 03-tablero-referencia.html (03 follows the user reference "Control de accesos": 8/4 grid, logins per hour, últimos accesos fallidos, usuarios más activos, motivos). Notes for T2/T3: heatmap = 53 full weeks starting on the Monday 52 weeks before the current week; dark-mode heatmap scale still to define; links use --color-brand-medium for AA contrast. Waiting for the user pick.
- **L4** — User request (verbatim): "haz el diseno ahroa baos en este modifica los que hicste ahroa '/Users/zodiako/Downloads/control-de-accesos (1).html'" — revise the artboards based on this second reference (copied to the session TMPDIR as control-de-accesos-v2.html).
- **L5** — T1 revision on reference v2 (writer): 01/02/03 updated (filters Sistema/Tipo de usuario, quick ranges incl. "Este mes" and "Horario laboral", Sistemas table, lists with chips and pager, empty/error states, demo state switch); 03 follows v2 with tabs Uso por día / Sistemas / Usuarios / Lista de accesos / Cambios auditados. Not imitated (no data): en línea ahora, session durations, Área (replaced by Tipo de usuario). Consultar button dropped (filters apply on change, veolia-ui-style). Notes for T2: 12-month retention → heatmap starts at retention date; Sistema/Tipo filters apply to the heatmap; audit counts ignore Sistema/Tipo; 03 widens T2 (per-system/per-hour counts, paged event list, audit page) and overlaps Logs de Acceso/Auditoría. Scratch removed by parent.
- **L6** — Design comments on 03 (verbatim): ilf69vu4 "quitaeste botón" (Horario laboral) → removed; 9xlqgzjc "agrega uno de ACTIVIDAD RECSIENTE UNA PARTE SECCION" → always-visible "Actividad reciente" card between the 4 cards and the tabs (8 newest events mixing accesses and audit changes, Todo/Accesos/Cambios toggle, follows filters; audit rows ignore Sistema/Tipo with a note; empty state). design.json 03 height 1660. jsdom smoke 0 errors in 8 runs.
- **L7** — User handoff (2026-11-26): implement design/superadmin-panel/03-tablero-referencia.html (S5). Canvas handoff status in_progress. T1 design files committed as their own work unit before T2.
