namespace PdfStudio.Core.Models;

public enum CertificateSourceType
{
    PfxFile,
    WindowsStore
}

public enum SignaturePosition
{
    BottomRight,
    BottomLeft,
    TopRight,
    TopLeft,
    Center
}

public sealed record InstalledCertificateInfo(
    string Thumbprint,
    string SubjectName,
    string IssuerName,
    DateTime NotAfterLocal)
{
    public string DisplayLabel => $"{SubjectName} (Hết hạn: {NotAfterLocal:dd/MM/yyyy})";
    public string DetailText => $"Cấp bởi: {IssuerName}  •  Hạn: {NotAfterLocal:dd/MM/yyyy}";
}

public sealed class DigitalSignatureOptions
{
    public CertificateSourceType SourceType { get; init; } = CertificateSourceType.PfxFile;
    public string? PfxFilePath { get; init; }
    public string? PfxPassword { get; init; }
    public string? StoreThumbprint { get; init; }

    public string Reason { get; init; } = "Tôi phê duyệt tài liệu này";
    public string Location { get; init; } = "TP. Hồ Chí Minh";

    public bool VisibleSignature { get; init; } = true;
    public int OneBasedPageNumber { get; init; } = 1;
    public SignaturePosition Position { get; init; } = SignaturePosition.BottomRight;
    public byte[]? SignatureImageBytes { get; init; }
}