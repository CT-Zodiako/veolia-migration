using System.Data;
using System.Data.Common;
using Dapper;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.LogAcceso;

namespace Veolia.Api.Modules.Auth.Panel;

/// <summary>
/// Superadmin panel reads (odd/tasks/superadmin-panel.md T2): aggregates over AUGE_LOGACCESO and
/// AUGE_AUDITORIA (VEOLIA_SEG, reached by their unqualified names through TARIFICADOR synonyms),
/// AUGE_SISUSUARIO and AUGE_SISTEMA. Read only, one connection per call and one statement per source;
/// every filter value is a bind variable (the SQL text only holds constants). Aggregation is done by
/// Oracle (TRUNC / EXTRACT(HOUR ...) / GROUP BY) and every list is bounded.
/// While a security script is not applied (ORA-00942 table, ORA-00904 column) the affected figures are
/// empty and the result is flagged <c>Degradado</c>, with one warning per process; the access figures, the
/// audit figures and the active users (summary) fail independently. Any other error propagates.
/// </summary>
public class PanelRepository(IOracleConnectionFactory connectionFactory, ILogger<PanelRepository> logger, OnceWarningLatch missingObjectsWarning) : IPanelRepository
{
    private static readonly OnceWarningLatch ProcessMissingObjectsWarning = new();

    public PanelRepository(IOracleConnectionFactory connectionFactory, ILogger<PanelRepository> logger)
        : this(connectionFactory, logger, ProcessMissingObjectsWarning)
    {
    }

    private const int TableOrViewDoesNotExistOraCode = 942;
    private const int InvalidIdentifierOraCode = 904;

    private const string Ingreso = "LOAC_EVENTO = 'LOGIN' AND LOAC_RESULTADO = 'EXITOSO'";
    private const string Fallido = "LOAC_EVENTO = 'LOGIN' AND LOAC_RESULTADO = 'FALLIDO'";
    private const string Salida = "LOAC_EVENTO = 'LOGOUT' AND LOAC_RESULTADO = 'EXITOSO'";
    private const string Actual = "LOAC_FECHA >= :desde AND LOAC_FECHA < :hasta";
    private const string Anterior = "LOAC_FECHA >= :anteriorDesde AND LOAC_FECHA < :anteriorHasta";
    private const string SieteDias = "LOAC_FECHA >= :sieteDesde AND LOAC_FECHA < :sieteHasta";
    private const string Hoy = "LOAC_FECHA >= :hoyDesde AND LOAC_FECHA < :hoyHasta";
    private const string AuditoriaActual = "AUDI_FECHA >= :desde AND AUDI_FECHA < :hasta";
    private const string AuditoriaAnterior = "AUDI_FECHA >= :anteriorDesde AND AUDI_FECHA < :anteriorHasta";

    private const string AuditoriaColumnas = @"AUDI_ID, AUDI_FECHA, AUDI_TIPO, AUDI_SISU_ACTOR, AUDI_ACTOR_CORREO,
    AUDI_SISU_OBJETIVO, AUDI_OBJETIVO_CORREO, AUDI_CAMPO, AUDI_VALOR_ANTERIOR, AUDI_VALOR_NUEVO";

    public Task<PanelResumenDatos> ResumenAsync(PanelConsulta consulta, PanelRangosResumen rangos, CancellationToken cancellationToken)
        => ConConexionAsync(async connection =>
        {
            // Without a previous period (before retention) its range is empty: same statement, nothing matches.
            var anterior = rangos.Anterior ?? new PanelRango(rangos.Actual.Desde, rangos.Actual.Desde);

            var parametros = Rango(rangos.Actual);
            parametros.Add("anteriorDesde", anterior.Desde);
            parametros.Add("anteriorHasta", anterior.HastaExclusivo);
            parametros.Add("hoyDesde", rangos.Hoy.Desde);
            parametros.Add("hoyHasta", rangos.Hoy.HastaExclusivo);
            parametros.Add("sieteDesde", rangos.UltimosSieteDias.Desde);
            parametros.Add("sieteHasta", rangos.UltimosSieteDias.HastaExclusivo);
            var filtros = Filtros(parametros, consulta.HoraDesde, consulta.HoraHasta, consulta.Sistema, consulta.TipoUsuario);

            var logSql = $@"
WITH base AS (
    SELECT LOAC_FECHA, LOAC_EVENTO, LOAC_RESULTADO, LOAC_MOTIVO, LOAC_SISU_ID
    FROM AUGE_LOGACCESO
    WHERE (({Actual}) OR ({Anterior}) OR ({SieteDias})){filtros}
)
SELECT t.INGRESOS, t.INGRESOS_ANTERIOR, t.FALLIDOS, t.FALLIDOS_ANTERIOR, t.USUARIOS, t.USUARIOS_ANTERIOR,
    t.INGRESOS_HOY, t.INGRESOS_SIETE_DIAS,
    m.LOAC_MOTIVO AS MOTIVO_PRINCIPAL, NVL(m.N, 0) AS MOTIVO_PRINCIPAL_N
FROM (
    SELECT {Suma(Actual + " AND " + Ingreso)} AS INGRESOS,
        {Suma(Anterior + " AND " + Ingreso)} AS INGRESOS_ANTERIOR,
        {Suma(Actual + " AND " + Fallido)} AS FALLIDOS,
        {Suma(Anterior + " AND " + Fallido)} AS FALLIDOS_ANTERIOR,
        COUNT(DISTINCT CASE WHEN {Actual} AND {Ingreso} THEN LOAC_SISU_ID END) AS USUARIOS,
        COUNT(DISTINCT CASE WHEN {Anterior} AND {Ingreso} THEN LOAC_SISU_ID END) AS USUARIOS_ANTERIOR,
        {Suma(Hoy + " AND " + Ingreso)} AS INGRESOS_HOY,
        {Suma(SieteDias + " AND " + Ingreso)} AS INGRESOS_SIETE_DIAS
    FROM base) t
LEFT JOIN (
    SELECT LOAC_MOTIVO, COUNT(*) AS N
    FROM base
    WHERE {Actual} AND {Fallido}
    GROUP BY LOAC_MOTIVO
    ORDER BY N DESC, LOAC_MOTIVO NULLS LAST
    FETCH FIRST 1 ROW ONLY) m ON 1 = 1";

            var (log, sinLog) = await LeerAsync(async () =>
            {
                var fila = await PrimeraFilaAsync(connection, logSql, parametros, cancellationToken);
                return fila is null ? PanelResumenDatos.Vacio : PanelResumenDatos.Vacio with
                {
                    Ingresos = Entero(fila, "INGRESOS"),
                    IngresosAnterior = Entero(fila, "INGRESOS_ANTERIOR"),
                    Fallidos = Entero(fila, "FALLIDOS"),
                    FallidosAnterior = Entero(fila, "FALLIDOS_ANTERIOR"),
                    Usuarios = Entero(fila, "USUARIOS"),
                    UsuariosAnterior = Entero(fila, "USUARIOS_ANTERIOR"),
                    IngresosHoy = Entero(fila, "INGRESOS_HOY"),
                    IngresosSieteDias = Entero(fila, "INGRESOS_SIETE_DIAS"),
                    MotivoPrincipal = Texto(fila, "MOTIVO_PRINCIPAL"),
                    MotivoPrincipalCantidad = Entero(fila, "MOTIVO_PRINCIPAL_N")
                };
            }, PanelResumenDatos.Vacio);

            // Audit figures follow the period and hours only (S5: they do not depend on Sistema / Tipo de usuario).
            var parametrosAuditoria = Rango(rangos.Actual);
            parametrosAuditoria.Add("anteriorDesde", anterior.Desde);
            parametrosAuditoria.Add("anteriorHasta", anterior.HastaExclusivo);
            var horas = HorasAuditoria(parametrosAuditoria, consulta);
            var auditoriaSql = $@"
WITH base AS (
    SELECT AUDI_FECHA, AUDI_TIPO
    FROM AUGE_AUDITORIA
    WHERE (({AuditoriaActual}) OR ({AuditoriaAnterior})){horas}
)
SELECT t.CAMBIOS, t.CAMBIOS_ANTERIOR, m.AUDI_TIPO AS TIPO_PRINCIPAL, NVL(m.N, 0) AS TIPO_PRINCIPAL_N
FROM (
    SELECT {Suma(AuditoriaActual)} AS CAMBIOS,
        {Suma(AuditoriaAnterior)} AS CAMBIOS_ANTERIOR
    FROM base) t
LEFT JOIN (
    SELECT AUDI_TIPO, COUNT(*) AS N
    FROM base
    WHERE {AuditoriaActual}
    GROUP BY AUDI_TIPO
    ORDER BY N DESC, AUDI_TIPO
    FETCH FIRST 1 ROW ONLY) m ON 1 = 1";

            var (datos, sinAuditoria) = await LeerAsync(async () =>
            {
                var fila = await PrimeraFilaAsync(connection, auditoriaSql, parametrosAuditoria, cancellationToken);
                return fila is null ? log : log with
                {
                    Cambios = Entero(fila, "CAMBIOS"),
                    CambiosAnterior = Entero(fila, "CAMBIOS_ANTERIOR"),
                    TipoPrincipal = Texto(fila, "TIPO_PRINCIPAL"),
                    TipoPrincipalCantidad = Entero(fila, "TIPO_PRINCIPAL_N")
                };
            }, log);

            // Active users are their own statement (T2b): the access-log script missing does not zero them.
            var parametrosHabilitados = new DynamicParameters();
            var habilitadosSql = HabilitadosSql(parametrosHabilitados, consulta.Sistema, consulta.TipoUsuario);
            var (habilitados, sinHabilitados) = await LeerAsync(async () =>
            {
                var fila = await PrimeraFilaAsync(connection, habilitadosSql, parametrosHabilitados, cancellationToken);
                return fila is null ? 0 : Entero(fila, "HABILITADOS");
            }, 0L);

            return datos with { Habilitados = habilitados, Degradado = sinLog || sinAuditoria || sinHabilitados };
        }, PanelResumenDatos.Vacio with { Degradado = true }, cancellationToken);

    public Task<PanelFilas<PanelConteoDia>> CalendarioAsync(PanelRango rango, int? sistema, string? tipoUsuario, CancellationToken cancellationToken)
        => ConConexionAsync(async connection =>
        {
            var parametros = Rango(rango);
            var filtros = Filtros(parametros, null, null, sistema, tipoUsuario);
            var sql = $@"
SELECT TRUNC(LOAC_FECHA) AS DIA, COUNT(*) AS INGRESOS
FROM AUGE_LOGACCESO
WHERE {Actual} AND {Ingreso}{filtros}
GROUP BY TRUNC(LOAC_FECHA)
ORDER BY DIA";

            var filas = await FilasAsync(connection, sql, parametros, cancellationToken);
            return new PanelFilas<PanelConteoDia>(filas.Select(f => new PanelConteoDia(Convert.ToDateTime(f["DIA"]).Date, Entero(f, "INGRESOS"))).ToList());
        }, new PanelFilas<PanelConteoDia>([], Degradado: true), cancellationToken);

    public Task<PanelFilas<PanelConteoHora>> DiaAsync(PanelRango rango, int? sistema, string? tipoUsuario, CancellationToken cancellationToken)
        => ConConexionAsync(async connection =>
        {
            var parametros = Rango(rango);
            var filtros = Filtros(parametros, null, null, sistema, tipoUsuario);
            var sql = $@"
SELECT EXTRACT(HOUR FROM LOAC_FECHA) AS HORA,
    {Suma(Ingreso)} AS INGRESOS,
    {Suma(Fallido)} AS FALLIDOS,
    {Suma(Salida)} AS SALIDAS,
    COUNT(*) AS EVENTOS
FROM AUGE_LOGACCESO
WHERE {Actual}{filtros}
GROUP BY EXTRACT(HOUR FROM LOAC_FECHA)
ORDER BY HORA";

            var filas = await FilasAsync(connection, sql, parametros, cancellationToken);
            return new PanelFilas<PanelConteoHora>(filas.Select(f => new PanelConteoHora(Convert.ToInt32(f["HORA"]), Entero(f, "INGRESOS"), Entero(f, "FALLIDOS"),
                Entero(f, "SALIDAS"), Entero(f, "EVENTOS"))).ToList());
        }, new PanelFilas<PanelConteoHora>([], Degradado: true), cancellationToken);

    public Task<PanelFilas<PanelSistemaFila>> SistemasAsync(PanelConsulta consulta, PanelRango? anterior, CancellationToken cancellationToken)
        => ConConexionAsync(async connection =>
        {
            var rangoAnterior = anterior ?? new PanelRango(consulta.Desde, consulta.Desde);
            var parametros = Rango(consulta.Rango);
            parametros.Add("anteriorDesde", rangoAnterior.Desde);
            parametros.Add("anteriorHasta", rangoAnterior.HastaExclusivo);
            var filtros = Filtros(parametros, consulta.HoraDesde, consulta.HoraHasta, consulta.Sistema, consulta.TipoUsuario);

            // K = S: totals per system, H: successful logins per system and hour, N: active system names.
            var sql = $@"
WITH base AS (
    SELECT LOAC_FECHA, LOAC_EVENTO, LOAC_RESULTADO, LOAC_SISU_ID, LOAC_SIST_ID
    FROM AUGE_LOGACCESO
    WHERE (({Actual}) OR ({Anterior})){filtros}
)
SELECT 'S' AS K, LOAC_SIST_ID AS SIST_ID, -1 AS HORA,
    {Suma(Actual + " AND " + Ingreso)} AS INGRESOS,
    {Suma(Anterior + " AND " + Ingreso)} AS INGRESOS_ANTERIOR,
    COUNT(DISTINCT CASE WHEN {Actual} AND {Ingreso} THEN LOAC_SISU_ID END) AS USUARIOS,
    {Suma(Actual + " AND " + Fallido)} AS FALLIDOS,
    CAST(NULL AS VARCHAR2(200)) AS NOMBRE
FROM base
GROUP BY LOAC_SIST_ID
UNION ALL
SELECT 'H', LOAC_SIST_ID, EXTRACT(HOUR FROM LOAC_FECHA), COUNT(*), 0, 0, 0, CAST(NULL AS VARCHAR2(200))
FROM base
WHERE {Actual} AND {Ingreso}
GROUP BY LOAC_SIST_ID, EXTRACT(HOUR FROM LOAC_FECHA)
UNION ALL
SELECT 'N', SIST_ID, -1, 0, 0, 0, 0, SIST_NOMBRE
FROM AUGE_SISTEMA WHERE SIST_ESTADO = 1";

            var filas = await FilasAsync(connection, sql, parametros, cancellationToken);
            var sistemas = new List<SistemaAcumulado>();
            SistemaAcumulado De(int? id)
            {
                var existente = sistemas.Find(s => s.Id == id);
                if (existente is null)
                {
                    existente = new SistemaAcumulado(id);
                    sistemas.Add(existente);
                }

                return existente;
            }

            foreach (var fila in filas)
            {
                var sistema = De(EnteroOpcional(fila, "SIST_ID") is { } id ? (int)id : null);
                switch (Texto(fila, "K"))
                {
                    case "N":
                        sistema.Nombre = Texto(fila, "NOMBRE");
                        break;
                    case "S":
                        sistema.Ingresos = Entero(fila, "INGRESOS");
                        sistema.IngresosAnterior = Entero(fila, "INGRESOS_ANTERIOR");
                        sistema.Usuarios = Entero(fila, "USUARIOS");
                        sistema.Fallidos = Entero(fila, "FALLIDOS");
                        break;
                    case "H" when Convert.ToInt32(fila["HORA"]) is var hora and >= 0 and < 24:
                        sistema.PorHora[hora] = Entero(fila, "INGRESOS");
                        break;
                }
            }

            return new PanelFilas<PanelSistemaFila>(sistemas.Select(s => new PanelSistemaFila(s.Id, s.Nombre, s.Ingresos, s.IngresosAnterior, s.Usuarios, s.Fallidos, s.PorHora)).ToList());
        }, new PanelFilas<PanelSistemaFila>([], Degradado: true), cancellationToken);

    public Task<PanelUsuariosDatos> UsuariosAsync(PanelConsulta consulta, string orden, int limite, CancellationToken cancellationToken)
    {
        // Whitelisted: only these constants ever reach the SQL text.
        var (metrica, columna) = orden switch
        {
            PanelOrdenUsuarios.Ingresos => (Ingreso, "INGRESOS"),
            PanelOrdenUsuarios.Fallidos => (Fallido, "FALLIDOS"),
            _ => throw new ArgumentOutOfRangeException(nameof(orden), orden, "Orden de usuarios no soportado")
        };

        return ConConexionAsync(async connection =>
        {
            var parametros = Rango(consulta.Rango);
            var filtros = Filtros(parametros, consulta.HoraDesde, consulta.HoraHasta, consulta.Sistema, consulta.TipoUsuario);
            parametros.Add("limite", limite);

            // R: ranking of existing users; C: accounts with failed attempts, nonexistent e-mails (SISU_ID null)
            // grouped by the typed e-mail. The user's current e-mail and flag come from AUGE_SISUSUARIO.
            var sql = $@"
WITH base AS (
    SELECT l.LOAC_ID, l.LOAC_FECHA, l.LOAC_EVENTO, l.LOAC_RESULTADO, l.LOAC_MOTIVO, l.LOAC_SISU_ID, l.LOAC_CORREO, l.LOAC_IP,
        cu.SISU_CORREO AS CORREO_USUARIO,
        CASE WHEN l.LOAC_SUPERADMIN = 1 OR cu.SISU_SUPERADMIN = 1 THEN 1 ELSE 0 END AS ES_SA
    FROM AUGE_LOGACCESO l LEFT JOIN AUGE_SISUSUARIO cu ON cu.SISU_ID = l.LOAC_SISU_ID
    WHERE {Actual}{filtros}
)
SELECT * FROM (
    SELECT 'R' AS K, LOAC_SISU_ID AS SISU_ID, NVL(MAX(CORREO_USUARIO), MAX(LOWER(LOAC_CORREO))) AS CORREO, MAX(ES_SA) AS SUPERADMIN,
        {Suma(Ingreso)} AS INGRESOS, {Suma(Fallido)} AS FALLIDOS,
        MAX(CASE WHEN {Ingreso} THEN LOAC_FECHA END) AS ULTIMO,
        CAST(NULL AS VARCHAR2(40)) AS MOTIVO, CAST(NULL AS VARCHAR2(45)) AS IP
    FROM base
    WHERE LOAC_SISU_ID IS NOT NULL
    GROUP BY LOAC_SISU_ID
    HAVING {Suma(metrica)} > 0
    ORDER BY {columna} DESC, ULTIMO DESC NULLS LAST, SISU_ID
    FETCH FIRST :limite ROWS ONLY)
UNION ALL
SELECT * FROM (
    SELECT 'C' AS K, LOAC_SISU_ID AS SISU_ID, NVL(MAX(CORREO_USUARIO), MAX(LOWER(LOAC_CORREO))) AS CORREO, MAX(ES_SA) AS SUPERADMIN,
        0 AS INGRESOS, COUNT(*) AS FALLIDOS, MAX(LOAC_FECHA) AS ULTIMO,
        MAX(LOAC_MOTIVO) KEEP (DENSE_RANK LAST ORDER BY LOAC_FECHA, LOAC_ID) AS MOTIVO,
        MAX(LOAC_IP) KEEP (DENSE_RANK LAST ORDER BY LOAC_FECHA, LOAC_ID) AS IP
    FROM base
    WHERE {Fallido}
    GROUP BY LOAC_SISU_ID, CASE WHEN LOAC_SISU_ID IS NULL THEN LOWER(LOAC_CORREO) END
    ORDER BY FALLIDOS DESC, ULTIMO DESC
    FETCH FIRST :limite ROWS ONLY)";

            var filas = await FilasAsync(connection, sql, parametros, cancellationToken);
            var ranking = new List<PanelUsuarioFila>();
            var cuentas = new List<PanelCuentaFallidaFila>();
            foreach (var fila in filas)
            {
                var superAdmin = Entero(fila, "SUPERADMIN") == 1;
                if (Texto(fila, "K") == "R")
                {
                    ranking.Add(new PanelUsuarioFila(Entero(fila, "SISU_ID"), Texto(fila, "CORREO"), superAdmin,
                        Entero(fila, "INGRESOS"), Entero(fila, "FALLIDOS"), Fecha(fila, "ULTIMO")));
                }
                else
                {
                    cuentas.Add(new PanelCuentaFallidaFila(EnteroOpcional(fila, "SISU_ID"), Texto(fila, "CORREO"), superAdmin,
                        Entero(fila, "FALLIDOS"), Fecha(fila, "ULTIMO") ?? default, Texto(fila, "MOTIVO"), Texto(fila, "IP")));
                }
            }

            return new PanelUsuariosDatos(ranking, cuentas);
        }, new PanelUsuariosDatos([], [], Degradado: true), cancellationToken);
    }

    public Task<PanelMotivosDatos> MotivosAsync(PanelConsulta consulta, int minimoCuenta, CancellationToken cancellationToken)
        => ConConexionAsync(async connection =>
        {
            var parametros = Rango(consulta.Rango);
            var filtros = Filtros(parametros, consulta.HoraDesde, consulta.HoraHasta, consulta.Sistema, consulta.TipoUsuario);
            parametros.Add("minimoCuenta", minimoCuenta);

            // K = M: failures per reason, H: per hour, C: accounts (user or typed e-mail) with at least :minimoCuenta.
            var sql = $@"
WITH base AS (
    SELECT LOAC_FECHA, LOAC_MOTIVO, LOAC_SISU_ID, LOAC_CORREO
    FROM AUGE_LOGACCESO
    WHERE {Actual} AND {Fallido}{filtros}
)
SELECT 'M' AS K, LOAC_MOTIVO AS CLAVE, COUNT(*) AS N FROM base GROUP BY LOAC_MOTIVO
UNION ALL
SELECT 'H', TO_CHAR(EXTRACT(HOUR FROM LOAC_FECHA)), COUNT(*) FROM base GROUP BY EXTRACT(HOUR FROM LOAC_FECHA)
UNION ALL
SELECT 'C', NULL, COUNT(*) FROM (
    SELECT LOAC_SISU_ID FROM base
    GROUP BY LOAC_SISU_ID, CASE WHEN LOAC_SISU_ID IS NULL THEN LOWER(LOAC_CORREO) END
    HAVING COUNT(*) >= :minimoCuenta)";

            var filas = await FilasAsync(connection, sql, parametros, cancellationToken);
            var motivos = new List<PanelMotivoConteo>();
            var porHora = new long[24];
            long cuentas = 0;
            foreach (var fila in filas)
            {
                switch (Texto(fila, "K"))
                {
                    case "M":
                        motivos.Add(new PanelMotivoConteo(Texto(fila, "CLAVE"), Entero(fila, "N")));
                        break;
                    case "H" when int.TryParse(Texto(fila, "CLAVE"), out var hora) && hora is >= 0 and < 24:
                        porHora[hora] = Entero(fila, "N");
                        break;
                    case "C":
                        cuentas = Entero(fila, "N");
                        break;
                }
            }

            return new PanelMotivosDatos(motivos, porHora, cuentas);
        }, new PanelMotivosDatos([], new long[24], 0, Degradado: true), cancellationToken);

    public Task<PanelActividadDatos> ActividadAsync(PanelConsulta consulta, int limite, CancellationToken cancellationToken)
        => ConConexionAsync(async connection =>
        {
            var parametros = Rango(consulta.Rango);
            var filtros = Filtros(parametros, consulta.HoraDesde, consulta.HoraHasta, consulta.Sistema, consulta.TipoUsuario);
            var parametrosConteo = Rango(consulta.Rango);
            Filtros(parametrosConteo, consulta.HoraDesde, consulta.HoraHasta, consulta.Sistema, consulta.TipoUsuario);
            parametros.Add("limite", limite);

            // A plain top-N (no analytic count before FETCH FIRST) so Oracle can stop at :limite rows; the total of
            // the period ("Ver los N accesos") is a separate COUNT, only needed when the top-N is full.
            var accesosSql = $@"
SELECT LOAC_ID, LOAC_FECHA, LOAC_EVENTO, LOAC_RESULTADO, LOAC_MOTIVO, LOAC_SISU_ID, LOAC_CORREO,
    CASE WHEN {LogAccesoFiltros.EsSuperAdminSql} THEN 1 ELSE 0 END AS SUPERADMIN,
    LOAC_SIST_ID, (SELECT s.SIST_NOMBRE FROM AUGE_SISTEMA s WHERE s.SIST_ID = LOAC_SIST_ID) AS SIST_NOMBRE, LOAC_IP
FROM AUGE_LOGACCESO
WHERE {Actual}{filtros}
ORDER BY LOAC_FECHA DESC, LOAC_ID DESC
FETCH FIRST :limite ROWS ONLY";
            var accesosConteoSql = $@"
SELECT COUNT(*) AS TOTAL
FROM AUGE_LOGACCESO
WHERE {Actual}{filtros}";

            var ((accesos, totalAccesos), sinLog) = await LeerAsync(async () =>
            {
                var filas = await FilasAsync(connection, accesosSql, parametros, cancellationToken);
                var lista = filas.Select(f => new PanelEventoAcceso(
                    Entero(f, "LOAC_ID"),
                    Convert.ToDateTime(f["LOAC_FECHA"]),
                    Texto(f, "LOAC_EVENTO") ?? string.Empty,
                    Texto(f, "LOAC_RESULTADO") ?? string.Empty,
                    Texto(f, "LOAC_MOTIVO"),
                    EnteroOpcional(f, "LOAC_SISU_ID"),
                    Texto(f, "LOAC_CORREO"),
                    Entero(f, "SUPERADMIN") == 1,
                    EnteroOpcional(f, "LOAC_SIST_ID") is { } sistema ? (int)sistema : null,
                    Texto(f, "SIST_NOMBRE"),
                    Texto(f, "LOAC_IP"))).ToList();
                return (lista, await TotalAsync(connection, lista.Count, limite, accesosConteoSql, parametrosConteo, cancellationToken));
            }, (new List<PanelEventoAcceso>(), 0L));

            // Audit rows follow the period and hours only (S5).
            var parametrosAuditoria = Rango(consulta.Rango);
            var horas = HorasAuditoria(parametrosAuditoria, consulta);
            var parametrosAuditoriaConteo = Rango(consulta.Rango);
            HorasAuditoria(parametrosAuditoriaConteo, consulta);
            parametrosAuditoria.Add("limite", limite);
            var cambiosSql = $@"
SELECT {AuditoriaColumnas}
FROM AUGE_AUDITORIA
WHERE {AuditoriaActual}{horas}
ORDER BY AUDI_FECHA DESC, AUDI_ID DESC
FETCH FIRST :limite ROWS ONLY";
            var cambiosConteoSql = $@"
SELECT COUNT(*) AS TOTAL
FROM AUGE_AUDITORIA
WHERE {AuditoriaActual}{horas}";

            var ((cambios, totalCambios), sinAuditoria) = await LeerAsync(async () =>
            {
                var filas = await FilasAsync(connection, cambiosSql, parametrosAuditoria, cancellationToken);
                var lista = filas.Select(f => AuditoriaRepository.ToFila(f)).ToList();
                return (lista, await TotalAsync(connection, lista.Count, limite, cambiosConteoSql, parametrosAuditoriaConteo, cancellationToken));
            }, (new List<AuditoriaFila>(), 0L));

            return new PanelActividadDatos(accesos, totalAccesos, cambios, totalCambios, sinLog || sinAuditoria);
        }, new PanelActividadDatos([], 0, [], 0, Degradado: true), cancellationToken);

    /// <summary>The period total behind a top-N: the rows read when fewer than the limit, otherwise a COUNT.</summary>
    private static async Task<long> TotalAsync(IDbConnection connection, int leidas, int limite, string conteoSql, DynamicParameters parametros, CancellationToken cancellationToken)
    {
        if (leidas < limite)
        {
            return leidas;
        }

        var fila = await PrimeraFilaAsync(connection, conteoSql, parametros, cancellationToken);
        return fila is null ? leidas : Entero(fila, "TOTAL");
    }

    // ---------- SQL pieces ----------

    private static string Suma(string condicion) => "SUM(CASE WHEN " + condicion + " THEN 1 ELSE 0 END)";

    private static DynamicParameters Rango(PanelRango rango)
    {
        var parametros = new DynamicParameters();
        parametros.Add("desde", rango.Desde);
        parametros.Add("hasta", rango.HastaExclusivo);
        return parametros;
    }

    private static string Filtros(DynamicParameters parametros, int? horaDesde, int? horaHasta, int? sistema, string? tipoUsuario)
    {
        var condiciones = new List<string>();
        LogAccesoFiltros.AgregarCondiciones(condiciones, parametros, horaDesde, horaHasta, sistema, tipoUsuario);
        return string.Concat(condiciones.Select(c => " AND " + c));
    }

    private static string HorasAuditoria(DynamicParameters parametros, PanelConsulta consulta)
    {
        var condiciones = new List<string>();
        LogAccesoFiltros.AgregarHoras(condiciones, parametros, "AUDI_FECHA", consulta.HoraDesde, consulta.HoraHasta);
        return string.Concat(condiciones.Select(c => " AND " + c));
    }

    /// <summary>Active users (SISU_ESTADO = 1), with the system assigned (AUGE_USUASISTEMA) and of the user type when filtered.</summary>
    private static string HabilitadosSql(DynamicParameters parametros, int? sistema, string? tipoUsuario)
    {
        var sql = "SELECT COUNT(*) AS HABILITADOS FROM AUGE_SISUSUARIO hu WHERE hu.SISU_ESTADO = 1";
        if (sistema is not null)
        {
            parametros.Add("sistema", sistema);
            sql += " AND EXISTS (SELECT 1 FROM AUGE_USUASISTEMA us WHERE us.USUA_ID = hu.SISU_ID AND us.SIST_ID = :sistema AND us.USSI_ESTADO = 1)";
        }

        if (tipoUsuario == TiposUsuario.SuperAdmin)
        {
            sql += " AND hu.SISU_SUPERADMIN = 1";
        }
        else if (tipoUsuario == TiposUsuario.Normal)
        {
            sql += " AND NVL(hu.SISU_SUPERADMIN, 0) = 0";
        }

        return sql;
    }

    // ---------- Reading ----------

    private static async Task<List<IDictionary<string, object?>>> FilasAsync(IDbConnection connection, string sql, DynamicParameters parametros, CancellationToken cancellationToken)
        => (await connection.QueryAsync(new CommandDefinition(sql, parametros, cancellationToken: cancellationToken)))
            .Select(row => (IDictionary<string, object?>)row)
            .ToList();

    private static async Task<IDictionary<string, object?>?> PrimeraFilaAsync(IDbConnection connection, string sql, DynamicParameters parametros, CancellationToken cancellationToken)
        => (await FilasAsync(connection, sql, parametros, cancellationToken)).FirstOrDefault();

    private static long Entero(IDictionary<string, object?> fila, string columna) => EnteroOpcional(fila, columna) ?? 0;

    private static long? EnteroOpcional(IDictionary<string, object?> fila, string columna)
        => fila.TryGetValue(columna, out var value) && value is not null and not DBNull ? Convert.ToInt64(value) : null;

    private static string? Texto(IDictionary<string, object?> fila, string columna)
        => fila.TryGetValue(columna, out var value) && value is not null and not DBNull ? Convert.ToString(value) : null;

    private static DateTime? Fecha(IDictionary<string, object?> fila, string columna)
        => fila.TryGetValue(columna, out var value) && value is not null and not DBNull ? Convert.ToDateTime(value) : null;

    /// <summary>
    /// One statement: a missing script gives <paramref name="vacio"/> with <c>Faltante</c> = true (warned once),
    /// other errors propagate.
    /// </summary>
    private async Task<(T Valor, bool Faltante)> LeerAsync<T>(Func<Task<T>> leer, T vacio)
    {
        try
        {
            return (await leer(), false);
        }
        catch (OracleException ex) when (EsScriptFaltante(ex))
        {
            WarnMissingObjects();
            return (vacio, true);
        }
    }

    private async Task<T> ConConexionAsync<T>(Func<IDbConnection, Task<T>> leer, T vacio, CancellationToken cancellationToken)
    {
        try
        {
            using var connection = await OpenConnectionAsync(cancellationToken);
            return await leer(connection);
        }
        catch (OracleException ex) when (EsScriptFaltante(ex))
        {
            WarnMissingObjects();
            return vacio;
        }
    }

    private static bool EsScriptFaltante(OracleException ex) => ex.Number is TableOrViewDoesNotExistOraCode or InvalidIdentifierOraCode;

    private void WarnMissingObjects()
    {
        if (missingObjectsWarning.TryFire())
        {
            logger.LogWarning(
                "El panel de superadministración no encuentra una tabla o columna de seguridad (ORA-00942/ORA-00904): aplique los scripts Database/SeguridadAccesos/F4-T3-LOGACCESO.sql, F5-T4-AUDITORIA.sql y F6-T1-SISU_SUPERADMIN.sql. Mientras tanto las cifras afectadas se muestran en cero. Este aviso se registra una sola vez por proceso.");
        }
    }

    private async Task<IDbConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = connectionFactory.CreateConnection();

        try
        {
            if (connection is DbConnection dbConnection)
            {
                await dbConnection.OpenAsync(cancellationToken);
            }
            else
            {
                connection.Open();
            }
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        return connection;
    }

    private sealed class SistemaAcumulado(int? id)
    {
        public int? Id { get; } = id;
        public string? Nombre { get; set; }
        public long Ingresos { get; set; }
        public long IngresosAnterior { get; set; }
        public long Usuarios { get; set; }
        public long Fallidos { get; set; }
        public long[] PorHora { get; } = new long[24];
    }
}
