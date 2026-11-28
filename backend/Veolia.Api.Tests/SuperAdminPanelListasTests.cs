using Microsoft.Extensions.Logging;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Auditoria;
using Veolia.Api.Modules.Auth.LogAcceso;

namespace Veolia.Api.Tests;

/// <summary>
/// superadmin-panel T2 (S5): the paged access list and audit list gain the panel's filters (hours, system,
/// user type, event, IP, user id, sort; audit target and hours). Each filter becomes one condition with a
/// bind variable; with none of them the SQL is unchanged (LogAccesoRepositoryTests pins it).
/// </summary>
public sealed class SuperAdminPanelListasTests
{
    private const string SuperAdminCond = "(LOAC_SUPERADMIN = 1 OR EXISTS (SELECT 1 FROM AUGE_SISUSUARIO su WHERE su.SISU_ID = LOAC_SISU_ID AND su.SISU_SUPERADMIN = 1))";

    [Fact]
    public async Task LogAcceso_PanelFilters_AreBoundConditions_InCountAndPage()
    {
        var db = new F4RecConnection { Scalar = 0m };
        var filtro = new LogAccesoFiltro(new DateTime(2026, 11, 20), new DateTime(2026, 11, 27), null, "EXITOSO",
            HoraDesde: 8, HoraHasta: 17, Sistema: 77, TipoUsuario: TiposUsuario.Normal, Evento: "LOGOUT", Ip: "10.0_1", SisuId: 4242);

        await LogRepository(db).ConsultarAsync(filtro, 2, 10, default);

        const string where = " WHERE LOAC_FECHA >= :desde AND LOAC_FECHA < :hasta AND LOAC_RESULTADO = :resultado"
            + " AND EXTRACT(HOUR FROM LOAC_FECHA) BETWEEN :horaDesde AND :horaHasta AND LOAC_SIST_ID = :sistema AND NOT " + SuperAdminCond
            + " AND LOAC_EVENTO = :evento AND LOWER(LOAC_IP) LIKE :ip ESCAPE '\\' AND LOAC_SISU_ID = :sisuId";
        Assert.Equal("SELECT COUNT(*) FROM AUGE_LOGACCESO" + where, db.Commands[0].Sql);
        Assert.Contains(" FROM AUGE_LOGACCESO" + where + " ORDER BY LOAC_FECHA DESC, LOAC_ID DESC OFFSET :offset ROWS", db.Commands[1].Sql);
        foreach (var (sql, binds) in db.Commands)
        {
            Assert.Equal((8, 17, 77, "LOGOUT", "%10.0\\_1%", 4242L), (binds["horaDesde"], binds["horaHasta"], binds["sistema"], binds["evento"], binds["ip"], binds["sisuId"]));
            Assert.DoesNotContain("4242", sql);
            Assert.DoesNotContain("77", sql);
        }
    }

    [Theory]
    [InlineData(LogAccesoOrden.Fecha, true, " ORDER BY LOAC_FECHA ASC, LOAC_ID ASC")]
    [InlineData(LogAccesoOrden.Fecha, false, " ORDER BY LOAC_FECHA DESC, LOAC_ID DESC")]
    [InlineData(LogAccesoOrden.Sistema, true, " ORDER BY LOAC_SIST_ID ASC, LOAC_FECHA DESC, LOAC_ID DESC")]
    [InlineData(LogAccesoOrden.Usuario, false, " ORDER BY LOWER(LOAC_CORREO) DESC, LOAC_FECHA DESC, LOAC_ID DESC")]
    [InlineData(LogAccesoOrden.Resultado, true, " ORDER BY LOAC_RESULTADO ASC, LOAC_FECHA DESC, LOAC_ID DESC")]
    public async Task LogAcceso_Sort_IsAWhitelistedColumn_InPageAndExport(string orden, bool ascendente, string orderBy)
    {
        var db = new F4RecConnection { Scalar = 0m };
        var filtro = new LogAccesoFiltro(null, null, null, null, Orden: orden, Ascendente: ascendente);

        await LogRepository(db).ConsultarAsync(filtro, 1, 10, default);
        await LogRepository(db).ExportarAsync(filtro, 10, default);

        Assert.EndsWith(orderBy + " OFFSET :offset ROWS FETCH NEXT :tamano ROWS ONLY", db.Commands[1].Sql);
        Assert.EndsWith(orderBy + " FETCH FIRST :maxFilas ROWS ONLY", db.Commands[2].Sql);
    }

    [Fact]
    public async Task LogAcceso_SuperAdminType_UsesTheEventOrCurrentUserFlag()
    {
        var db = new F4RecConnection();

        await LogRepository(db).ExportarAsync(new LogAccesoFiltro(null, null, null, null, TipoUsuario: TiposUsuario.SuperAdmin), 10, default);

        Assert.Contains(" WHERE " + SuperAdminCond + " ORDER BY", Assert.Single(db.Commands).Sql);
    }

    [Fact]
    public async Task Auditoria_TargetAndHours_AreBoundConditions()
    {
        var db = new F4RecConnection { Scalar = 0m };

        await new AuditoriaRepository(new F4RecFactory(db), new F4ListLogger<AuditoriaRepository>(), new OnceWarningLatch())
            .ConsultarAsync(new AuditoriaFiltro(new DateTime(2026, 11, 20), new DateTime(2026, 11, 27), null, "USUARIO_CREADO", "Ana_%", 8, 12), 1, 10, default);

        const string where = " WHERE AUDI_FECHA >= :desde AND AUDI_FECHA < :hasta AND AUDI_TIPO = :tipo"
            + " AND LOWER(AUDI_OBJETIVO_CORREO) LIKE :objetivo ESCAPE '\\' AND EXTRACT(HOUR FROM AUDI_FECHA) BETWEEN :horaDesde AND :horaHasta";
        Assert.Equal("SELECT COUNT(*) FROM AUGE_AUDITORIA" + where, db.Commands[0].Sql);
        Assert.Contains(" FROM AUGE_AUDITORIA" + where + " ORDER BY AUDI_FECHA DESC, AUDI_ID DESC", db.Commands[1].Sql);
        Assert.Equal(("%ana\\_\\%%", 8, 12), (db.Commands[1].Binds["objetivo"], db.Commands[1].Binds["horaDesde"], db.Commands[1].Binds["horaHasta"]));
    }

    private static LogAccesoRepository LogRepository(F4RecConnection db)
        => new(new F4RecFactory(db), new F4ListLogger<LogAccesoRepository>(), new OnceWarningLatch());
}
