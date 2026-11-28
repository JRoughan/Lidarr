using System;
using Dapper;
using NzbDrone.Core.Datastore;

namespace NzbDrone.Core.Spotarr
{
    // Separate version ledger: future upstream migrations keep their original numbers.
    public static class SpotarrSchema
    {
        public const int Version = 1;

        public static void Ensure(IDatabase database)
        {
            using var connection = database.OpenConnection();
            using var transaction = connection.BeginTransaction();
            connection.Execute("CREATE TABLE IF NOT EXISTS \"SpotarrSchema\" (\"Version\" INTEGER NOT NULL)", transaction: transaction);
            var current = connection.ExecuteScalar<int>("SELECT COALESCE(MAX(\"Version\"), 0) FROM \"SpotarrSchema\"", transaction: transaction);
            if (current > Version)
            {
                throw new InvalidOperationException("This config belongs to a newer Spotarr. Restore a matching backup to downgrade.");
            }

            if (current < 1)
            {
                connection.Execute("ALTER TABLE \"Tracks\" ADD COLUMN \"SpotarrMonitored\" BOOLEAN NOT NULL DEFAULT TRUE", transaction: transaction);
                connection.Execute("ALTER TABLE \"Albums\" ADD COLUMN \"SpotarrSelectedRecordings\" TEXT NULL", transaction: transaction);
                connection.Execute("CREATE TABLE \"SpotarrDownloads\" (\"DownloadId\" TEXT NOT NULL, \"ClientId\" INTEGER NOT NULL, \"Value\" TEXT NOT NULL, PRIMARY KEY (\"DownloadId\", \"ClientId\"))", transaction: transaction);
                connection.Execute("INSERT INTO \"SpotarrSchema\" (\"Version\") VALUES (1)", transaction: transaction);
            }

            transaction.Commit();
        }
    }
}
