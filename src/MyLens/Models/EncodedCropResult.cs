namespace MyLens.Models;

public sealed record EncodedCropResult(
    byte[] ImageBytes,
    string ContentType,
    string FileName,
    int EncodedWidth,
    int EncodedHeight,
    int OriginalWidth,
    int OriginalHeight,
    double EncodeMs);
