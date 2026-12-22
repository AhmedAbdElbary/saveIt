using System.Reflection;
using System.Text;
using CuttingOptimizer.Application.Reporting;
using SkiaSharp;

namespace CuttingOptimizer.Infrastructure.Reporting;

/// <summary>
/// Loads explicitly licensed IBM Plex Sans embedded font resources strictly from memory without host-font fallback.
/// </summary>
internal sealed class BundledFontProvider : IDisposable
{
    public const string RegularResourceName =
        "CuttingOptimizer.Infrastructure.Reporting.Fonts.IBMPlexSans-Regular.ttf";

    public const string BoldResourceName =
        "CuttingOptimizer.Infrastructure.Reporting.Fonts.IBMPlexSans-Bold.ttf";

    private readonly SKTypeface _regularTypeface;
    private readonly SKTypeface _boldTypeface;
    private readonly SKFont _regularGlyphFont;
    private readonly SKFont _boldGlyphFont;
    private bool _disposed;

    public BundledFontProvider()
    {
        var regularBytes = ReadEmbeddedFontBytes(RegularResourceName);
        var boldBytes = ReadEmbeddedFontBytes(BoldResourceName);

        try
        {
            _regularTypeface = LoadTypefaceFromBytes(regularBytes, RegularResourceName);
            _boldTypeface = LoadTypefaceFromBytes(boldBytes, BoldResourceName);
            _regularGlyphFont = new SKFont(_regularTypeface);
            _boldGlyphFont = new SKFont(_boldTypeface);
        }
        catch (CutSheetRenderingException)
        {
            _regularGlyphFont?.Dispose();
            _boldGlyphFont?.Dispose();
            _regularTypeface?.Dispose();
            _boldTypeface?.Dispose();
            throw;
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or BadImageFormatException or InvalidOperationException)
        {
            _regularGlyphFont?.Dispose();
            _boldGlyphFont?.Dispose();
            _regularTypeface?.Dispose();
            _boldTypeface?.Dispose();
            throw new CutSheetRenderingException(
                "Failed to initialize SkiaSharp native runtime or load bundled IBM Plex Sans fonts. " +
                "Verify that SkiaSharp.NativeAssets.Linux.NoDependencies (on Linux) or platform native assets are deployed.",
                ex);
        }
    }

    public SKTypeface Regular
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _regularTypeface;
        }
    }

    public SKTypeface Bold
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _boldTypeface;
        }
    }

    public static BundledFontProvider CreateFromResources()
    {
        return new BundledFontProvider();
    }

    public void ValidateGlyphCoverage(string text, string fieldName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(fieldName);

        List<int>? unsupported = null;
        HashSet<int>? seen = null;

        foreach (var rune in text.EnumerateRunes())
        {
            var codePoint = rune.Value;
            if (codePoint is '\r' or '\n' or '\t')
            {
                continue;
            }

            if (_regularGlyphFont.ContainsGlyph(codePoint) && _boldGlyphFont.ContainsGlyph(codePoint))
            {
                continue;
            }

            seen ??= new HashSet<int>();
            if (!seen.Add(codePoint))
            {
                continue;
            }

            unsupported ??= new List<int>();
            unsupported.Add(codePoint);
        }

        if (unsupported is null || unsupported.Count == 0)
        {
            return;
        }

        var list = string.Join(", ", unsupported.Select(static cp =>
        {
            return $"U+{cp:X4}";
        }));
        throw new CutSheetRenderingException(
            $"Field '{fieldName}' contains characters not covered by the bundled IBM Plex Sans font: {list}. " +
            "Host system font fallback is disabled to guarantee consistent Linux rendering without silent glyph loss.");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _regularGlyphFont.Dispose();
        _boldGlyphFont.Dispose();
        _regularTypeface.Dispose();
        _boldTypeface.Dispose();
        _disposed = true;
    }

    private static byte[] ReadEmbeddedFontBytes(string resourceName)
    {
        var assembly = typeof(BundledFontProvider).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            throw new CutSheetRenderingException(
                $"Embedded font resource '{resourceName}' was not found in assembly '{assembly.GetName().Name}'.");
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var bytes = memory.ToArray();
        if (bytes.Length == 0)
        {
            throw new CutSheetRenderingException(
                $"Embedded font resource '{resourceName}' is empty.");
        }

        return bytes;
    }

    private static SKTypeface LoadTypefaceFromBytes(byte[] bytes, string resourceName)
    {
        using var data = SKData.CreateCopy(bytes);
        var typeface = SKTypeface.FromData(data);
        if (typeface is null)
        {
            throw new CutSheetRenderingException(
                $"SkiaSharp failed to decode embedded font resource '{resourceName}'.");
        }

        return typeface;
    }
}
