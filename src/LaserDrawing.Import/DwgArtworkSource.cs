using System.Text;
using ACadSharp.IO;

namespace LaserDrawing.Import;

/// <summary>Outcome of decoding a DWG container: the DXF text plus whatever the reader reported while doing it.</summary>
internal sealed record DwgConversionResult(string DxfText, IReadOnlyList<string> ReaderNotices);

/// <summary>
/// Decodes the proprietary binary DWG container into the ASCII DXF text that <see cref="ArtworkImportService"/>
/// already parses, so the coordinate unit rule, the entity whitelist, the chord-height tolerances and the
/// retessellation snapshot all keep a single implementation. Block references are not expanded, so geometry that
/// lives inside a block never reaches the contour list; the caller keeps reporting those entities as skipped.
/// </summary>
internal static class DwgArtworkSource
{
    /// <summary>Reads and converts off the calling thread: the reader is synchronous and has no cancellation support.</summary>
    internal static async Task<DwgConversionResult> ConvertAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        return await Task.Run(() => Convert(bytes, cancellationToken), cancellationToken);
    }

    private static DwgConversionResult Convert(byte[] bytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var notices = new List<string>();
        using var input = new MemoryStream(bytes, writable: false);
        var document = DwgReader.Read(input, (_, arguments) => Record(notices, arguments));

        cancellationToken.ThrowIfCancellationRequested();
        // The writer closes the stream it was handed, and neither the constructor nor CadWriterConfiguration.CloseStream
        // changes that, so the buffer is kept readable by the stream itself rather than by a temp file.
        using var output = new RetainedBufferStream();
        using (var writer = new DxfWriter(output, document, false))
        {
            writer.OnNotification += (_, arguments) => Record(notices, arguments);
            writer.Write();
        }
        return new(Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length), notices);
    }

    /// <summary>
    /// Keeps only the reader's own decode failures, because those are the ones that can mean missing geometry. A
    /// deliberately skipped non-graphical object such as a visual style carries no geometry, and reporting every
    /// one of them would fill the import report with noise the operator cannot act on. Bounded so a badly damaged
    /// file cannot flood the issue list.
    /// </summary>
    private static void Record(List<string> notices, NotificationEventArgs arguments)
    {
        const int limit = 8;
        if (arguments.NotificationType is not NotificationType.Error) return;
        if (notices.Count > limit) return;
        if (notices.Count == limit)
        {
            notices.Add("DWG 解析器还报告了更多同类问题，仅显示前若干条。");
            return;
        }
        var message = arguments.Message ?? arguments.Exception?.Message ?? arguments.NotificationType.ToString();
        notices.Add($"DWG 解析器报告（{arguments.NotificationType}）：{message}");
    }

    /// <summary>
    /// A memory buffer the DXF writer cannot close, so the translated text can be read back without staging it in
    /// a file. Nothing is leaked by ignoring the dispose: the buffer is a managed array.
    /// </summary>
    private sealed class RetainedBufferStream : MemoryStream
    {
        public override void Close() { }

        protected override void Dispose(bool disposing) { }
    }
}
