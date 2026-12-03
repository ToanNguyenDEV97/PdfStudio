using System.Text;
using iText.IO.Font;
using iText.Kernel.Pdf;
using PdfStudio.Core.Models;

namespace PdfStudio.Engines.IText;

internal static class ITextAttachmentService
{
    private static readonly PdfName NamesKey = new("Names");
    private static readonly PdfName KidsKey = new("Kids");
    private static readonly PdfName LimitsKey = new("Limits");
    private static readonly PdfName EmbeddedFilesKey = new("EmbeddedFiles");
    private static readonly PdfName FilespecKey = new("Filespec");
    private static readonly PdfName EmbeddedFileKey = new("EmbeddedFile");
    private static readonly PdfName FKey = new("F");
    private static readonly PdfName UFKey = new("UF");
    private static readonly PdfName EFKey = new("EF");
    private static readonly PdfName DescKey = new("Desc");
    private static readonly PdfName ParamsKey = new("Params");
    private static readonly PdfName SizeKey = new("Size");

    internal static List<PdfAttachmentItem> ReadList(PdfDocument doc)
    {
        var result = new List<PdfAttachmentItem>();
        foreach (var (key, spec) in GetAllEntries(doc))
        {
            string fileName = spec.GetAsString(UFKey)?.ToUnicodeString()
                ?? spec.GetAsString(FKey)?.ToUnicodeString()
                ?? key;

            string desc = spec.GetAsString(DescKey)?.ToUnicodeString() ?? string.Empty;
            long size = ReadEmbeddedSize(spec);
            result.Add(new PdfAttachmentItem(key, fileName, desc, size));
        }
        return result;
    }
    public static List<PdfAttachmentItem> ReadList(string filePath, byte[]? decryptedBytes = null)
    {
        var result = new List<PdfAttachmentItem>();
        try
        {
            using Stream? memStream = decryptedBytes is not null
                ? new MemoryStream(decryptedBytes, writable: false)
                : null;
            using var reader = memStream is not null
                ? new PdfReader(memStream)
                : new PdfReader(filePath);
            reader.SetUnethicalReading(true);

            using var doc = new PdfDocument(reader);
            var entries = GetAllEntries(doc);

            foreach (var (key, spec) in entries)
            {
                string fileName = spec.GetAsString(UFKey)?.ToUnicodeString()
                    ?? spec.GetAsString(FKey)?.ToUnicodeString()
                    ?? key;

                string desc = spec.GetAsString(DescKey)?.ToUnicodeString() ?? string.Empty;
                long size = ReadEmbeddedSize(spec);

                result.Add(new PdfAttachmentItem(key, fileName, desc, size));
            }
        }
        catch
        {
            return [];
        }

        return result;
    }

    public static byte[]? ReadBytes(string filePath, string keyName, byte[]? decryptedBytes = null)
    {
        try
        {
            using Stream? memStream = decryptedBytes is not null
                ? new MemoryStream(decryptedBytes, writable: false)
                : null;
            using var reader = memStream is not null
                ? new PdfReader(memStream)
                : new PdfReader(filePath);
            reader.SetUnethicalReading(true);

            using var doc = new PdfDocument(reader);
            var entries = GetAllEntries(doc);

            var match = entries.FirstOrDefault(e => string.Equals(e.Key, keyName, StringComparison.Ordinal));
            if (match.FileSpec is null) return null;

            PdfStream? stream = GetEmbeddedStream(match.FileSpec);
            return stream?.GetBytes(true);
        }
        catch
        {
            return null;
        }
    }

    public static void Add(
        string inputPath,
        string outputPath,
        string attachmentFilePath,
        string? description = null,
        string? password = null)
    {
        if (!File.Exists(attachmentFilePath))
            throw new FileNotFoundException("Không tìm thấy tệp cần đính kèm.", attachmentFilePath);

        byte[] fileBytes = File.ReadAllBytes(attachmentFilePath);
        string fileName = Path.GetFileName(attachmentFilePath);

        using var reader = CreateReader(inputPath, password);
        using var writer = new PdfWriter(outputPath, CreateWriterProperties(password));
        using var doc = new PdfDocument(reader, writer);

        var entries = GetAllEntries(doc);
        string uniqueKey = MakeUniqueKey(fileName, entries.Select(e => e.Key));

        var paramsDict = new PdfDictionary();
        paramsDict.Put(SizeKey, new PdfNumber(fileBytes.Length));

        var embeddedStream = new PdfStream(fileBytes);
        embeddedStream.SetCompressionLevel(CompressionConstants.DEFAULT_COMPRESSION);
        embeddedStream.Put(PdfName.Type, EmbeddedFileKey);
        embeddedStream.Put(ParamsKey, paramsDict);
        embeddedStream.MakeIndirect(doc);

        var efDict = new PdfDictionary();
        efDict.Put(FKey, embeddedStream);
        efDict.Put(UFKey, embeddedStream);

        var fileSpec = new PdfDictionary();
        fileSpec.Put(PdfName.Type, FilespecKey);
        fileSpec.Put(FKey, new PdfString(ToAsciiFallback(fileName)));
        fileSpec.Put(UFKey, new PdfString(fileName, PdfEncodings.UNICODE_BIG));
        fileSpec.Put(EFKey, efDict);
        if (!string.IsNullOrWhiteSpace(description))
            fileSpec.Put(DescKey, new PdfString(description.Trim(), PdfEncodings.UNICODE_BIG));
        fileSpec.MakeIndirect(doc);

        entries.Add((uniqueKey, fileSpec));
        WriteEntriesToCatalog(doc, entries);
    }

    public static void Remove(string inputPath, string outputPath, string keyName, string? password = null)
    {
        using var reader = CreateReader(inputPath, password);
        using var writer = new PdfWriter(outputPath, CreateWriterProperties(password));
        using var doc = new PdfDocument(reader, writer);

        var entries = GetAllEntries(doc);
        int removed = entries.RemoveAll(e => string.Equals(e.Key, keyName, StringComparison.Ordinal));
        if (removed > 0)
            WriteEntriesToCatalog(doc, entries);
    }

    private static List<(string Key, PdfDictionary FileSpec)> GetAllEntries(PdfDocument doc)
    {
        var entries = new List<(string Key, PdfDictionary FileSpec)>();
        PdfDictionary catalog = doc.GetCatalog().GetPdfObject();
        PdfDictionary? namesDict = catalog.GetAsDictionary(NamesKey);
        PdfDictionary? embeddedFiles = namesDict?.GetAsDictionary(EmbeddedFilesKey);
        if (embeddedFiles is null) return entries;

        CollectNameTreeEntries(embeddedFiles, entries);
        return entries;
    }

    private static void CollectNameTreeEntries(PdfDictionary node, List<(string Key, PdfDictionary FileSpec)> result)
    {
        PdfArray? names = node.GetAsArray(NamesKey);
        if (names is not null)
        {
            for (int i = 0; i + 1 < names.Size(); i += 2)
            {
                PdfString? keyStr = names.GetAsString(i);
                PdfDictionary? spec = names.GetAsDictionary(i + 1);
                if (keyStr is not null && spec is not null)
                    result.Add((keyStr.ToUnicodeString(), spec));
            }
        }

        PdfArray? kids = node.GetAsArray(KidsKey);
        if (kids is not null)
        {
            for (int i = 0; i < kids.Size(); i++)
            {
                PdfDictionary? kid = kids.GetAsDictionary(i);
                if (kid is not null)
                    CollectNameTreeEntries(kid, result);
            }
        }
    }

    private static void WriteEntriesToCatalog(PdfDocument doc, List<(string Key, PdfDictionary FileSpec)> entries)
    {
        PdfDictionary catalog = doc.GetCatalog().GetPdfObject();
        PdfDictionary? namesDict = catalog.GetAsDictionary(NamesKey);

        if (entries.Count == 0)
        {
            if (namesDict is not null)
            {
                namesDict.Remove(EmbeddedFilesKey);
                namesDict.SetModified();
            }
            catalog.SetModified();
            return;
        }

        if (namesDict is null)
        {
            namesDict = new PdfDictionary();
            catalog.Put(NamesKey, namesDict);
        }

        var sorted = entries.OrderBy(e => e.Key, StringComparer.Ordinal).ToList();
        var namesArray = new PdfArray();
        foreach (var (key, spec) in sorted)
        {
            namesArray.Add(new PdfString(key, PdfEncodings.UNICODE_BIG));
            namesArray.Add(spec);
        }

        var embeddedTree = new PdfDictionary();
        embeddedTree.Put(NamesKey, namesArray);
        embeddedTree.Remove(KidsKey);
        embeddedTree.Remove(LimitsKey);
        embeddedTree.MakeIndirect(doc);

        namesDict.Put(EmbeddedFilesKey, embeddedTree);
        namesDict.SetModified();
        catalog.SetModified();
    }

    private static PdfStream? GetEmbeddedStream(PdfDictionary fileSpec)
    {
        PdfDictionary? ef = fileSpec.GetAsDictionary(EFKey);
        if (ef is null) return null;
        return ef.GetAsStream(UFKey) ?? ef.GetAsStream(FKey);
    }

    private static long ReadEmbeddedSize(PdfDictionary fileSpec)
    {
        PdfStream? stream = GetEmbeddedStream(fileSpec);
        if (stream is null) return 0;

        PdfNumber? paramSize = stream.GetAsDictionary(ParamsKey)?.GetAsNumber(SizeKey);
        if (paramSize is not null && paramSize.LongValue() > 0)
            return paramSize.LongValue();

        try
        {
            return stream.GetBytes(true)?.LongLength ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    private static string MakeUniqueKey(string baseName, IEnumerable<string> existingKeys)
    {
        var set = new HashSet<string>(existingKeys, StringComparer.OrdinalIgnoreCase);
        if (!set.Contains(baseName)) return baseName;

        string nameOnly = Path.GetFileNameWithoutExtension(baseName);
        string ext = Path.GetExtension(baseName);
        int counter = 2;
        while (true)
        {
            string candidate = $"{nameOnly} ({counter}){ext}";
            if (!set.Contains(candidate)) return candidate;
            counter++;
        }
    }

    private static string ToAsciiFallback(string fileName)
    {
        var sb = new StringBuilder(fileName.Length);
        foreach (char c in fileName)
            sb.Append(c <= 127 ? c : '_');
        return sb.ToString();
    }

    private static PdfReader CreateReader(string inputPath, string? password)
    {
        var props = new ReaderProperties();
        if (!string.IsNullOrEmpty(password))
            props.SetPassword(Encoding.UTF8.GetBytes(password));

        var reader = new PdfReader(inputPath, props);
        reader.SetUnethicalReading(true);
        return reader;
    }

    private static WriterProperties CreateWriterProperties(string? password)
    {
        var props = new WriterProperties();
        if (!string.IsNullOrEmpty(password))
        {
            byte[] passBytes = Encoding.UTF8.GetBytes(password);
            props.SetStandardEncryption(
                passBytes,
                passBytes,
                EncryptionConstants.ALLOW_PRINTING | EncryptionConstants.ALLOW_COPY,
                EncryptionConstants.ENCRYPTION_AES_256);
        }
        return props;
    }
}