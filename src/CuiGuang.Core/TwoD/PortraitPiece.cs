namespace CuiGuang.Core;

/// <summary>Cropped straight-alpha BGRA image in top-left source pixel coordinates.</summary>
public sealed record PortraitPiece(string Name, int X, int Y, int Width, int Height, byte[] Pixels, int FilledPixels);
