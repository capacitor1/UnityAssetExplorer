namespace UnityAssetExplorer.Core.Preview;

/// <summary>A complete text or hex document, accessed in caller-selected display windows.</summary>
public interface IPreviewTextDocument : IDisposable
{
    long LineCount { get; }
    long MaxColumns { get; }
    long GetLineLength(long line);
    string[] ReadWindow(long firstLine, long firstColumn, int lineCount, int columns,
        CancellationToken cancellationToken = default);
    string ReadSelection(PreviewTextPosition start, PreviewTextPosition selectionEnd,
        CancellationToken cancellationToken = default);
}
