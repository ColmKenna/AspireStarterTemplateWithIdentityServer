using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

internal sealed class ListQuerySqlCaptureInterceptor : DbCommandInterceptor
{
    public List<(string Sql, IReadOnlyList<(string Name, object? Value)> Parameters)> Commands { get; } = [];

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        var parameters = command.Parameters
            .Cast<DbParameter>()
            .Select(p => (p.ParameterName, p.Value))
            .ToArray();
        Commands.Add((command.CommandText, parameters));
        return ValueTask.FromResult(result);
    }

    public static void AssertAllLikePatternsArePrefixOnly(
        IEnumerable<(string Sql, IReadOnlyList<(string Name, object? Value)> Parameters)> commands,
        string? expectedPattern = null)
    {
        int observedLikePatterns = 0;

        foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in commands)
        {
            Assert.Contains("LIKE", sql, StringComparison.OrdinalIgnoreCase);

            foreach ((string _, object? value) in parameters)
            {
                if (value is string s && s.Contains('%'))
                {
                    observedLikePatterns++;
                    Assert.False(s.StartsWith('%'),
                        $"Leading-wildcard LIKE pattern '{s}' defeats B-tree index seeks. SQL: {sql}");
                    Assert.EndsWith("%", s, StringComparison.Ordinal);

                    if (expectedPattern is not null)
                        Assert.Equal(expectedPattern, s);
                }
            }
        }

        Assert.True(observedLikePatterns > 0, "Expected at least one LIKE pattern parameter to be captured.");
    }

    public static async Task<List<string>> ExplainQueryPlanWithLiteralLikeAsync(
        DbConnection connection,
        string sql,
        IReadOnlyList<(string Name, object? Value)> parameters)
    {
        string explainSql = sql;
        var remainingParameters = new List<(string Name, object? Value)>();

        foreach ((string name, object? value) in parameters)
        {
            if (value is string s && Regex.IsMatch(explainSql, $@"\bLIKE\s+{Regex.Escape(name)}\b",
                    RegexOptions.IgnoreCase))
            {
                string escapedLiteral = $"'{s.Replace("'", "''", StringComparison.Ordinal)}'";
                explainSql = Regex.Replace(explainSql, $@"\bLIKE\s+{Regex.Escape(name)}\b",
                    $"LIKE {escapedLiteral}", RegexOptions.IgnoreCase);
            }
            else
            {
                remainingParameters.Add((name, value));
            }
        }

        await using (DbCommand pragmaOn = connection.CreateCommand())
        {
            pragmaOn.CommandText = "PRAGMA case_sensitive_like = ON;";
            await pragmaOn.ExecuteNonQueryAsync();
        }

        try
        {
            await using DbCommand explainCommand = connection.CreateCommand();
            explainCommand.CommandText = $"EXPLAIN QUERY PLAN {explainSql}";
            foreach ((string name, object? value) in remainingParameters)
            {
                DbParameter parameter = explainCommand.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value ?? DBNull.Value;
                explainCommand.Parameters.Add(parameter);
            }

            List<string> planLines = [];
            await using DbDataReader reader = await explainCommand.ExecuteReaderAsync();
            while (await reader.ReadAsync()) planLines.Add(reader.GetString(3));
            return planLines;
        }
        finally
        {
            await using DbCommand pragmaOff = connection.CreateCommand();
            pragmaOff.CommandText = "PRAGMA case_sensitive_like = OFF;";
            await pragmaOff.ExecuteNonQueryAsync();
        }
    }
}
