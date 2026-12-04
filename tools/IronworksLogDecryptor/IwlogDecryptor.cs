using System.Security.Cryptography;
using System.Text;

namespace IronworksLogDecryptor
{
    public static class IwlogDecryptor
    {
        public const int TagSizeBytes = 16;
        public const string Magic = "IWLOG2";
        public const byte FormatVersion = 2;
        public const string Algorithm = "RSA-OAEP-SHA256+A256GCM";

        public static void DecryptStream(Stream input, RSA rsa, TextWriter output)
        {
            ArgumentNullException.ThrowIfNull(input);
            ArgumentNullException.ThrowIfNull(rsa);
            ArgumentNullException.ThrowIfNull(output);

            using var reader = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
            ReadHeader(reader, rsa, out var key);

            try
            {
                while (input.Position < input.Length)
                {
                    ReadFrame(reader, key, output);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        public static string DecryptFileToString(string inputPath, RSA rsa)
        {
            using var input = File.OpenRead(inputPath);
            using var output = new StringWriter();
            DecryptStream(input, rsa, output);
            return output.ToString();
        }

        private static void ReadHeader(BinaryReader reader, RSA rsa, out byte[] key)
        {
            var magic = Encoding.ASCII.GetString(ReadExact(reader, Magic.Length, "log header magic"));
            if (magic != Magic)
            {
                throw new InvalidDataException($"Unsupported encrypted log format. Expected {Magic}.");
            }

            var version = reader.ReadByte();
            if (version != FormatVersion)
            {
                throw new InvalidDataException($"Unsupported encrypted log version: {version}");
            }

            _ = ReadShortString(reader, "key id");
            var algorithm = ReadShortString(reader, "algorithm");
            if (algorithm != Algorithm)
            {
                throw new InvalidDataException($"Unsupported encrypted log algorithm: {algorithm}");
            }

            var encryptedKeyLength = reader.ReadUInt16();
            var encryptedKey = ReadExact(reader, encryptedKeyLength, "encrypted session key");
            key = rsa.Decrypt(encryptedKey, RSAEncryptionPadding.OaepSHA256);
        }

        private static void ReadFrame(BinaryReader reader, byte[] key, TextWriter output)
        {
            _ = reader.ReadUInt64();
            var nonce = ReadExact(reader, 12, "frame nonce");
            var ciphertextLength = reader.ReadInt32();
            if (ciphertextLength < 0)
            {
                throw new InvalidDataException($"Invalid ciphertext length: {ciphertextLength}");
            }

            var ciphertext = ReadExact(reader, ciphertextLength, "frame ciphertext");
            var tag = ReadExact(reader, TagSizeBytes, "frame authentication tag");
            var plaintext = new byte[ciphertext.Length];

            try
            {
                using var aes = new AesGcm(key, TagSizeBytes);
                aes.Decrypt(nonce, ciphertext, tag, plaintext);
                output.Write(Encoding.UTF8.GetString(plaintext));
            }
            catch (CryptographicException ex)
            {
                throw new CryptographicException("Failed to decrypt a log frame. The file may be corrupted or tampered with.", ex);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }

        private static string ReadShortString(BinaryReader reader, string fieldName)
        {
            var length = reader.ReadByte();
            return Encoding.UTF8.GetString(ReadExact(reader, length, fieldName));
        }

        private static byte[] ReadExact(BinaryReader reader, int length, string fieldName)
        {
            var bytes = reader.ReadBytes(length);
            if (bytes.Length != length)
            {
                throw new EndOfStreamException($"Unexpected end of file while reading {fieldName}.");
            }

            return bytes;
        }
    }
}
