using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Apex.SolePOS.Application.Common;

namespace Apex.SolePOS.Application.Backups;

/// <summary>
/// Optional password protection of a backup file: AES-256-GCM (authenticated encryption) in chunks of 1 MiB, with
/// the key derived from the password by PBKDF2-SHA256. Each chunk carries its own tag and is bound to its position
/// and to the file header, and the last chunk is marked, so a changed, reordered or cut-off file is refused.
/// </summary>
/// <remarks>
/// Layout: "APXENC01", iterations (int32 LE), salt (16), nonce prefix (4); then chunks of
/// [last-chunk flag (1)] [plain length (int32 LE)] [cipher text] [tag (16)]. The nonce of a chunk is the prefix
/// followed by its index (uint64 BE); the associated data is the header, the index and the flag.
/// </remarks>
public static class BackupEncryption
{
    public const int MinimumPasswordLength = 8;
    private const int ChunkSize = 1 << 20;
    private const int Iterations = 300_000;
    private const int SaltSize = 16;
    private const int PrefixSize = 4;
    private const int TagSize = 16;
    private static readonly byte[] Magic = "APXENC01"u8.ToArray();
    private const int HeaderSize = 8 + 4 + SaltSize + PrefixSize;

    /// <summary>True when the file starts with the header of an encrypted backup.</summary>
    public static bool IsEncrypted(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> start = stackalloc byte[8];
        return stream.ReadAtLeast(start, 8, throwOnEndOfStream: false) == 8 && start.SequenceEqual(Magic);
    }

    /// <summary>Null when the password may be used for backups, otherwise a message for the user.</summary>
    public static string? CheckPassword(string? password) =>
        string.IsNullOrEmpty(password) || password.Length < MinimumPasswordLength
            ? $"The backup password needs at least {MinimumPasswordLength} characters."
            : null;

    public static void Encrypt(string source, string destination, string password)
    {
        if (CheckPassword(password) is { } problem)
        {
            throw new AppValidationException(problem);
        }

        var header = new byte[HeaderSize];
        Magic.CopyTo(header, 0);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), Iterations);
        RandomNumberGenerator.Fill(header.AsSpan(12, SaltSize + PrefixSize));
        var key = DeriveKey(password, header.AsSpan(12, SaltSize), Iterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            using var input = File.OpenRead(source);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(header);

            var length = input.Length;
            var plain = new byte[ChunkSize];
            var cipher = new byte[ChunkSize];
            var tag = new byte[TagSize];
            var prefix = new byte[5];
            long index = 0;
            long done = 0;
            do
            {
                var read = input.ReadAtLeast(plain, (int)Math.Min(ChunkSize, length - done), throwOnEndOfStream: true);
                done += read;
                var last = done >= length;
                aes.Encrypt(Nonce(header, index), plain.AsSpan(0, read), cipher.AsSpan(0, read), tag, Associated(header, index, last));

                prefix[0] = last ? (byte)1 : (byte)0;
                BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(1), read);
                output.Write(prefix);
                output.Write(cipher, 0, read);
                output.Write(tag);
                index++;
                if (last)
                {
                    break;
                }
            }
            while (true);

            output.Flush(flushToDisk: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Decrypts <paramref name="source"/>; a wrong password or a changed file gives an <see cref="AppValidationException"/>.</summary>
    public static void Decrypt(string source, string destination, string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new AppValidationException("This backup is protected with a password. Type the backup password.");
        }

        using var input = File.OpenRead(source);
        var header = new byte[HeaderSize];
        if (input.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false) != HeaderSize || !header.AsSpan(0, 8).SequenceEqual(Magic))
        {
            throw new AppValidationException("This file is not a password-protected backup of the program.");
        }

        var iterations = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
        if (iterations is < 10_000 or > 10_000_000)
        {
            throw Damaged();
        }

        var key = DeriveKey(password, header.AsSpan(12, SaltSize), iterations);
        var completed = false;
        try
        {
            using var aes = new AesGcm(key, TagSize);
            using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            var cipher = new byte[ChunkSize];
            var plain = new byte[ChunkSize];
            var tag = new byte[TagSize];
            Span<byte> prefix = stackalloc byte[5];
            long index = 0;
            while (true)
            {
                if (input.ReadAtLeast(prefix, 5, throwOnEndOfStream: false) != 5)
                {
                    throw Damaged(); // cut off before the last part
                }

                var last = prefix[0] switch { 0 => false, 1 => true, _ => throw Damaged() };
                var length = BinaryPrimitives.ReadInt32LittleEndian(prefix[1..]);
                if (length is < 0 or > ChunkSize ||
                    input.ReadAtLeast(cipher.AsSpan(0, length), length, throwOnEndOfStream: false) != length ||
                    input.ReadAtLeast(tag, TagSize, throwOnEndOfStream: false) != TagSize)
                {
                    throw Damaged();
                }

                try
                {
                    aes.Decrypt(Nonce(header, index), cipher.AsSpan(0, length), tag, plain.AsSpan(0, length), Associated(header, index, last));
                }
                catch (AuthenticationTagMismatchException)
                {
                    throw index == 0
                        ? new AppValidationException("The backup password is not right (or the file was changed).")
                        : Damaged();
                }

                output.Write(plain, 0, length);
                index++;
                if (last)
                {
                    break;
                }
            }

            if (input.ReadByte() != -1)
            {
                throw Damaged(); // something added after the end
            }

            completed = true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (!completed)
            {
                File.Delete(destination); // never leave part of a backup behind
            }
        }
    }

    private static AppValidationException Damaged() =>
        new("The backup file is damaged or was changed, so it cannot be used. Try another backup copy.");

    private static byte[] DeriveKey(string password, ReadOnlySpan<byte> salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    private static byte[] Nonce(byte[] header, long index)
    {
        var nonce = new byte[12];
        header.AsSpan(12 + SaltSize, PrefixSize).CopyTo(nonce);
        BinaryPrimitives.WriteInt64BigEndian(nonce.AsSpan(PrefixSize), index);
        return nonce;
    }

    private static byte[] Associated(byte[] header, long index, bool last)
    {
        var data = new byte[HeaderSize + 9];
        header.CopyTo(data, 0);
        BinaryPrimitives.WriteInt64BigEndian(data.AsSpan(HeaderSize), index);
        data[^1] = last ? (byte)1 : (byte)0;
        return data;
    }
}
