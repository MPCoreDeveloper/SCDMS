using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace ServerProbe;

/// <summary>
/// Connection settings for <see cref="ServerProbeRunner"/>, read from SCDB_SERVER_* environment
/// variables so the probe never carries a credential of its own.
/// </summary>
/// <param name="Host">Server host.</param>
/// <param name="Port">gRPC port.</param>
/// <param name="Database">Database name.</param>
/// <param name="Username">Server user.</param>
/// <param name="Password">Server password.</param>
/// <param name="UseSsl">Whether the gRPC channel uses TLS.</param>
/// <param name="AcceptAnyServerCertificate">
/// Whether to accept the server's certificate without validating its chain. Off by default: the
/// documented recipe trusts the dev certificate on the host instead. Turn it on
/// (<c>SCDB_SERVER_ACCEPT_ANY_CERT=true</c>) for a throw-away container with a self-signed certificate.
/// </param>
public sealed record class ServerProbeSettings(
    string Host,
    int Port,
    string Database,
    string Username,
    string Password,
    bool UseSsl,
    bool AcceptAnyServerCertificate)
{
    /// <summary>Gets the connection string SCDMS builds for the same server.</summary>
    public string ConnectionString =>
        $"Server={Host};Port={Port};Database={Database};SSL={UseSsl};PreferHttp3=false;" +
        $"Username={Username};Password={Password}";

    /// <summary>Gets the gRPC address the probe (and SCDMS) dials.</summary>
    public string Address => $"{(UseSsl ? "https" : "http")}://{Host}:{Port}";

    /// <summary>Reads the settings from the environment, or explains what is missing.</summary>
    /// <param name="settings">The resolved settings.</param>
    /// <param name="error">The usage message when the settings are incomplete.</param>
    /// <returns><c>true</c> when the settings are complete.</returns>
    public static bool TryFromEnvironment(
        [NotNullWhen(true)] out ServerProbeSettings? settings,
        [NotNullWhen(false)] out string? error)
    {
        var host = Environment.GetEnvironmentVariable("SCDB_SERVER_HOST") is { Length: > 0 } hostValue
            ? hostValue
            : "localhost";
        var database = Environment.GetEnvironmentVariable("SCDB_SERVER_DATABASE") is { Length: > 0 } databaseValue
            ? databaseValue
            : "master";
        var username = Environment.GetEnvironmentVariable("SCDB_SERVER_USERNAME") is { Length: > 0 } usernameValue
            ? usernameValue
            : "admin";
        var password = Environment.GetEnvironmentVariable("SCDB_SERVER_PASSWORD");
        var useSsl = Environment.GetEnvironmentVariable("SCDB_SERVER_SSL") is not "false";
        var acceptAnyServerCertificate =
            string.Equals(Environment.GetEnvironmentVariable("SCDB_SERVER_ACCEPT_ANY_CERT"), "true", StringComparison.OrdinalIgnoreCase);
        var portText = Environment.GetEnvironmentVariable("SCDB_SERVER_PORT") is { Length: > 0 } portValue
            ? portValue
            : "5001";

        if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
        {
            settings = null;
            error = $"SCDB_SERVER_PORT '{portText}' is not a port number.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            settings = null;
            error =
                "SCDB_SERVER_PASSWORD is required. The published server image ships the development account " +
                "'admin'; set SCDB_SERVER_PASSWORD to that account's password, or set SCDB_SERVER_USERNAME to " +
                "your own server user and pass its password.";
            return false;
        }

        settings = new ServerProbeSettings(host, port, database, username, password, useSsl, acceptAnyServerCertificate);
        error = null;
        return true;
    }

    /// <inheritdoc />
    public override string ToString() =>
        $"{Host}:{Port}/{Database} user={Username} ssl={UseSsl} acceptAnyCert={AcceptAnyServerCertificate}";
}
