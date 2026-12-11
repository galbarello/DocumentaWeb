using Documenta.Domain.Documents;

namespace Documenta.Domain.ReadModels;

public enum DiffLineKind
{
    Unchanged = 0,
    Added = 1,
    Removed = 2
}

public sealed record DiffLine(
    DiffLineKind Kind,
    int? OldLineNumber,
    int? NewLineNumber,
    string Text);

public sealed record DocumentVersionDiff(
    Guid DocumentId,
    int FromVersion,
    int ToVersion,
    string OldTitle,
    string NewTitle,
    DocumentStatus OldStatus,
    DocumentStatus NewStatus,
    IReadOnlyList<string> AddedTags,
    IReadOnlyList<string> RemovedTags,
    IReadOnlyList<string> UnchangedTags,
    IReadOnlyList<DiffLine> ContentLines)
{
    public bool TitleChanged => !string.Equals(OldTitle, NewTitle, StringComparison.Ordinal);
    public bool StatusChanged => OldStatus != NewStatus;
    public int AddedLineCount => ContentLines.Count(l => l.Kind == DiffLineKind.Added);
    public int RemovedLineCount => ContentLines.Count(l => l.Kind == DiffLineKind.Removed);
    public bool HasAnyChange => TitleChanged || StatusChanged || AddedTags.Count > 0 || RemovedTags.Count > 0 || AddedLineCount > 0 || RemovedLineCount > 0;
}

public sealed class DocumentDiffService(DocumentTimeTravelService timeTravel)
{
    private readonly DocumentTimeTravelService _timeTravel = timeTravel ?? throw new ArgumentNullException(nameof(timeTravel));

    public async Task<DocumentVersionDiff> CompareVersionsAsync(
        Guid documentId,
        int fromVersion,
        int toVersion,
        CancellationToken cancellationToken = default)
    {
        var fromSnapshot = await _timeTravel.ReplayToVersionAsync(documentId, fromVersion, cancellationToken).ConfigureAwait(false);
        var toSnapshot = await _timeTravel.ReplayToVersionAsync(documentId, toVersion, cancellationToken).ConfigureAwait(false);

        return CompareSnapshots(fromSnapshot, toSnapshot);
    }

    public static DocumentVersionDiff CompareSnapshots(DocumentSnapshot fromSnapshot, DocumentSnapshot toSnapshot)
    {
        ArgumentNullException.ThrowIfNull(fromSnapshot);
        ArgumentNullException.ThrowIfNull(toSnapshot);

        var fromTags = new HashSet<string>(fromSnapshot.Tags, StringComparer.OrdinalIgnoreCase);
        var toTags = new HashSet<string>(toSnapshot.Tags, StringComparer.OrdinalIgnoreCase);

        var addedTags = toTags.Except(fromTags, StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        var removedTags = fromTags.Except(toTags, StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        var unchangedTags = fromTags.Intersect(toTags, StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();

        var lines = ComputeLineDiff(SplitLines(fromSnapshot.Content), SplitLines(toSnapshot.Content));

        return new DocumentVersionDiff(
            fromSnapshot.Id,
            fromSnapshot.Version,
            toSnapshot.Version,
            fromSnapshot.Title,
            toSnapshot.Title,
            fromSnapshot.Status,
            toSnapshot.Status,
            addedTags,
            removedTags,
            unchangedTags,
            lines);
    }

    private static string[] SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        return text.Replace("\r\n", "\n").Split('\n');
    }

    private static IReadOnlyList<DiffLine> ComputeLineDiff(string[] oldLines, string[] newLines)
    {
        var m = oldLines.Length;
        var n = newLines.Length;

        var dp = new int[m + 1, n + 1];
        for (var i = m - 1; i >= 0; i--)
        {
            for (var j = n - 1; j >= 0; j--)
            {
                dp[i, j] = string.Equals(oldLines[i], newLines[j], StringComparison.Ordinal)
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var result = new List<DiffLine>(Math.Max(m, n));
        var oi = 0;
        var ni = 0;

        while (oi < m && ni < n)
        {
            if (string.Equals(oldLines[oi], newLines[ni], StringComparison.Ordinal))
            {
                result.Add(new DiffLine(DiffLineKind.Unchanged, oi + 1, ni + 1, oldLines[oi]));
                oi++;
                ni++;
            }
            else if (dp[oi + 1, ni] >= dp[oi, ni + 1])
            {
                result.Add(new DiffLine(DiffLineKind.Removed, oi + 1, null, oldLines[oi]));
                oi++;
            }
            else
            {
                result.Add(new DiffLine(DiffLineKind.Added, null, ni + 1, newLines[ni]));
                ni++;
            }
        }

        while (oi < m)
        {
            result.Add(new DiffLine(DiffLineKind.Removed, oi + 1, null, oldLines[oi]));
            oi++;
        }

        while (ni < n)
        {
            result.Add(new DiffLine(DiffLineKind.Added, null, ni + 1, newLines[ni]));
            ni++;
        }

        return result;
    }
}
