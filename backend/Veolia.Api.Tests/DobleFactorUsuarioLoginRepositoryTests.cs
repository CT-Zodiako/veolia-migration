using System.Data;
using Microsoft.Extensions.Configuration;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/doble-factor-por-usuario.md T2 (S6): LoginRepository reads SISU_DOBLEFACTOR with the same user row as the
/// password check. Only an exact 0 turns the second factor off; a missing, null or unreadable value keeps it required
/// (fail closed). The column never reaches the login response.
/// </summary>
public sealed class DobleFactorUsuarioLoginRepositoryTests
{
    private static readonly string Pass = TestPasswords.Compliant();
    private static readonly string Hash = BCrypt.Net.BCrypt.HashPassword(Pass, workFactor: 4);
    private static readonly string WrongPass = TestPasswords.Compliant(14);

    [Fact]
    public async Task UserLookup_ReadsTheFlagInTheSameQuery()
    {
        var db = new F4RecConnection();

        await Repository(db).ValidarCredencialesDobleFactorAsync("ana@veolia.com", Pass, default);

        var (sql, binds) = Assert.Single(db.Commands);
        // politica-clave-parametrizable T2 (S4): the lockout state is read with the same row too.
        Assert.Contains("SISU_DOBLEFACTOR, SISU_INTENTOS_FALLIDOS, SISU_BLOQUEADO FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO) = LOWER(:correo)", sql);
        Assert.Equal("ana@veolia.com", binds["correo"]);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task ValidCredentials_ReportTheFlag_AndTheSameValidation(int bandera, bool requerido)
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(User(bandera));
        db.Results.Enqueue(Sistema());

        var resultado = await Repository(db).ValidarCredencialesDobleFactorAsync("ana@veolia.com", Pass, default);

        Assert.Equal(requerido, resultado.DobleFactorRequerido);
        Assert.Equal((null, 55L, "ana@veolia.com"), (resultado.Validacion.Motivo, resultado.Validacion.SisuIdIntento, resultado.Validacion.Correo));
        var sistema = Assert.IsType<Dictionary<string, object?>>(Assert.Single(resultado.Validacion.Sistemas!));
        Assert.Equal(1m, sistema["SIST_ID"]);
    }

    [Fact]
    public async Task MissingOrNullFlag_MeansRequired()
    {
        var sinColumna = new F4RecConnection();
        sinColumna.Results.Enqueue(User(null, conColumna: false));
        sinColumna.Results.Enqueue(Sistema());
        var nulo = new F4RecConnection();
        nulo.Results.Enqueue(User(null));
        nulo.Results.Enqueue(Sistema());

        Assert.True((await Repository(sinColumna).ValidarCredencialesDobleFactorAsync("ana@veolia.com", Pass, default)).DobleFactorRequerido);
        Assert.True((await Repository(nulo).ValidarCredencialesDobleFactorAsync("ana@veolia.com", Pass, default)).DobleFactorRequerido);
    }

    [Fact]
    public async Task RejectedCredentials_SameReasonAsValidarCredenciales_NoSystems()
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(User(0));
        var dbInexistente = new F4RecConnection();

        var clave = await Repository(db).ValidarCredencialesDobleFactorAsync("ana@veolia.com", WrongPass, default);
        var inexistente = await Repository(dbInexistente).ValidarCredencialesDobleFactorAsync("nadie@veolia.com", Pass, default);

        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.ClaveIncorrecta, 55), clave.Validacion);
        Assert.Equal(new ValidacionCredencialesResult(null, LoginMotivoFallo.UsuarioInexistente, null), inexistente.Validacion);
        Assert.Single(db.Commands);
    }

    // PRESERVE: ValidarCredencialesAsync keeps its result; the flag is never part of the login response.
    [Fact]
    public async Task ValidarCredenciales_AndLogin_KeepTheirContract_WithoutTheFlag()
    {
        var dbValidar = new F4RecConnection();
        dbValidar.Results.Enqueue(User(0));
        dbValidar.Results.Enqueue(Sistema());
        var dbLogin = new F4RecConnection();
        dbLogin.Results.Enqueue(User(0));
        dbLogin.Results.Enqueue(Sistema());

        var validacion = await Repository(dbValidar).ValidarCredencialesAsync("ana@veolia.com", Pass, default);
        var login = Assert.IsType<LoginRepositoryResult>(await Repository(dbLogin).LoginAsync("ana@veolia.com", Pass, 1, default));

        Assert.Equal((null, 55L, "ana@veolia.com"), (validacion.Motivo, validacion.SisuIdIntento, validacion.Correo));
        Assert.Single(validacion.Sistemas!);
        Assert.Equal(LoginOutcomeKind.Success, login.Kind);
        var usuario = Assert.IsType<Dictionary<string, object?>>(login.Usuario);
        Assert.Equal(["SISU_ID", "SISU_NOMBRE", "SISU_APELLIDO", "SISU_CORREO", "SISU_ESTADO"], usuario.Keys.ToArray());
    }

    // T3b (native review R1-001/R3-002 of T3): POST login reports the flag read with its own password check, with the
    // same fail-closed reading, so the controller can refuse a proof minted without second factor once the flag is on.
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(null, true)]
    public async Task Login_ReportsTheFlagItRead_OnSuccessAndOnInvalidSystem(int? bandera, bool requerido)
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(User(bandera));
        db.Results.Enqueue(Sistema());
        var sinSistema = new F4RecConnection();
        sinSistema.Results.Enqueue(User(bandera));

        var login = Assert.IsType<LoginRepositoryResult>(await Repository(db).LoginAsync("ana@veolia.com", Pass, 1, default));
        var invalido = Assert.IsType<LoginRepositoryResult>(await Repository(sinSistema).LoginAsync("ana@veolia.com", Pass, 9, default));

        Assert.Equal((LoginOutcomeKind.Success, requerido), (login.Kind, login.DobleFactorRequerido));
        Assert.Equal((LoginOutcomeKind.InvalidSystem, requerido), (invalido.Kind, invalido.DobleFactorRequerido));
    }

    private static LoginRepository Repository(F4RecConnection db)
        => new(new F4RecFactory(db), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret })
            .Build());

    private static DataTable User(int? bandera, bool conColumna = true)
    {
        var table = new DataTable();
        table.Columns.Add("SISU_ID", typeof(decimal));
        table.Columns.Add("SISU_NOMBRE", typeof(string));
        table.Columns.Add("SISU_APELLIDO", typeof(string));
        table.Columns.Add("SISU_CORREO", typeof(string));
        table.Columns.Add("SISU_PASS", typeof(string));
        table.Columns.Add("SISU_ESTADO", typeof(decimal));
        if (conColumna)
        {
            table.Columns.Add("SISU_DOBLEFACTOR", typeof(decimal));
            table.Rows.Add(55m, "Ana", "Pérez", "ana@veolia.com", Hash, 1m, bandera is { } b ? (decimal)b : DBNull.Value);
        }
        else
        {
            table.Rows.Add(55m, "Ana", "Pérez", "ana@veolia.com", Hash, 1m);
        }

        return table;
    }

    private static DataTable Sistema()
    {
        var table = new DataTable();
        table.Columns.Add("SIST_ID", typeof(decimal));
        table.Columns.Add("SIST_NOMBRE", typeof(string));
        table.Rows.Add(1m, "Regulator");
        return table;
    }
}
