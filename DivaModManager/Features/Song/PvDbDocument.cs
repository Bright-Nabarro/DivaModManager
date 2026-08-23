using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

#nullable enable

namespace DivaModManager.Features.Song
{
    public sealed class PvDbLine
    {
        public int LineNumber { get; init; }
        public string Content { get; init; } = string.Empty;
        public string LineEnding { get; init; } = string.Empty;
    }

    public sealed class PvDbRecord
    {
        public int LineNumber { get; init; }
        public uint PvId { get; init; }
        public string RawPvId { get; init; } = string.Empty;
        public string Key { get; init; } = string.Empty;
        public string Value { get; init; } = string.Empty;
        public string OriginalContent { get; init; } = string.Empty;
        public string ActiveContent { get; init; } = string.Empty;
        public bool IsManagerDisabled { get; init; }
        public string DisableOperationId { get; init; } = string.Empty;
    }

    public sealed class PvDbDocument
    {
        public const string DisabledMarker = "# DMM-SONG-DISABLED:";

        private static readonly Regex RecordRegex = new(
            @"^\s*pv_(?<id>\d+)\.(?<key>[^=]+)=(?<value>.*)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex DisabledRecordRegex = new(
            @"^\s*#\s*DMM-SONG-DISABLED:(?<operation>\S+)\s+(?<record>\s*pv_\d+\.[^=]+=.*)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        static PvDbDocument()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        public string FilePath { get; private init; } = string.Empty;
        public Encoding Encoding { get; private init; } = new UTF8Encoding(false);
        public bool HasByteOrderMark { get; private init; }
        public string Sha256 { get; private init; } = string.Empty;
        public IReadOnlyList<PvDbLine> Lines { get; private init; } = Array.Empty<PvDbLine>();
        public IReadOnlyList<PvDbRecord> Records { get; private init; } = Array.Empty<PvDbRecord>();

        public static PvDbDocument Load(string filePath)
        {
            var bytes = File.ReadAllBytes(filePath);
            var (encoding, preambleLength, hasBom) = DetectEncoding(bytes);
            var text = encoding.GetString(bytes, preambleLength, bytes.Length - preambleLength);
            var lines = SplitLines(text);
            var records = new List<PvDbRecord>();

            foreach (var line in lines)
            {
                if (TryParseRecord(line, out var record))
                    records.Add(record);
            }

            return new PvDbDocument
            {
                FilePath = Path.GetFullPath(filePath),
                Encoding = encoding,
                HasByteOrderMark = hasBom,
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                Lines = lines,
                Records = records,
            };
        }

        public byte[] Encode(IEnumerable<string> lineContents)
        {
            var contents = lineContents.ToList();
            if (contents.Count != Lines.Count)
                throw new InvalidOperationException("The number of PV DB lines changed during a lossless edit.");

            var text = string.Concat(contents.Select((content, index) => content + Lines[index].LineEnding));
            return EncodeText(text);
        }

        public byte[] EncodeWithAppendedLines(
            IEnumerable<string> lineContents,
            IEnumerable<string> appendedLineContents)
        {
            var contents = lineContents.ToList();
            if (contents.Count != Lines.Count)
                throw new InvalidOperationException("The number of existing PV DB lines changed during a recovery edit.");

            var appended = appendedLineContents.ToList();
            if (appended.Count == 0)
                return Encode(contents);

            var text = string.Concat(contents.Select((content, index) => content + Lines[index].LineEnding));
            var lineEnding = Lines
                .Select(line => line.LineEnding)
                .FirstOrDefault(ending => !string.IsNullOrEmpty(ending))
                ?? "\r\n";
            if (text.Length > 0 && !text.EndsWith('\r') && !text.EndsWith('\n'))
                text += lineEnding;
            text += string.Join(lineEnding, appended);
            return EncodeText(text);
        }

        private byte[] EncodeText(string text)
        {
            var payload = Encoding.GetBytes(text);
            if (!HasByteOrderMark)
                return payload;

            var preamble = Encoding.GetPreamble();
            var result = new byte[preamble.Length + payload.Length];
            Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
            Buffer.BlockCopy(payload, 0, result, preamble.Length, payload.Length);
            return result;
        }

        private static bool TryParseRecord(PvDbLine line, out PvDbRecord record)
        {
            var candidate = line.Content;
            var isDisabled = false;
            var operationId = string.Empty;
            var disabledMatch = DisabledRecordRegex.Match(candidate);
            if (disabledMatch.Success)
            {
                isDisabled = true;
                operationId = disabledMatch.Groups["operation"].Value;
                candidate = disabledMatch.Groups["record"].Value;
            }

            var match = RecordRegex.Match(candidate);
            if (!match.Success
                || !uint.TryParse(match.Groups["id"].Value, out var pvId)
                || pvId == 0)
            {
                record = new PvDbRecord();
                return false;
            }

            record = new PvDbRecord
            {
                LineNumber = line.LineNumber,
                PvId = pvId,
                RawPvId = match.Groups["id"].Value,
                Key = match.Groups["key"].Value.Trim(),
                Value = match.Groups["value"].Value.Trim(),
                OriginalContent = line.Content,
                ActiveContent = candidate,
                IsManagerDisabled = isDisabled,
                DisableOperationId = operationId,
            };
            return true;
        }

        private static IReadOnlyList<PvDbLine> SplitLines(string text)
        {
            var lines = new List<PvDbLine>();
            var start = 0;
            var lineNumber = 1;

            for (var index = 0; index < text.Length; index++)
            {
                if (text[index] != '\r' && text[index] != '\n')
                    continue;

                var endingLength = text[index] == '\r'
                    && index + 1 < text.Length
                    && text[index + 1] == '\n' ? 2 : 1;
                lines.Add(new PvDbLine
                {
                    LineNumber = lineNumber++,
                    Content = text.Substring(start, index - start),
                    LineEnding = text.Substring(index, endingLength),
                });
                index += endingLength - 1;
                start = index + 1;
            }

            if (start < text.Length || text.Length == 0)
            {
                lines.Add(new PvDbLine
                {
                    LineNumber = lineNumber,
                    Content = text.Substring(start),
                    LineEnding = string.Empty,
                });
            }

            return lines;
        }

        private static (Encoding Encoding, int PreambleLength, bool HasBom) DetectEncoding(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return (new UTF8Encoding(true, true), 3, true);
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return (new UnicodeEncoding(false, true, true), 2, true);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return (new UnicodeEncoding(true, true, true), 2, true);

            try
            {
                var utf8 = new UTF8Encoding(false, true);
                _ = utf8.GetString(bytes);
                return (utf8, 0, false);
            }
            catch (DecoderFallbackException)
            {
                return (Encoding.GetEncoding(932), 0, false);
            }
        }
    }
}
