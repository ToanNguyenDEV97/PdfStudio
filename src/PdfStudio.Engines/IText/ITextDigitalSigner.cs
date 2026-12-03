using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using iText.Bouncycastle.X509;
using iText.Commons.Bouncycastle.Cert;
using iText.Forms.Fields.Properties;
using iText.Forms.Form.Element;
using iText.IO.Font;
using iText.IO.Font.Constants;
using iText.IO.Image;
using iText.Kernel.Colors;
using iText.Kernel.Font;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Layout.Borders;
using iText.Signatures;
using Org.BouncyCastle.X509;
using PdfStudio.Core.Models;
using iText.Kernel.Crypto;

namespace PdfStudio.Engines.IText;

internal static class ITextDigitalSigner
{
    public static IReadOnlyList<InstalledCertificateInfo> GetWindowsCertificates()
    {
        var list = new List<InstalledCertificateInfo>();
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

            DateTime now = DateTime.Now;
            foreach (X509Certificate2 cert in store.Certificates)
            {
                if (!cert.HasPrivateKey || cert.NotAfter < now)
                    continue;

                string subject = cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
                if (string.IsNullOrWhiteSpace(subject))
                    subject = cert.Subject;

                string issuer = cert.GetNameInfo(X509NameType.SimpleName, forIssuer: true);
                if (string.IsNullOrWhiteSpace(issuer))
                    issuer = cert.Issuer;

                list.Add(new InstalledCertificateInfo(cert.Thumbprint, subject, issuer, cert.NotAfter));
            }
        }
        catch
        {
            return [];
        }

        return list.OrderBy(c => c.SubjectName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static void CreateSelfSignedPfx(string outputPfxPath, string commonName, string password)
    {
        if (string.IsNullOrWhiteSpace(commonName))
            throw new ArgumentException("Vui lòng nhập tên người ký / tổ chức.", nameof(commonName));

        string safeCn = commonName
            .Replace(",", " ")
            .Replace("=", " ")
            .Replace("\"", string.Empty)
            .Replace(";", " ")
            .Trim();

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN={safeCn}, O=PdfStudio Internal, C=VN",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation,
            critical: true));

        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 cert = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(2));
        byte[] pfxBytes = cert.Export(X509ContentType.Pfx, password);
        File.WriteAllBytes(outputPfxPath, pfxBytes);
    }

    public static void Sign(string inputPath, string outputPath, DigitalSignatureOptions options, string? pdfPassword = null)
    {
        var (signingCert, chainCerts) = LoadCertificateAndChain(options);
        try
        {
            var bcParser = new X509CertificateParser();
            IX509Certificate[] bcChain = chainCerts
                .Select(c => (IX509Certificate)new X509CertificateBC(bcParser.ReadCertificate(c.RawData)))
                .ToArray();

            var externalSignature = new DotNetExternalSignature(signingCert);

            var readerProps = new ReaderProperties();
            if (!string.IsNullOrEmpty(pdfPassword))
                readerProps.SetPassword(Encoding.UTF8.GetBytes(pdfPassword));

            using var reader = new PdfReader(inputPath, readerProps);
            reader.SetUnethicalReading(true);

            using var outputStream = new FileStream(outputPath, FileMode.Create, FileAccess.ReadWrite);
            var stampingProps = new StampingProperties().UseAppendMode();
            var signer = new PdfSigner(reader, outputStream, stampingProps);

            PdfDocument pdfDoc = signer.GetDocument();
            int totalPages = Math.Max(1, pdfDoc.GetNumberOfPages());
            int pageNum = Math.Clamp(options.OneBasedPageNumber, 1, totalPages);
            string fieldName = $"PdfStudioSig_{DateTime.Now:yyyyMMdd_HHmmss_fff}";

            var signerProps = new SignerProperties()
                .SetFieldName(fieldName)
                .SetPageNumber(pageNum)
                .SetReason(options.Reason ?? string.Empty)
                .SetLocation(options.Location ?? string.Empty);

            if (options.VisibleSignature)
            {
                Rectangle crop = pdfDoc.GetPage(pageNum).GetCropBox();
                Rectangle sigRect = CalculateSignatureRect(crop, options.Position, hasImage: options.SignatureImageBytes is { Length: > 0 });
                signerProps.SetPageRect(sigRect);

                string signerName = signingCert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
                if (string.IsNullOrWhiteSpace(signerName))
                    signerName = signingCert.Subject;

                PdfFont font = LoadVietnameseFont();
                var appearance = new SignatureFieldAppearance(fieldName);
                appearance.SetFont(font);
                appearance.SetFontSize(8.5f);
                appearance.SetFontColor(new DeviceRgb(15, 23, 42));
                appearance.SetBackgroundColor(new DeviceRgb(248, 250, 252));
                appearance.SetBorder(new SolidBorder(new DeviceRgb(37, 99, 235), 0.8f));

                if (options.SignatureImageBytes is { Length: > 0 })
                {
                    ImageData imgData = ImageDataFactory.Create(options.SignatureImageBytes);
                    var signedText = new SignedAppearanceText()
                        .SetSignedBy(signerName)
                        .SetReasonLine(string.IsNullOrWhiteSpace(options.Reason) ? string.Empty : $"Lý do: {options.Reason.Trim()}")
                        .SetLocationLine(string.IsNullOrWhiteSpace(options.Location) ? string.Empty : $"Tại: {options.Location.Trim()}");

                    appearance.SetContent(signedText, imgData);
                }
                else
                {
                    var sb = new StringBuilder();
                    sb.AppendLine($"Ký số bởi: {signerName}");
                    sb.AppendLine($"Ngày ký: {DateTime.Now:dd/MM/yyyy HH:mm:ss}");
                    if (!string.IsNullOrWhiteSpace(options.Reason))
                        sb.AppendLine($"Lý do: {options.Reason.Trim()}");
                    if (!string.IsNullOrWhiteSpace(options.Location))
                        sb.Append($"Tại: {options.Location.Trim()}");

                    appearance.SetContent(sb.ToString().TrimEnd());
                }

                signerProps.SetSignatureAppearance(appearance);
            }
            else
            {
                signerProps.SetPageRect(new Rectangle(0, 0, 0, 0));
            }

            signer.SetSignerProperties(signerProps);

            signer.SignDetached(
                new BouncyCastleDigest(),
                externalSignature,
                bcChain,
                null,
                null,
                null,
                0,
                PdfSigner.CryptoStandard.CMS);
        }
        finally
        {
            foreach (var c in chainCerts)
                c.Dispose();
        }
    }

    private static (X509Certificate2 SigningCert, List<X509Certificate2> ChainCerts) LoadCertificateAndChain(DigitalSignatureOptions options)
    {
        if (options.SourceType == CertificateSourceType.PfxFile)
        {
            if (string.IsNullOrWhiteSpace(options.PfxFilePath) || !File.Exists(options.PfxFilePath))
                throw new FileNotFoundException("Không tìm thấy tệp chứng thư số (.pfx / .p12).");

            var collection = new X509Certificate2Collection();
            collection.Import(options.PfxFilePath, options.PfxPassword, X509KeyStorageFlags.DefaultKeySet);

            X509Certificate2? signingCert = collection.FirstOrDefault(c => c.HasPrivateKey);
            if (signingCert is null)
            {
                foreach (var c in collection) c.Dispose();
                throw new InvalidOperationException("Tệp chứng thư số không chứa khóa riêng để ký.");
            }

            var chain = new List<X509Certificate2> { signingCert };
            foreach (X509Certificate2 cert in collection)
            {
                if (!ReferenceEquals(cert, signingCert))
                    chain.Add(cert);
            }

            return (signingCert, chain);
        }

        if (string.IsNullOrWhiteSpace(options.StoreThumbprint))
            throw new InvalidOperationException("Vui lòng chọn một chứng thư số trong Windows Certificate Store.");

        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

        X509Certificate2Collection found = store.Certificates.Find(
            X509FindType.FindByThumbprint,
            options.StoreThumbprint,
            validOnly: false);

        if (found.Count == 0 || !found[0].HasPrivateKey)
            throw new InvalidOperationException("Không tìm thấy chứng thư số đã chọn hoặc thiết bị USB Token chưa được kết nối.");

        X509Certificate2 selected = found[0];
        var storeChain = new List<X509Certificate2> { selected };

        try
        {
            using var x509Chain = new X509Chain();
            x509Chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            if (x509Chain.Build(selected))
            {
                for (int i = 1; i < x509Chain.ChainElements.Count; i++)
                    storeChain.Add(new X509Certificate2(x509Chain.ChainElements[i].Certificate.RawData));
            }
        }
        catch
        {
            // Bỏ qua nếu chỉ có chứng thư tự ký không có chuỗi CA trung gian
        }

        return (selected, storeChain);
    }

    private static Rectangle CalculateSignatureRect(Rectangle crop, SignaturePosition pos, bool hasImage)
    {
        float margin = 36f;
        float width = Math.Min(hasImage ? 235f : 210f, Math.Max(120f, crop.GetWidth() - margin * 2));
        float height = Math.Min(hasImage ? 78f : 64f, Math.Max(48f, crop.GetHeight() - margin * 2));

        float x = pos switch
        {
            SignaturePosition.TopLeft or SignaturePosition.BottomLeft => crop.GetLeft() + margin,
            SignaturePosition.Center => crop.GetLeft() + (crop.GetWidth() - width) / 2f,
            _ => crop.GetRight() - margin - width
        };

        float y = pos switch
        {
            SignaturePosition.TopLeft or SignaturePosition.TopRight => crop.GetTop() - margin - height,
            SignaturePosition.Center => crop.GetBottom() + (crop.GetHeight() - height) / 2f,
            _ => crop.GetBottom() + margin
        };

        return new Rectangle(x, y, width, height);
    }

    private static PdfFont LoadVietnameseFont()
    {
        string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string[] candidates = ["arial.ttf", "segoeui.ttf", "tahoma.ttf"];

        foreach (string file in candidates)
        {
            string fullPath = System.IO.Path.Combine(fontsDir, file);
            if (File.Exists(fullPath))
                return PdfFontFactory.CreateFont(fullPath, PdfEncodings.IDENTITY_H, PdfFontFactory.EmbeddingStrategy.PREFER_EMBEDDED);
        }

        return PdfFontFactory.CreateFont(StandardFonts.HELVETICA);
    }

    private sealed class DotNetExternalSignature : IExternalSignature
    {
        private readonly X509Certificate2 _cert;
        private readonly string _signatureAlgorithm;

        public DotNetExternalSignature(X509Certificate2 cert)
        {
            _cert = cert;
            if (cert.GetRSAPrivateKey() is not null)
                _signatureAlgorithm = "RSA";
            else if (cert.GetECDsaPrivateKey() is not null)
                _signatureAlgorithm = "ECDSA";
            else
                throw new InvalidOperationException("Chứng thư số không hỗ trợ thuật toán ký RSA hoặc ECDSA.");
        }

        public string GetDigestAlgorithmName() => DigestAlgorithms.SHA256;
        public string GetSignatureAlgorithmName() => _signatureAlgorithm;
        public ISignatureMechanismParams? GetSignatureMechanismParameters() => null;

        public byte[] Sign(byte[] message)
        {
            if (_signatureAlgorithm == "RSA")
            {
                using RSA? rsa = _cert.GetRSAPrivateKey();
                if (rsa is null)
                    throw new InvalidOperationException("Không thể truy cập khóa riêng RSA để ký.");
                return rsa.SignData(message, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }

            using ECDsa? ecdsa = _cert.GetECDsaPrivateKey();
            if (ecdsa is null)
                throw new InvalidOperationException("Không thể truy cập khóa riêng ECDSA để ký.");
            return ecdsa.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
    }
}