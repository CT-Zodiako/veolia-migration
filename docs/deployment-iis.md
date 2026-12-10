# Deploy to IIS with GitHub Actions

## Deployment model

`.github/workflows/deploy.yml` builds on every push and pull request using an Ubuntu-hosted runner. It publishes `backend/Veolia.Api/Veolia.Api.csproj` for .NET 10 / Windows x64 (framework-dependent), runs the Angular production build, and packages `frontend/dist/veolia-frontend/browser`.

The artifact `veolia-iis-<commit SHA>` contains `api/`, `frontend/`, `deploy/deploy.ps1`, and `commit-sha.txt`. GitHub retains it for 14 days. Each run downloads its own artifact; production does not rebuild or check out source. The API also receives the source revision at publish time.

Only a **push to `main`** can enter the protected `production` environment and execute the package on the IIS server. PR code runs on Ubuntu, never on the production runner. CI currently validates compilation and packaging, not automated application tests. Docker Compose is not part of this deployment path.

## One-time server prerequisites

1. Use a dedicated Windows x64 IIS server. Install IIS, its management scripting tools (including the `WebAdministration` Windows PowerShell module), Static Content, and the IIS URL Rewrite module if used by the SPA configuration.
2. Install the **.NET 10 ASP.NET Core Hosting Bundle** after IIS; repair it if IIS was installed later. Restart IIS as directed by the installer. Node and the .NET SDK are not needed on this server: the frontend is built on the GitHub-hosted runner with the Node version pinned in `.nvmrc` (24.22.1). If Node is installed on the server for other reasons, keep it on a patched LTS; the deployment does not use it. After each deployment, `deploy/check-node-version.ps1` compares the server's Node.js with `.nvmrc` and adds a GitHub Actions warning when it is older; it never fails the deployment.
3. Create these sites and pools (the script does not provision IIS):

   | Site physical path | App Pool | Local binding |
   | --- | --- | --- |
   | `C:\inetpub\wwwroot\veolia-api` | `veolia-api` | `http://localhost:5000/` |
   | `C:\inetpub\wwwroot\veolia-frontend` | `veolia-frontend` | `http://localhost/` |

   Use distinct dedicated pools, Integrated mode, No Managed Code, and 64-bit workers. Ensure the bindings reach these sites rather than the default IIS site. Grant the pool identities read/execute access to their site files; grant write access only to application directories that actually require it.
4. Provision the frontend `web.config` on the server **before deployment**: configure SPA fallback to `index.html` for non-file/non-directory routes. Configure an `/api` reverse proxy before that fallback if the frontend uses a same-origin API. IIS ARR and proxy enablement are required for that option. Alternatively configure the production frontend API URL and backend CORS before building. Validate the browser-facing URL: browser `localhost` refers to the user's machine, not the IIS server.
   - **Client IP in Logs de acceso.** Behind the `/api` reverse proxy the API sees ARR's own address (`::1` / `127.0.0.1`), not the user. ARR passes the user's IP in `X-Forwarded-For`: keep **Server Proxy Settings › Preserve client IP in the following header** checked with `X-Forwarded-For` (the ARR default). The API (`backend/Veolia.Api/Shared/Http/ProxiesConfiables.cs`, `UseForwardedHeaders` first in `Program.cs`) replaces the remote address with the client from `X-Forwarded-For` only when the request comes from a trusted proxy, by default loopback only (`127.0.0.1`, `::1`), which covers ARR on the same server. From any other address the header is ignored, because a client can write it. The header is read from the right through every trusted proxy, and the first untrusted address is the client, so entries a client adds to the left never win. Only `X-Forwarded-For` is read; `X-Forwarded-Proto` is ignored. To check: log in through the public URL and open Logs de acceso; the IP must be the user's, not `::1`.
   - **Another proxy in front of the API** (a load balancer, or ARR on another server): add its address to the trusted proxies on the API server, as machine environment variables visible to the `veolia-api` pool (or in the server-only `appsettings.Production.json`), then recycle the pool. Loopback stays trusted. Add only addresses you control: any trusted address can set the logged IP.

     | Setting (environment variable) | Default | Meaning |
     | --- | --- | --- |
     | `ForwardedHeaders__KnownProxies__0`, `__1`, ... | none (loopback always trusted) | Proxy IP addresses, for example `10.20.0.5` |
     | `ForwardedHeaders__KnownNetworks__0`, `__1`, ... | none | Proxy networks in CIDR, for example `10.20.0.0/24` |

     Each setting is a list: use `__0`, `__1`, ... even for a single address. An invalid value, or a setting without an index (`ForwardedHeaders__KnownProxies=10.20.0.5`), stops the API at startup with `ForwardedHeaders:KnownProxies contains an invalid IP address: '<value>'.`, `ForwardedHeaders:KnownNetworks contains an invalid network (expected CIDR such as 10.0.0.0/8): '<value>'.` or `ForwardedHeaders:KnownProxies must be a list: set ForwardedHeaders__KnownProxies__0, __1, ... (one value each), not ForwardedHeaders__KnownProxies.` (same for `KnownNetworks`).

     Example, load balancer `10.20.0.5` → ARR on the API server → API: ARR forwards `X-Forwarded-For: <user>, 10.20.0.5`. With `ForwardedHeaders__KnownProxies__0=10.20.0.5` the log shows the user; without it, every event shows `10.20.0.5`. The balancer must append the user's IP to `X-Forwarded-For`.
   - **Docker Compose** (not this deployment path): `frontend/nginx.conf` sends `X-Forwarded-For` from the nginx container, whose address is not loopback. Set `ForwardedHeaders__KnownNetworks__0` on the backend service to the compose network (for example `172.16.0.0/12`, or the exact subnet from `docker network inspect`); otherwise the log shows the nginx container IP.
5. Provision any required backend `appsettings*.json` on the server. Published copies are deliberately excluded, including on the first deployment. The API `web.config` comes from `dotnet publish` and is replaced on deployment; do not store server-only settings there.
6. Configure `ConnectionStrings__Oracle` securely **on the server**, outside deployed files (for example in the machine environment). Restart the relevant services/workers after changing environment variables. Provision Oracle wallet/client prerequisites if applicable, and grant the API identity access to them. Never put Oracle credentials or wallets in repository artifacts, workflow YAML, runner labels, or script arguments.
7. Configure `Auth__JwtSecret` **on the server** the same way as the connection string (machine environment variable visible to the `veolia-api` pool, or `Auth:JwtSecret` in the server-only `appsettings.Production.json`). It is the HMAC key that signs and verifies session tokens. Requirements:
   - At least **32 characters**; use a cryptographically random value (for example, in Windows PowerShell: `$b = New-Object byte[] 48; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)`, or a password-manager generator). Never reuse a value from the repository, documentation or chat, and never commit it.
   - There is no fallback in code. If the setting is missing or shorter than 32 characters, the API **refuses to start** with `Auth:JwtSecret is not configured or is shorter than 32 characters...` and the deployment smoke check on `/api/health` fails.
   - Set it **before deploying** the version that introduced this rule (S10 auth hardening), then recycle the `veolia-api` pool. Earlier versions signed tokens with a built-in default when the setting was absent, so after this deployment **every existing session is invalid and all users must log in again**. Changing the secret later has the same effect.
   - Session tokens expire 12 hours after login; expired tokens are rejected with 401 and the user must log in again.
8. Configure `SegundoFactor__ClaveCifrado` **on the server** the same way (the two-factor encryption key, required since the `seguridad` release), keep the `veolia-api` pool on a single worker process on a single server, and keep the server clock synchronized. See [Release `seguridad`](#release-seguridad-prerequisites-before-merging-to-main) steps 1 and 2.
9. **Business time zone (`ZonaHoraria__Id`, optional).** The API's local wall clock (superadmin panel `generado`, "Hoy", periods, second-factor dates) uses this time zone, never the server's OS zone: the IIS server may run in UTC while Oracle stamps events with `SYSTIMESTAMP` in Bogotá. Default `America/Bogota` (`backend/Veolia.Api/Shared/Tiempo/ZonaHorariaNegocioTimeProvider.cs`); when that IANA id is not available on the server, the Windows id `SA Pacific Standard Time` is used. To change it, set `ZonaHoraria__Id` as a machine environment variable visible to the `veolia-api` pool (or `ZonaHoraria:Id` in the server-only `appsettings.Production.json`) to an IANA id (`America/Bogota`) or a Windows id (`SA Pacific Standard Time`), then recycle the pool. An unknown id stops the API at startup with `ZonaHoraria:Id '<value>' is not a time zone known to this server (zona horaria desconocida). Use an IANA id such as America/Bogota or a Windows id such as SA Pacific Standard Time.` UTC-based logic (TOTP codes, connected users, token expiry) does not depend on this setting. **First deploy of this change:** second-factor lockouts written by the previous build (server in UTC) are read in Bogotá time, so they can last up to ~5 hours longer; an administrator can reset the second factor of an affected user from Superadministradores.
10. Allow outbound HTTPS from the runner to the GitHub Actions service and artifact storage endpoints, according to GitHub's current runner networking requirements. No inbound GitHub connection to IIS is needed. Allow the API server to reach the Oracle listener and any other required application services. Configure client-facing DNS, TLS certificates, firewall rules and IIS bindings independently.

Smoke tests use local HTTP, not the public load balancer or Oracle database. Production TLS, authentication, proxy behavior and database connectivity require separate acceptance checks. The default API check is `/api/health`, not `/api/health/db`.

## Runner, permissions and approval

- In repository **Settings → Actions → Runners**, add a Windows x64 self-hosted runner on the IIS server using GitHub's generated setup instructions and short-lived registration token. Install it as a service under a dedicated deployment account. Add the custom `iis` label; the job requires `[self-hosted, windows, iis]`.
- The account must run elevated for `WebAdministration` and the script's administrator requirement, control the two App Pools, and read/write the site directories and `C:\inetpub\veolia-backups`. Protect the runner installation, work directory, temporary packages and backups with restrictive ACLs. Backups may contain server-side credentials even though CI must not.
- An administrative runner is privileged code execution. Restrict runner groups/repository access where available, protect `main`, require review for workflow/script changes, and never reuse this runner for untrusted PR jobs or unrelated repositories.
- Create the **`production` environment** in Settings → Environments **before enabling production deployment**. Configure required reviewers, prevent self-review where available, and restrict deployment branches to `main`. The YAML environment name alone does not enable approval. Required-reviewer availability depends on the GitHub plan/repository visibility; verify it before using this pipeline.
- No custom GitHub secrets are required. GitHub supplies its scoped Actions token for artifact access; repository permission is `contents: read`. **No Oracle secret belongs in GitHub Actions.** Runner registration credentials are used only during setup.

## Release seguridad: prerequisites before merging to main

Merging the `seguridad` branch into `main` deploys, in one workflow run, the security release: superadmin profile, password policy, access logs, audit, roles, two-factor authentication (TOTP) decided per user by a superadmin, API keys for APItarifasOCI, and "Conectados ahora" (specs: `odd/tasks/seguridad.md`, `odd/tasks/doble-factor.md`, `odd/tasks/doble-factor-por-usuario.md`, `odd/tasks/roles.md`, `odd/tasks/apikeys.md`, `odd/tasks/conectados.md`). Complete steps 1–3 **before** merging and step 4 when you merge. Without step 1 the new API does not start. Without step 3 the new API cannot complete logins or save user changes. Values in `<angle brackets>` are server facts that this repository does not record; fill them in before the release.

### 1. Server configuration

**New required setting: `SegundoFactor:ClaveCifrado`** (environment variable `SegundoFactor__ClaveCifrado`). Set it up like `Auth__JwtSecret`: either as a machine environment variable visible to the `veolia-api` pool, or as `SegundoFactor:ClaveCifrado` in the server-only `appsettings.Production.json` (`"SegundoFactor": { "ClaveCifrado": "..." }`). Never put it in the repository, the workflow, GitHub secrets, the API `web.config`, chat or tickets.

- **What it is:** the AES-256-GCM key that encrypts each user's TOTP secret in `VEOLIA_SEG.AUGE_SEGUNDOFACTOR` (`backend/Veolia.Api/Modules/Auth/SegundoFactor/SegundoFactorCifrado.cs`).
- **Format:** base64 of **exactly 32 random bytes** (44 characters). Surrounding whitespace is trimmed.
- **No fallback:** `Program.cs` checks the key at startup. If the key is missing or not 32 bytes of base64, the API **refuses to start** with `SegundoFactor:ClaveCifrado is not configured or is not a base64 value of exactly 32 bytes...`, and the deployment smoke check on `/api/health` fails.
- **Generate it on the IIS server** in an elevated Windows PowerShell session, interactively. Do not use the Actions runner, because GitHub keeps its logs. The value is never printed:

  ```powershell
  $b = New-Object byte[] 32
  [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
  [Environment]::SetEnvironmentVariable('SegundoFactor__ClaveCifrado', [Convert]::ToBase64String($b), 'Machine')
  [Array]::Clear($b, 0, $b.Length); Remove-Variable b
  ```

  Restart the relevant services/workers so the `veolia-api` pool sees the new variable (as for `ConnectionStrings__Oracle`). Check it without printing it. The command must output `32`:

  ```powershell
  [Convert]::FromBase64String([Environment]::GetEnvironmentVariable('SegundoFactor__ClaveCifrado', 'Machine')).Length
  ```

- **Back it up securely before the release.** To copy it into `<organisation password vault>` without displaying it, run `[Environment]::GetEnvironmentVariable('SegundoFactor__ClaveCifrado', 'Machine') | Set-Clipboard`, paste it into the vault, then clear the clipboard. Use a new key for production. Never reuse the key from the test or development environments.
- **Never lose or change it.** Every enrolment is encrypted with this key, and this release has no key rotation. With a different key, authenticator codes stop working for **every** user. Each user's two-factor then has to be reset, and the user has to enroll again:
  - Normal users and admins: an admin resets them in Usuarios › Doble factor.
  - Superadmin accounts: another superadmin resets them in Superadministradores.
  - Nobody can reset their own two-factor. If every admin and superadmin is locked out, recovery needs direct database work.

**Optional settings.** The defaults apply when these are absent. A value below 1 stops the API at startup with `SegundoFactor:IntentosMaximos, VentanaIntentosMinutos and BloqueoMinutos must be at least 1.`

| Setting (environment variable) | Default | Meaning |
| --- | --- | --- |
| `SegundoFactor__IntentosMaximos` | 5 | Failed second-factor codes before the second step locks |
| `SegundoFactor__VentanaIntentosMinutos` | 10 | Window in which failures count |
| `SegundoFactor__BloqueoMinutos` | 5 | Lock duration |

**Unchanged settings.** `ConnectionStrings__Oracle` and `Auth__JwtSecret` are still required. `Auth__JwtSecret` now also derives the keys of the 5-minute two-factor step tokens, so changing it also cancels logins in progress. The branch adds no other required setting: the only startup checks in `backend/Veolia.Api/Program.cs` are `AuthJwtSecret.EnsureConfigured`, `SegundoFactorClave.EnsureConfigured` and `ZonaHorariaNegocioTimeProvider.EnsureConfigured` (optional `ZonaHoraria:Id`, default `America/Bogota`, rejected only when the zone is unknown; see [One-time server prerequisites](#one-time-server-prerequisites) step 9), the `SegundoFactor` options validation in `Modules/Auth/AuthModule.cs`, and the optional trusted-proxy lists `ForwardedHeaders:KnownProxies` / `KnownNetworks` (rejected only when a value is invalid; see [One-time server prerequisites](#one-time-server-prerequisites) step 4).

**Oracle user of the API in production:** `<ORACLE_USER_OF_THE_API>`. The least-privilege grants of the scripts protect logs and audit only when the API connects as `TARIFICADOR`. If it connects as `TARIFICADOR_ADMIN`, read "Si la aplicación se conecta como TARIFICADOR_ADMIN" in the scripts README.

**Server clock:** TOTP accepts only ±1 interval of 30 seconds, so the IIS server clock must be synchronized by NTP (Windows Time service; check with `w32tm /query /status`).

### 2. Single API instance

Two things live in the memory of the API process:

- the two-factor login attempts between the password and the session: pending tokens and single-use proof tokens (`SegundoFactorSesiones`);
- the presence list behind "Conectados ahora" (`PresenciaUsuarios`).

With more than one worker process or server, a login whose steps reach different processes is refused, and "Conectados ahora" shows only part of the users. The failed-code counters and the two-factor lock are stored in Oracle (`AUGE_SEGUNDOFACTOR`), not in memory.

- The `veolia-api` App Pool must run **one worker process**: Maximum Worker Processes (`processModel.maxProcesses`) = 1, no web garden.
- The API must run on **one IIS server**. No load balancer may spread `/api` over several API servers: `<confirm with infrastructure>`. Supporting more instances would need sticky sessions plus a shared store, which this release does not include.
- A pool restart, recycle or deployment empties this memory. Logins in progress go back to the password step, and "Conectados ahora" refills within about one minute.

To check this in IIS Manager, open Application Pools › `veolia-api` › Advanced Settings › Process Model: **Maximum Worker Processes** must be `1`. To check it in elevated Windows PowerShell:

```powershell
Import-Module WebAdministration
(Get-Item 'IIS:\AppPools\veolia-api').processModel.maxProcesses   # must print 1
# to fix: Set-ItemProperty 'IIS:\AppPools\veolia-api' -Name processModel.maxProcesses -Value 1
```

### 3. Oracle scripts on the production database

The scripts and their full instructions are in [`backend/Veolia.Api/Database/SeguridadAccesos/README.md`](../backend/Veolia.Api/Database/SeguridadAccesos/README.md) (in Spanish), with expected errors and verification queries. Run them on `<PRODUCTION_DB_SERVICE>` before the merge: the new code reads these tables at login and on every user change.

- Without `SISU_SUPERADMIN` readable, the superadmin check fails closed and the normal API answers 503.
- Without the F3 tables, no user with two-factor on can pass the two-factor step, and F8 stops before any change.
- Without the F8 column `SISU_DOBLEFACTOR`, every login fails (ORA-00904): the API reads it on every login.
- Without the F9 policy columns, the API applies the default password policy (15 characters, 3 numbers, 3 special characters, 3 attempts; a longer stored minimum length is kept) and saving the policy in Módulo de Seguridad fails (ORA-00904).
- Without the F9-T2 lockout columns there is **no lockout**: logins work without lockout by failed passwords (passwords can be tried without limit; one warning in the technical log, ORA-00904) and accounts cannot be unlocked. Run F9-T2 **before** deploying the API.
- Forced password change (`odd/tasks/politica-clave-parametrizable.md` T3, S6; no database object of its own): from this API on, a user who logs in with a correct password that does not comply with the current policy must change it in that login before getting a session. With the F9-T1 defaults (15 characters, 3 numbers, 3 special characters) expect most existing users to be asked once. The change token is kept in the API's memory, like the two-factor step: a single API instance (or sticky sessions plus a shared store), and a restart sends the user back to the password step. If the policy cannot be read at login, the API checks against the most lenient policy (10 characters, no counts) and counts failed passwords against 10 attempts (one warning in the technical log per outage; T3b: the change itself uses the same fallback). T3b: an account with the second factor on changes its password only after the second-factor code (the code answers the change token instead of the proof), and POST login re-checks the policy, so a proof obtained before a policy tightening opens no session.
- Without the F5 scripts, every user, assignment or policy change fails without being applied.

Rules:

- Connect as **TARIFICADOR_ADMIN** (DBA role). Run **one script at a time**, in the order below, outside business hours: the scripts lock `TARIFICADOR.AUGE_SISUSUARIO`, the login table, for up to 30 seconds.
- Run the scripts in SQL Developer with **Run Script (F5)**, files opened as UTF-8, or use the copies in [`dbeaver/`](../backend/Veolia.Api/Database/SeguridadAccesos/dbeaver/) **one statement at a time** (Cmd/Ctrl+Enter, never Alt+X). Running whole scripts in DBeaver failed on the test database.
- After each script, check its verification queries before running the next one. On any `ORA-` error, stop and follow "Si aparece un error ORA-" in the README. Record each execution in [`BITACORA-BD.md`](../backend/Veolia.Api/Database/SeguridadAccesos/BITACORA-BD.md).

| # | Script | Notes |
| --- | --- | --- |
| 0 | Backup (README "Antes de empezar: respaldo") | `BK_` copies of `AUGE_SISUSUARIO`, `AUGE_MENU`, `AUGE_USUAMENU`. They contain password hashes; drop them after verification (README section). |
| 1 | `F0-T5-ESQUEMA_VEOLIA_SEG.sql` | Schema-only account `VEOLIA_SEG` (no password, tablespace `USERS`). Verifications 3 and 4 must be clean. |
| 2 | `F6-T1-SISU_SUPERADMIN.sql` | Superadmin flag column in `TARIFICADOR.AUGE_SISUSUARIO`. |
| 3 | `F2-T2-POLITICACLAVE.sql` | Password policy. |
| 4 | `F2-T2-MENU_MODULO_SEGURIDAD.sql` | Menu 205 "Módulo de Seguridad". |
| 5 | `F4-T3-LOGACCESO.sql` | Access log. |
| 6 | `F5-T4-SISU_FECHAS.sql` | User date columns in `AUGE_SISUSUARIO`. |
| 7 | `F5-T4-AUDITORIA.sql` | Audit. |
| 8 | `F1-T2-ROLES.sql` | Role tables in TARIFICADOR. Creates no roles; every user keeps the same access. |
| 9 | `F1-T2b-MENU_ROLES.sql` | Menu 206 "Roles", granted to the current holders of menu 204 "Usuarios". |
| 10 | `F3-T2-SEGUNDO_FACTOR.sql` | Two-factor tables. |
| 11 | `F7-T2-APIKEYS.sql` | API keys table `VEOLIA_SEG.AUGE_APIKEY`. **Case A** (APItarifasOCI connects as `TARIFICADOR`, as in the test installation): in the main script replace `<USUARIO_APITARIFAS>` in `c_usuario_apitarifas` with `TARIFICADOR`; in DBeaver run only the case A statement `GRANT UPDATE (APIK_ULTIMOUSO) ON VEOLIA_SEG.AUGE_APIKEY TO TARIFICADOR` and skip case B. Verification 4b then shows 5 rows. APItarifasOCI production Oracle user: `<APITARIFAS_ORACLE_USER>`. If it is another user, follow case B in the README. |
| 12 | `F6-T1-SEED_SUPERADMIN.sql` | First superadmin: `DEFINE SUPERADMIN_SISU_ID = <SISU_ID>`. SQL Developer/SQL*Plus only (no DBeaver version). It works only while no superadmin exists, and the user must be active. |
| 13 | `F8-T1-SISU_DOBLEFACTOR.sql` | Per-user two-factor flag `SISU_DOBLEFACTOR` in `AUGE_SISUSUARIO` (README step 13): 0 by default, 1 for users whose two-factor is already active. Explicit `COMMIT` after its `UPDATE`. **Order: this script, then the API and frontend together.** The API reads the column on every login, so without it every login fails (ORA-00904); for flag-0 users validate-credentials returns a new response (`segundoFactor.requerido: false`) that only the new frontend understands. Run it right before the merge (rerun it if time passed): while the current API is live, a user can enroll with the flag at 0. |
| 14 | `F9-T1-POLITICACLAVE_CANTIDADES.sql` | Password policy counts (README step 14): minimum numbers, minimum special characters and failed attempts before lockout on `VEOLIA_SEG.AUGE_POLITICACLAVE`, 3 by default; the existing policy row becomes 15 characters, 3 numbers, 3 specials, 3 attempts (only on the first run; a longer stored minimum length is kept). Run it before the merge: without it the new API applies those defaults and cannot save the policy (ORA-00904). The current API keeps working with it (the F2 switch columns are kept), and the new API keeps the F2 switch columns in sync on every policy save (1 when the count is above 0), so after an API rollback the current API enforces what the superadmin set. |
| 15 | `F9-T2-SISU_BLOQUEO.sql` | Lockout by failed passwords (README step 15): counter `SISU_INTENTOS_FALLIDOS`, flag `SISU_BLOQUEADO` (0 by default, nobody starts locked) and lock date `SISU_FECHA_BLOQUEO` in `AUGE_SISUSUARIO`; no data step. The new API locks an account when consecutive wrong passwords reach the policy's attempts (3 by default) and a correct password resets the counter; only an admin (Usuarios) or, for a superadmin account, another superadmin (Superadministradores) unlocks it, audited. Run it **before** deploying the API: without the script there is **no lockout** (the new API logs in without lockout, warned once, ORA-00904, and cannot unlock accounts). |

Not before the merge:

- `F2-T9-MENU_205_DESACTIVAR.sql` is **optional** and runs **after** the API and frontend are deployed (README step 10). It only sets menu 205 inactive, because the screen moved to the superadmin section.
- Do **not** run `F4-T3-LOGACCESO_PURGA.sql` (manual purge of logs older than 12 months; it needs client approval).
- Do **not** create the test-only superadmin account used on the test database.

**Superadmins: at least two real, dedicated accounts** (`<SUPERADMIN_1 e-mail / SISU_ID>`, `<SUPERADMIN_2 e-mail / SISU_ID>`):

- The seed script loads only the first one. After the deployment, that superadmin signs in, enrolls the two-factor and grants the second one in Superadministradores.
- Why two: the last active superadmin cannot be revoked or deactivated, and only another superadmin can reset a superadmin's password or two-factor. A lone superadmin who loses the password or the phone needs database recovery.
- The superadmin profile is exclusive. These accounts see only the Superadministrador section (Panel, Logs de Acceso, Auditoría, Superadministradores, Módulo de Seguridad, Llaves de API) and get 403 on every normal screen. Use dedicated accounts with real e-mail addresses, not someone's everyday account.
  - **Note (2026-11-30):** this exclusive profile is superseded by [`odd/tasks/superadmin-multisistema.md`](../odd/tasks/superadmin-multisistema.md) S2-S5. At login and in the system selector, a superadmin chooses **Superadministrador** (the section above only, landing on Panel) or one of their assigned normal systems, where they get only their own menus and roles of that system, like any user. Admins and superadmins can assign systems, menus and roles to superadmin accounts. Password reset, deactivation, APS and two-factor reset of superadmin accounts stay restricted.

Run the scripts close to the merge. From script 4 (menu 205) and script 9 (menu 206) on, the current production frontend may already list the new menu items for admins until the new frontend is deployed.

### 4. Merge: backend and frontend together, two-factor per user

- Merge only after steps 1–3. The workflow deploys the API and the frontend in the same run. Never deploy only one of them: the current frontend cannot log in against the new two-factor login API. For a manual deployment, deploy the whole artifact (`api/` and `frontend/`).
- Two-factor is decided **per user** by a superadmin in **Superadministradores** ("Doble factor" column), and it is off by default. After F8, only the users whose two-factor was already active keep it on; everyone else signs in with the password only, with no enrolment. Nobody can change their own two-factor: another superadmin does it.
- A user with two-factor on who is not enrolled must enroll at the **next login**: after a correct password, and before getting a session. No device is remembered, so every login asks for a code. Turning it off deletes the user's enrolment and recovery codes; turning it on again means scanning a new QR code. **Tell those users before turning it on** (`<release date/time and channel>`):
  - Install an authenticator app on the phone: Google Authenticator, Microsoft Authenticator or any TOTP app.
  - At login, scan the QR code (or type the key), then enter the first code.
  - Store the **10 recovery codes** shown once. Each one works only once.
  - After 5 wrong codes the second step locks for 5 minutes (defaults).
  - If the phone is lost, ask an admin to reset the two-factor. Superadmins ask another superadmin.
- The deployment restarts the pools. Logins in progress at that moment go back to the password step.

### 5. APItarifasOCI coordination

- **Order:** F7 (step 3) → Veolia release (this merge) → APItarifasOCI release.
- Veolia superadmins issue and revoke keys in **Llaves de API** (`/llaves-api`):
  - Only the SHA-256 of each key is stored, in `VEOLIA_SEG.AUGE_APIKEY`.
  - The key (`ato_…`, sent in the `X-Api-Key` header) is shown once.
  - Expiry is optional, and a key can be revoked at any time.
- APItarifasOCI reads that table only after **its own release** (branch `feat/apikeys-bd` of its repository) with `ApiKeys:BaseDeDatos:Habilitada=true`, which defaults to `false`; its installer offers `-EnableDatabaseKeys`. Follow the deployment docs in that repository.
- Its keys configured in `ApiKeys:Clientes` keep working. It refreshes database keys about every 60 seconds, so issuing and revoking need no restart.
- Do not hand out Veolia-issued keys until APItarifasOCI is released with the setting enabled: before that, it rejects them.

### 6. After the deployment: checks and rollback

The `/api/health` smoke check only proves that the API process started. `/api/health/db` checks Oracle connectivity from the server. With real accounts in the browser, also check:

1. **Normal user (two-factor off, the default):** sign in with the password only: no code or enrolment step, then the session. The menu shows the same items as before (roles do not change direct permissions).
2. **Two-factor on:** in **Superadministradores**, turn on the two-factor of a test user. At its next login: password, then enrolment (QR code, manual key, recovery codes), then the session. Sign out and in again with a code. Turn it off again: the user signs in with the password only, and turning it on later asks for a new QR code.
3. **First superadmin:** signs in (with a code only if its two-factor was already active when F8 ran) and lands on **Panel**. The sidebar shows only the Superadministrador section. **Conectados ahora** lists the signed-in users (refreshes every 30 s). Grant the second superadmin in **Superadministradores**, and check that the second one can sign in.
4. **Llaves de API:** the screen loads. If you issue a test key, revoke it. Keys are revoked, never deleted, and both actions are audited.
5. **Roles:** an admin (holder of menu 204) sees Configuración › **Roles** (`/roles`), and Usuarios shows the "Doble factor" column.
6. **Logs de Acceso** and **Auditoría** show the logins, two-factor events (including the on/off changes) and the superadmin grant.
7. Optionally run `F2-T9-MENU_205_DESACTIVAR.sql`. When everything works, drop the `BK_` backup tables (scripts README).

Rollback:

- `.\deploy\deploy.ps1 -Rollback` restores the API and frontend files and their configuration from the latest snapshot. It **does not undo the Oracle scripts**, machine environment variables (`SegundoFactor__ClaveCifrado` stays) or IIS settings.
- The previous release has no two-factor step, so users sign in with the password only until the release is deployed again. Enrolments stay in Oracle and remain valid on redeployment as long as the same `SegundoFactor__ClaveCifrado` is kept.
- Leave the Oracle objects in place after an application rollback. Each script ends with a **commented rollback section**. Run it only as a deliberate decision, in reverse order (`F9` … `F0`; `F0` drops `VEOLIA_SEG` with everything in it, so it goes last). Back up any table that has rows first. Reverting F3, F7, F4 or F5 deletes enrolments, keys, access logs or audit history. The menu 205 deactivation is reverted with `MENU_ESTADO = 1`.
- If APItarifasOCI is already reading database keys, set `ApiKeys:BaseDeDatos:Habilitada=false` there before reverting F7.
- Never revert F8 (drop `SISU_DOBLEFACTOR`) while the API of this release is live: every login would fail (ORA-00904). Roll back the API and frontend first.
- Reverting F9-T2 (dropping the lockout columns) unlocks every account. Roll back the API and frontend first: the new API keeps logging in without the columns, but cannot unlock accounts.

### 7. Emergency: unlock an account when no administrator can sign in

An account is locked after the policy's consecutive wrong passwords (Módulo de Seguridad, 3 by default) and stays locked until it is unlocked by hand: an admin uses **Desbloquear** in Configuración › Usuarios, and a superadmin account is unlocked by another superadmin in **Superadministradores** (both audited). There is no time-based unlock.

If nobody who could unlock it can sign in (for example the only admin, or the only superadmin, is the locked account), a DBA unlocks it in Oracle. Connect as **TARIFICADOR_ADMIN** (DBA role), replace `<correo>` with the account's e-mail, check that the `SELECT` returns exactly that one account, then run the `UPDATE` and the `COMMIT`:

```sql
SELECT SISU_ID, SISU_CORREO, SISU_ESTADO, SISU_BLOQUEADO, SISU_INTENTOS_FALLIDOS, SISU_FECHA_BLOQUEO
FROM TARIFICADOR.AUGE_SISUSUARIO
WHERE LOWER(SISU_CORREO) = LOWER('<correo>');

UPDATE TARIFICADOR.AUGE_SISUSUARIO
SET SISU_BLOQUEADO = 0, SISU_INTENTOS_FALLIDOS = 0, SISU_FECHA_BLOQUEO = NULL
WHERE LOWER(SISU_CORREO) = LOWER('<correo>');
COMMIT;
```

- It must update 1 row. The user can sign in again with the current password; if it is lost too, an admin (or another superadmin) resets it after signing in.
- This bypasses the application, so no audit row is written: record who ran it, when, for which account and why in [`BITACORA-BD.md`](../backend/Veolia.Api/Database/SeguridadAccesos/BITACORA-BD.md).
- Use it only for this emergency; in normal operation unlock from the application so the unlock is audited.

## First deployment

1. Complete the prerequisites, create both site directories, and provision the frontend `web.config` and required server configuration (including `ConnectionStrings__Oracle`, `Auth__JwtSecret` and `SegundoFactor__ClaveCifrado`). Verify the runner can control the pools and that its PowerShell execution policy permits the reviewed deployment script.
2. Merge the reviewed workflow/script changes into protected `main`. Inspect the Ubuntu build and the artifact SHA, then approve the production environment job.
3. The script validates the package and directory separation, obtains a server-wide deployment lock, stops both pools with bounded retries, and snapshots both sites under `C:\inetpub\veolia-backups\<UTC timestamp>`. A `complete.json` marker is written only after both backups succeed.
4. Robocopy mirrors application files, removing stale application files. Backend `appsettings*.json` and frontend `web.config`/`web.config.bak` are neither overwritten nor deleted. It then starts the pools with bounded retries and checks the frontend root and API `/api/health`, retrying while workers warm up.
5. Validate the public UI, a deep SPA route, browser API calls and Oracle connectivity separately. Inspect IIS/application logs if anything fails.

Repeated deployments converge to the package contents, preserving the specified configuration and creating a fresh backup each time. Paths must be local, separate, non-overlapping directories without reparse points. Deployments to the same server are serialized; workflow deployment concurrency does not cancel an in-progress deployment. Monitor disk space: server backups and runner packages are not automatically pruned, and GitHub's artifact retention does not remove them. Schedule retention maintenance outside deployment, preserving known-good recovery points.

## Manual deployment and overrides

Extract the artifact to a dedicated directory outside both sites and the backup tree. In **elevated Windows PowerShell 5.1**, run the reviewed script:

```powershell
.\deploy\deploy.ps1 -ArtifactPath 'C:\releases\veolia-<sha>'
```

Optional parameters: `-ApiPath`, `-FrontendPath`, `-ApiPool`, `-FrontendPool`, `-BackupRoot`, `-FrontendUrl`, and `-ApiUrl`. URL values must resolve syntactically to loopback HTTP(S) URLs; `-ApiUrl` is the API base URL with a trailing slash, and the script appends `api/health`. For example:

```powershell
.\deploy\deploy.ps1 -ArtifactPath 'C:\releases\veolia-<sha>' `
  -FrontendUrl 'http://localhost:8080/' -ApiUrl 'http://localhost:5000/'
```

Defaults are the paths, pools and bindings in the prerequisites table. The workflow uses these defaults; review and update its invocation if production bindings or paths differ. Custom host-only IIS bindings require a loopback-accessible binding for these checks.

## Failure and rollback

The job fails on invalid input, incomplete artifacts, backup/copy errors, pool timeouts or smoke-test failures. Robocopy exit codes below 8 are successful. If copying fails, the script attempts to restart both pools and reports restart errors without concealing the original failure. A partially copied or unhealthy release is **not automatically rolled back**; inspect the logs and perform explicit recovery promptly. Deployment involves downtime and is not an atomic or blue/green switch.

To restore the latest complete snapshot for the configured paths:

```powershell
.\deploy\deploy.ps1 -Rollback
```

Supply the same path/pool/backup/URL overrides used for deployment, if any. Rollback needs no artifact, stops the pools, mirrors the complete saved trees (including configuration), restarts the pools and repeats smoke checks. It ignores incomplete backups and rejects the latest backup if its target paths differ. Rollback does not create another backup, so repeating it restores the same snapshot. It does not roll back Oracle data, machine environment settings, IIS configuration, certificates or external services.

The latest backup is the state **before the latest deployment attempt**, not necessarily the last healthy release. Do not retry a failed deployment before recovering, because a retry can back up an already broken state. Before rolling back, inspect the latest snapshot and preserve any post-backup configuration changes through your approved operational process. For an older known-good release, download its retained artifact and explicitly deploy it after assessing server configuration compatibility. An initial empty-site backup restores empty sites and will fail smoke checks; complete first-deployment prerequisites and redeploy instead.
