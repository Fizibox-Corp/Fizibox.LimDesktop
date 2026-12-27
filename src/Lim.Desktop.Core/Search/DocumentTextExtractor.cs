using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Lim.Desktop.Core.Search;

public static class DocumentTextExtractor
{
    public const int MaxExtractedChars = 96_000;
    public const long MaxPlainTextBytes = 512 * 1024;
    public const long MaxBinaryFileBytes = 25 * 1024 * 1024;

    private static readonly HashSet<string> PlainTextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml",
        ".ini", ".cfg", ".conf", ".log", ".ics", ".srt", ".vtt", ".html", ".htm", ".css",
        ".cs", ".fs", ".vb", ".js", ".jsx", ".ts", ".tsx", ".py", ".go", ".rs", ".java",
        ".kt", ".c", ".h", ".cpp", ".hpp", ".sql", ".ps1", ".sh", ".bat", ".cmd",
        ".csproj", ".sln", ".slnx", ".xaml", ".props", ".targets", ".toml"
    };

    private static readonly HashSet<string> OpenXmlExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".docx", ".xlsx", ".pptx"
    };

    public static bool IsContentIndexable(string extension)
    {
        if (string.IsNullOrEmpty(extension))
        {
            return false;
        }

        return PlainTextExtensions.Contains(extension)
            || OpenXmlExtensions.Contains(extension)
            || extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase);
    }

    public static string ExtractText(string filePath, string extension, long fileSizeBytes)
    {
        if (fileSizeBytes <= 0)
        {
            return string.Empty;
        }

        try
        {
            if (PlainTextExtensions.Contains(extension))
            {
                return ExtractPlainText(filePath);
            }

            if (fileSizeBytes > MaxBinaryFileBytes)
            {
                return string.Empty;
            }

            if (OpenXmlExtensions.Contains(extension))
            {
                return ExtractOpenXmlText(filePath, extension);
            }

            if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                return ExtractPdfText(filePath);
            }
        }
        catch
        {
            // Corrupted, encrypted, or locked files are indexed by file name only.
        }

        return string.Empty;
    }

    private static string ExtractPlainText(string filePath)
    {
        using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int toRead = (int)Math.Min(fs.Length, MaxPlainTextBytes);
        byte[] buffer = new byte[toRead];
        int read = fs.Read(buffer, 0, toRead);
        if (read <= 0)
        {
            return string.Empty;
        }

        // Skip binary files containing NUL bytes
        int sample = Math.Min(read, 4096);
        for (int i = 0; i < sample; i++)
        {
            if (buffer[i] == 0)
            {
                return string.Empty;
            }
        }

        string text = Encoding.UTF8.GetString(buffer, 0, read);
        return text.Length > MaxExtractedChars ? text[..MaxExtractedChars] : text;
    }

    private static string ExtractOpenXmlText(string filePath, string extension)
    {
        using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using ZipArchive zip = new(fs, ZipArchiveMode.Read, leaveOpen: false);
        StringBuilder sb = new(4096);

        IEnumerable<ZipArchiveEntry> entries = extension.ToLowerInvariant() switch
        {
            ".docx" => zip.Entries.Where(e =>
                e.FullName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.StartsWith("word/header", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.StartsWith("word/footer", StringComparison.OrdinalIgnoreCase)),
            ".xlsx" => zip.Entries.Where(e =>
                e.FullName.Equals("xl/sharedStrings.xml", StringComparison.OrdinalIgnoreCase) ||
                (e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) &&
                 e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))),
            ".pptx" => zip.Entries.Where(e =>
                e.FullName.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase) &&
                e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)),
            _ => []
        };

        XmlReaderSettings xmlSettings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true
        };

        foreach (ZipArchiveEntry entry in entries)
        {
            if (sb.Length >= MaxExtractedChars)
            {
                break;
            }

            using Stream entryStream = entry.Open();
            using XmlReader reader = XmlReader.Create(entryStream, xmlSettings);
            while (reader.Read() && sb.Length < MaxExtractedChars)
            {
                if (reader.NodeType == XmlNodeType.Text && !string.IsNullOrWhiteSpace(reader.Value))
                {
                    if (sb.Length > 0)
                    {
                        sb.Append(' ');
                    }
                    sb.Append(reader.Value.Trim());
                }
            }
        }

        string result = sb.ToString();
        return result.Length > MaxExtractedChars ? result[..MaxExtractedChars] : result;
    }

    private static string ExtractPdfText(string filePath)
    {
        // Lightweight zero-dependency extraction of literal PDF text strings and uncompressed text blocks.
        using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        int toRead = (int)Math.Min(fs.Length, 2 * 1024 * 1024);
        byte[] raw = new byte[toRead];
        int read = fs.Read(raw, 0, toRead);
        if (read <= 0)
        {
            return string.Empty;
        }

        StringBuilder sb = new(2048);
        ExtractPdfParenthesizedStrings(raw, read, sb);

        // Also scan FlateDecode streams (common in modern PDFs) for text operators
        ExtractPdfFlateStreams(raw, read, sb);

        string text = sb.ToString();
        return text.Length > MaxExtractedChars ? text[..MaxExtractedChars] : text;
    }

    private static void ExtractPdfFlateStreams(byte[] raw, int length, StringBuilder sb)
    {
        ReadOnlySpan<byte> streamMarker = "stream"u8;
        ReadOnlySpan<byte> endStreamMarker = "endstream"u8;
        ReadOnlySpan<byte> data = raw.AsSpan(0, length);

        int pos = 0;
        int streamsProcessed = 0;
        while (pos < length && sb.Length < MaxExtractedChars && streamsProcessed < 40)
        {
            int start = data[pos..].IndexOf(streamMarker);
            if (start < 0)
            {
                break;
            }
            start += pos + streamMarker.Length;
            if (start < length && raw[start] == '\r') start++;
            if (start < length && raw[start] == '\n') start++;

            int end = data[start..].IndexOf(endStreamMarker);
            if (end < 0)
            {
                break;
            }

            int streamLen = end;
            pos = start + end + endStreamMarker.Length;
            if (streamLen <= 8 || streamLen > 512 * 1024)
            {
                continue;
            }

            // Zlib header usually starts with 0x78
            if (raw[start] != 0x78)
            {
                continue;
            }

            streamsProcessed++;
            try
            {
                using MemoryStream ms = new(raw, start, streamLen, writable: false);
                using ZLibStream zlib = new(ms, CompressionMode.Decompress);
                using MemoryStream outMs = new();
                byte[] chunk = new byte[8192];
                int total = 0;
                int n;
                while ((n = zlib.Read(chunk, 0, chunk.Length)) > 0 && total < 256 * 1024)
                {
                    outMs.Write(chunk, 0, n);
                    total += n;
                }

                byte[] inflated = outMs.ToArray();
                ExtractPdfParenthesizedStrings(inflated, inflated.Length, sb);
            }
            catch
            {
            }
        }
    }

    private static void ExtractPdfParenthesizedStrings(byte[] data, int length, StringBuilder sb)
    {
        int i = 0;
        while (i < length && sb.Length < MaxExtractedChars)
        {
            if (data[i] != '(')
            {
                i++;
                continue;
            }

            i++;
            int depth = 1;
            StringBuilder token = new();
            while (i < length && depth > 0 && token.Length < 1024)
            {
                byte b = data[i++];
                if (b == '\\' && i < length)
                {
                    byte next = data[i++];
                    switch (next)
                    {
                        case (byte)'n': token.Append(' '); break;
                        case (byte)'r': token.Append(' '); break;
                        case (byte)'t': token.Append(' '); break;
                        case (byte)'(': token.Append('('); break;
                        case (byte)')': token.Append(')'); break;
                        case (byte)'\\': token.Append('\\'); break;
                        default:
                            if (next >= 32 && next < 127) token.Append((char)next);
                            break;
                    }
                    continue;
                }

                if (b == '(') { depth++; continue; }
                if (b == ')') { depth--; continue; }

                if (b >= 32 && b < 127)
                {
                    token.Append((char)b);
                }
            }

            string piece = token.ToString().Trim();
            if (piece.Length >= 2 && piece.Any(char.IsLetterOrDigit))
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(piece);
            }
        }
    }
}
