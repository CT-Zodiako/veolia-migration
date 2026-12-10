using System.Text.RegularExpressions;
using Xunit;

namespace Veolia.Api.Tests;

// T6 verifier probe, moved to the T7 layout (L35): every column the API reads or writes in the new security tables
// exists in the VEOLIA_SEG CREATE TABLE of its script, the API keeps unqualified names that TARIFICADOR resolves
// through same-name synonyms, and every DML verb it uses is covered by TARIFICADOR's grant (S1-S4 compatibility).
public sealed class SeguridadAccesosT6VerifierProbeTests
{
    private static string Backend(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { AppContext.BaseDirectory, "..", "..", "..", ".." }.Concat(parts).ToArray()));

    private static string Script(string name) => Backend("Veolia.Api", "Database", "SeguridadAccesos", name);

    private static string Source(string source) => Backend(new[] { "Veolia.Api" }.Concat(source.Split('/')).ToArray());

    private static string CreateBlock(string script, string table)
    {
        var start = script.IndexOf($"CREATE TABLE VEOLIA_SEG.{table} (", StringComparison.Ordinal);
        Assert.True(start >= 0, $"CREATE TABLE VEOLIA_SEG.{table} missing");
        var end = script.IndexOf("COMMENT ON TABLE", start, StringComparison.Ordinal);
        Assert.True(end > start, $"COMMENT ON TABLE after CREATE TABLE VEOLIA_SEG.{table} missing (end of the CREATE block)");
        return script[start..end];
    }

    [Theory]
    [InlineData("F4-T3-LOGACCESO.sql", "AUGE_LOGACCESO", "LOAC_", "Modules/Auth/LogAcceso/LogAccesoRepository.cs")]
    [InlineData("F5-T4-AUDITORIA.sql", "AUGE_AUDITORIA", "AUDI_", "Modules/Auth/Auditoria/AuditoriaEscritura.cs")]
    [InlineData("F5-T4-AUDITORIA.sql", "AUGE_AUDITORIA", "AUDI_", "Modules/Auth/Auditoria/AuditoriaRepository.cs")]
    // AUGE_POLITICACLAVE: its columns come from F2 and F9 (politica-clave-parametrizable T1), checked by
    // SeguridadAccesosPoliticaClaveCantidadesScriptTests.EveryColumnTheRepositoryUses_ExistsInF2OrIsAddedByF9.
    public void EveryColumnTheCodeUses_ExistsInTheVeoliaSegTable(string script, string table, string prefix, string source)
    {
        var create = CreateBlock(Script(script), table);
        var code = Source(source);
        var used = Regex.Matches(code, $@"\b{prefix}[A-Z_]+\b").Select(m => m.Value).Distinct().ToList();
        Assert.NotEmpty(used);
        foreach (var column in used)
        {
            Assert.Matches(new Regex($@"\b{column}\s+(NUMBER|VARCHAR2|TIMESTAMP|DATE)"), create);
        }
    }

    // The API code does not change: unqualified names resolve, under CURRENT_SCHEMA = TARIFICADOR, through the
    // TARIFICADOR synonyms; every UPDATE or DELETE the code runs on the table must be covered by the grant.
    [Theory]
    [InlineData("F4-T3-LOGACCESO.sql", "AUGE_LOGACCESO", "SELECT, INSERT", "Modules/Auth/LogAcceso/LogAccesoRepository.cs")]
    [InlineData("F5-T4-AUDITORIA.sql", "AUGE_AUDITORIA", "SELECT, INSERT", "Modules/Auth/Auditoria/AuditoriaEscritura.cs")]
    [InlineData("F5-T4-AUDITORIA.sql", "AUGE_AUDITORIA", "SELECT, INSERT", "Modules/Auth/Auditoria/AuditoriaRepository.cs")]
    [InlineData("F2-T2-POLITICACLAVE.sql", "AUGE_POLITICACLAVE", "SELECT, INSERT, UPDATE", "Modules/Auth/Seguridad/PoliticaClaveRepository.cs")]
    public void CodeUsesUnqualifiedNames_ResolvedBySynonym_WithinTheGrant(string script, string table, string grant, string source)
    {
        var sql = Regex.Replace(Script(script), @"\s+", " ");
        var code = Source(source);

        Assert.Contains(table, code);
        Assert.DoesNotContain("VEOLIA_SEG", code);
        Assert.DoesNotContain($"TARIFICADOR.{table}", code);
        Assert.Contains($"CREATE OR REPLACE SYNONYM TARIFICADOR.{table} FOR VEOLIA_SEG.{table};", sql);
        Assert.Contains($"GRANT {grant} ON VEOLIA_SEG.{table} TO TARIFICADOR;", sql);

        foreach (var verb in new[] { "UPDATE", "DELETE" })
        {
            if (Regex.IsMatch(code, $@"\b{verb}\s+(FROM\s+)?{table}\b"))
            {
                Assert.Contains(verb, grant);
            }
        }
    }

    [Theory]
    [InlineData("F4-T3-LOGACCESO.sql", "SAUGE_LOGACCESO", "Modules/Auth/LogAcceso/LogAccesoRepository.cs")]
    [InlineData("F5-T4-AUDITORIA.sql", "SAUGE_AUDITORIA", "Modules/Auth/Auditoria/AuditoriaEscritura.cs")]
    public void SequenceTheCodeUses_IsCreatedInVeoliaSeg_AndReachableFromTarificador(string script, string sequence, string source)
    {
        var sql = Regex.Replace(Script(script), @"\s+", " ");

        Assert.Contains($"{sequence}.NEXTVAL", Source(source));
        Assert.Contains($"CREATE SEQUENCE VEOLIA_SEG.{sequence} ", sql);
        Assert.Contains($"GRANT SELECT ON VEOLIA_SEG.{sequence} TO TARIFICADOR;", sql);
        Assert.Contains($"CREATE OR REPLACE SYNONYM TARIFICADOR.{sequence} FOR VEOLIA_SEG.{sequence};", sql);
    }
}
