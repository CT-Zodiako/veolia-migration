# Feature: live connected users in the superadmin Panel

Branch `seguridad`. The superadmin Panel (`/panel`, design/superadmin-panel/03) shows how many users are connected right now and who they are. "Connected" is activity-based: the open Veolia page sends a light heartbeat; the API keeps presence in memory.

## Specs
- **S1** — User request (verbatim): "nos falta algo aca importante para acabar, quieor que en el panel de superadmnistrador  tenga informacion decuantos usuarios estan conectados en vivo como lo podmeos hacer"
- **S2** — What to show (user decision): "Número + lista de quiénes (recomendado)" — card "Conectados ahora" with the number, and a list: user, system they are in, since when, last activity.
- **S3** — Window (user decision): "5 minutos (recomendado)" — a user stops counting as connected 5 minutes after the last heartbeat.
- **S4** — Idle users (user decision): "Sí, pero marcado \"inactivo\" (recomendado)" — open tab without use counts as connected but marked inactive; "activo" = used the page recently.
- **S5** — Storage (user decision): "En memoria de la API (recomendado)" — no new tables or Oracle load; requires a single API instance (already required by 2FA); after an API restart the list refills within about 1 minute.
- **S6** — Mockups first for UI (standing user preference).
- **S8** — Chosen direction (user, canvas handoff 2026-11-28): design/conectados/03-tarjeta-panel-lateral.html — "03 · Tarjeta ancha que se abre en panel lateral" (after first picking 02 in chat, the user handed off 03 from the canvas; 03 wins).
- **S7** — Shared contract (parent, binds T2–T4):
  - `POST api/v1/auth/presencia` body `{activo: boolean}` — any authenticated session (superadmins included; allowed by the exclusive filter); the body is read after authentication; `activo` = the user interacted with a visible page since the previous heartbeat. Response 204. Calls more frequent than one per 20 s per user are accepted but not re-processed. Sent every 60 s while a session is open (not on /login), immediately when the tab becomes visible again, and stopped on logout.
  - Logout removes the user from presence immediately.
  - Presence entry per user (sisuId; several tabs/devices merge into one): correo, nombre, sistema (current system name from the session), `desde` (first heartbeat of the current presence), `ultimaSenal`, `ultimaActividad` (last heartbeat with activo=true, or first heartbeat), esSuperAdmin. Entries with `ultimaSenal` older than 5 min are dropped.
  - Estado: `ACTIVO` when `ultimaActividad` is within the last 5 min, otherwise `INACTIVO`.
  - `GET api/v1/auth/panel/conectados` (active superadmins only) → `{ventanaMinutos: 5, generadoEn, total, activos, inactivos, porSistema: [{sistema, cantidad}], usuarios: [{sisuId, correo, nombre, sistema, desde, ultimaSenal, ultimaActividad, estado, esSuperAdmin}]}` ordered ACTIVO first, then by ultimaActividad desc. Timestamps ISO 8601 UTC.
  - Panel refreshes the card/list every 30 s while visible.

## Tasks
| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S1, S2, S4, S6 | Mockup directions for "Conectados ahora" inside the Panel | worker (gentle-design) | |
| T2 | S3, S5, S7 | API: in-memory presence store, POST presencia, GET panel/conectados, logout removal, tests | worker | |
| T3 | S7 | Frontend heartbeat service (visibility + interaction tracking), started after login, stopped on logout | worker | |
| T4 | S2, S4, S7 | Panel UI per chosen artboard + help article update | worker | |

## Log
- **L1** — User request (verbatim, 2026-11-28): "nos falta algo aca importante para acabar, quieor que en el panel de superadmnistrador  tenga informacion decuantos usuarios estan conectados en vivo como lo podmeos hacer"
- **L2** — Parent exploration: JWT lifetime 12 h (Shared/Auth/AuthJwt.cs:14); logout inserts into AUGE_DEADTOKEN and logs LOGOUT; many users close the browser without logging out → login-minus-logout would overcount; no heartbeat exists in the frontend.
- **L3** — User answers (2026-11-28): "Número + lista de quiénes (recomendado)"; "5 minutos (recomendado)"; "Sí, pero marcado \"inactivo\" (recomendado)"; "En memoria de la API (recomendado)". Parent fixed contract S7 so T1, T2 and T3 run in parallel.
- **L4** — T1 design directions in design/conectados/: 01-tarjeta-pestana-en-vivo.html (5th KPI card + "En vivo" tab with table), 02-columna-lateral.html (always-visible right column grouped Activos/Inactivos), 03-tarjeta-panel-lateral.html (wide card with per-system bars, opens a 480 px side panel); design.json feature → odd/tasks/conectados.md. Note: per-system activos/inactivos split is derived client-side from `usuarios`.
- **L5** — User picked "02 · Columna lateral siempre visible" in chat, then requested the canvas handoff of design/conectados/03-tarjeta-panel-lateral.html → S8 = 03. T4 launched against S7 + S8; handoff in_progress.
- **L6** — T3 (writer): PresenciaService (POST presencia on start, every 60 s, on visible after ≥20 s; activo from passive interaction listeners; outside the zone; one request in flight) bypasses interceptors via HttpBackend with x-access-token from AuthService.tokenSesion() (parent decision B: heartbeat errors never toast or log out; 401/403 stop until a new token); AuthService.sesionCerrada$ emits at logout start; started/stopped by LayoutComponent lifecycle. Writer: focused 86/86, ng build OK, npm test 1376 passed / 1 skipped (one earlier run had 6 unrelated 30 s timeouts under load, passed alone). Parent spot check below.
- **L7** — T2 (writer): in-memory PresenciaUsuarios (per SISU_ID, TimeProvider, 5-min window, 20 s throttle with activo upgrade, cap 10,000, shared lookup with 5 s timeout, re-lookup on system change, closed-token hashes kept 5 min so in-flight heartbeats cannot revive a logged-out user); POST api/v1/auth/presencia (204 always, body after auth, [PermitirSuperAdmin]); GET api/v1/auth/panel/conectados (superadmin, S7 shape, porSistema count desc then name, no-store); logout removes presence without changing its response. Writer: full backend 2843 passed / 5 skipped. Parent spot check below; independent verifier launched (Risk: item 2 — exclusive-filter allowlist + logout path).
- **L8** — Independent verifier of 2aded9c + ffa8e36: no blockers; S3, S5, S7 met (56/56 backend presence tests, 22/22 heartbeat spec, 15 own probes). Advisories: A1 null lookup or full cap → every heartbeat re-runs the lookup (no throttle); A2 a system switch within 20 s of a processed heartbeat is ignored until the next processed one; A3 connection open not bounded by the 5 s limit; A4 closed-token set stops recording at 10,000; A5 logout removes the user even if another device stays open (refills ≤60 s, matches S7). Probe sources saved by the parent to $TMPDIR/presencia-probes/verifier-report.md for a follow-up writer (A1, A2 + probes).
- **L9** — T4 (writer): app-panel-conectados standalone OnPush card (2 of 6 KPI columns, per-system bars derived from usuarios, 5 recent avatars, En vivo pulse with reduced-motion, "Actualizado hace N s") + non-modal 480 px side panel (accent-insensitive search, Todos/Activos/Inactivos counts, system p-select, groups, Vos, Esc returns focus), states loading/empty/stale/error, polling 30 s only while visible, errors without toast (EXPECTED_ERROR_STATUSES 0 + 400–599); period dimming limited to the 4 period cards; help article updated. RED observed only as a compile failure. Writer: focused 52 passed / 1 skipped, ng build OK, npm test 1390 passed / 1 skipped. Parent spot check below; browser check pending.
