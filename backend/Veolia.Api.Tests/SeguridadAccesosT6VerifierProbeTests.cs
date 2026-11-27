using System.Text.RegularExpressions;
using Xunit;

namespace Veolia.Api.Tests;

// T6 verifier probe: every column the API reads or writes in the new security tables
// exists in the TARIFICADOR CREATE TABLE of its script (S1-S4 application compatibility).
public sealed class SeguridadAccesosT6VerifierProbeTests
{
    private static string Backend(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { AppContext.BaseDirectory, "..", "..", "..", ".." }.Concat(parts).ToArray()));

    private static string CreateBlock(string script, string table)
    {
        var start = script.IndexOf($"CREATE TABLE TARIFICADOR.{table} (", StringComparison.Ordinal);
        Assert.True(start >= 0, $"CREATE TABLE TARIFICADOR.{table} missing");
        var end = script.IndexOf("COMMENT ON TABLE", start, StringComparison.Ordinal);
        Assert.True(end > start, $"COMMENT ON TABLE after CREATE TABLE TARIFICADOR.{table} missing (end of the CREATE block)");
        return script[start..end];
    }

    [Theory]
    [InlineData("F4-T3-LOGACCESO.sql", "AUGE_LOGACCESO", "LOAC_", "Modules/Auth/LogAcceso/LogAccesoRepository.cs")]
    [InlineData("F5-T4-AUDITORIA.sql", "AUGE_AUDITORIA", "AUDI_", "Modules/Auth/Auditoria/AuditoriaEscritura.cs")]
    [InlineData("F5-T4-AUDITORIA.sql", "AUGE_AUDITORIA", "AUDI_", "Modules/Auth/Auditoria/AuditoriaRepository.cs")]
    [InlineData("F2-T2-POLITICACLAVE.sql", "AUGE_POLITICACLAVE", "POCL_", "Modules/Auth/Seguridad/PoliticaClaveRepository.cs")]
    public void EveryColumnTheCodeUses_ExistsInTheTarificadorTable(string script, string table, string prefix, string source)
    {
        var create = CreateBlock(Backend("Veolia.Api", "Database", "SeguridadAccesos", script), table);
        var code = Backend(new[] { "Veolia.Api" }.Concat(source.Split('/')).ToArray());
        var used = Regex.Matches(code, $@"\b{prefix}[A-Z_]+\b").Select(m => m.Value).Distinct().ToList();
        Assert.NotEmpty(used);
        foreach (var column in used)
        {
            Assert.Matches(new Regex($@"\b{column}\s+(NUMBER|VARCHAR2|TIMESTAMP|DATE)"), create);
        }
    }

    [Theory]
    [InlineData("F4-T3-LOGACCESO.sql", "SAUGE_LOGACCESO", "Modules/Auth/LogAcceso/LogAccesoRepository.cs")]
    [InlineData("F5-T4-AUDITORIA.sql", "SAUGE_AUDITORIA", "Modules/Auth/Auditoria/AuditoriaEscritura.cs")]
    public void SequenceTheCodeUses_IsCreatedInTarificador(string script, string sequence, string source)
    {
        Assert.Contains($"{sequence}.NEXTVAL", Backend(new[] { "Veolia.Api" }.Concat(source.Split('/')).ToArray()));
        Assert.Contains($"CREATE SEQUENCE TARIFICADOR.{sequence} ", Backend("Veolia.Api", "Database", "SeguridadAccesos", script));
    }
}
