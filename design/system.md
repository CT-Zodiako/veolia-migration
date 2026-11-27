# Sistema de diseño — Veolia Migration (frontend Angular)

Capturado en solo lectura (sincronizado 2026-11-26). Cada entrada nombra su fuente. Solo valores encontrados en las fuentes.

Fuentes leídas:
- `frontend/src/styles.css` — tokens claro (`:root`) y oscuro (`.app-dark`), tokens del shell (`--shell-*`), tipografía base, utilidades.
- `frontend/src/app/components/layout/layout.component.css` — sidebar navy, secciones del menú, barra superior con migas, tarjeta de usuario.
- `frontend/src/app/components/layout/profile/profile.component.css` — botón de perfil (píldora) y avatar.
- `frontend/src/app/components/shared/tabla-avanzada.component.css` — densidad de tablas, clases de celda/fila.
- `frontend/src/app/components/infogerenciales/verificacion-aps.component.css` — `.card-section`, fila de parámetros.
- `frontend/src/app/services/sidebar-menu.service.ts` — secciones (`OPERACIÓN`, `INFORMES`, `PLANEACIÓN`, `SISTEMA`) e íconos de línea del menú.
- `frontend/src/app/interceptors/http-context.tokens.ts` — leído: contiene `HttpContextToken` de Angular (`EXPECTED_ERROR_STATUSES`, `KEEP_ERROR_BODY`), no tokens de diseño; no aporta valores.
- `.agents/skills/veolia-ui-style/SKILL.md` — reglas de uso (marca vs. superficie, cards, tablas, tabs).

Cambios respecto de la captura anterior (2026-11-08): se agregan los tokens `--shell-*` del shell navy; se quita `--color-bg-book-page` (ya no existe en `styles.css`); la barra superior ahora tiene migas y título 18px/700; el ítem de navegación tiene radio 8px y barra roja `inset 3px`.

## Colores — superficies y texto

Fuente: `frontend/src/styles.css`.

| Token | Claro (`:root`) | Oscuro (`.app-dark`) | Uso |
|---|---|---|---|
| `--color-bg-page` | `#f1f5f9` | `#0f172a` | Fondo general de página |
| `--color-bg-card` | `#ffffff` | `#1e293b` | Cards, tablas, modales, barra superior |
| `--color-bg-soft` | `#f8fafc` | `#172033` | Hover sutil, fila TOTAL (`.fila-total`) |
| `--color-bg-card-glass` | `rgba(255, 255, 255, 0.95)` | `rgba(30, 41, 59, 0.92)` | Card translúcida sobre fondo de marca |
| `--color-border` | `#e2e8f0` | `#334155` | Bordes neutros |
| `--color-border-soft` | `#f1f5f9` | `#1e293b` | Separadores suaves |
| `--color-text-primary` | `#0f172a` | `#f1f5f9` | Títulos, valores clave |
| `--color-text-body` | `#334155` | `#cbd5e1` | Texto de cuerpo (color base de `body`) |
| `--color-text-secondary` | `#64748b` | `#94a3b8` | Metadatos, etiquetas secundarias, migas |
| `--color-text-muted` | `#94a3b8` | `#64748b` | Estado vacío de tabla; no apto para texto pequeño informativo en claro (2.6:1) |
| `--color-scrollbar-track` | `#f1f5f9` | `#1e293b` | Pista de scrollbar |
| `--color-scrollbar-thumb` | `#cbd5e1` | `#475569` | Barra de scrollbar |
| `--color-scrollbar-thumb-hover` | `#94a3b8` | `#64748b` | Barra de scrollbar en hover |

## Colores — estado

Fuente: `frontend/src/styles.css`.

| Token | Claro | Oscuro | Uso |
|---|---|---|---|
| `--color-bg-danger-soft` | `#fff2f2` | `#3f1212` | Fondo de mensaje de error |
| `--color-bg-danger-soft-alt` | `#ffe6e5` | `#4a1717` | Variante de fondo de error |
| `--color-border-danger-soft` | `#ffcdcc` | `#5c2323` | Borde de mensaje de error |
| `--color-bg-success-soft` | `#f0fdf4` | `#14291d` | Fondo de mensaje de éxito |
| `--color-border-success-soft` | `#bbf7d0` | `#1e4a2f` | Borde de mensaje de éxito |
| `--color-text-success` | `#16a34a` | `#4ade80` | Texto de éxito (en claro 3.3:1: usar solo en texto ≥ 18.66px bold o como acento no textual) |

## Colores — marca (texto sobre superficie que cambia de tema)

Fuente: `frontend/src/styles.css`.

| Token | Claro | Oscuro | Uso |
|---|---|---|---|
| `--color-brand-strong` | `#780200` | `#ffa5a3` | Títulos h2/h3, tab activo |
| `--color-brand-medium` | `#c40300` | `#ff6966` | Hover de texto |
| `--color-brand-accent` | `#f10400` | `#ff2a26` | Texto de error, links, foco de inputs |

Marca fija, no cambia con el tema (`.agents/skills/veolia-ui-style/SKILL.md`): `#f10400`, `#c40300`, `#780200`, `#9c0300` — botones primarios, gradiente de login, barra activa de tabs. Regla: nunca `--color-brand-*` como `background` de botón; nunca hex literal de marca como `color` de texto sobre superficie neutra.

## Colores — shell (sidebar navy, avatar)

Fuente: `frontend/src/styles.css`. El sidebar es navy en ambos temas; `--shell-accent` es el rojo fijo de la barra/punto activo.

| Token | Claro (`:root`) | Oscuro (`.app-dark`) | Uso |
|---|---|---|---|
| `--shell-sidebar-bg` | `#0b1f3a` | `#0b1f3a` | Fondo del sidebar |
| `--shell-sidebar-bg-hover` | `#13294a` | `#13294a` | Hover de ítem, fondo de tarjeta de usuario |
| `--shell-sidebar-bg-active` | `#1b3459` | `#1b3459` | Ítem activo, padre activo, avatar del sidebar |
| `--shell-sidebar-border` | `rgba(255, 255, 255, 0.08)` | `rgba(255, 255, 255, 0.1)` | Borde derecho, separador de sección colapsada |
| `--shell-sidebar-text` | `#dbe4f0` | `#dbe4f0` | Texto de ítems |
| `--shell-sidebar-text-strong` | `#ffffff` | `#ffffff` | Texto activo / hover, nombre del sistema |
| `--shell-sidebar-text-muted` | `#8a9bb5` | `#8a9bb5` | Títulos de sección, flechas, estado de sesión |
| `--shell-sidebar-dot` | `#5f7392` | `#5f7392` | Punto de submenú |
| `--shell-accent` | `#f10400` | `#f10400` | Barra `inset 3px` del activo, punto del subítem activo |
| `--shell-avatar-bg` | `#0b1f3a` | `#1b3459` | Avatar del botón de perfil |
| `--shell-avatar-text` | `#ffffff` | `#ffffff` | Inicial del avatar |

Colores de celda por dato (`tabla-avanzada.component.css`, solo vía `[cellClass]`): `.color-red rgb(250,124,115)`, `.color-green rgb(191,252,184)`, `.color-blue rgb(152,190,243)`, `.color-orange rgb(236,167,16)`, `.color-gray rgb(184,186,184)` (semántica PGIRS); `.sui853-bg-g #edf5ff`, `.sui853-bg-t #ecfdf5`, `.sui853-bg-r #fff1f2` (SUI853).

## Tipografía

- Familia: `'Segoe UI', system-ui, -apple-system, sans-serif`; `line-height: 1.5` — `frontend/src/styles.css` (`body`). Íconos: PrimeIcons (`primeicons/primeicons.css`).
- Migas de la barra superior: 12px, `line-height 1.3`, `--color-text-secondary` — `layout.component.css` (`.top-bar-breadcrumb`).
- Título de barra superior: 18px / 700, `line-height 1.3`, `--color-text-primary` — `layout.component.css` (`.top-bar-title`).
- Título h2 de pantalla (patrón viejo, no repetir el título de la barra): 28px / 700 / `--color-brand-strong` — skill §3.
- Título de sección del sidebar: 11px / 700, `letter-spacing 1.2px`, `--shell-sidebar-text-muted` — `layout.component.css` (`.menu-section-title`).
- Nombre del sistema en el sidebar: 13px / 700, mayúsculas, `letter-spacing 0.4px` — `layout.component.css`.
- Navegación: 14px / 500 (activo 700); subítem 13px / 400 (activo 700) — `layout.component.css`.
- Botón de sistema y perfil: 14px / 600 — `layout.component.css`, `profile.component.css`.
- Label de formulario: 13px / 600 / `--color-text-body` — `verificacion-aps.component.css` (`.form-group label`).
- Tabs: 13px, padding `6px 12px` — `frontend/src/styles.css` (`.p-tabs .p-tab`).
- Encabezado de tabla: 12px / 600, `nowrap`, padding `4px 6px` — `tabla-avanzada.component.css`.
- Celda de tabla: 13px, `line-height 1.3`, padding `5px 8px`; compacta 12px, padding `1px 4px` — `tabla-avanzada.component.css`.
- Mensajes y estado vacío: 14px — skill §3, `tabla-avanzada.component.css` (`.tabla-vacia`).

## Espaciado

- Escala de utilidades: 4 / 8 / 12 / 16px (`.mt-1..4`, `.mb-1..4`, `.gap-1..4`) — `frontend/src/styles.css`.
- Padding de contenido: 24px — `layout.component.css` (`.content-area`).
- Card: padding 20px, separación 20px — `verificacion-aps.component.css` (`.card-section`).
- Fila de parámetros: `gap 16px`; APS `flex 0 1 220px`, Año/Mes `flex 0 1 130px` — `verificacion-aps.component.css`.
- Sidebar 260px (colapsado 72px), nav padding `4px 12px 12px`, ítem padding `10px 12px` con gap 12px — `layout.component.css`.
- Barra superior 64px, padding `0 24px`, acciones con gap 10px — `layout.component.css`.

## Radios

- 12px: cards, tablas, dropdowns — `.card-section`, `.table-container`, `.sistema-dropdown`, `.profile-dropdown`.
- 10px: botón de tema, botón de sistema, tarjeta de usuario del sidebar — `layout.component.css`.
- 8px: ítem y subítem de navegación, botón de colapsar; mensajes de error/éxito — `layout.component.css`, skill §3.
- 999px: botón de perfil (píldora); 50%: avatar — `profile.component.css`.
- 4px: scrollbar — `frontend/src/styles.css`.

## Sombras

- Card: `0 1px 3px rgba(0, 0, 0, 0.1)` — `.card-section`, `.table-container`.
- Dropdown flotante: `0 25px 50px -12px rgba(0, 0, 0, 0.25)` — `.sistema-dropdown`, `.profile-dropdown`.
- Activo de navegación: `inset 3px 0 0 var(--shell-accent)` — `.nav-item.active`, `.menu-parent.parent-active`, `.sistema-dropdown-item.active`.

## Reglas de componentes

Fuente: `.agents/skills/veolia-ui-style/SKILL.md`, salvo donde se indica.

- Shell (`layout.component.*`): sidebar navy con secciones `OPERACIÓN`, `INFORMES`, `PLANEACIÓN`, `SISTEMA` (`sidebar-menu.service.ts`); el grupo `Superadministrador` (ícono `pi-shield`) va en `SISTEMA`. Padre activo con fondo `--shell-sidebar-bg-active` y barra roja; subítem activo con punto `--shell-accent`. Tarjeta de usuario al pie ("Sesión activa").
- Barra superior: migas (grupo padre) + título de la ruta (`getPageTitle()`); a la derecha botón de tema (40×40), selector de sistema y botón de perfil.
- Todo grupo de contenido va en una `.card-section`; un grupo lógico por card. `verificacion-aps` le suma borde `1px solid var(--p-select-border-color, #cbd5e1)`.
- No repetir el título de la pantalla: la barra superior ya lo muestra.
- Parámetros APS/Año/Mes con `app-aps-selector`, `app-anno-selector`, `app-mes-selector`; consulta automática al completar los tres, sin botón "Consultar".
- Tablas con reorder/ocultar/exportar: `<app-tabla-avanzada>`; columnas de valor `numero: true` (alineadas a la derecha), IDs/códigos a la izquierda.
- Clases de celda/fila por dato (`.fila-total`, `.fila-promedio`, `.color-*`) se definen en `tabla-avanzada.component.css`.
- Tabs (`p-tabs`) solo con contenido real detrás; tab activo en `--color-brand-strong` con barra `#f10400`.
- Acciones de fila: solo ícono, sin label, `severity` semántico.
- Mensaje error: `--color-bg-danger-soft` + `--color-border-danger-soft` + `--color-brand-accent`, radio 8px, 14px. Éxito: tokens `success` equivalentes.
- Confirmaciones con `ConfirmDialog` de PrimeNG, nunca `window.confirm()`.
- Modo oscuro: clase `app-dark` en `<html>`; todo CSS propio usa tokens.
