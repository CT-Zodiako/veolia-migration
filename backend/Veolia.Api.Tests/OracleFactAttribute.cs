namespace Veolia.Api.Tests;

/// <summary>
/// Integration test against a real Oracle instance. Skipped unless VEOLIA_ORACLE_TESTS=1, so a
/// run without Oracle reports it as skipped instead of passing without asserting anything.
/// </summary>
public sealed class OracleFactAttribute : FactAttribute
{
    internal const string EnableVariable = "VEOLIA_ORACLE_TESTS";

    public OracleFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(EnableVariable) != "1")
        {
            Skip = $"Requires a reachable Oracle database; set {EnableVariable}=1 to run.";
        }
    }
}

/// <summary>
/// odd/tasks/seguridad.md T4b (L16): a real-Oracle test whose repository call changes an assignment, so it
/// writes AUGE_AUDITORIA rows that nobody can delete afterwards (F5 insert-only audit, trigger blocks
/// DELETE). It runs only against a disposable database: VEOLIA_ORACLE_TESTS=1 and
/// VEOLIA_ORACLE_AUDIT_DISPOSABLE=1.
/// </summary>
public sealed class OracleAuditoriaDesechableFactAttribute : FactAttribute
{
    internal const string DisposableVariable = "VEOLIA_ORACLE_AUDIT_DISPOSABLE";

    public OracleAuditoriaDesechableFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(OracleFactAttribute.EnableVariable) != "1"
            || Environment.GetEnvironmentVariable(DisposableVariable) != "1")
        {
            Skip = $"Writes insert-only AUGE_AUDITORIA rows that cannot be deleted (F5); run only against a disposable database with {OracleFactAttribute.EnableVariable}=1 and {DisposableVariable}=1.";
        }
    }
}
