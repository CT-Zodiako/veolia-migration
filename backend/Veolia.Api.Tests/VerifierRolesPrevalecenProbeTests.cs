using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Veolia.Api.Infrastructure.Auth;
using Veolia.Api.Modules.Auth.Menu;
using Veolia.Api.Modules.Auth.Roles;

namespace Veolia.Api.Tests;

/// <summary>Independent verifier probes for odd/tasks/roles-prevalecen.md S2-S6, S4 as rewritten by L14 (SQLite copy, no Oracle).</summary>
public sealed class VerifierRolesPrevalecenProbeTests : IDisposable
{
    private readonly MenuDb db = new();
    public void Dispose() => db.Dispose();

    private Task<IReadOnlyList<long>> Menu(long sisuId, int sistema = 1)
        => new MenuRepository(db.Factory).GetUserMenuAsync(sisuId, sistema, CancellationToken.None);

    private List<long> Activos(long sisuId)
    {
        using var c = db.Factory.CreateConnection();
        return c.Query<long>("SELECT MENU_ID FROM AUGE_USUAMENU WHERE SISU_ID = :sisuId AND USME_ESTADO = 1 ORDER BY MENU_ID", new { sisuId }).ToList();
    }

    private int Desactivar(long sisuId)
    {
        using var c = db.Factory.CreateConnection();
        return c.Execute(RolesRepository.DesactivarMenusFueraDeRolesSql, new { sisuId });
    }

    // S4: an active role whose only option is an INACTIVE menu (299) still prevails: nothing effective, every
    // individual row deactivated on assignment.
    [Fact]
    public async Task S4_ActiveRoleWithOnlyInactiveMenuOption_LeavesNothing()
    {
        db.Directo(1, 100).Directo(1, 202).Rol(10, activo: true, 299).Asignar(1, 10);
        Assert.Empty(await Menu(1));
        Assert.Equal(2, Desactivar(1));
        Assert.Empty(Activos(1));
    }

    // S3: an inactive role = no role, in every system.
    [Fact]
    public async Task S3_InactiveRole_IndividualPermissionsApply()
    {
        db.Directo(1, 100).Directo(1, 202).Directo(1, 301).Rol(10, activo: false, 201, 301).Asignar(1, 10);
        Assert.Equal([100L, 202L], await Menu(1));
        Assert.Equal([301L], await Menu(1, 3));
    }

    // S3/S4: several active roles are united; individual rows add nothing in any system (3: the roles have no options).
    [Fact]
    public async Task S3_SeveralRoles_United_IndividualAddsNothingAnywhere()
    {
        db.Directo(1, 202).Directo(1, 301).Rol(10, activo: true, 100).Rol(11, activo: true, 201, 204).Asignar(1, 10).Asignar(1, 11);
        Assert.Equal([100L, 201L, 204L], await Menu(1));
        Assert.Empty(await Menu(1, 3));
    }

    // S6: admin 204 follows the role through IsAdminAsync.
    [Theory]
    [InlineData(true, 100L, false)]   // active role of system 1 without 204 removes the direct 204
    [InlineData(true, 301L, false)]   // role only of system 3: removes the direct 204 of system 1 too (S4)
    [InlineData(false, 100L, true)]   // inactive role = no role
    [InlineData(true, 204L, true)]    // role with 204
    public async Task S6_Admin204_FollowsTheRole(bool activo, long item, bool admin)
    {
        db.Directo(7, 204).Rol(10, activo, item).Asignar(7, 10);
        Assert.Equal(admin, await new UserAdminAuthorization(new MenuRepository(db.Factory)).IsAdminAsync(7, CancellationToken.None));
    }

    // S2 + removal: assign, deactivate, remove the link -> only the individual rows that were role options survive, in
    // every system (301 of system 3 is gone too).
    [Fact]
    public async Task S2_RemovalRestoresNothing_RowsThatWereRoleOptionsSurvive()
    {
        db.Directo(5, 100).Directo(5, 202).Directo(5, 204).Directo(5, 301).Directo(6, 204).Rol(10, activo: true, 100, 201).Asignar(5, 10);
        Assert.Equal(3, Desactivar(5));
        db.Ejecutar("DELETE FROM AUGE_USUAROL WHERE SISU_ID = 5 AND ROL_ID = 10");
        Assert.Equal([100L], await Menu(5));
        Assert.Empty(await Menu(5, 3));
        Assert.Equal([204L], Activos(6));
    }

    // S2: a user without roles is never touched by the deactivation statement.
    [Fact]
    public void S2_UserWithoutRoles_NothingDeactivated()
    {
        db.Directo(5, 100).Directo(5, 204).Rol(10, activo: true, 100).Asignar(6, 10);
        Assert.Equal(0, Desactivar(5));
        Assert.Equal([100L, 204L], Activos(5));
    }

    // Contract kept (L14: harmless, no longer used to decide locking): `sistemas` of GET roles/usuarios/{id} = MENU_SISTEMA
    // of the role's ACTIVE options (inactive 299 excluded).
    [Fact]
    public async Task S4_RolesDeUsuario_Sistemas_OnlyActiveOptions()
    {
        db.Ejecutar("CREATE TABLE AUGE_SISUSUARIO (SISU_ID INTEGER PRIMARY KEY, SISU_SUPERADMIN INTEGER)");
        db.Ejecutar("INSERT INTO AUGE_SISUSUARIO VALUES (5, 0)");
        db.Rol(10, activo: true, 299, 301).Rol(11, activo: false, 100).Rol(12, activo: true).Asignar(5, 10).Asignar(5, 11).Asignar(5, 12);
        db.Ejecutar("ALTER TABLE AUGE_ROL ADD COLUMN ROL_DESCRIPCION TEXT");
        var roles = await new RolesRepository(db.Factory, NullLogger<RolesRepository>.Instance).RolesDeUsuarioAsync(5, CancellationToken.None);
        var porId = roles!.ToDictionary(r => r.Id);
        Assert.Equal([3], porId[10].Sistemas);
        Assert.Equal([1], porId[11].Sistemas);
        Assert.Empty(porId[12].Sistemas);
    }
}
