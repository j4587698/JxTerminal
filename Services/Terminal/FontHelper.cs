using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using AwAUI.Graphics.Text;
using AwAUI.Text;
using AwAUI.Text.OpenType;

namespace JxTerminal.Services.Terminal;

/// <summary>
/// Discovers and validates monospaced fonts using standard OpenType metrics
/// and glyph advance measurements, without relying on hardcoded name lists.
/// </summary>
/// <remarks>
/// The catalog is built once (lazily, thread-safe) by parsing every system font file with
/// <see cref="OpenTypeFace"/>. Files are memory-mapped so only the few tables actually read
/// (head, hhea, maxp, OS/2, post, name, cmap, hmtx) are paged in. Building it takes a moment,
/// so UI callers should invoke it from a background thread.
/// </remarks>
public static class FontHelper
{
    private static readonly Lazy<FontCatalog> Catalog = new(BuildCatalog, isThreadSafe: true);

    /// <summary>
    /// Standard monospace families used for fast checks and headless environments.
    /// </summary>
    private static readonly HashSet<string> StandardMonospaceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cascadia Mono",
        "Cascadia Code",
        "Consolas",
        "Courier New",
        "Courier",
        "DejaVu Sans Mono",
        "Fira Code",
        "Fira Mono",
        "Hack",
        "Inconsolata",
        "JetBrains Mono",
        "Liberation Mono",
        "Lucida Console",
        "Menlo",
        "Monaco",
        "Monospace",
        "Noto Sans Mono",
        "Oxygen Mono",
        "PT Mono",
        "Roboto Mono",
        "Sarasa Mono",
        "Sarasa Mono SC",
        "Maple Mono",
        "Source Code Pro",
        "Ubuntu Mono"
    };

    /// <summary>
    /// Returns all monospaced font families available on the current system, sorted by name.
    /// Falls back to the standard monospace names when no font could be enumerated.
    /// </summary>
    public static List<string> GetMonospaceFonts() => Catalog.Value.Monospace;

    /// <summary>
    /// Returns all available system font families sorted by name.
    /// </summary>
    public static List<string> GetAllFonts() => Catalog.Value.All;

    /// <summary>
    /// Determines whether the specified font name or CSS-style font family list is monospaced.
    /// </summary>
    public static bool IsMonospace(string fontName)
    {
        if (string.IsNullOrWhiteSpace(fontName)) return false;

        if (fontName.Contains("monospace", StringComparison.OrdinalIgnoreCase))
            return true;

        var primary = fontName.Split(',')[0].Trim().Trim('"', '\'');
        if (StandardMonospaceNames.Contains(primary))
            return true;

        if (Catalog.Value.Families.TryGetValue(primary, out var isMonospace))
            return isMonospace;

        return primary.Contains("Mono", StringComparison.OrdinalIgnoreCase)
            || primary.Contains("Console", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Evaluates whether a single font face is usable on a terminal grid:
    /// 1. The OpenType post.isFixedPitch flag must be set.
    /// 2. Box drawing ('─' U+2500), when present, must occupy one cell like 'A'. Legacy CJK document
    ///    fonts (NSimSun, YouYuan, LiSu, ...) declare isFixedPitch but draw box characters full-width.
    /// 3. Narrow, wide and symbol glyphs ('i', 'M', 'W', '@', '.') must share the same advance.
    /// </summary>
    internal static bool IsMonospaceFace(OpenTypeFace face)
    {
        if (!face.Metrics.IsFixedPitch) return false;

        if (!TryGetAdvance(face, 'A', out var advA)) return false;
        if (TryGetAdvance(face, '\u2500', out var advBox) && advBox != advA) return false;

        foreach (var ch in "iMW@.")
        {
            if (!TryGetAdvance(face, ch, out var adv) || adv != advA) return false;
        }

        return true;
    }

    private static bool TryGetAdvance(OpenTypeFace face, int codePoint, out int advance)
    {
        advance = 0;
        if (!face.TryGetGlyph(codePoint, out var glyph) || glyph == 0) return false;
        advance = face.GetAdvance(glyph);
        return advance > 0;
    }

    private sealed record FontCatalog(
        List<string> Monospace,
        List<string> All,
        Dictionary<string, bool> Families);

    private static FontCatalog BuildCatalog()
    {
        // Per family: the face closest to Regular (what the terminal renders by default) decides.
        var representative = new Dictionary<string, (int Score, bool IsMonospace)>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var path in SystemFonts.Default.FontFiles)
            {
                try
                {
                    InspectFontFile(path, representative);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidFontException
                                               or ArgumentException or NotSupportedException or IndexOutOfRangeException)
                {
                    // Unreadable or malformed font file: skip it.
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Failed to enumerate system fonts: {ex.Message}");
        }

        var families = representative.ToDictionary(kv => kv.Key, kv => kv.Value.IsMonospace, StringComparer.OrdinalIgnoreCase);
        var comparer = StringComparer.CurrentCultureIgnoreCase;

        var monospace = families.Where(kv => kv.Value).Select(kv => kv.Key).ToList();
        if (monospace.Count == 0)
        {
            // Headless / sandboxed environments without readable system fonts.
            monospace.AddRange(StandardMonospaceNames);
        }
        monospace.Sort(comparer);

        var all = families.Keys.Union(monospace, StringComparer.OrdinalIgnoreCase).ToList();
        all.Sort(comparer);

        return new FontCatalog(monospace, all, families);
    }

    private static void InspectFontFile(string path, Dictionary<string, (int Score, bool IsMonospace)> representative)
    {
        var length = new FileInfo(path).Length;
        if (length < 12 || length > int.MaxValue) return;

        using var mapped = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        using var view = mapped.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
        using var memory = new MappedMemoryManager(view, (int)length);
        var data = memory.Memory;

        var faceCount = OpenTypeFace.GetFaceCount(data.Span);
        for (var i = 0; i < faceCount; i++)
        {
            if (!OpenTypeFace.TryLoad(data, i, out var face)) continue;

            var family = face.Names.TypographicFamily ?? face.Names.Family;
            if (string.IsNullOrWhiteSpace(family) || family.StartsWith('.')) continue;
            family = family.Trim();

            var descriptor = face.Descriptor;
            var score = Math.Abs(descriptor.Weight.Value - 400) + (descriptor.Style == FontStyle.Normal ? 0 : 1000);
            if (representative.TryGetValue(family, out var existing) && existing.Score <= score) continue;

            bool isMonospace;
            try
            {
                isMonospace = IsMonospaceFace(face);
            }
            catch (Exception ex) when (ex is InvalidFontException or ArgumentException or IndexOutOfRangeException)
            {
                isMonospace = false;
            }
            representative[family] = (score, isMonospace);
        }
    }

    /// <summary>Exposes a read-only memory-mapped view as <see cref="Memory{T}"/> without copying.</summary>
    private sealed unsafe class MappedMemoryManager : MemoryManager<byte>
    {
        private readonly MemoryMappedViewAccessor _view;
        private readonly int _length;
        private byte* _pointer;

        public MappedMemoryManager(MemoryMappedViewAccessor view, int length)
        {
            _view = view;
            _length = length;
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref _pointer);
            _pointer += _view.PointerOffset;
        }

        public override Span<byte> GetSpan() => new(_pointer, _length);

        public override MemoryHandle Pin(int elementIndex = 0) => new(_pointer + elementIndex);

        public override void Unpin() { }

        protected override void Dispose(bool disposing)
        {
            if (_pointer == null) return;
            _pointer = null;
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }
}