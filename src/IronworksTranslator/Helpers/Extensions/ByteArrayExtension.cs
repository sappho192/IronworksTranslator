using IronworksTranslator.Models.Enums;
using IronworksTranslator.Services.FFXIV;
using Serilog;
using Sharlayan.Core;
using Sharlayan.Utilities;
using System.Text;

namespace IronworksTranslator.Helpers.Extensions
{
    public static class ByteArrayExtension
    {
        internal static bool TryGetAutoTranslatePayloadKey(byte[] payload, out ulong key)
        {
            key = 0;
            if (payload.Length == 0 || payload.Length > sizeof(ulong))
            {
                return false;
            }

            foreach (var value in payload)
            {
                key = (key << 8) | value;
            }

            return true;
        }

        internal static (AutoTranslateDecodeResult Marker, AutoTranslateDecodeResult Source, AutoTranslateDecodeResult Target)
            DecodeAutoTranslateAll(
                this byte[] rawMessage,
                ClientLanguage sourceLanguage,
                ClientLanguage targetLanguage)
        {
            List<byte> markerBytes = new(rawMessage.Length);
            List<byte>? sourceBytes = null;
            List<byte>? targetBytes = null;
            List<AutoTranslateBlock> blocks = [];

            for (int i = 0; i < rawMessage.Length; i++)
            {
                if (!TryReadAutoTranslateBlock(rawMessage, i, out var payload, out var endIndex))
                {
                    var b = rawMessage[i];
                    markerBytes.Add(b);
                    sourceBytes?.Add(b);
                    targetBytes?.Add(b);
                    continue;
                }

                if (sourceBytes == null)
                {
                    sourceBytes = new List<byte>(rawMessage.Length);
                    sourceBytes.AddRange(markerBytes);
                    targetBytes = new List<byte>(rawMessage.Length);
                    targetBytes.AddRange(markerBytes);
                }

                var block = CreateBlock(
                    payload,
                    sourceLanguage,
                    targetLanguage,
                    sourceLanguage,
                    logUnsupportedPayload: true);
                blocks.Add(block);

                markerBytes.AddRange(Encoding.UTF8.GetBytes(block.MarkerText));
                sourceBytes.AddRange(Encoding.UTF8.GetBytes(block.SourceText));
                targetBytes!.AddRange(Encoding.UTF8.GetBytes(block.TargetText));
                i = endIndex;
            }

            var markerResult = new AutoTranslateDecodeResult(ChatEntry.Process(markerBytes.ToArray()), blocks);
            if (sourceBytes == null)
            {
                return (markerResult, markerResult, markerResult);
            }

            var sourceResult = new AutoTranslateDecodeResult(ChatEntry.Process(sourceBytes.ToArray()), blocks);
            var targetResult = new AutoTranslateDecodeResult(ChatEntry.Process(targetBytes!.ToArray()), blocks);
            return (markerResult, sourceResult, targetResult);
        }

        private static bool TryReadAutoTranslateBlock(
            byte[] rawMessage,
            int startIndex,
            out byte[] payload,
            out int endIndex)
        {
            payload = [];
            endIndex = startIndex;

            if (!rawMessage[startIndex].Equals(0x02)) // STX
            {
                return false;
            }

            if (startIndex + 2 >= rawMessage.Length)
            {
                return false;
            }

            if (!rawMessage[startIndex + 1].Equals(0x2E)) // ASCII '.'
            {
                return false;
            }

            byte range = rawMessage[startIndex + 2];
            endIndex = startIndex + range + 2;
            if (range < 1 || endIndex >= rawMessage.Length)
            {
                return false;
            }

            if (!rawMessage[endIndex].Equals(0x03)) // ETX
            {
                return false;
            }

            payload = new byte[range - 1];
            Array.Copy(rawMessage, startIndex + 3, payload, 0, range - 1);
            return true;
        }

        private static AutoTranslateBlock CreateBlock(
            byte[] payload,
            ClientLanguage? sourceLanguage,
            ClientLanguage? targetLanguage,
            ClientLanguage fallbackLanguage,
            bool logUnsupportedPayload)
        {
            if (!TryGetAutoTranslatePayloadKey(payload, out var key))
            {
                if (logUnsupportedPayload)
                {
                    Log.Warning("Unsupported auto-translate payload length: {Length}", payload.Length);
                }

                return new AutoTranslateBlock(
                    0,
                    AutoTranslateDictionary.FallbackText,
                    AutoTranslateDictionary.FallbackText,
                    AutoTranslateDictionary.FallbackText,
                    false,
                    false);
            }

            var sourceText = ResolveBlockText(key, sourceLanguage, fallbackLanguage, out var sourceResolved);
            var targetText = ResolveBlockText(key, targetLanguage, fallbackLanguage, out var targetResolved);

            return new AutoTranslateBlock(
                key,
                AutoTranslateDictionary.FallbackText,
                sourceText,
                targetText,
                sourceResolved,
                targetResolved);
        }

        private static string ResolveBlockText(
            ulong key,
            ClientLanguage? language,
            ClientLanguage fallbackLanguage,
            out bool resolved)
        {
            if (language.HasValue &&
                AutoTranslateDictionary.TryResolveWithFallback(
                    key,
                    language.Value,
                    fallbackLanguage,
                    out var text,
                    out _))
            {
                resolved = true;
                return text;
            }

            resolved = false;
            return AutoTranslateDictionary.FallbackText;
        }
    }
}
