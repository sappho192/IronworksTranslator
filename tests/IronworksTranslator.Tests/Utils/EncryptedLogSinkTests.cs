using IronworksLogDecryptor;
using IronworksTranslator.Tests.TestSupport;
using IronworksTranslator.Utils.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Parsing;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace IronworksTranslator.Tests.Utils;

public sealed class EncryptedLogSinkTests : IDisposable
{
    private readonly RSA _rsa = RSA.Create(3072);

    public void Dispose()
    {
        Log.CloseAndFlush();
        _rsa.Dispose();
    }

    [Fact]
    public void Emit_WritesV2BinaryLogAndDoesNotLeakPlaintext()
    {
        const string sensitiveMessage = "Free Company secret chat";
        using var tempDir = new TempDirectoryScope();
        var tempFile = tempDir.FilePath("log.iwlog");

        using (var sink = new EncryptedLogSink(tempFile, _rsa.ExportSubjectPublicKeyInfoPem()))
        {
            sink.Emit(CreateLogEvent("Adding {Message}", sensitiveMessage));
        }

        var encryptedBytes = File.ReadAllBytes(tempFile);
        Assert.Equal(
            Encoding.ASCII.GetBytes(EncryptedLogSink.Magic),
            encryptedBytes.Take(EncryptedLogSink.Magic.Length).ToArray());
        Assert.DoesNotContain(
            sensitiveMessage,
            Encoding.UTF8.GetString(encryptedBytes, 0, encryptedBytes.Length));
        Assert.Contains(sensitiveMessage, IwlogDecryptor.DecryptFileToString(tempFile, _rsa));
    }

    [Fact]
    public void Emit_FailsToDecryptWithDifferentPrivateKey()
    {
        using var tempDir = new TempDirectoryScope();
        var tempFile = tempDir.FilePath("log.iwlog");

        using (var sink = new EncryptedLogSink(tempFile, _rsa.ExportSubjectPublicKeyInfoPem()))
        {
            sink.Emit(CreateLogEvent("Adding {Message}", "party chat"));
        }

        using var otherKey = RSA.Create(3072);
        Assert.ThrowsAny<CryptographicException>(() => IwlogDecryptor.DecryptFileToString(tempFile, otherKey));
    }

    [Fact]
    public void Emit_FailsToDecryptWhenFrameTagIsTampered()
    {
        using var tempDir = new TempDirectoryScope();
        var tempFile = tempDir.FilePath("log.iwlog");

        using (var sink = new EncryptedLogSink(tempFile, _rsa.ExportSubjectPublicKeyInfoPem()))
        {
            sink.Emit(CreateLogEvent("Adding {Message}", "party chat"));
        }

        var bytes = File.ReadAllBytes(tempFile);
        bytes[^1] ^= 0x01;
        File.WriteAllBytes(tempFile, bytes);

        Assert.ThrowsAny<CryptographicException>(() => IwlogDecryptor.DecryptFileToString(tempFile, _rsa));
    }

    [Fact]
    public void MigrateLegacyTextLogs_WritesEncryptedCopyAndDeletesPlaintext()
    {
        using var tempDir = new TempDirectoryScope();
        var legacyLogPath = tempDir.FilePath("legacy.txt");
        var encryptedLogPath = tempDir.FilePath("encrypted.iwlog");
        const string sensitiveMessage = "legacy tell message";

        try
        {
            File.WriteAllText(legacyLogPath, sensitiveMessage);
            Log.Logger = new LoggerConfiguration()
                .WriteTo.Sink(new EncryptedLogSink(encryptedLogPath, _rsa.ExportSubjectPublicKeyInfoPem()))
                .CreateLogger();

            LegacyLogMigrator.MigrateLegacyTextLogs(tempDir.Path);
            Log.CloseAndFlush();

            Assert.False(File.Exists(legacyLogPath));
            var encryptedBytes = File.ReadAllBytes(encryptedLogPath);
            Assert.DoesNotContain(
                sensitiveMessage,
                Encoding.UTF8.GetString(encryptedBytes, 0, encryptedBytes.Length));
            Assert.Contains(sensitiveMessage, IwlogDecryptor.DecryptFileToString(encryptedLogPath, _rsa));
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    [Fact]
    public void MigrateLegacyTextLogs_StreamsLargeTextLogInMultipleChunks()
    {
        using var tempDir = new TempDirectoryScope();
        var legacyLogPath = tempDir.FilePath("large.txt");
        var encryptedLogPath = tempDir.FilePath("encrypted.iwlog");
        var largeContent = new string('A', 20_000) + "TAIL_MARKER_END";

        try
        {
            File.WriteAllText(legacyLogPath, largeContent);
            Log.Logger = new LoggerConfiguration()
                .WriteTo.Sink(new EncryptedLogSink(encryptedLogPath, _rsa.ExportSubjectPublicKeyInfoPem()))
                .CreateLogger();

            LegacyLogMigrator.MigrateLegacyTextLogs(tempDir.Path);
            Log.CloseAndFlush();

            Assert.False(File.Exists(legacyLogPath));
            var decrypted = IwlogDecryptor.DecryptFileToString(encryptedLogPath, _rsa);
            Assert.Contains("chunk 1", decrypted);
            Assert.Contains("chunk 2", decrypted);
            Assert.Contains("TAIL_MARKER_END", decrypted);
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    [Fact]
    public void PruneOldEncryptedLogs_KeepsNewestAndActiveFile()
    {
        using var tempDir = new TempDirectoryScope();
        var baseTime = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var files = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var path = tempDir.FilePath($"log_{i}.iwlog");
            File.WriteAllText(path, $"entry-{i}");
            File.SetLastWriteTimeUtc(path, baseTime.AddMinutes(i));
            files.Add(path);
        }

        // Active file is the oldest one (log_0) to verify active-file protection.
        LegacyLogMigrator.PruneOldEncryptedLogs(tempDir.Path, maxFiles: 3, activeLogFilePath: files[0]);

        Assert.True(File.Exists(files[0]));
        Assert.False(File.Exists(files[1]));
        Assert.False(File.Exists(files[2]));
        Assert.True(File.Exists(files[3]));
        Assert.True(File.Exists(files[4]));
    }

    private static LogEvent CreateLogEvent(string template, string message)
    {
        var parser = new MessageTemplateParser();
        var messageTemplate = parser.Parse(template);
        return new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Information,
            exception: null,
            messageTemplate,
            [new LogEventProperty("Message", new ScalarValue(message))]);
    }
}
