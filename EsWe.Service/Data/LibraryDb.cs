using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

public sealed class LibraryDb(EsWeOptions options)
{
    static LibraryDb() => DefaultTypeMap.MatchNamesWithUnderscores = true;

    public SqliteConnection Open() => Connect(options.DatabasePath);

    public void Initialize()
    {
        var path = options.DatabasePath;
        if (File.Exists(path))
            return;

        using var schema = typeof(LibraryDb).Assembly.GetManifestResourceStream(typeof(LibraryDb), "Data.Schema.sql")
            ?? throw new InvalidOperationException("Missing embedded Data/Schema.sql.");
        using var reader = new StreamReader(schema);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Publish a complete database without ever opening an existing mount for schema writes.
        var staging = $"{path}.{Guid.NewGuid():N}.new";
        File.Open(staging, FileMode.CreateNew).Dispose();
        try
        {
            using (var db = Connect(staging, pooling: false))
            using (var transaction = db.BeginTransaction())
            {
                db.Execute(reader.ReadToEnd(), transaction: transaction);
                transaction.Commit();
            }

            File.Move(staging, path, overwrite: false);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another instance published its database first.
        }
        finally
        {
            File.Delete(staging);
        }
    }

    private static SqliteConnection Connect(string path, bool pooling = true)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            ForeignKeys = true,
            Pooling = pooling
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
