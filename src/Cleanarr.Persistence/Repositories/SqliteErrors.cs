using Microsoft.Data.Sqlite;

namespace Cleanarr.Persistence.Repositories;

/// <summary>Classifies SQLite failures so a busy or broken database is never reported as a duplicate row.</summary>
internal static class SqliteErrors
{
    /// <summary>SQLITE_CONSTRAINT: a primary-key, unique or other constraint refused the write.</summary>
    private const int Constraint = 19;

    public static bool IsConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: Constraint };
}
