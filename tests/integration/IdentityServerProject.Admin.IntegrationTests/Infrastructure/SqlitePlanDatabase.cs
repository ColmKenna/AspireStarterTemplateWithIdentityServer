using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

internal static class SqlitePlanDatabase
{
    // PRAGMA case_sensitive_like changes connection state. Keep plan probes off the fixture connection.
    public static SqliteConnection Snapshot(DbConnection source)
    {
        var copy = new SqliteConnection("Data Source=:memory:");
        try
        {
            copy.Open();
            ((SqliteConnection)source).BackupDatabase(copy);
            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }
}
