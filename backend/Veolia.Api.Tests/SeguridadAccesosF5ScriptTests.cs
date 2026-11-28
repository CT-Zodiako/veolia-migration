using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// F5 versioned scripts (odd/tasks/seguridad.md S4, never executed by the tests): the user dates are
/// optional for existing rows and never invented (RF-F5-1, D10, RNF compatibilidad), and the audit table
/// is insert-only with the RF-F5-8 fields and indexes for the RF-F5-10 filters.
/// </summary>
public sealed class SeguridadAccesosF5ScriptTests
{
    private static string Script(string name) => Regex.Replace(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos", name)),
        @"\s+", " ");

    // Criterio D10: an existing user keeps a NULL creation date ("No disponible"); nothing is backfilled.
    [Fact]
    public void UserDates_AreNullableDates_WithoutDefaultOrBackfill()
    {
        var script = Script("F5-T4-SISU_FECHAS.sql");

        Assert.Contains("'ALTER TABLE TARIFICADOR.AUGE_SISUSUARIO ADD (' || p_columna || ' DATE)'", script);
        foreach (var column in new[] { "SISU_FECHA_CREACION", "SISU_FECHA_MODIFICACION", "SISU_FECHA_DESACTIVACION" })
        {
            Assert.Contains($"agregar('{column}',", script);
        }

        Assert.DoesNotContain("NOT NULL", script);
        Assert.DoesNotContain("DEFAULT", script);
        Assert.DoesNotMatch(@"(?i)\bUPDATE\s+(TARIFICADOR\.)?AUGE_SISUSUARIO\b", script);
    }

    // ALTER TABLE on the live AUGE_SISUSUARIO waits up to 30 s for in-flight transactions instead of failing at once (ORA-00054).
    [Fact]
    public void UserDates_WaitForDdlLock_RightAfterTheErrorHandler()
    {
        var script = Script("F5-T4-SISU_FECHAS.sql");

        Assert.Contains("WHENEVER SQLERROR EXIT SQL.SQLCODE ROLLBACK ALTER SESSION SET DDL_LOCK_TIMEOUT = 30;", script);
    }

    // RF-F5-8: who, target, change type, field, previous value, new value and date-time; no secret column.
    [Fact]
    public void AuditTable_HasTheRfF58Fields_AndNoSecretColumn()
    {
        var script = Script("F5-T4-AUDITORIA.sql");

        foreach (var column in new[] { "AUDI_FECHA TIMESTAMP", "AUDI_TIPO VARCHAR2", "AUDI_SISU_ACTOR NUMBER", "AUDI_ACTOR_CORREO", "AUDI_SISU_OBJETIVO NUMBER",
                     "AUDI_OBJETIVO_CORREO", "AUDI_CAMPO", "AUDI_VALOR_ANTERIOR VARCHAR2(4000)", "AUDI_VALOR_NUEVO VARCHAR2(4000)" })
        {
            Assert.Contains(column, script);
        }

        Assert.DoesNotContain("PASS", script.Replace("SISU_PASS", string.Empty), StringComparison.OrdinalIgnoreCase);
    }

    // RF-F5-10 / RNF rendimiento: date range, acting user and change type are indexed.
    [Fact]
    public void AuditTable_IndexesTheQueryFilters()
    {
        var script = Script("F5-T4-AUDITORIA.sql");

        Assert.Contains("CREATE INDEX VEOLIA_SEG.IX_AUDI_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (AUDI_FECHA)", script);
        Assert.Contains("CREATE INDEX VEOLIA_SEG.IX_AUDI_ACTOR_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (LOWER(AUDI_ACTOR_CORREO), AUDI_FECHA)", script);
        Assert.Contains("CREATE INDEX VEOLIA_SEG.IX_AUDI_TIPO_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (AUDI_TIPO, AUDI_FECHA)", script);
        Assert.Contains("CREATE INDEX VEOLIA_SEG.IX_AUDI_OBJETIVO_FECHA ON VEOLIA_SEG.AUGE_AUDITORIA (AUDI_SISU_OBJETIVO, AUDI_FECHA)", script);
    }

    // Regla: solo inserción — every UPDATE and every DELETE is rejected (no retention window defined, D9 only a reference).
    [Fact]
    public void AuditTable_TriggerRejectsEveryUpdateAndDelete()
    {
        var script = Script("F5-T4-AUDITORIA.sql");

        // T7 (L35): table and trigger live in VEOLIA_SEG; TARIFICADOR only gets a synonym and SELECT/INSERT.
        Assert.Contains("CREATE TABLE VEOLIA_SEG.AUGE_AUDITORIA (", script);
        Assert.Contains("CREATE OR REPLACE TRIGGER VEOLIA_SEG.TRG_AUDITORIA_SOLO_INSERCION BEFORE UPDATE OR DELETE ON VEOLIA_SEG.AUGE_AUDITORIA FOR EACH ROW BEGIN RAISE_APPLICATION_ERROR(", script);
        Assert.DoesNotContain("IF DELETING", script);
        Assert.Contains("GRANT SELECT, INSERT ON VEOLIA_SEG.AUGE_AUDITORIA TO TARIFICADOR;", script);
        Assert.Contains("CREATE OR REPLACE SYNONYM TARIFICADOR.AUGE_AUDITORIA FOR VEOLIA_SEG.AUGE_AUDITORIA;", script);
    }
}
