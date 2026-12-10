# Feature: zona-horaria-api (API wall clock in the business time zone)

The production IIS runs in UTC while Oracle stamps events with SYSTIMESTAMP in America/Bogota (−05:00), so the superadmin panel shows new events as "hace 5 horas" and "Hoy" rolls over at 19:00 Colombia. Branch `fix/zona-horaria-bogota` from `main` (f62fb6b).

## Specs

- **S1** — User report (verbatim): "porque lo de activad resienteno esta ctualziando en produccion". Evidence: panel "Hoy: 2 (hasta las 17:07)" while Oracle `SYSTIMESTAMP` was `2026-12-07 12:15:40.673 -0500` and `DBTIMEZONE +00:00`, `SESSIONTIMEZONE America/Bogota`; new events displayed "hace 5 horas".
- **S2** — Decision (verbatim): "Código: la API usa la hora de Bogotá (recomendado)". The API's local wall clock (every `TimeProvider.GetLocalNow()` / local-time use: panel `generado`, "Hoy", periods, second-factor dates, any other local-time call) comes from a configured time zone, default `America/Bogota`, with the Windows id `SA Pacific Standard Time` as fallback when the IANA id is not available; never from the server's OS time zone. UTC-based logic (`GetUtcNow`, TOTP, presence, token expiry) is unchanged.
- **S3** — A test proves the bug and the fix: server OS zone UTC, DB timestamps in Bogotá; an event stamped "now" in Bogotá is shown as minutes ago, not hours, and "Hoy" is the Bogotá day. Invalid/unknown configured zone fails at startup with a clear message (or falls back documented). Config key and default documented in `docs/deployment-iis.md`; the code default applies when the key is absent (L4).

## Tasks

| ID | Specs | Task | Route | Commit |
|---|---|---|---|---|
| T1 | S1-S3 | Configurable business time zone for the API local clock (TimeProvider whose LocalTimeZone is the configured zone), wired where TimeProvider.System is used for local time, tests, config and docs | worker | 7eca1a6 |
| T1b | S2, S3 | Verifier probe (UTC clock unchanged) and second-factor deploy note (L4) | worker | 15a3417 |

## Log

- **L1** — User (verbatim, 2026-12-07): "porque lo de activad resienteno esta ctualziando en produccion" (screenshot of Actividad reciente with "hace 5 horas").
- **L2** — Diagnosis: `PanelController.Ahora()` = `timeProvider.GetLocalNow().DateTime` (TimeProvider.System, AuthModule.cs:68); events from Oracle SYSTIMESTAMP; both serialized without offset; production IIS in UTC (panel 17:07 vs Oracle 12:15 −0500).
- **L3** — Decision (2026-12-10, ask, verbatim): "Código: la API usa la hora de Bogotá (recomendado)".
- **L4** — T1 committed; native review approved; independent verifier: S1, S2 met, S3 met except the key in the committed `appsettings.json`. S3 rewritten: that file is skip-worktree locally because it holds credentials, and production deploys exclude appsettings, so the key lives in docs and the code default (America/Bogota) applies. Follow-up T1b: adopt the verifier's UTC-clock probe test and add a deploy note about the one-time second-factor lockout shift (lockouts written by the old UTC build read ~5 h longer after deploy).
- **L5** — T1b committed 15a3417; ZonaHoraria tests 20/20.
