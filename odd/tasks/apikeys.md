# Feature: API keys for APItarifasOCI managed by superadmins

Branch `seguridad`. The superadmin section of Veolia gets a screen to issue, list and revoke the API keys that clients use to call `~/DEV/APItarifasOCI` (`X-Api-Key`). Both systems share one Oracle table that holds only the SHA-256 of each key; APItarifasOCI reads it with a short cache.

## Specs
- **S1** — User request (verbatim): "en el superusuario hay algo que quiero implemtnar hya un proyecot que es este ~/DEV/APItarifasOCI el cual debe generarce un api key para poder hacer consultas a esa api quiero que enestesistema sea el cual en superusuario una opcion para poder generar esa apikey y entregarla al qeu va a utilizar"
- **S2** — Integration (user decision): "Tabla compartida en Oracle (recomendado)" — Veolia stores only the SHA-256 of each key in a shared table; APItarifasOCI is modified to read it (cache ~1 min), so issuing and revoking need no restart and no file edits.
- **S3** — Expiry (user decision): "Vencimiento opcional (recomendado)" — when issuing, the superadmin chooses: no expiry, 90 days, 1 year or a date. A key can always be revoked.
- **S4** — Same database (user decision): "Sí, la misma base" — APItarifasOCI gets read permission on the shared table.
- **S5** — Existing APItarifasOCI behaviour stays: header `X-Api-Key`, key format `ato_` + 32 random bytes base64url, SHA-256 compared in constant time, the key shown once and never stored, keys configured in `ApiKeys:Clientes` keep working.
- **S6** — Mockups first for UI (standing user preference).
- **S7** — Chosen direction (user decision): "02 · Tarjetas por cliente" — design/apikeys/02-tarjetas-por-cliente.html.
- **S8** — Last use (user decision): "Sí, guardar la fecha de último uso (recomendado)" — APItarifasOCI updates one date column, at most once every few minutes per key; besides SELECT it gets UPDATE on that column only.
- **S9** — Shared contract (parent, binds T2–T5):
  - Table `VEOLIA_SEG.AUGE_APIKEY`: `APIK_ID` NUMBER PK (sequence `VEOLIA_SEG.SAUGE_APIKEY`), `APIK_CLIENTE` VARCHAR2(100) NOT NULL, `APIK_DESCRIPCION` VARCHAR2(400), `APIK_PREFIJO` VARCHAR2(16) NOT NULL (first 12 characters of the key, e.g. `ato_AbC1d2E3`), `APIK_HASH` CHAR(64) NOT NULL UNIQUE (uppercase hex SHA-256 of the UTF-8 key), `APIK_FECHACREACION` TIMESTAMP DEFAULT SYSTIMESTAMP NOT NULL, `APIK_CREADOPOR` NUMBER (SISU_ID), `APIK_VENCE` TIMESTAMP NULL (null = no expiry), `APIK_REVOCADA` NUMBER(1) DEFAULT 0 NOT NULL CHECK IN (0,1), `APIK_FECHAREVOCACION` TIMESTAMP, `APIK_REVOCADAPOR` NUMBER, `APIK_MOTIVOREVOCACION` VARCHAR2(400), `APIK_ULTIMOUSO` TIMESTAMP NULL. Grants: SELECT and UPDATE(APIK_ULTIMOUSO) to the APItarifasOCI Oracle user (placeholder `<USUARIO_APITARIFAS>` until the user names it); Veolia access follows the existing VEOLIA_SEG pattern (synonym + least privilege).
  - A key is valid when `APIK_REVOCADA = 0 AND (APIK_VENCE IS NULL OR APIK_VENCE > SYSTIMESTAMP)`.
  - Veolia API (superadmin only): `GET api/v1/auth/apikeys` → `[{id, cliente, descripcion, prefijo, fechaCreacion, creadoPor, vence, revocada, fechaRevocacion, revocadaPor, motivoRevocacion, ultimoUso, estado: "ACTIVA"|"VENCIDA"|"REVOCADA"}]` (creadoPor/revocadaPor as e-mail); `POST api/v1/auth/apikeys` `{cliente, descripcion?, vence?}` (vence: ISO date or null, must be in the future) → `{id, llave, prefijo, cliente, vence}` — `llave` is returned only here, never stored or logged; `POST api/v1/auth/apikeys/{id}/revocar` `{motivo?}`. Audit rows APIKEY_EMITIR / APIKEY_REVOCAR (never the key or hash).
  - Key format unchanged: `ato_` + base64url (no padding) of 32 random bytes.

## Tasks
| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S1, S3, S6 | Mockup directions for the superadmin "Llaves de API" screen (list, issue with expiry, show-once delivery, revoke) | worker (gentle-design) | |
| T2 | S2, S4 | DB script: shared key table in VEOLIA_SEG (hash, prefix, client, expiry, revoked, audit columns) + read grant for the APItarifasOCI user; DBeaver plain statements | worker | |
| T3 | S1–S3, S5 | Veolia API: superadmin-only endpoints issue/list/revoke, key shown once, audit rows | worker | |
| T4 | S1, S3, S6 | Veolia frontend screen per the chosen artboard + superadmin menu entry + help article | worker | |
| T5 | S2, S5 | APItarifasOCI: DB-backed key store (cache, expiry, revoked) alongside configured keys | worker (repo APItarifasOCI) | |

## Log
- **L1** — User request (verbatim, 2026-11-27): "vale ahora en el superusuario hay algo que quiero implemtnar hya un proyecot que es este ~/DEV/APItarifasOCI el cual debe generarce un api key para poder hacer consultas a esa api quiero que enestesistema sea el cual en superusuario una opcion para poder generar esa apikey y entregarla al qeu va a utilizar"
- **L2** — Parent exploration of APItarifasOCI (read-only): `src/APItarifasOCI.Api/Seguridad/ApiKeyOptions.cs` (`ApiKeys:Clientes[{Nombre, Hash}]`, hex SHA-256), `ApiKeyAuthenticationHandler.cs` (header `X-Api-Key`, FixedTimeEquals over all hashes, bound with `IOptions` → read at startup), `tools/new-api-key.cs` (key `ato_` + base64url of 32 random bytes, printed once). Oracle 19c via ODP.NET/Dapper.
- **L3** — User answers (2026-11-27): integration "Tabla compartida en Oracle (recomendado)"; expiry "Vencimiento opcional (recomendado)"; same database "Sí, la misma base".
- **L4** — T1 design directions in design/apikeys/: 01-tabla-panel-lateral.html (table + side panel), 02-tarjetas-por-cliente.html (cards per client with history), 03-asistente-tabla-compacta.html (step wizard + compact table); design.json feature → odd/tasks/apikeys.md. Open point raised by the writer: "Último uso" needs APItarifasOCI to write (one column or a usage log) — S4 grants only read.
- **L5** — User answers (2026-11-27): direction "02 · Tarjetas por cliente"; last use "Sí, guardar la fecha de último uso (recomendado)". Parent fixed the shared contract S9 so T2+T3, T4 and T5 can run in parallel.
- **L6** — Canvas handoff requested for design/apikeys/02-tarjetas-por-cliente.html (chosen artboard); tracked as T4 (writer already running against S7/S9); handoff reported in_progress.
- **L7** — T5 (writer, APItarifasOCI): DB-backed key store (refresh 60 s single-flight, stale ≤5 min on error then none, ORA-00942 → none), handler constant-time over config+DB with config precedence, last use throttled 5 min via background queue; `ApiKeys:BaseDeDatos:Habilitada` default false (operator enables after the table and grants exist). Writer: build 0 warnings; UnitTests 135/135, ApiTests 84/84, IntegrationTests 17 passed / 6 skipped. Parent spot check ApiTests 84/84. Commit e2230bb on APItarifasOCI branch feat/apikeys-bd (user doc edits left uncommitted; pending README text in APItarifasOCI odd/tasks/apikeys-bd.md). Independent verifier launched.
- **L8** — T4 (writer): /llaves-api screen per artboard 02 (client cards, lifetime bar, history with revoke reasons, inferred "Cambio de llave en curso" when a client has ≥2 active keys, attention first, issue modal with expiry options sending YYYY-MM-DD or null, show-once delivery cleared on close/destroy, revoke dialog), route + RUTAS_SUPERADMIN + sidebar + title, help article (audiencia superadmin). Writer: focused 163 passed / 1 skipped, ng build OK, npm test 1343 passed / 1 skipped. Parent spot check below; browser check pending the backend.
