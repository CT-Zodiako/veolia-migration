using Microsoft.Extensions.Configuration;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Login;
using Veolia.Api.Modules.Auth.SegundoFactor;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T3 (S6): the forced-change token issued by validate-credentials when the typed
/// (correct) password does not comply with the policy. Short-lived, single use, bound to its user by a server-side record
/// (a correct signature alone is never enough), and never a session token, a second-factor step or a second-factor proof.
/// </summary>
public sealed class CambioClaveSesionesTests
{
    private static readonly DateTime Inicio = new(2026, 12, 7, 12, 0, 0);

    private static (CambioClaveSesiones Cambios, SegundoFactorReloj Reloj, IConfiguration Configuracion) Nuevas()
    {
        var reloj = new SegundoFactorReloj(Inicio);
        var configuracion = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:JwtSecret"] = TestJwt.Secret }).Build();
        return (new CambioClaveSesiones(configuracion, reloj), reloj, configuracion);
    }

    [Fact]
    public void Token_IsBoundToItsUser_SingleUse_AndNeverASessionToken()
    {
        var (cambios, _, _) = Nuevas();

        var token = cambios.Emitir(101);

        Assert.Equal(101L, cambios.Leer(token));
        Assert.Equal(101L, cambios.Leer(token)); // reading spends nothing
        Assert.False(cambios.Consumir(token, 202)); // another user cannot spend it
        Assert.Equal(101L, cambios.Leer(token));
        Assert.True(cambios.Consumir(token, 101));
        Assert.False(cambios.Consumir(token, 101));
        Assert.Null(cambios.Leer(token));
        Assert.False(AuthTokenContextAccessor.TryRead(token, out _));
        Assert.False(AuthJwt.HasValidSignature(token, TestJwt.Secret));
        Assert.True(AuthJwtProposito.TieneProposito(token));
        Assert.Equal(300, CambioClaveSesiones.VigenciaSegundos);
    }

    [Fact]
    public void Token_Expires_AfterFiveMinutes()
    {
        var (cambios, reloj, _) = Nuevas();
        var token = cambios.Emitir(101);

        reloj.Avanzar(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Equal(101L, cambios.Leer(token));

        reloj.Avanzar(TimeSpan.FromSeconds(1));
        Assert.Null(cambios.Leer(token));
        Assert.False(cambios.Consumir(token, 101));
    }

    // Forged, foreign-purpose or never-issued tokens are refused, and the real one still works afterwards.
    [Fact]
    public void ForgedOrForeignTokens_AreRefused()
    {
        var (cambios, reloj, configuracion) = Nuevas();
        var real = cambios.Emitir(101);
        var sesiones = new SegundoFactorSesiones(configuracion, reloj);
        var nuncaEmitido = AuthJwtProposito.Emitir(TestJwt.Secret, CambioClaveSesiones.Proposito,
            new Dictionary<string, object> { ["sub"] = 101L, ["jti"] = "inventado" }, reloj.GetUtcNow(), TimeSpan.FromMinutes(5));

        foreach (var falso in new[]
                 {
                     null, "", "no-es-un-token", TestJwt.Build(101), nuncaEmitido,
                     SegundoFactorPrueba.Comprobante(sesiones, 101),
                     sesiones.IniciarPaso(101, "ana@veolia.com", superAdmin: false)
                 })
        {
            Assert.Null(cambios.Leer(falso));
            Assert.False(cambios.Consumir(falso, 101));
        }

        // The change token is neither a second-factor proof nor a pending step.
        Assert.False(sesiones.ComprobanteValido(real, 101));
        Assert.Null(sesiones.LeerPaso(real));
        Assert.True(cambios.Consumir(real, 101));
    }

    // T3b (L10 item 3), T3c (L11 items 1, 2): a token claimed for a write that then stored nothing is given back (usable
    // again) with no replay mark; the mark comes only once a write committed or may have committed, keeps the token claimed
    // and lasts until it expires, so a retry after a lost answer can be recognised. Nothing else can claim it.
    [Fact]
    public void ClaimedToken_IsGivenBackUnmarked_AndIsMarkedOnlyOnceAWriteMayHaveCommitted()
    {
        var (cambios, reloj, _) = Nuevas();
        var token = cambios.Emitir(101);
        Assert.Null(cambios.DuenoTrasEscritura(token));
        Assert.False(cambios.MarcarEscritura(token, 101)); // only a claimed token is marked

        Assert.True(cambios.Consumir(token, 101));
        Assert.Null(cambios.Leer(token));
        Assert.Null(cambios.DuenoTrasEscritura(token)); // claimed is not written
        Assert.False(cambios.Devolver(token, 202)); // another user cannot give it back
        Assert.True(cambios.Devolver(token, 101));
        Assert.False(cambios.Devolver(token, 101)); // only a claimed token is given back

        Assert.Equal(101L, cambios.Leer(token));
        Assert.Null(cambios.DuenoTrasEscritura(token));
        Assert.True(cambios.Consumir(token, 101));
        Assert.False(cambios.MarcarEscritura(token, 202)); // another user cannot mark it
        Assert.True(cambios.MarcarEscritura(token, 101));
        Assert.Equal(101L, cambios.DuenoTrasEscritura(token));
        Assert.Null(cambios.Leer(token));
        Assert.False(cambios.Consumir(token, 101));

        reloj.Avanzar(TimeSpan.FromMinutes(5));
        Assert.Null(cambios.DuenoTrasEscritura(token));
        Assert.False(cambios.Devolver(token, 101));
        Assert.Null(cambios.DuenoTrasEscritura("no-es-un-token"));
    }

    // T3c (L11 item 4): revoking a user drops every token of that user (pending, claimed or marked), not other users' tokens.
    [Fact]
    public void RevocarDeUsuario_DropsEveryTokenOfThatUserOnly()
    {
        var (cambios, _, _) = Nuevas();
        var pendiente = cambios.Emitir(101);
        var marcado = cambios.Emitir(101);
        var ajeno = cambios.Emitir(202);
        Assert.True(cambios.Consumir(marcado, 101));
        Assert.True(cambios.MarcarEscritura(marcado, 101));

        cambios.RevocarDeUsuario(101);

        Assert.Null(cambios.Leer(pendiente));
        Assert.False(cambios.Consumir(pendiente, 101));
        Assert.Null(cambios.DuenoTrasEscritura(marcado));
        Assert.Equal(202L, cambios.Leer(ajeno));
    }

    // T3d (L12): a token issued without the second factor whose mark predates turning the second factor on is dropped, also
    // when it was issued after the activation; a mark taken after it, other users and tokens issued after a code are unaffected.
    [Fact]
    public void TokenWithoutSecondFactor_MarkedBeforeActivation_IsDropped_OthersAreNot()
    {
        var (cambios, _, _) = Nuevas();
        var marcaAntes = cambios.MarcaRevocacion();
        var ajeno = cambios.EmitirSinSegundoFactor(202, marcaAntes);

        cambios.RevocarDeUsuario(101);

        var tardio = cambios.EmitirSinSegundoFactor(101, marcaAntes); // request in flight during the activation
        Assert.Null(cambios.Leer(tardio));
        Assert.False(cambios.Consumir(tardio, 101));
        Assert.Null(cambios.DuenoTrasEscritura(tardio));

        var posterior = cambios.EmitirSinSegundoFactor(101, cambios.MarcaRevocacion());
        var conCodigo = cambios.Emitir(101);
        Assert.Equal(101L, cambios.Leer(posterior));
        Assert.Equal(101L, cambios.Leer(conCodigo));
        Assert.Equal(202L, cambios.Leer(ajeno));
        Assert.True(cambios.Consumir(posterior, 101));
        Assert.True(cambios.Consumir(conCodigo, 101));
        Assert.True(cambios.Consumir(ajeno, 202));
    }

    // T3b (L10 item 1): a second-factor step started for a password that must be changed never yields a proof; a valid code
    // completes it once, for the change only.
    [Fact]
    public void StepOfAPasswordToChange_NeverGivesAProof_AndCompletesOnceForTheChange()
    {
        var (_, reloj, configuracion) = Nuevas();
        var sesiones = new SegundoFactorSesiones(configuracion, reloj);

        var paso = sesiones.LeerPaso(sesiones.IniciarPaso(101, "ana@veolia.com", superAdmin: false, cambioClave: true))!;
        Assert.True(paso.CambioClave);
        Assert.Null(sesiones.Completar(paso));
        Assert.True(sesiones.CompletarParaCambioClave(paso));
        Assert.False(sesiones.CompletarParaCambioClave(paso));
        Assert.Null(sesiones.LeerPaso(sesiones.IniciarPaso(101, "ana@veolia.com", false, cambioClave: true) + "x"));

        // PRESERVE: a normal step gives its proof and is no change step.
        var normal = sesiones.LeerPaso(sesiones.IniciarPaso(101, "ana@veolia.com", false))!;
        Assert.False(normal.CambioClave);
        Assert.False(sesiones.CompletarParaCambioClave(normal));
        Assert.True(sesiones.ConsumirComprobante(sesiones.Completar(normal), 101));

        // A change step read in time but completed after its window gives nothing.
        var tarde = sesiones.LeerPaso(sesiones.IniciarPaso(101, "ana@veolia.com", false, cambioClave: true))!;
        reloj.Avanzar(TimeSpan.FromMinutes(5));
        Assert.False(sesiones.CompletarParaCambioClave(tarde));
    }
}
