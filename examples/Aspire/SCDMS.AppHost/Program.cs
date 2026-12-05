using System.Security.Cryptography;
using Aspire.Hosting;
using Scdms.Aspire.Hosting;
using SharpCoreDB.Aspire.Hosting;

var builder = DistributedApplication.CreateBuilder(args);

// JWT secret for the dev server (min. 32 chars). Override with SCDMS_SERVER_JWT_SECRET to keep
// it stable across runs; otherwise a random per-run secret is generated (dev only - JWT tokens
// do not survive restarts).
var jwtSecret = builder.Configuration["SCDMS_SERVER_JWT_SECRET"];
if (string.IsNullOrWhiteSpace(jwtSecret))
{
    jwtSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}

// SharpCoreDB network server container (HTTPS gRPC on container port 5001, HTTPS REST API on
// container port 8443) from ghcr.io/mpcoredeveloper/sharpcoredb-server. Pin the tested 2.3.6
// image; override with SCDB_IMAGE_TAG when testing another release.
const string DefaultServerImageTag = "2.3.6";
const string DefaultServerUsername = "admin";
var sharpCoreDb = builder.AddSharpCoreDB("db")
    .WithServerContainer()
    .WithImageTag(builder.Configuration["SCDB_IMAGE_TAG"] is { Length: > 0 } serverImageTag
        ? serverImageTag
        : DefaultServerImageTag)
    .WithJwtSecret(jwtSecret);

// Optional local development certificate. Drop certs/server.pfx next to this project
// (generate with: dotnet dev-certs https -ep certs/server.pfx -p devonly) and the server
// container mounts and uses it. The server only speaks TLS and will not start without a
// certificate. A password-protected PFX also needs its password — without it the container
// exits with "The certificate data cannot be read with the provided password" — so the
// documented dev password is passed too; override it with SCDB_SERVER_CERT_PASSWORD.
// See README.md for the TLS notes.
const string DefaultCertificatePassword = "devonly";
var certDirectory = Path.Combine(Environment.CurrentDirectory, "certs");
var certFile = Path.Combine(certDirectory, "server.pfx");
if (Directory.Exists(certDirectory) && File.Exists(certFile))
{
    var certificatePassword = builder.Configuration["SCDB_SERVER_CERT_PASSWORD"] is { Length: > 0 } certPassword
        ? certPassword
        : DefaultCertificatePassword;

    sharpCoreDb
        .WithBindMount(certDirectory, "/app/certs", isReadOnly: true)
        .WithEnvironment("Server__Security__TlsCertificatePath", "/app/certs/server.pfx")
        .WithEnvironment("Server__Security__TlsCertificatePassword", certificatePassword);
}

// SCDMS web studio container (plain HTTP on container port 8080), linked to the server over gRPC
// through the SCDMS__DefaultServer* environment variables (see ScdmsAspireExtensions).
var scdms = builder.AddSCDMS("admin", sharpCoreDb)
    .WithEnvironment(
        "SCDMS__DefaultServerUsername",
        builder.Configuration["SCDMS_SERVER_USERNAME"] is { Length: > 0 } serverUsername
            ? serverUsername
            : DefaultServerUsername);

// The server image ships development accounts (admin/writer/reader) whose passwords are meant to be
// replaced, so the password is never defaulted here: pass it out-of-band with
// SCDMS_SERVER_PASSWORD=... dotnet run, or point SCDMS_SERVER_USERNAME at your own server user.
if (builder.Configuration["SCDMS_SERVER_PASSWORD"] is { Length: > 0 } serverPassword)
{
    scdms.WithEnvironment("SCDMS__DefaultServerPassword", serverPassword);
}

await builder.Build().RunAsync();

