using System.Data;
using Microsoft.Extensions.Configuration;
using Veolia.Api.Modules.Auth;
using Veolia.Api.Modules.Auth.Login;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/superadmin-multisistema.md T1 (S4): the database side of the "Superadministrador" mode. ValidarUsuarioAsync
/// runs exactly the password/inactive checks of LoginAsync and never reads AUGE_USUASISTEMA (zero assigned systems is
/// fine); CorreoDelUsuarioAsync tells whether an e-mail is the active account of a SISU_ID.
/// </summary>
public sealed class LoginRepositoryModoSuperAdminTests
{
    private static readonly string Pass = TestPasswords.Compliant();
    private static readonly string Hash = BCrypt.Net.BCrypt.HashPassword(Pass, workFactor: 4);

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task ValidarUsuario_ValidCredentials_ReturnsTheUser_WithoutReadingSystems(int bandera, bool requerido)
    {
        var db = new F4RecConnection();
        db.Results.Enqueue(User(estado: 1, bandera));

        var resultado = await Repository(db).ValidarUsuarioAsync("ana@veolia.com", Pass, default);

        Assert.Equal((LoginOutcomeKind.Success, 55L, requerido, (object?)null, (string?)null),
            (resultado.Kind, resultado.SisuIdIntento!.Value, resultado.DobleFactorRequerido, resultado.Sistema, resultado.AuthToken));
        var usuario = Assert.IsType<Dictionary<string, object?>>(resultado.Usuario);
        Assert.Equal(["SISU_ID", "SISU_NOMBRE", "SISU_APELLIDO", "SISU_CORREO", "SISU_ESTADO"], usuario.Keys.ToArray());
        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Contains("FROM AUGE_SISUSUARIO WHERE LOWER(SISU_CORREO) = LOWER(:correo)", sql);
        Assert.Equal("ana@veolia.com", binds["correo"]);
    }

    [Fact]
    public async Task ValidarUsuario_WrongPasswordOrInactive_IsRejectedWithTheReason()
    {
        var clave = new F4RecConnection();
        clave.Results.Enqueue(User(estado: 1, 0));
        var inactivo = new F4RecConnection();
        inactivo.Results.Enqueue(User(estado: 0, 0));

        var conClave = await Repository(clave).ValidarUsuarioAsync("ana@veolia.com", TestPasswords.Compliant(14), default);
        var conInactivo = await Repository(inactivo).ValidarUsuarioAsync("ana@veolia.com", Pass, default);

        Assert.Equal((LoginOutcomeKind.InvalidCredentials, "Correo o contraseña inválida", LoginMotivoFallo.ClaveIncorrecta, 55L, (object?)null),
            (conClave.Kind, conClave.Message, conClave.Motivo!.Value, conClave.SisuIdIntento!.Value, conClave.Usuario));
        Assert.Equal((LoginOutcomeKind.InvalidCredentials, LoginMotivoFallo.UsuarioInactivo), (conInactivo.Kind, conInactivo.Motivo!.Value));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public async Task CorreoDelUsuario_MatchesTheActiveAccountOfTheId(int filas, bool esperado)
    {
        var db = new F4RecConnection { Scalar = (decimal)filas };

        var resultado = await Repository(db).CorreoDelUsuarioAsync(303, "Sara@Veolia.com", default);

        Assert.Equal(esperado, resultado);
        var (sql, binds) = Assert.Single(db.Commands);
        Assert.Equal("SELECT COUNT(1) FROM AUGE_SISUSUARIO WHERE SISU_ID = :sisuId AND LOWER(SISU_CORREO) = LOWER(:correo) AND SISU_ESTADO = 1", sql);
        Assert.Equal((303L, "Sara@Veolia.com"), (Convert.ToInt64(binds["sisuId"]), binds["correo"]));
    }

    private static LoginRepository Repository(F4RecConnection db)
        => new(new F4RecFactory(db), new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret })
            .Build());

    private static DataTable User(int estado, int bandera)
    {
        var table = new DataTable();
        table.Columns.Add("SISU_ID", typeof(decimal));
        table.Columns.Add("SISU_NOMBRE", typeof(string));
        table.Columns.Add("SISU_APELLIDO", typeof(string));
        table.Columns.Add("SISU_CORREO", typeof(string));
        table.Columns.Add("SISU_PASS", typeof(string));
        table.Columns.Add("SISU_ESTADO", typeof(decimal));
        table.Columns.Add("SISU_DOBLEFACTOR", typeof(decimal));
        table.Rows.Add(55m, "Ana", "Pérez", "ana@veolia.com", Hash, (decimal)estado, (decimal)bandera);
        return table;
    }
}
