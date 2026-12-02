# Feature: control-bitacora (Control tables as a day-grouped log)

Implements artboard design/control-tablas/02-bitacora-por-dia.html (chosen) in Logs de acceso, Auditoría and Superadministradores. Alternatives: 01-tabla-refinada.html, 03-densa-con-panel.html. Branch `seguridad`. Frontend only unless a screen lacks data the artboard shows (report, don't invent).

## Specs

- **S1** — Request (user, verbatim, 2026-12-01): "redisena todo lo que son tablas en Control que se vean mejorno tna planas"; then "Ver propuestas primero"; then handoff "Implement the design artboard design/control-tablas/02-bitacora-por-dia.html".
- **S2** — Visual spec: the artboard (tradeoff verbatim): "La que mejor cuenta qué pasó: eventos agrupados por día con encabezado fijo, un ícono por tipo de evento, frases (\"diana.rojas… cambió los menús de…\"), ráfagas de intentos fallidos agrupadas (\"3 veces en 41 s\") y la diferencia de auditoría visible sin abrir nada. Superadministradores pasa a una lista agrupada por perfil." Tokens from design/system.md; project conventions from .agents/skills/veolia-ui-style/SKILL.md; existing filters, KPI cards, pagination, export, actions and their rules stay as they are.
- **S3** — States per the artboard: loading, no results (keeps filters, "Limpiar filtros"), error ("Reintentar"), narrow screens, dark mode, accessible (icon + label, focus, reduced motion).

## Tasks

| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S2, S3 | Shared bitácora building blocks (day group with sticky header, event row with icon/sentence/meta, burst grouping helper) + Logs de acceso | worker | f505015 |
| T2 | S2, S3 | Auditoría as day-grouped sentences with visible antes → después, reusing T1 blocks | worker | cac3f93 |
| T3 | S2, S3 | Superadministradores as a list grouped by profile, actions and rules unchanged | worker | fc780a1 |

## Log

- **L1** — Request and choice as in S1. Design: design/control-tablas/ (3 artboards); chosen 02-bitacora-por-dia.html, others alternatives.
- **L2** — T1 (writer): shared blocks in frontend/src/app/components/shared/bitacora/ (<app-bitacora-dia> titulo/resumen/destacado; <li app-bitacora-evento> fecha/relativo/icono/etiqueta/tono/lado with slots [bitacora-frase]/[bitacora-meta]/[bitacora-detalle]; bitacora.util agruparPorDia, agruparRafagas with VENTANA_RAFAGA_MS = 5 min, textoRafaga, relativoHoy) and Logs de acceso as 'Bitácora de accesos' (day groups, sentences, bursts with 'Ver los N intentos', chips, loading/empty/error states, server paging kept). RED 9 failed → GREEN 43/43. Data gaps: list API returns only idSistema (shows 'Sistema N'); relative time uses browser clock; user agent hidden by earlier decision.
- **L3** — T3 (writer): Superadministradores as two groups ('Superadministradores · N · siempre debe quedar al menos uno activo', 'Otros usuarios · N') with avatar initials, 'Tú' badge, estado chip, doble factor line; all actions/rules unchanged; filters in toolbar; loading/empty/error states; paginator (10/page). RED 17 failed → GREEN 48/48; full frontend 1548 passed / 1 skipped.
- **L4** — T2 (writer): Auditoría as 'Bitácora de cambios' (sentences from AuditoriaTipos, icon per family, security tint, visible diff kept/+added/−removed), shared bitacora-pantalla.css, system names via allSistemas cache in both screens (null on successful LOGIN/LOGOUT → 'en Control'). RED 15 failed → GREEN 66; full frontend 1561 passed / 1 skipped. Gap: menu/APS/role-item ids shown as ids in audit diffs.
- **L5** — Help texts (seguridad.docs.ts) updated to the new screens and pinned; full frontend 1562 passed / 1 skipped. Handoff of 02-bitacora-por-dia.html marked implemented.
- **L6** — Released (2026-12-01): PR #5 (seguridad → main) merged as 4b129e1; workflow run 46801843231 succeeded (Build versioned package + Deploy production IIS with local smoke checks). Pre-release: backend 3129 passed / 5 skipped, frontend 1587 passed / 1 skipped, production build OK. User confirmed F8 already applied on the production DB. Post-deploy browser checks pending with the user (login per flag, Control mode, role prevails, client IP in Logs de acceso).
