using System.Security.Cryptography;

namespace Scdms.Services;

/// <summary>
/// Generates the master passwords of the databases SCDMS creates itself (ADR-0006).
/// </summary>
/// <remarks>
/// The alphabet leaves out look-alike characters (0/O, 1/l/I) so a password can be read from the
/// one-time reveal banner and typed back without transcription errors. Every character is drawn with
/// <see cref="RandomNumberGenerator.GetInt32(int)"/>, so the draw is uniform (no modulo bias) and
/// cryptographically strong.
/// </remarks>
public static class DatabasePasswordGenerator
{
    private const string Alphabet = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    /// <summary>Length of a generated password: 32 characters over a 57-symbol alphabet ≈ 186 bits.</summary>
    public const int PasswordLength = 32;

    /// <summary>Creates a new random database password.</summary>
    /// <returns>A password of <see cref="PasswordLength"/> characters.</returns>
    public static string Create()
    {
        char[] password = new char[PasswordLength];
        for (int index = 0; index < password.Length; index++)
        {
            password[index] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return new string(password);
    }
}
