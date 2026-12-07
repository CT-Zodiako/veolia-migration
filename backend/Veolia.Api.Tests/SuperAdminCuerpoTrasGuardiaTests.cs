using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veolia.Api.Modules.Auth.ApiKeys;
using Veolia.Api.Modules.Auth.SegundoFactor;
using Veolia.Api.Modules.Auth.Seguridad;
using Veolia.Api.Modules.Auth.SuperAdmin;
using Veolia.Api.Modules.Auth.Usuarios;

namespace Veolia.Api.Tests;

/// <summary>
/// odd/tasks/apikeys.md L13 B1 (verifier, blocking) and A1. The superadmin POST endpoints (API keys and the
/// Superadministradores screen) read their body only after the superadmin guard: a non-superadmin (admin, plain user,
/// deactivated superadmin, unknown SISU_ID) sending a malformed body — broken JSON, wrong JSON types or text/plain —
/// gets the guard's 403, never a 400/415 from model binding, and nothing behind the guard runs. A superadmin sending a
/// malformed body gets 400 with the Spanish <c>message</c> of the other validation errors.
/// </summary>
public sealed class SuperAdminCuerpoTrasGuardiaTests(SuperAdminCuerpoTrasGuardiaTests.Host host) : IClassFixture<SuperAdminCuerpoTrasGuardiaTests.Host>
{
    private const string NotSuperAdminMessage = "Acceso denegado: esta opción es exclusiva del superadministrador";
    private const string SolicitudInvalida = "La solicitud no tiene un formato válido";

    private static readonly string[] Rutas =
    [
        "/api/v1/auth/apikeys",
        "/api/v1/auth/apikeys/7/revocar",
        "/api/v1/auth/superadmin/otorgar",
        "/api/v1/auth/superadmin/retirar",
        "/api/v1/auth/superadmin/restablecerClave",
        "/api/v1/auth/superadmin/restablecerSegundoFactor",
        "/api/v1/auth/superadmin/desactivar",
        "/api/v1/auth/superadmin/reactivar",
        // odd/tasks/doble-factor-por-usuario.md T3 (S5).
        "/api/v1/auth/superadmin/activarDobleFactor",
        "/api/v1/auth/superadmin/desactivarDobleFactor",
        // odd/tasks/politica-clave-parametrizable.md T2 (S5).
        "/api/v1/auth/superadmin/desbloquear",
    ];

    // Broken JSON; valid JSON with the wrong types for every route's fields; a non-JSON content type.
    private static readonly (string Cuerpo, string Tipo)[] Cuerpos =
    [
        ("{", "application/json"),
        ("{\"cliente\":5,\"motivo\":7,\"sisuId\":\"x\",\"password\":5}", "application/json"),
        ("cliente=Acueducto&sisuId=44", "text/plain"),
    ];

    private const long SisuDesconocido = 987654;

    public static TheoryData<string, int, long> NoSuperAdmins()
    {
        var data = new TheoryData<string, int, long>();
        foreach (var ruta in Rutas)
        {
            for (var cuerpo = 0; cuerpo < Cuerpos.Length; cuerpo++)
            {
                foreach (var sisuId in new[] { TestJwt.AdminSisuId, TestJwt.NonAdminSisuId, TestJwt.InactiveSuperAdminSisuId, SisuDesconocido })
                {
                    data.Add(ruta, cuerpo, sisuId);
                }
            }
        }

        return data;
    }

    public static TheoryData<string, int> SuperAdminCuerpos()
    {
        var data = new TheoryData<string, int>();
        foreach (var ruta in Rutas)
        {
            for (var cuerpo = 0; cuerpo < Cuerpos.Length; cuerpo++)
            {
                data.Add(ruta, cuerpo);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(NoSuperAdmins))]
    public async Task NonSuperAdmin_MalformedBody_Gets403_AndNothingBehindTheGuardRuns(string ruta, int cuerpo, long sisuId)
    {
        var antes = host.Llamadas.Count;

        var response = await PostAsync(ruta, Cuerpos[cuerpo], TestJwt.Build(sisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotSuperAdminMessage, await MessageAsync(response));
        Assert.Equal(antes, host.Llamadas.Count);
    }

    [Theory]
    [MemberData(nameof(SuperAdminCuerpos))]
    public async Task SuperAdmin_MalformedBody_Gets400WithASpanishMessage_AndNothingRuns(string ruta, int cuerpo)
    {
        var antes = host.Llamadas.Count;

        var response = await PostAsync(ruta, Cuerpos[cuerpo], TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(SolicitudInvalida, await MessageAsync(response));
        Assert.Equal(antes, host.Llamadas.Count);
    }

    // Preserved: an empty body (or JSON null) is still "no body", so each route keeps its missing-field message.
    [Theory]
    [InlineData("/api/v1/auth/superadmin/otorgar", "")]
    [InlineData("/api/v1/auth/superadmin/retirar", "null")]
    [InlineData("/api/v1/auth/superadmin/restablecerClave", "")]
    [InlineData("/api/v1/auth/superadmin/restablecerSegundoFactor", "{}")]
    [InlineData("/api/v1/auth/superadmin/desactivar", "")]
    [InlineData("/api/v1/auth/superadmin/reactivar", "null")]
    public async Task SuperAdmin_EmptyBody_KeepsTheMissingUserMessage(string ruta, string cuerpo)
    {
        var antes = host.Llamadas.Count;

        var response = await PostAsync(ruta, (cuerpo, "application/json"), TestJwt.BuildModoSuperAdmin());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(SuperAdminMensajes.UsuarioObligatorio, await MessageAsync(response));
        Assert.Equal(antes, host.Llamadas.Count);
    }

    // odd/tasks/politica-clave-parametrizable.md T2b (L7): desbloquearUsuario (users screen) follows the same rule with the
    // user-admin guard: a caller without menu 204 sending a malformed body gets that guard's 403 and nothing runs; an admin
    // sending one gets 400 with the same Spanish message; an empty body keeps the missing-user message.
    private const string DesbloquearUsuario = "/api/v1/auth/desbloquearUsuario";
    private const string NotAdminMessage = "No tiene permisos para administrar usuarios";

    // Broken JSON; the wrong JSON type for its id; a non-JSON content type.
    private static readonly (string Cuerpo, string Tipo)[] CuerposDesbloqueo =
    [
        ("{", "application/json"),
        ("{\"id\":\"x\"}", "application/json"),
        ("id=44", "text/plain"),
    ];

    public static TheoryData<int, long> NoAdmins()
    {
        var data = new TheoryData<int, long>();
        for (var cuerpo = 0; cuerpo < CuerposDesbloqueo.Length; cuerpo++)
        {
            foreach (var sisuId in new[] { TestJwt.NonAdminSisuId, SisuDesconocido })
            {
                data.Add(cuerpo, sisuId);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(NoAdmins))]
    public async Task DesbloquearUsuario_NonAdmin_MalformedBody_Gets403_AndNothingRuns(int cuerpo, long sisuId)
    {
        var antes = host.Llamadas.Count;

        var response = await PostAsync(DesbloquearUsuario, CuerposDesbloqueo[cuerpo], TestJwt.Build(sisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(NotAdminMessage, await MessageAsync(response));
        Assert.Equal(antes, host.Llamadas.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task DesbloquearUsuario_Admin_MalformedBody_Gets400WithASpanishMessage_AndNothingRuns(int cuerpo)
    {
        var antes = host.Llamadas.Count;

        var response = await PostAsync(DesbloquearUsuario, CuerposDesbloqueo[cuerpo], TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(SolicitudInvalida, await MessageAsync(response));
        Assert.Equal(antes, host.Llamadas.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task DesbloquearUsuario_Admin_EmptyBody_KeepsTheMissingUserMessage(string cuerpo)
    {
        var antes = host.Llamadas.Count;

        var response = await PostAsync(DesbloquearUsuario, (cuerpo, "application/json"), TestJwt.Build(TestJwt.AdminSisuId, idSistema: 1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Debe indicar el usuario (id)", await MessageAsync(response));
        Assert.Equal(antes, host.Llamadas.Count);
    }

    [Fact]
    public void Messages_AreTheSameSpanishText()
    {
        Assert.Equal(SolicitudInvalida, ApiKeysMensajes.SolicitudInvalida);
        Assert.Equal(SolicitudInvalida, SuperAdminMensajes.SolicitudInvalida);
    }

    private async Task<HttpResponseMessage> PostAsync(string ruta, (string Cuerpo, string Tipo) cuerpo, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ruta) { Content = new StringContent(cuerpo.Cuerpo, Encoding.UTF8, cuerpo.Tipo) };
        request.Headers.Add("x-access-token", token);
        return await host.Client.SendAsync(request);
    }

    private static async Task<string?> MessageAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        return json.RootElement.TryGetProperty("message", out var message) ? message.GetString() : $"(sin message) {text}";
    }

    /// <summary>The auth smoke host with every dependency behind the guards replaced by a recorder that fails if called.</summary>
    public sealed class Host : IDisposable
    {
        private readonly AuthApiSmokeFactory smoke = new();
        private readonly WebApplicationFactory<Program> factory;

        public Host()
        {
            factory = smoke.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                Reemplazar<IApiKeysRepository>(services);
                Reemplazar<ISuperAdminPerfilRepository>(services);
                Reemplazar<ISegundoFactorService>(services);
                Reemplazar<IPoliticaClaveRepository>(services);
                Reemplazar<ICuentaDesbloqueoRepository>(services);
            }));
            Client = factory.CreateClient();
        }

        internal HttpClient Client { get; }

        internal ConcurrentQueue<string> Llamadas { get; } = new();

        private void Reemplazar<T>(IServiceCollection services) where T : class
        {
            services.RemoveAll<T>();
            services.AddSingleton(Grabadora<T>.Crear(Llamadas));
        }

        public void Dispose()
        {
            factory.Dispose();
            smoke.Dispose();
        }
    }
}

/// <summary>Records every call to <typeparamref name="T"/> and throws: these tests prove nothing behind the guard is reached.</summary>
public class Grabadora<T> : DispatchProxy where T : class
{
    private ConcurrentQueue<string> llamadas = new();

    internal static T Crear(ConcurrentQueue<string> llamadas)
    {
        var proxy = Create<T, Grabadora<T>>();
        ((Grabadora<T>)(object)proxy).llamadas = llamadas;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        llamadas.Enqueue($"{typeof(T).Name}.{targetMethod?.Name}");
        throw new InvalidOperationException($"{typeof(T).Name}.{targetMethod?.Name} must not be reached");
    }
}
