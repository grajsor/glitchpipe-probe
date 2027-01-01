namespace Ssh.App;

public sealed record CopyProgress(
    string Name,
    string ToFolder,
    long Done,
    long Total,
    double BytesPerSecond,
    FileWork Work = FileWork.Copy,
    int FileNumber = 1,
    int? FileCount = null,
    long BatchDone = 0,
    long? BatchTotal = null,
    double BatchBytesPerSecond = 0,
    string? Route = null,
    bool ForEdit = false,
    string? Waits = null,
    bool WentOn = false);

public sealed record CopyProblem(string Name, string Reason);

public sealed record CopyReport(int Copied, IReadOnlyList<CopyProblem> Skipped, IReadOnlyList<CopyProblem> Failed, bool Stopped)
{
    public int Moved { get; init; }

    public int Deleted { get; init; }

    /// <summary>Files that grew while copied; the copy holds what they had at the start (PLAN.md 7.1).</summary>
    public IReadOnlyList<CopyProblem> Grew { get; init; } = [];

    public int LeftOut { get; init; }

    /// <summary>Newly made folders whose original stays.</summary>
    public int FoldersCopied { get; init; }

    /// <summary>Folders whose original is gone, the renamed ones too.</summary>
    public int FoldersMoved { get; init; }

    /// <summary><see cref="Moved"/> counts each of these as one, whatever it holds.</summary>
    public int FoldersRenamed { get; init; }

    public bool DidNothing => Copied + Moved + Deleted + (SaysFoldersCopied ? FoldersCopied : 0) + FoldersMoved == 0;

    /// <summary>A folder made for a file that did not arrive is no copy.</summary>
    private bool SaysFoldersCopied => Failed.Count == 0 && Skipped.Count == 0;

    /// <summary>The server file as an edit's download found it at its start, which is what the copy holds.</summary>
    internal (long Size, DateTime Changed)? Fetched { get; init; }

    /// <summary>The permissions as an edit's download saw them last; the list it was opened from can be older.</summary>
    internal string? FetchedPermissions { get; init; }

    /// <summary>
    /// The server refused the permissions of a restored file (<see cref="CopyItem.Permissions"/>), so it has the
    /// server's default.
    /// </summary>
    internal bool PermissionsRefused { get; init; }

    /// <summary>It waited behind a copy that was stopped, and was stopped with it, or its tab was closing.</summary>
    internal bool NeverBegan { get; init; }

    /// <summary>Synchronise deletes were held back, as an earlier copy failed, was skipped or stopped (PLAN.md 7.1).</summary>
    public bool NothingDeleted { get; init; }

    /// <summary>The server refused to set the changed time of something copied, so it has the time of the copy.</summary>
    public bool TimeNotKept { get; init; }

    /// <summary>A download was stopped and its part is kept for the next copy to resume.</summary>
    public bool PartKept { get; init; }

    /// <summary>What Try Again copies or moves: each item of <see cref="Failed"/> that did not come, and what was left with it.</summary>
    internal IReadOnlyList<CopyAgain> NotCome { get; init; } = [];

    /// <summary>The connection ended it, and the user had not stopped it (PLAN.md 7.1).</summary>
    internal bool Lost { get; init; }

    /// <summary>This is the rest of a copy that the connection cut, started by itself.</summary>
    internal bool WentOn { get; init; }

    /// <summary>A file arrived, or more of one that the next copy resumes.</summary>
    internal bool GotOn { get; init; }

    /// <summary>
    /// True on <see cref="CopyQueue.Finished"/> when all batches were edits, so there is nothing to report (PLAN.md
    /// 7.1).
    /// </summary>
    public bool Nothing { get; init; }

    /// <summary>Progress line text when the queue is done (PLAN.md 7.1).</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (Copied == 0 && Moved == FoldersRenamed)
            {
                // With no files, the folders are what was done.
                if (FoldersCopied > 0 && SaysFoldersCopied)
                {
                    parts.Add($"{Folders(FoldersCopied)} copied");
                }

                if (FoldersMoved > 0)
                {
                    parts.Add($"{Folders(FoldersMoved)} moved");
                }
            }
            else
            {
                if (Copied > 0)
                {
                    parts.Add($"{Copied} copied");
                }

                if (Moved > 0)
                {
                    parts.Add($"{Moved} moved");
                }
            }

            if (Deleted > 0)
            {
                parts.Add($"{Deleted} deleted");
            }

            if (TimeNotKept && !DidNothing)
            {
                parts.Add("the changed time could not be kept");
            }

            if (Grew.Count > 0)
            {
                parts.Add(Grew.Count == 1
                    ? $"{FileWords.Visible(Grew[0].Name)} grew during the copy"
                    : $"{Grew.Count} grew during the copy");
            }

            if (Skipped.Count > 0)
            {
                string? reason = Skipped[0].Reason;
                parts.Add(Skipped.All(problem => problem.Reason == reason)
                    ? $"{Skipped.Count} skipped ({FileWords.Visible(reason ?? string.Empty)})"
                    : $"{Skipped.Count} skipped");
            }

            if (LeftOut > 0)
            {
                parts.Add($"{LeftOut} left out");
            }

            if (Failed.Count > 0)
            {
                parts.Add($"{Failed.Count} failed: {FileWords.Visible(Failed[0].Name)}: {FileWords.Visible(Failed[0].Reason)}");
            }

            if (Stopped)
            {
                parts.Add("stopped");
            }

            if (PartKept)
            {
                parts.Add("the part is kept");
            }

            if (parts.Count == 0)
            {
                return "nothing copied";
            }

            return DidNothing && Skipped.Count == 0 && Failed.Count == 0 && !Stopped
                ? $"nothing copied · {string.Join(" · ", parts)}"
                : string.Join(" · ", parts);

            static string Folders(int count) => count == 1 ? "1 folder" : $"{count} folders";
        }
    }
}
