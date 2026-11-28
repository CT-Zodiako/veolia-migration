using System.Text.RegularExpressions;

namespace Veolia.Api.Tests;

/// <summary>
/// F1 roles T2 independent verifier probe (odd/tasks/roles.md L3, L4), kept as a regression test. The existing DBeaver
/// parity tests compare object names and order only; this one compares the DDL text itself: every CREATE and COMMENT the
/// main script runs through EXECUTE IMMEDIATE is, statement for statement and in the same order, the plain statement of
/// dbeaver/F1-T2-ROLES.dbeaver.sql (the version the user actually ran, L6). It also pins two structural invariants on
/// both versions: every foreign key is the leading column(s) of an index of its table (no unindexed FK, so deleting a
/// role or a menu option never locks the whole child table) and no foreign key cascades or nulls on delete (RNF
/// retención, RF-F1-5).
/// </summary>
public sealed class SeguridadAccesosRolesParityProbeTests
{
    private static string Folder => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Veolia.Api", "Database", "SeguridadAccesos");

    private static string Executable(string text) => Regex.Replace(Regex.Replace(text, @"--[^\n]*", " "), @"\s+", " ").Trim();

    private static string MainScript() => Executable(File.ReadAllText(Path.Combine(Folder, "F1-T2-ROLES.sql")));

    private static string Dbeaver() => Executable(File.ReadAllText(Path.Combine(Folder, "dbeaver", "F1-T2-ROLES.dbeaver.sql")));

    // Whitespace around parentheses and commas is layout, not DDL.
    private static string Normalize(string statement) => Regex.Replace(Regex.Replace(statement, @"\s*([(),])\s*", "$1"), @"\s+", " ").Trim();

    // The DDL of the main script, in execution order: 'CREATE ...' literals and q'[COMMENT ...]' literals.
    private static List<string> MainDdl() =>
        Regex.Matches(MainScript(), @"EXECUTE IMMEDIATE (?:q'\[(?<q>.*?)\]'|'(?<s>(?:[^']|'')*)')")
            .Select(m => m.Groups["q"].Success ? m.Groups["q"].Value : m.Groups["s"].Value.Replace("''", "'", StringComparison.Ordinal))
            .Select(Normalize)
            .Where(s => s.StartsWith("CREATE ", StringComparison.Ordinal) || s.StartsWith("COMMENT ", StringComparison.Ordinal))
            .ToList();

    // The DDL of the DBeaver version, in file order. Statements end at a ';' outside string literals (two comment
    // literals contain ';'; a doubled quote toggles twice, so it stays inside the literal).
    private static List<string> DbeaverDdl() =>
        SplitStatements(Dbeaver())
            .Select(Normalize)
            .Where(s => s.StartsWith("CREATE ", StringComparison.Ordinal) || s.StartsWith("COMMENT ", StringComparison.Ordinal))
            .ToList();

    private static List<string> SplitStatements(string sql)
    {
        var statements = new List<string>();
        var inLiteral = false;
        var start = 0;
        for (var i = 0; i < sql.Length; i++)
        {
            if (sql[i] == '\'')
            {
                inLiteral = !inLiteral;
            }
            else if (sql[i] == ';' && !inLiteral)
            {
                statements.Add(sql[start..i]);
                start = i + 1;
            }
        }

        statements.Add(sql[start..]);
        return statements;
    }

    [Fact]
    public void DbeaverDdl_IsTheExecuteImmediateDdlOfTheMainScript_StatementForStatement()
    {
        var main = MainDdl();
        var dbeaver = DbeaverDdl();

        // 1 sequence, 3 tables, 3 indexes (UX_ROL_NOMBRE, IX_ROME_MENU, IX_USRO_ROL) and 6 comments.
        Assert.Equal(13, main.Count);
        Assert.Equal(main, dbeaver);
    }

    public static TheoryData<string> Versions() => new() { "main", "dbeaver" };

    [Theory]
    [MemberData(nameof(Versions))]
    public void EveryForeignKey_IsTheLeadingColumnsOfAnIndexOfItsTable(string version)
    {
        var ddl = version == "main" ? MainDdl() : DbeaverDdl();
        var indexes = new List<(string Table, string[] Columns)>();
        var foreignKeys = new List<(string Name, string Table, string[] Columns)>();

        foreach (var statement in ddl)
        {
            var table = Regex.Match(statement, @"^CREATE TABLE TARIFICADOR\.(\w+)\(");
            if (table.Success)
            {
                foreach (Match key in Regex.Matches(statement, @"CONSTRAINT \w+ (?:PRIMARY KEY|UNIQUE)\(([^)]*)\)"))
                {
                    indexes.Add((table.Groups[1].Value, Columns(key.Groups[1].Value)));
                }

                foreach (Match fk in Regex.Matches(statement, @"CONSTRAINT (\w+) FOREIGN KEY\(([^)]*)\) ?REFERENCES"))
                {
                    foreignKeys.Add((fk.Groups[1].Value, table.Groups[1].Value, Columns(fk.Groups[2].Value)));
                }
            }

            var index = Regex.Match(statement, @"^CREATE (?:UNIQUE )?INDEX TARIFICADOR\.\w+ ON TARIFICADOR\.(\w+)\(([^)]*)\)$");
            if (index.Success)
            {
                indexes.Add((index.Groups[1].Value, Columns(index.Groups[2].Value)));
            }
        }

        Assert.Equal(["FK_ROME_ROL", "FK_ROME_MENU", "FK_USRO_SISU", "FK_USRO_ROL"], foreignKeys.Select(fk => fk.Name));
        foreach (var fk in foreignKeys)
        {
            Assert.True(
                indexes.Any(ix => ix.Table == fk.Table && ix.Columns.Length >= fk.Columns.Length && ix.Columns.Take(fk.Columns.Length).SequenceEqual(fk.Columns)),
                $"{version}: {fk.Name} ({string.Join(", ", fk.Columns)}) on {fk.Table} is not the leading part of any index");
        }
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public void NoForeignKey_HasAnOnDeleteRule(string version)
    {
        var sql = version == "main" ? MainScript() : Dbeaver();

        Assert.DoesNotMatch(@"(?i)\bON\s+DELETE\b", sql);
        Assert.Equal(4, Regex.Count(sql, @"FOREIGN KEY \("));
    }

    private static string[] Columns(string list) => list.Split(',').Select(c => c.Trim()).ToArray();
}
