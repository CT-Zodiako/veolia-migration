using System.Data;
using System.Data.Common;
using Microsoft.Extensions.Logging.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Veolia.Api.Infrastructure.Data;
using Veolia.Api.Modules.Auth.SuperAdmin;

namespace Veolia.Api.Modules.Auth.Usuarios;

/// <summary>odd/tasks/politica-clave-parametrizable.md T2 (S5): outcome of an unlock from the users screen.</summary>
public enum DesbloqueoResultado
{
    Desbloqueado,
    NoBloqueado,
    UsuarioNoEncontrado,
    /// <summary>T2b (L7): F9-T2-SISU_BLOQUEO.sql not applied (ORA-00904 on the lockout columns); nothing written.</summary>
    BloqueoNoDisponible
}

/// <summary>
/// odd/tasks/politica-clave-parametrizable.md T2 (S5, "Solo manual por el admin"): the manual unlock of an account locked by
/// failed passwords (Login/CuentaBloqueo). Each one runs in one transaction with the locks and checks of its screen, then
/// the shared write and audit row (<see cref="UsuarioEscritura.DesbloquearAsync"/>). T2b (L7): before F9-T2 (ORA-00904 on
/// the lockout columns) the outcome is BloqueoNoDisponible and nothing is written.
/// </summary>
public interface ICuentaDesbloqueoRepository
{
    /// <summary>Usuarios (admins): any account but a superadmin one, which throws <see cref="SuperAdminProtegidoException"/> (L17).</summary>
    Task<DesbloqueoResultado> DesbloquearUsuarioAsync(long objetivoSisuId, long actorSisuId, CancellationToken cancellationToken);

    /// <summary>Superadministradores: another superadmin account only (T8b rule: the actor re-checked on the locked rows).</summary>
    Task<CuentaSuperAdminResultado> DesbloquearSuperAdminAsync(long objetivoSisuId, long actorSisuId, CancellationToken cancellationToken);
}

public sealed class CuentaDesbloqueoRepository(IOracleConnectionFactory connectionFactory, ILogger<CuentaDesbloqueoRepository> logger) : ICuentaDesbloqueoRepository
{
    public CuentaDesbloqueoRepository(IOracleConnectionFactory connectionFactory)
        : this(connectionFactory, NullLogger<CuentaDesbloqueoRepository>.Instance)
    {
    }

    public async Task<DesbloqueoResultado> DesbloquearUsuarioAsync(long objetivoSisuId, long actorSisuId, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        if (!await SuperAdminProteccion.ExigirPermisoSobreObjetivoAsync(connection, transaction, objetivoSisuId, cancellationToken))
        {
            return DesbloqueoResultado.UsuarioNoEncontrado;
        }

        switch (await DesbloquearAsync(connection, transaction, objetivoSisuId, actorSisuId, cancellationToken))
        {
            case null:
                return DesbloqueoResultado.BloqueoNoDisponible;
            case false:
                return DesbloqueoResultado.NoBloqueado;
        }

        transaction.Commit();
        return DesbloqueoResultado.Desbloqueado;
    }

    // Same lock order and checks as the password reset of another superadmin account (SuperAdminPerfilRepository).
    public async Task<CuentaSuperAdminResultado> DesbloquearSuperAdminAsync(long objetivoSisuId, long actorSisuId, CancellationToken cancellationToken)
    {
        using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        var (rechazo, _, _) = await SuperAdminPerfilRepository.BloquearCuentaAsync(connection, transaction, objetivoSisuId, actorSisuId, cancellationToken);
        if (rechazo is not null)
        {
            return rechazo.Value;
        }

        // S5: a superadmin account is unlocked by another superadmin.
        if (objetivoSisuId == actorSisuId)
        {
            return CuentaSuperAdminResultado.MismaCuenta;
        }

        switch (await DesbloquearAsync(connection, transaction, objetivoSisuId, actorSisuId, cancellationToken))
        {
            case null:
                return CuentaSuperAdminResultado.BloqueoNoDisponible;
            case false:
                return CuentaSuperAdminResultado.SinCambio;
        }

        transaction.Commit();
        return CuentaSuperAdminResultado.Aplicado;
    }

    // ORA-00904 "invalid identifier".
    private const int InvalidIdentifierOraCode = 904;

    // T2b (L7): the shared unlock; null when the F9-T2 columns are missing (the caller's transaction is not committed).
    private async Task<bool?> DesbloquearAsync(IDbConnection connection, IDbTransaction transaction, long objetivoSisuId, long actorSisuId, CancellationToken cancellationToken)
    {
        try
        {
            return await UsuarioEscritura.DesbloquearAsync(connection, transaction, objetivoSisuId, actorSisuId, logger, cancellationToken);
        }
        catch (OracleException ex) when (ex.Number == InvalidIdentifierOraCode)
        {
            return null;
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
}
