using Npgsql;

namespace BlotterSync.Sync;

public static class DatabaseConnection
{
    public static string? ResolveCloudConnectionString(IConfiguration configuration)
    {
        return Environment.GetEnvironmentVariable("DATABASE_URL")
            ?? configuration.GetConnectionString("DefaultConnection")
            ?? configuration.GetConnectionString("SupabaseConnection");
    }

    public static string ResolveLocalConnectionString(IConfiguration configuration, string contentRootPath)
    {
        var configured = configuration.GetConnectionString("LocalConnection");
        var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(
            string.IsNullOrWhiteSpace(configured) ? "Data Source=App_Data/blottersync-local.db" : configured);

        builder.ForeignKeys = true;
        if (!Path.IsPathRooted(builder.DataSource))
        {
            builder.DataSource = Path.Combine(contentRootPath, builder.DataSource);
        }

        var directory = Path.GetDirectoryName(builder.DataSource);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return builder.ConnectionString;
    }

    public static bool IsPostgreSql(string? provider, string? conn)
    {
        if (string.Equals(provider, "PostgreSQL", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(provider, "Supabase", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(provider, "SqlServer", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(provider, "SQLite", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(conn))
        {
            return false;
        }

        return conn.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            || conn.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
            || conn.Contains("Host=", StringComparison.OrdinalIgnoreCase)
            || conn.Contains("Port=5432", StringComparison.OrdinalIgnoreCase)
            || conn.Contains("Port=6543", StringComparison.OrdinalIgnoreCase)
            || conn.Contains("supabase.co", StringComparison.OrdinalIgnoreCase)
            || conn.Contains("pooler.supabase.com", StringComparison.OrdinalIgnoreCase)
            || conn.Contains("Username=postgres", StringComparison.OrdinalIgnoreCase)
            || conn.Contains("User Id=postgres", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Splits a postgres:// URL by hand. Dashboard connection strings often contain a raw password with
    /// characters such as ? # / @ that System.Uri treats as delimiters, which corrupts the host.
    /// The credentials end at the last @ before the host; percent-encoded values are decoded.
    /// </summary>
    public static (string Username, string Password, string Host, int Port, string Database) ParsePostgresUrl(string url)
    {
        var rest = url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var at = rest.LastIndexOf('@');
        var credentials = at >= 0 ? rest[..at] : "";
        var location = at >= 0 ? rest[(at + 1)..] : rest;
        var query = location.IndexOf('?');
        if (query >= 0) location = location[..query];
        var slash = location.IndexOf('/');
        var authority = slash >= 0 ? location[..slash] : location;
        var database = slash >= 0 ? Uri.UnescapeDataString(location[(slash + 1)..]) : "";
        var colon = authority.LastIndexOf(':');
        var port = 5432;
        var host = authority;
        if (colon > 0 && int.TryParse(authority[(colon + 1)..], out var parsed))
        {
            host = authority[..colon];
            port = parsed;
        }
        var separator = credentials.IndexOf(':');
        var username = separator >= 0 ? credentials[..separator] : credentials;
        var password = separator >= 0 ? credentials[(separator + 1)..] : "";
        return (Decode(username), Decode(password), host, port, database);
    }

    private static string Decode(string value)
    {
        try { return Uri.UnescapeDataString(value); }
        catch (UriFormatException) { return value; }
    }

    public static string FormatNpgsqlConnectionString(string rawConnection)
    {
        if (string.IsNullOrWhiteSpace(rawConnection))
        {
            return rawConnection;
        }

        try
        {
            NpgsqlConnectionStringBuilder builder;

            if (rawConnection.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase) ||
                rawConnection.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase))
            {
                var url = ParsePostgresUrl(rawConnection);
                var username = url.Username;
                var password = url.Password;
                var database = string.IsNullOrEmpty(url.Database) ? "postgres" : url.Database;

                builder = new NpgsqlConnectionStringBuilder
                {
                    Host = url.Host,
                    Port = url.Port,
                    Database = database,
                    Username = username,
                    Password = password,
                    SslMode = SslMode.Require
                };
            }
            else
            {
                builder = new NpgsqlConnectionStringBuilder(rawConnection);

                if (!rawConnection.Contains("SSL Mode", StringComparison.OrdinalIgnoreCase) &&
                    !rawConnection.Contains("SslMode", StringComparison.OrdinalIgnoreCase))
                {
                    builder.SslMode = SslMode.Require;
                }
            }

            if (builder.Port == 6543)
            {
                builder.Multiplexing = false;
            }

            // Fail fast when the internet is down instead of hanging the sync loop.
            if (!rawConnection.Contains("Timeout", StringComparison.OrdinalIgnoreCase))
            {
                builder.Timeout = 10;
            }

            return builder.ConnectionString;
        }
        catch
        {
            return rawConnection;
        }
    }
}
