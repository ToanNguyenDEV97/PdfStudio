using System.Text;
using MuPDFCore;
using PdfStudio.Core;
using PdfStudio.Core.Interfaces;
using PdfStudio.Core.Models;
using PdfStudio.Engines.IText;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using ITextBadPasswordException = iText.Kernel.Exceptions.BadPasswordException;
using ITextPdfDocument = iText.Kernel.Pdf.PdfDocument;
using ITextPdfReader = iText.Kernel.Pdf.PdfReader;
using ITextPdfWriter = iText.Kernel.Pdf.PdfWriter;
using ITextReaderProperties = iText.Kernel.Pdf.ReaderProperties;
using ITextPdfDestination = iText.Kernel.Pdf.Navigation.PdfDestination;
using ITextPdfDictionary = iText.Kernel.Pdf.PdfDictionary;
using ITextPdfName = iText.Kernel.Pdf.PdfName;
using ITextPdfNumber = iText.Kernel.Pdf.PdfNumber;
using ITextPdfObject = iText.Kernel.Pdf.PdfObject;
using ITextPdfOutline = iText.Kernel.Pdf.PdfOutline;

namespace PdfStudio.Engines.MuPdf;

public sealed class MuPdfReaderEngine : IPdfReaderEngine
{
    private readonly object _syncLock = new();
    private readonly object _textLock = new();
    private MuPDFContext? _context;
    private MuPDFDocument? _document;
    private PdfDocument? _pigDocument;
    private bool _disposed;
    private byte[]? _decryptedBytes;
    private readonly List<PdfAnnotationModel> _editableAnnotations = [];
    private readonly List<PdfAttachmentItem> _attachments = [];
    private readonly List<PdfExternalComment> _externalComments = [];

    // >>> [1] Cache lưu tọa độ các vùng chữ cũ đã bị che khi sửa văn bản
    private readonly Dictionary<int, List<PdfTextMaskEntry>> _pageTextMasks = [];

    public IReadOnlyList<PdfAttachmentItem> GetAttachments() => _attachments;
    public IReadOnlyList<PdfExternalComment> GetExternalComments() => _externalComments;
    public IReadOnlyList<PdfAnnotationModel> GetEditableAnnotations() => _editableAnnotations;
    private WatermarkOptions? _watermarkOptions;
    public WatermarkOptions? GetWatermarkOptions() => _watermarkOptions;

    public string FilePath { get; }
    public int PageCount { get; }

    public MuPdfReaderEngine(string filePath, string? password = null)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("Không tìm thấy tệp PDF.", filePath);

        FilePath = filePath;

        // >>> [2] Nhận thêm loadedTextMasks từ PreparePdfAndLoadAnnotations
        (_decryptedBytes, var loadedAnnotations, _watermarkOptions, var loadedAttachments, var loadedExternalComments, var loadedTextMasks) =
            PreparePdfAndLoadAnnotations(filePath, password);
        _editableAnnotations.AddRange(loadedAnnotations);
        _attachments.AddRange(loadedAttachments);
        _externalComments.AddRange(loadedExternalComments);
        foreach (var kv in loadedTextMasks)
            _pageTextMasks[kv.Key] = kv.Value;

        try
        {
            _context = new MuPDFContext();
            _document = _decryptedBytes is not null
                ? new MuPDFDocument(_context, _decryptedBytes, InputFileTypes.PDF)
                : new MuPDFDocument(_context, filePath);
            PageCount = _document.Pages.Count;
        }
        catch
        {
            _document?.Dispose();
            _document = null;
            _context?.Dispose();
            _context = null;
            _decryptedBytes = null;
            throw;
        }
    }

    // >>> [3] Bổ sung PageTextMasks vào kiểu trả về và đọc metadata vùng che trên từng trang
    private static (
        byte[]? CleanPdfBytes,
        List<PdfAnnotationModel> EditableAnnotations,
        WatermarkOptions? Watermark,
        List<PdfAttachmentItem> Attachments,
        List<PdfExternalComment> ExternalComments,
        Dictionary<int, List<PdfTextMaskEntry>> PageTextMasks)
    PreparePdfAndLoadAnnotations(string filePath, string? password)
    {
        var loaded = new List<PdfAnnotationModel>();
        var attachments = new List<PdfAttachmentItem>();
        var externalComments = new List<PdfExternalComment>();
        var pageTextMasks = new Dictionary<int, List<PdfTextMaskEntry>>();
        WatermarkOptions? watermark = null;

        var readerProps = new ITextReaderProperties();
        if (!string.IsNullOrEmpty(password))
            readerProps.SetPassword(Encoding.UTF8.GetBytes(password));

        try
        {
            if (password is null)
            {
                bool hasStudioAnnotations = false;
                using (var checkReader = new ITextPdfReader(filePath, readerProps))
                {
                    checkReader.SetUnethicalReading(true);
                    using var checkDoc = new ITextPdfDocument(checkReader);

                    watermark = ITextWatermarkApplier.TryReadMetadata(checkDoc);
                    attachments = ITextAttachmentService.ReadList(checkDoc);
                    externalComments = ITextCommentReader.ReadExternalComments(checkDoc);

                    for (int p = 1; p <= checkDoc.GetNumberOfPages(); p++)
                    {
                        var page = checkDoc.GetPage(p);
                        var masks = ITextTextEditApplier.ReadPageMasks(page);
                        if (masks.Count > 0)
                            pageTextMasks[p - 1] = masks;

                        foreach (var annot in page.GetAnnotations())
                        {
                            var model = ITextAnnotationSaver.TryReadMetadata(annot.GetPdfObject(), p - 1);
                            if (model is not null)
                            {
                                loaded.Add(model);
                                hasStudioAnnotations = true;
                            }
                        }
                    }
                }

                if (!hasStudioAnnotations)
                    return (null, loaded, watermark, attachments, externalComments, pageTextMasks);

                using var msClean = new MemoryStream();
                using (var reader = new ITextPdfReader(filePath, new ITextReaderProperties()))
                {
                    reader.SetUnethicalReading(true);
                    using var writer = new ITextPdfWriter(msClean);
                    writer.SetCloseStream(false);
                    using var doc = new ITextPdfDocument(reader, writer);
                    StripStudioAnnotations(doc);
                }
                return (msClean.ToArray(), loaded, watermark, attachments, externalComments, pageTextMasks);
            }

            using var ms = new MemoryStream();
            using (var reader = new ITextPdfReader(filePath, readerProps))
            {
                reader.SetUnethicalReading(true);
                using var writer = new ITextPdfWriter(ms);
                writer.SetCloseStream(false);
                using var doc = new ITextPdfDocument(reader, writer);

                watermark = ITextWatermarkApplier.TryReadMetadata(doc);
                attachments = ITextAttachmentService.ReadList(doc);
                externalComments = ITextCommentReader.ReadExternalComments(doc);

                for (int p = 1; p <= doc.GetNumberOfPages(); p++)
                {
                    var page = doc.GetPage(p);
                    var masks = ITextTextEditApplier.ReadPageMasks(page);
                    if (masks.Count > 0)
                        pageTextMasks[p - 1] = masks;

                    var existing = page.GetAnnotations().ToList();
                    foreach (var annot in existing)
                    {
                        var model = ITextAnnotationSaver.TryReadMetadata(annot.GetPdfObject(), p - 1);
                        if (model is not null)
                        {
                            loaded.Add(model);
                            page.RemoveAnnotation(annot);
                        }
                    }
                }
            }
            return (ms.ToArray(), loaded, watermark, attachments, externalComments, pageTextMasks);
        }
        catch (ITextBadPasswordException ex)
        {
            throw new PdfPasswordRequiredException(isIncorrectPassword: password is not null, ex);
        }
        catch when (password is null)
        {
            return (null, [], null, [], [], new Dictionary<int, List<PdfTextMaskEntry>>());
        }
    }

    private static void StripStudioAnnotations(ITextPdfDocument doc)
    {
        for (int p = 1; p <= doc.GetNumberOfPages(); p++)
        {
            var page = doc.GetPage(p);
            var existing = page.GetAnnotations().ToList();
            foreach (var annot in existing)
            {
                if (annot.GetPdfObject().ContainsKey(ITextAnnotationSaver.StudioMetaKey))
                    page.RemoveAnnotation(annot);
            }
        }
    }

    private static bool IsPasswordError(Exception ex)
    {
        string typeName = ex.GetType().Name;
        string msg = ex.Message ?? string.Empty;
        return typeName.Contains("Password", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("password", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("authenticate", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("encrypted", StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<PageMetadata> GetAllPageMetadata()
    {
        lock (_syncLock)
        {
            ThrowIfDisposed();
            var list = new List<PageMetadata>(PageCount);

            for (int i = 0; i < PageCount; i++)
            {
                Rectangle bounds = _document!.Pages[i].Bounds;
                list.Add(new PageMetadata(i, bounds.Width, bounds.Height));
            }

            return list;
        }
    }

    public RenderedPageResult RenderPage(int pageIndex, double scaleFactor)
    {
        lock (_syncLock)
        {
            ThrowIfDisposed();
            if (pageIndex < 0 || pageIndex >= PageCount)
                throw new ArgumentOutOfRangeException(nameof(pageIndex));

            float zoom = (float)Math.Clamp(scaleFactor, 0.1, 6.0);
            Rectangle bounds = _document!.Pages[pageIndex].Bounds;
            RoundedRectangle rounded = bounds.Round(zoom);

            byte[] pixels = _document.Render(
                pageIndex,
                bounds,
                zoom,
                PixelFormats.BGRA,
                true);

            int width = Math.Max(1, rounded.Width);
            int stride = width * 4;
            int height = Math.Max(1, Math.Min(rounded.Height, pixels.Length / stride));

            return new RenderedPageResult(width, height, stride, pixels);
        }
    }

    public RenderedPageResult RenderThumbnail(int pageIndex, double targetWidthPx = 140)
    {
        lock (_syncLock)
        {
            ThrowIfDisposed();
            Rectangle bounds = _document!.Pages[pageIndex].Bounds;
            double scale = bounds.Width > 0 ? targetWidthPx / bounds.Width : 0.2;
            return RenderPage(pageIndex, scale);
        }
    }

    public IReadOnlyList<PageCharInfo> GetPageChars(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= PageCount)
            return [];

        // Đọc kích thước hiển thị từ MuPDF trước (giữ đúng thứ tự khóa tránh deadlock)
        Rectangle muBounds;
        lock (_syncLock)
        {
            ThrowIfDisposed();
            muBounds = _document!.Pages[pageIndex].Bounds;
        }

        lock (_textLock)
        {
            ThrowIfDisposed();

            _pigDocument ??= _decryptedBytes is not null
                ? PdfDocument.Open(_decryptedBytes)
                : PdfDocument.Open(FilePath);
            if (pageIndex + 1 > _pigDocument.NumberOfPages)
                return [];

            Page page = _pigDocument.GetPage(pageIndex + 1);
            PdfRectangle cropBox = page.CropBox.Bounds;
            int rot = ((page.Rotation.Value % 360) + 360) % 360;

            // Tự phát hiện xem PdfPig đã xoay CropBox theo /Rotate chưa
            bool cropBoxSwapped = (rot == 90 || rot == 270)
                && Math.Abs(cropBox.Width - muBounds.Height) < Math.Abs(cropBox.Width - muBounds.Width);

            double visualW = cropBoxSwapped ? cropBox.Height : cropBox.Width;
            double visualH = cropBoxSwapped ? cropBox.Width : cropBox.Height;
            double scaleX = visualW > 0 ? muBounds.Width / visualW : 1.0;
            double scaleY = visualH > 0 ? muBounds.Height / visualH : 1.0;

            _pageTextMasks.TryGetValue(pageIndex, out var pageMasks);
            var letters = page.Letters;

            var rawGlyphs = new List<(int LetterIdx, char Ch, double X, double Y, double W, double H, double OriginX, double OriginY, string FontName, double FontSize)>();

            for (int letterIdx = 0; letterIdx < letters.Count; letterIdx++)
            {
                Letter letter = letters[letterIdx];
                if (string.IsNullOrEmpty(letter.Value)) continue;

                PdfRectangle glyph = letter.BoundingBox;
                double fontSize = letter.PointSize > 0 ? letter.PointSize : Math.Max(1, letter.FontSize);
                string fontName = letter.FontName ?? string.Empty;

                var (x, y, w, h) = ToVisualRect(glyph, cropBox, rot, cropBoxSwapped, scaleX, scaleY);
                if (pageMasks is not null && IsLetterMasked(letterIdx, x, y, w, h, rot, pageMasks))
                    continue;

                var (originX, originY) = ToVisualPoint(letter.StartBaseLine.X, letter.StartBaseLine.Y, cropBox, rot, cropBoxSwapped, scaleX, scaleY);

                int len = letter.Value.Length;
                double charWidth = w / len;
                for (int k = 0; k < len; k++)
                {
                    rawGlyphs.Add((
                        letterIdx,
                        letter.Value[k],
                        x + k * charWidth,
                        y,
                        Math.Max(1, charWidth),
                        h,
                        originX + k * charWidth,
                        originY,
                        fontName,
                        fontSize));
                }
            }

            // 1. Khử các ký tự trùng tọa độ giữa lớp cũ và lớp mới (giữ lớp vẽ sau nằm trên cùng)
            var deduped = new List<(int LetterIdx, char Ch, double X, double Y, double W, double H, double OriginX, double OriginY, string FontName, double FontSize)>(rawGlyphs.Count);
            for (int i = rawGlyphs.Count - 1; i >= 0; i--)
            {
                var g = rawGlyphs[i];
                bool isCombining = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(g.Ch)
                    == System.Globalization.UnicodeCategory.NonSpacingMark;

                if (!char.IsWhiteSpace(g.Ch) && !isCombining)
                {
                    bool coveredByNewer = false;
                    for (int j = 0; j < deduped.Count; j++)
                    {
                        var top = deduped[j];
                        if (char.IsWhiteSpace(top.Ch)) continue;

                        double ix0 = Math.Max(g.X, top.X);
                        double iy0 = Math.Max(g.Y, top.Y);
                        double ix1 = Math.Min(g.X + g.W, top.X + top.W);
                        double iy1 = Math.Min(g.Y + g.H, top.Y + top.H);
                        if (ix1 > ix0 && iy1 > iy0)
                        {
                            double interArea = (ix1 - ix0) * (iy1 - iy0);
                            double minArea = Math.Min(g.W * g.H, top.W * top.H);
                            if (minArea > 0 && (interArea / minArea) >= 0.55)
                            {
                                coveredByNewer = true;
                                break;
                            }
                        }
                    }

                    if (coveredByNewer) continue;
                }

                deduped.Add(g);
            }

            // 2. Gom theo từng dòng hiển thị (từ trên xuống dưới, từ trái sang phải) để bôi đen không bị nhảy cóc
            deduped.Sort((a, b) => a.OriginY.CompareTo(b.OriginY));
            var lines = new List<List<(int LetterIdx, char Ch, double X, double Y, double W, double H, double OriginX, double OriginY, string FontName, double FontSize)>>();
            foreach (var g in deduped)
            {
                var matchedLine = lines.LastOrDefault(line =>
                {
                    var refG = line[0];
                    double tol = Math.Max(3.5, Math.Min(g.FontSize, refG.FontSize) * 0.45);
                    return Math.Abs(g.OriginY - refG.OriginY) <= tol;
                });

                if (matchedLine is not null)
                    matchedLine.Add(g);
                else
                    lines.Add([g]);
            }

            var result = new List<PageCharInfo>(deduped.Count + lines.Count);
            PageCharInfo? prev = null;

            foreach (var line in lines)
            {
                line.Sort((a, b) => a.X.CompareTo(b.X));

                if (prev is not null)
                {
                    result.Add(new PageCharInfo(
                        '\n',
                        new PdfRect(prev.Bounds.X + prev.Bounds.Width, prev.Bounds.Y, 0, prev.Bounds.Height),
                        prev.OriginX,
                        prev.OriginY,
                        prev.FontName,
                        prev.FontSize));
                    prev = null;
                }

                foreach (var g in line)
                {
                    if (prev is not null)
                    {
                        double gap = g.X - (prev.Bounds.X + prev.Bounds.Width);
                        if (gap > Math.Max(1.8, g.FontSize * 0.22) && prev.Character != ' ' && g.Ch != ' ')
                        {
                            // Giới hạn bề rộng dấu cách để không kéo dải xanh băng ngang vùng trống
                            double spaceW = Math.Min(gap, Math.Max(3.0, g.FontSize * 0.5));
                            result.Add(new PageCharInfo(
                                ' ',
                                new PdfRect(prev.Bounds.X + prev.Bounds.Width, g.Y, spaceW, g.H),
                                g.OriginX,
                                g.OriginY,
                                g.FontName,
                                g.FontSize));
                        }
                    }

                    var info = new PageCharInfo(
                        g.Ch,
                        new PdfRect(g.X, g.Y, g.W, g.H),
                        g.OriginX,
                        g.OriginY,
                        g.FontName,
                        g.FontSize);

                    result.Add(info);
                    prev = info;
                }
            }

            return result;
        }
    }

    // >>> [5] Hàm kiểm tra ký tự gốc có nằm trong vùng đã che phủ hay không
    private static bool IsLetterMasked(
        int letterIndex, double x, double y, double w, double h, int rot, List<PdfTextMaskEntry> masks)
    {
        double cx = x + w / 2.0;
        double cy = y + h / 2.0;

        foreach (var m in masks)
        {
            if (m.Rotation == rot
                && letterIndex < m.CutIndex
                && cx >= m.X && cx <= m.X + m.W
                && cy >= m.Y && cy <= m.Y + m.H)
            {
                return true;
            }
        }

        return false;
    }

    private static (double X, double Y) ToVisualPoint(
        double px, double py, PdfRectangle cb, int rot, bool applyManualRotation, double scaleX, double scaleY)
    {
        double vx, vy;
        if (!applyManualRotation)
        {
            vx = px - cb.Left;
            vy = cb.Top - py;
        }
        else
        {
            (vx, vy) = rot switch
            {
                90 => (py - cb.Bottom, px - cb.Left),
                180 => (cb.Right - px, py - cb.Bottom),
                270 => (cb.Top - py, cb.Right - px),
                _ => (px - cb.Left, cb.Top - py)
            };
        }

        return (vx * scaleX, vy * scaleY);
    }

    private static (double X, double Y, double W, double H) ToVisualRect(
        PdfRectangle glyph, PdfRectangle cb, int rot, bool applyManualRotation, double scaleX, double scaleY)
    {
        var p1 = ToVisualPoint(glyph.Left, glyph.Bottom, cb, rot, applyManualRotation, scaleX, scaleY);
        var p2 = ToVisualPoint(glyph.Right, glyph.Top, cb, rot, applyManualRotation, scaleX, scaleY);

        double minX = Math.Min(p1.X, p2.X);
        double maxX = Math.Max(p1.X, p2.X);
        double minY = Math.Min(p1.Y, p2.Y);
        double maxY = Math.Max(p1.Y, p2.Y);

        return (minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
    }

    public IReadOnlyList<PdfBookmarkItem> GetBookmarks()
    {
        byte[]? decryptedCopy;
        string path;
        int totalPages;

        lock (_syncLock)
        {
            ThrowIfDisposed();
            decryptedCopy = _decryptedBytes;
            path = FilePath;
            totalPages = PageCount;
        }

        try
        {
            using Stream? memStream = decryptedCopy is not null
                ? new MemoryStream(decryptedCopy, writable: false)
                : null;

            using var reader = memStream is not null
                ? new ITextPdfReader(memStream)
                : new ITextPdfReader(path);
            reader.SetUnethicalReading(true);

            using var doc = new ITextPdfDocument(reader);
            ITextPdfOutline? root = doc.GetOutlines(false);
            if (root is null) return [];

            var namedDests = doc.GetCatalog().GetNameTree(ITextPdfName.Dests).GetNames();
            return ReadOutlineChildren(root, doc, namedDests, totalPages, depth: 0);
        }
        catch
        {
            return [];
        }
    }

    public byte[]? GetAttachmentBytes(string keyName)
    {
        byte[]? decryptedCopy;
        string path;

        lock (_syncLock)
        {
            ThrowIfDisposed();
            decryptedCopy = _decryptedBytes;
            path = FilePath;
        }

        return ITextAttachmentService.ReadBytes(path, keyName, decryptedCopy);
    }

    private static List<PdfBookmarkItem> ReadOutlineChildren<TNameKey>(
        ITextPdfOutline parent,
        ITextPdfDocument doc,
        IDictionary<TNameKey, ITextPdfObject> namedDests,
        int totalPages,
        int depth)
    {
        var list = new List<PdfBookmarkItem>();
        if (depth > 20) return list;

        IList<ITextPdfOutline>? children = parent.GetAllChildren();
        if (children is null || children.Count == 0) return list;

        foreach (ITextPdfOutline child in children)
        {
            if (child is null) continue;

            int pageIndex = ResolveOutlinePageIndex(child, doc, namedDests, totalPages);
            var subItems = ReadOutlineChildren(child, doc, namedDests, totalPages, depth + 1);
            list.Add(new PdfBookmarkItem(child.GetTitle() ?? string.Empty, pageIndex, subItems));
        }

        return list;
    }

    private static int ResolveOutlinePageIndex<TNameKey>(
        ITextPdfOutline outline,
        ITextPdfDocument doc,
        IDictionary<TNameKey, ITextPdfObject> namedDests,
        int totalPages)
    {
        try
        {
            ITextPdfDestination? dest = outline.GetDestination();

            if (dest is null)
            {
                ITextPdfDictionary? action = outline.GetContent()?.GetAsDictionary(ITextPdfName.A);
                if (action is not null && ITextPdfName.GoTo.Equals(action.GetAsName(ITextPdfName.S)))
                {
                    ITextPdfObject? dObj = action.Get(ITextPdfName.D);
                    if (dObj is not null)
                        dest = ITextPdfDestination.MakeDestination(dObj);
                }
            }

            if (dest is null) return -1;

            // Gọi động với dictionary chuẩn của phiên bản iText đang cài
            ITextPdfObject? pageObj = dest.GetDestinationPage((dynamic)namedDests);

            int oneBasedPage = pageObj switch
            {
                ITextPdfDictionary pageDict => doc.GetPageNumber(pageDict),
                ITextPdfNumber pageNum => pageNum.IntValue() + 1,
                _ => 0
            };

            return oneBasedPage >= 1 && oneBasedPage <= totalPages
                ? oneBasedPage - 1
                : -1;
        }
        catch
        {
            return -1;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        lock (_syncLock)
        {
            lock (_textLock)
            {
                if (_disposed) return;
                _disposed = true;

                _pigDocument?.Dispose();
                _pigDocument = null;
                _document?.Dispose();
                _document = null;
                _context?.Dispose();
                _context = null;
                _decryptedBytes = null;
            }
        }
    }
}