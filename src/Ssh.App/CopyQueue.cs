using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace Ssh.App;

/// <summary>
/// One queue per file tab, on a copy channel of its own: one file at a time, but several small ones together (PLAN.md
/// 7.1). A new file is written as <c>&lt;name&gt;.shh-part</c> and renamed when whole. A name that exists is skipped
/// and reported, unless the user is asked or chose to overwrite. F5 and typed copies join the same queue;
/// <see cref="Add"/>'s task is done when its own items are.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Naming",
    "CA1711:Identifiers should not have incorrect suffix",
    Justification = "The plan and the panes call it a copy queue.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The queue lives as long as the tab; CloseAsync stops the copy and releases the channel.")]
public sealed partial class CopyQueue(LocalFiles here, RemoteFiles server, ContinuedUploads? continued = null)
{
    private readonly ContinuedUploads _continued = continued ?? new();
    private volatile RemoteFiles _server = server;
    private TaskCompletionSource _serverReady = CompletedGate();
    private Batch? _currentBatch;

    /// <summary>A test seam: false always copies through this PC.</summary>
    public bool CopyOnServer { get; init; } = true;

    private static TaskCompletionSource CompletedGate()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        done.SetResult();
        return done;
    }

    /// <summary>Copies, moves and deletes on this PC alone need no connection.</summary>
    private static bool ItemUsesServer(CopyItem item) =>
        item.Direction != CopyDirection.OnThisPc &&
        !(item.Work == FileWork.Delete && item.Direction == CopyDirection.ToServer);

    private static bool UsesServer(Batch batch) => batch.Items.Any(ItemUsesServer);
    /// <summary>The window that the Recycle Bin question belongs to.</summary>
    public IntPtr Owner { get; set; }

    /// <summary>Asks before an existing file is replaced; null skips the file.</summary>
    public Func<ExistingFile, CancellationToken, Task<ExistingAnswer>>? AskExisting { get; set; }

    /// <summary>
    /// True when <paramref name="changed"/> is more than 2 s newer than <paramref name="changedThere"/> (both compared
    /// in UTC). Nothing is newer than a time the server does not tell.
    /// </summary>
    public static bool IsNewer(DateTime changed, DateTime changedThere) =>
        changedThere != DateTime.MinValue &&
        changed.ToUniversalTime() - changedThere.ToUniversalTime() > TimeSpan.FromSeconds(2);

    /// <summary>
    /// Requests on the copy channel: lstat, fstat, open, delete, upload (one, with open and close), set attributes,
    /// rename, create folder. A test seam (<c>LiveTests.Files.A_typed_copy_replaces</c>,
    /// <c>LiveTests.Files.A_small_download_takes_its_start_from_the_listing</c>).
    /// </summary>
    public int ServerRequests => Volatile.Read(ref _serverRequests);

    /// <summary>
    /// The most files copying at the same time in this queue's life, a test seam
    /// (<c>LiveTests.Files.A_folder_copies_both_ways</c>, PLAN.md 7.1).
    /// </summary>
    public int MostAtOnce => Volatile.Read(ref _mostAtOnce);

    /// <summary>A file of this size or smaller copies beside others, because its time is round trips, not bytes.</summary>
    public const long SmallFile = 1024 * 1024;

    /// <summary>How many small files copy at once (PLAN.md 7.1).</summary>
    public const int Lanes = 6;

    /// <summary>One read from the server: 64 KiB takes half the requests of SSH.NET's 32 KiB.</summary>
    public const int ReadBlock = 64 * 1024;

    /// <summary>At most one report per this much of a file's own time (PLAN.md 7.1).</summary>
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>A synchronise leaves it alone, because it is not as its list showed.</summary>
    internal const string ChangedMeanwhile = "changed meanwhile";

    private const string SourceChanged = "changed during the copy";

    /// <summary>
    /// The server file that each download part here belongs to, by the part's path, so no other file resumes it. Kept
    /// until the app ends.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> s_partOf = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Nothing was written, because the opened file or name is not what was seen there.</summary>
    internal const string ChangedOnServer = "it changed on the server";

    /// <summary>The server file is not the one the save was for any more, so the user is asked instead of overwriting.</summary>
    internal const string ChangedWhileSaving = "it changed on the server while the save was on its way";

    /// <summary>A save is not written because its name or folder is not what was opened (PLAN.md 7.1).</summary>
    internal const string FolderElsewhere = "its folder leads somewhere else now";

    /// <inheritdoc cref="FolderElsewhere"/>
    internal static string NoFileNow(bool link) => link ? "it is a link now" : "it is not a file any more";

    /// <summary>Another program holds the local file that is to be replaced, or the new one.</summary>
    private const string OpenElsewhere = "it is open in another program";

    /// <summary>The file is not taken because its stated size is not what it holds (<see cref="IsMadeUp"/>).</summary>
    internal const string NoTrueSize = "the server gives no true size for it";

    /// <summary>
    /// The server's kernel makes files under <c>/proc</c> and <c>/sys</c> as they are read: they state 0, a page or 256
    /// bytes (device settings), and their time can change at each look. Judged by path, as size 0 alone can also be an
    /// outdated list. Other sizes are true (an ordinary file on a server that shows a folder of its own as <c>/</c>),
    /// except <c>/proc/kcore</c>'s, which is all possible memory.
    /// </summary>
    internal static bool IsMadeUp(string remotePath, long size) =>
        remotePath == "/proc/kcore" ||
        (size is 0 or 256 or 4096 or 16384 or 65536 && (remotePath.StartsWith("/proc/", StringComparison.Ordinal) || remotePath.StartsWith("/sys/", StringComparison.Ordinal)));

    // True on a small file's lane task: what it sends is counted with the others' (_beside), and a lone file counts its
    // own (_confirmed).
    private static readonly AsyncLocal<bool> InLane = new();

    /// <summary>The item being copied, used to word and handle its failures.</summary>
    private static readonly AsyncLocal<ItemState?> CurrentItem = new();

    private readonly Lock _channelGate = new();
    private readonly SemaphoreSlim _askOne = new(1, 1);
    private int _serverRequests;
    private int _mostAtOnce;
    private int _atOnce;

    /// <summary>What the small files in flight ask for (<see cref="AsksFor"/>).</summary>
    private long _asked;
    private volatile bool _laneFailed;

    /// <summary>Local deletes already recycled with an earlier item's chunk, and what each one does on its turn.</summary>
    private Dictionary<string, Recycled>? _recycled;

    /// <summary>Where the next chunk's search through the batch starts.</summary>
    private int _recycleScan;

    private readonly object _gate = new();
    private readonly Queue<Batch> _queue = new();
    private readonly SemaphoreSlim _confirmedSignal = new(0);
    private readonly CopyPace _pace = new();

    /// <summary>What the small files going up side by side have in flight.</summary>
    private readonly SharedPace _beside = new();
    private TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _running;
    private volatile bool _stopped;

    /// <summary>The tab closed, so this queue takes no more work; set for good under <see cref="_gate"/>.</summary>
    private bool _takesNoMore;

    private long _stoppedAt;
    private SftpClient? _copy;

    /// <summary>Channels the server stopped answering on; small files beside the first to notice may still wait there.</summary>
    private readonly List<SftpClient> _silent = [];

    /// <summary>Why the server gave no channel; files beside that one are told the same and do not ask again.</summary>
    private ExceptionDispatchInfo? _noChannel;

    /// <summary>
    /// The server did not answer or gave no channel, so no file starts until those running have ended
    /// (<see cref="EndSilence"/>).
    /// </summary>
    private volatile bool _unanswered;

    /// <summary>This channel's server refused attributes set on an open file but took them by name.</summary>
    private volatile bool _setsByName;

    /// <summary>This channel's server knows a new file only once it is closed (cloud storage behind it).</summary>
    private volatile bool _knowsWhenClosed;

    /// <summary>The tab is closed, so the PC is no longer kept awake, however long the cleanup takes.</summary>
    private readonly CancellationTokenSource _closed = new();

    private Batch? _batch;
    private long _confirmed;

    /// <summary>When something last moved: a byte up or down, or an answer, which the next request shows (<see cref="IsQuiet"/>).</summary>
    private long _movedAt;

    /// <summary>When a byte of a file last moved.</summary>
    private long _byteAt;

    /// <summary>
    /// Whether no byte moved during the unanswered wait when the silent channel was closed; after that nothing can move
    /// on it.
    /// </summary>
    private bool? _nothingMoved;

    private int _sending;

    /// <summary>The parts of files that had no answer (<see cref="RemovePartsLeftAsync"/>).</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _partsLeft = new();

    private DateTime _lastReport;
    private SynchronizationContext? _caller;
    private RunTotals _totals = new();
    private CancellationTokenSource? _asking;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _running;
            }
        }
    }

    /// <summary>Done when nothing runs or waits any more; stopped work has removed its parts by then.</summary>
    internal Task Idle
    {
        get
        {
            lock (_gate)
            {
                return _running ? _idle.Task : Task.CompletedTask;
            }
        }
    }

    /// <summary>Something runs or waits, so anything added now, an edit too, comes after it.</summary>
    internal bool HoldsUpAnEdit
    {
        get
        {
            lock (_gate)
            {
                return _running && (_currentBatch is { ForEdit: false } || _queue.Any(batch => !batch.ForEdit));
            }
        }
    }

    /// <summary>How long stopped work has not ended yet; null when nothing is stopping.</summary>
    internal TimeSpan? StoppingFor
    {
        get
        {
            lock (_gate)
            {
                return _running && _stopped ? TimeSpan.FromMilliseconds(Environment.TickCount64 - _stoppedAt) : null;
            }
        }
    }

    /// <summary>At most five a second, on the caller's thread if there is one.</summary>
    public event Action<CopyProgress>? Progressed;

    /// <summary>Raised once when the queue empties, for all batches but edits', which only <see cref="Add"/>'s caller hears of.</summary>
    public event Action<CopyReport>? Finished;

    /// <summary>Adds to the queue; the task ends when these items do.</summary>
    public Task<CopyReport> Add(IReadOnlyList<CopyItem> items, CopyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        var batch = new Batch(items, options ?? CopyOptions.None);
        Enqueue([batch]);
        return batch.Done.Task;
    }

    /// <summary>Tries again what did not come, all in one run with one report.</summary>
    /// <param name="wentOn">Nobody asked: a lost connection cut it, and the files are back.</param>
    internal void AddAgain(IReadOnlyList<CopyAgain> again, bool wentOn = false) =>
        Enqueue([.. again.Select(copy => new Batch(copy.Items, copy.Options) { WentOn = wentOn })]);

    private void Enqueue(Batch[] batches)
    {
        bool refused;
        lock (_gate)
        {
            refused = _takesNoMore;
            if (!refused)
            {
                foreach (Batch batch in batches)
                {
                    _queue.Enqueue(batch);
                }

                if (_running)
                {
                    return;
                }

                _running = true;
                _stopped = false;
                _caller = SynchronizationContext.Current;
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        if (refused)
        {
            foreach (Batch batch in batches)
            {
                batch.Stopped = true;
                Complete(batch);
            }

            return;
        }

        _ = Task.Run(RunAsync);
    }

    /// <summary>Empties the queue; every waiting batch ends as <c>Stopped</c>.</summary>
    public void Stop()
    {
        List<Batch> waiting;
        CancellationTokenSource? asking;
        Batch? running;
        lock (_gate)
        {
            MarkStopped();
            running = _currentBatch;
            asking = _asking;
            waiting = [.. _queue];
            _queue.Clear();
        }

        // Not Cancel: the copy would go on, and close its channel, on this thread.
        _ = asking?.CancelAsync();
        foreach (Batch batch in waiting)
        {
            batch.Stopped = true;
            Complete(batch);
        }

        if (running is not null && UsesServer(running))
        {
            _ = EndHeldAsync(running);
        }
    }

    /// <summary>Call under <see cref="_gate"/>. A second Stop does not restart the count.</summary>
    private void MarkStopped()
    {
        if (!_stopped)
        {
            _stoppedAt = Environment.TickCount64;
        }

        _stopped = true;
    }

    /// <summary>
    /// A server that takes no more data blocks the send for ever, and a hung one delays answers a minute. A stopped
    /// copy that overruns or stalls loses its channel, which ends both; the cleanup opens another and gets as long.
    /// </summary>
    private async Task EndHeldAsync(Batch stopped)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                _ = await stopped.Done.Task.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
                return;
            }
            catch (TimeoutException)
            {
                if (clock.Elapsed > StopWait || (!_copiesThere && IsQuiet(StopQuiet)))
                {
                    HoldPlaces(stopped);
                    LeaveChannel();
                    CloseSilent();
                    Moved();
                    clock.Restart();
                }
            }
        }
    }

    /// <summary>
    /// Far longer than the data in flight takes (<see cref="CopyPace"/>); on a slower line still, the next copy resumes
    /// the part.
    /// </summary>
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A stopped copy with nothing moving for this long is held by the server: what was in flight has arrived or never
    /// will.
    /// </summary>
    private static readonly TimeSpan StopQuiet = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Until when requests on a channel closed before its answers had their minute may still run
    /// (<see cref="HoldPlaces"/>).
    /// </summary>
    private long _heldUntil;

    /// <summary>The server is copying a block itself: it is silent until that is done, and that is fine.</summary>
    private volatile bool _copiesThere;

    /// <summary>
    /// A paused server may run requests after their channel closed: a late rename would place the next copy's half
    /// file, a late delete remove a new one. So until the answer minute ends, this queue writes nothing there and no
    /// other tab writes where it did.
    /// </summary>
    private void HoldPlaces(Batch? batch)
    {
        if (batch is null || !WritesThere(batch))
        {
            return;
        }

        long until = Interlocked.Read(ref _movedAt) + (long)RemoteFiles.AnswerWait.TotalMilliseconds;
        if (until > Interlocked.Read(ref _heldUntil))
        {
            Interlocked.Exchange(ref _heldUntil, until);
        }
    }

    private static bool WritesThere(Batch batch) =>
        batch.Items.Any(item => ItemUsesServer(item) && (item.Direction != CopyDirection.ToHere || item.Work != FileWork.Copy));

    private async Task WaitForPlacesAsync(Batch batch)
    {
        if (!WritesThere(batch))
        {
            return;
        }

        CopyItem first = batch.Items[0];
        var waited = Stopwatch.StartNew();
        while (!_stopped && _server.HasConnection && Environment.TickCount64 < Interlocked.Read(ref _heldUntil))
        {
            if ((int)waited.Elapsed.TotalSeconds is > 0 and int seconds)
            {
                Report(first.Entry.Name, first.ToFolder, 0, first.Entry.Size, first.Work, waited, waits: $"waiting for the server · {seconds} s");
            }

            await Task.Delay(250).ConfigureAwait(false);
            batch.BatchWatch.Restart(); // the wait is no part of its speed
        }
    }

    /// <summary>Stops, waits up to 5 s for cleanup, and closes the channel.</summary>
    public async Task CloseAsync()
    {
        lock (_gate)
        {
            _takesNoMore = true;
        }

        _closed.Cancel();
        Stop();
        if (IsRunning)
        {
            try
            {
                await _idle.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The copy did not end in 5 s, and closing the channel below ends it.
                HoldPlaces(_batch);
            }
        }

        try
        {
            await Task.Run(DropChannel).WaitAsync(Session.CloseWait).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A server that takes no more data also blocks the close; it ends with the connection.
        }
    }

    /// <summary>
    /// After the tab's connection was made again, server batches stop and local batches go on. If only the panes'
    /// channel was reopened, every batch goes on.
    /// </summary>
    public async Task ReattachAsync(RemoteFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var stopped = new List<Batch>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Batch? runningServer;
        lock (_gate)
        {
            if (ReferenceEquals(_server, files))
            {
                return;
            }

            if (_server.SharesConnection(files))
            {
                if (_currentBatch is { Server: not null } running)
                {
                    running.Server = files;
                }

                _server = files;
                return;
            }

            _serverReady = gate;
            runningServer = _currentBatch is { } current && UsesServer(current) ? current : null;
            if (runningServer is not null)
            {
                runningServer.Stopped = true;
                MarkStopped();
                _ = _asking?.CancelAsync();
            }

            int waiting = _queue.Count;
            for (int i = 0; i < waiting; i++)
            {
                Batch batch = _queue.Dequeue();
                if (UsesServer(batch))
                {
                    batch.Stopped = true;
                    stopped.Add(batch);
                }
                else
                {
                    _queue.Enqueue(batch);
                }
            }
        }

        foreach (Batch batch in stopped)
        {
            Complete(batch);
        }

        if (runningServer is not null)
        {
            try
            {
                await runningServer.Done.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Dropping the channel below ends it.
            }
        }

        // The close waits for the server, so not on the window's thread, which may have called.
        await Task.Run(DropChannel).ConfigureAwait(false);
        lock (_gate)
        {
            _server = files;
            gate.TrySetResult();
        }
    }

    private async Task RunAsync()
    {
        using var paceStop = new CancellationTokenSource();
        try
        {
            _ = KeepAwakeAsync(paceStop.Token);
            RemoteFiles? measured = null;
            while (true)
            {
                Batch? batch;
                Task? gate = null;
                lock (_gate)
                {
                    if (_queue.Count == 0)
                    {
                        batch = null;
                    }
                    else if (UsesServer(_queue.Peek()) && !_serverReady.Task.IsCompleted)
                    {
                        batch = null;
                        gate = _serverReady.Task;
                    }
                    else
                    {
                        if (_stopped)
                        {
                            // These were added after Stop, so they run.
                            _stopped = false;
                        }

                        batch = _queue.Dequeue();
                        if (UsesServer(batch))
                        {
                            batch.Server = _server;
                        }

                        batch.Began = true;
                        _currentBatch = batch;
                    }
                }

                if (gate is not null)
                {
                    await gate.ConfigureAwait(false);
                    continue;
                }

                if (batch is null)
                {
                    break;
                }

                Batch running = batch;
                try
                {
                    if (running.Server is { } files && files != measured && measured?.SharesConnection(files) != true)
                    {
                        // One round trip before the first byte, so the copy starts at this connection's pace, not the
                        // maximum, the last run's or the old connection's.
                        _pace.Forget();
                        await PingAsync().ConfigureAwait(false);
                        if (measured is null)
                        {
                            _pace.Start(() => _server.PingAsync(), paceStop.Token);
                        }

                        measured = files;
                    }

                    if (!await RunBatchAsync(running).ConfigureAwait(false))
                    {
                        bool sameServer;
                        lock (_gate)
                        {
                            sameServer = ReferenceEquals(_server, running.Server);
                        }

                        if (sameServer)
                        {
                            var stopped = new List<Batch>();
                            lock (_gate)
                            {
                                int waiting = _queue.Count;
                                for (int i = 0; i < waiting; i++)
                                {
                                    Batch next = _queue.Dequeue();
                                    if (UsesServer(next))
                                    {
                                        next.Stopped = true;
                                        stopped.Add(next);
                                    }
                                    else
                                    {
                                        _queue.Enqueue(next);
                                    }
                                }
                            }

                            foreach (Batch next in stopped)
                            {
                                next.Gone = true;

                                // An edit's caller sends it again itself.
                                if (!next.ForEdit)
                                {
                                    next.LeaveFrom(PathOf(next.Items[0]), WhyLeft(running));
                                    foreach (CopyItem item in next.Items)
                                    {
                                        AddLeft(item, next);
                                    }
                                }

                                Complete(next);
                            }
                        }
                    }
                }
                finally
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(_currentBatch, running))
                        {
                            _currentBatch = null;
                        }
                    }
                }
            }
        }
        finally
        {
            paceStop.Cancel();
            DropChannel();
            bool again;
            CopyReport report;
            lock (_gate)
            {
                again = _queue.Count > 0;
                report = _totals.ToReport();
                if (!again)
                {
                    _totals = new RunTotals();
                    _running = false;
                }
            }

            if (again)
            {
                // A batch was added while the cleanup ran, so it runs now on the new channel.
                _ = Task.Run(RunAsync);
            }
            else
            {
                _idle.TrySetResult();
                if (_caller is { } caller)
                {
                    // After every progress post, so the summary comes last.
                    caller.Post(_ => Finished?.Invoke(report), null);
                }
                else
                {
                    Finished?.Invoke(report);
                }
            }
        }
    }

    /// <summary>
    /// Keeps the PC from sleeping while a copy gets on, but not while it waits for an answer to a question, for the
    /// connection or for a silent server.
    /// </summary>
    private async Task KeepAwakeAsync(CancellationToken ended)
    {
        using var until = CancellationTokenSource.CreateLinkedTokenSource(ended, _closed.Token);
        using var awake = new AwakeRequest("copying files") { Stands = true };
        try
        {
            while (true)
            {
                await Task.Delay(AwakeLook, until.Token).ConfigureAwait(false);
                awake.Stands = !IsQuiet(AwakeQuiet);
            }
        }
        catch (OperationCanceledException)
        {
            // The copy is over, or its tab closed.
        }
    }

    private static readonly TimeSpan AwakeLook = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan AwakeQuiet = TimeSpan.FromMinutes(2);

    private async Task<bool> RunBatchAsync(Batch batch)
    {
        var asking = new CancellationTokenSource();
        lock (_gate)
        {
            _asking = asking;
        }

        try
        {
            // Synchronise's deletes do not count.
            List<CopyItem> counted = batch.DeletesWait ? [.. batch.Items.Where(item => item.Work != FileWork.Delete)] : batch.Items;
            bool allFiles = counted.All(item => item.Entry.Kind == FileKind.File);
            if (allFiles)
            {
                batch.SetCount(counted.Count, FileEntry.TotalSize(counted.Select(item => item.Entry)));
            }
            else if (batch.Items.Any(item => item.Work != FileWork.Delete))
            {
                // The tree is counted beside the copy (PLAN.md 7.1), so the line can show a total once it is known.
                batch.Listing = Task.Run(() => ListBatchAsync(batch, batch.ListingStop.Token));
            }

            _batch = batch;
            _recycled = null;
            _recycleScan = 0;
            await WaitForPlacesAsync(batch).ConfigureAwait(false);
            _ = await CopyAllAsync(batch.Items, batch, asking.Token).ConfigureAwait(false);
            await RemovePartsLeftAsync(batch).ConfigureAwait(false);
            if (_stopped || batch.LeftSome)
            {
                batch.Stopped = true;
            }

            Complete(batch);
            return !batch.Gone;
        }
        finally
        {
            if (!batch.Done.Task.IsCompleted)
            {
                // Something unexpected ended it, and whoever waits for it must not wait for ever.
                batch.Stopped = true;
                Complete(batch);
            }

            batch.ListingStop.Cancel();
            _batch = null;
            lock (_gate)
            {
                if (ReferenceEquals(_asking, asking))
                {
                    _asking = null;
                }
            }
        }
    }

    /// <summary>
    /// Copies the items in order. Up to <see cref="Lanes"/> small files (<see cref="SmallFile"/>) go side by side, as
    /// they spend their time on round trips. Anything else waits for them first, so a link or a big file keeps its place
    /// (PLAN.md 7.1), but for a folder that <see cref="RunsOn"/>: its files go in the same lanes, and whoever made those
    /// waits for them. Marked server files are deleted side by side too
    /// (<see cref="DeleteServerFilesAsync"/>). False when the connection is gone or the batch is given up; the first
    /// item left is then named.
    /// </summary>
    private async Task<bool> CopyAllAsync(IEnumerable<CopyItem> items, Batch batch, CancellationToken askToken)
    {
        ItemState? folder = CurrentItem.Value;
        folder?.Entered = true;
        LaneSet lanes = folder?.Lanes ?? new LaneSet();
        bool alive = true;
        bool left = false;
        int index = 0;
        int deletedTo = 0;
        foreach (CopyItem item in items)
        {
            if (left)
            {
                AddLeft(item, batch);
                continue;
            }

            if (_stopped)
            {
                break;
            }

            int at = index++;
            if (at < deletedTo)
            {
                continue; // it went with those before it
            }

            bool small = IsSmall(item);
            long asks = small ? AsksFor(item) : 0;
            if (asks > 0 && item.Direction == CopyDirection.ToHere && !HasRoomFor(asks) && StaysHere(item, batch))
            {
                asks = 0;
            }

            alive &= await TakeEndedAsync(lanes).ConfigureAwait(false);
            bool runsOn = RunsOn(item, lanes, batch);
            if (!small)
            {
                if (!runsOn)
                {
                    alive &= await SettleAsync(lanes, batch, askToken).ConfigureAwait(false);
                }
            }
            else
            {
                while (alive && !_stopped && !_unanswered && lanes.Running.Count > 0 && (lanes.Running.Count >= Lanes || !HasRoomFor(asks)))
                {
                    // The next bytes can free room before a file ends.
                    bool full = lanes.Running.Count >= Lanes;
                    Task<Task<LaneEnd>> first = Task.WhenAny(lanes.Running);
                    await WaitForLanesAsync(first, full ? null : () => _stopped || _unanswered || HasRoomFor(asks)).ConfigureAwait(false);
                    if (!first.IsCompleted)
                    {
                        break;
                    }

                    Task<LaneEnd> done = await first.ConfigureAwait(false);
                    lanes.Running.Remove(done);
                    alive = lanes.Took(await done.ConfigureAwait(false));
                }

                if (lanes.HasAsideOutside(folder))
                {
                    // An earlier folder's question comes before more of this one.
                    alive &= await SettleAsync(lanes, batch, askToken).ConfigureAwait(false);
                }
            }

            if (alive && _unanswered)
            {
                // Sent after an unanswered one, it would wait out its minute behind it.
                alive = await EndLanesAsync(lanes, batch).ConfigureAwait(false);
            }

            if (_stopped)
            {
                break;
            }

            if (batch.GivesUp)
            {
                // First the files still waiting for their question.
                _ = await SettleAsync(lanes, batch, askToken).ConfigureAwait(false);
                batch.LeaveFrom(PathOf(item), WhyLeft(batch));
                AddLeft(item, batch);
                left = true;
                continue;
            }

            if (small)
            {
                Interlocked.Add(ref _asked, asks);
                folder?.Began();
                int place = lanes.Next();
                if (item is { Work: FileWork.Copy, Direction: CopyDirection.ToHere or CopyDirection.ToServer })
                {
                    // Before its lane runs, for a folder right behind it with the same name there (RunsOn).
                    (Claims claims, string claimed) = ClaimsAt(item, batch);
                    _ = claims.TryClaim(claimed, PathOf(item));
                }

                lanes.Running.Add(Task.Run(() => CopyInLaneAsync(place, item, asks, batch, askToken)));
            }
            else if (IsMarkedServerFile(item))
            {
                // Only marked items are deletes, so these are the batch's own.
                deletedTo = await DeleteServerFilesAsync(at, batch, askToken).ConfigureAwait(false);
                alive = !batch.Gone;
            }
            else
            {
                alive = await CopyEntryAsync(item, batch, askToken, runsOn ? lanes : null).ConfigureAwait(false);
            }
        }

        bool settled = folder?.Lanes is not null || await SettleAsync(lanes, batch, askToken).ConfigureAwait(false);
        return alive && settled && !batch.LeftSome;
    }

    /// <summary>Why the rest of a batch is skipped.</summary>
    private string WhyLeft(Batch batch) => !batch.Gone ? "the server does not answer" : _server.HasConnection ? Session.FilesClosed : ConnectionLost;

    /// <summary>Where an item comes from, in full.</summary>
    private string PathOf(CopyItem item) => item.Direction is CopyDirection.ToHere or CopyDirection.OnServer
        ? _server.Join(item.FromFolder, item.Entry.Name)
        : Path.Combine(item.FromFolder, item.Entry.Name);

    /// <summary>
    /// The biggest server file renamed in under a second; 0 after a slower one. Some servers copy to rename, so one
    /// over four times as big goes alone, or others would time out behind it.
    /// </summary>
    private long _quickRename;

    /// <returns>Whether the whole folder was gone through; after a stop its own end (its time, its removal) does not follow.</returns>
    private async Task<bool> CopyChildrenAsync(IReadOnlyList<FileEntry> children, Batch batch, SeenThere? seen, Func<FileEntry, CopyItem> item, CancellationToken askToken) =>
        await CopyAllAsync(ChildItems(children, batch, seen, item), batch, askToken).ConfigureAwait(false) && !_stopped;

    /// <summary>
    /// A folder's entries as items, in order. A link, pipe or device inside a copied folder is skipped. For Synchronise
    /// (<paramref name="seen"/>), what its list left out is not reported again, and nothing may be there yet where the
    /// others go.
    /// </summary>
    private static IEnumerable<CopyItem> ChildItems(IReadOnlyList<FileEntry> children, Batch batch, SeenThere? seen, Func<FileEntry, CopyItem> item)
    {
        string within = CurrentItem.Value?.Item.Inside ?? string.Empty;
        foreach ((FileEntry listed, LastTime? last) in ToCopy(children))
        {
            FileEntry child = seen is null ? listed : listed.AsItIs;
            if (seen?.Inside?.LeavesOut(child) == true)
            {
                continue;
            }

            if (seen is not null && child.Kind != FileKind.Folder && IsPartName(child.Name))
            {
                // It is reported but does not hold back the deletes. It was counted, so it is done.
                batch.NextFile();
                batch.AddDone(child.Size);
                batch.AddLeftOut();
                continue;
            }

            if (!batch.Filter.Takes(child.Name, child.Kind == FileKind.Folder))
            {
                batch.AddLeftOut();
                continue;
            }

            if (child.Kind is FileKind.Link or FileKind.Other)
            {
                batch.Skipped.AddNamed(new CopyProblem(within + child.Name, child.Kind == FileKind.Link ? "a link" : "not a file"));
                continue;
            }

            yield return item(child) with
            {
                JustListed = true,
                Within = within,
                Seen = seen is null ? null : new SeenThere(null, seen.Inside?.Folders.GetValueOrDefault(child.Name)),
                Last = last,
            };
        }
    }

    /// <summary>
    /// Which of the folder's entries are to be copied: all of them, or for Try Again only what did not come. An entry
    /// gone since then is returned as it was listed, so its own copy reports it.
    /// </summary>
    private static IEnumerable<(FileEntry Entry, LastTime? Last)> ToCopy(IReadOnlyList<FileEntry> children)
    {
        if (CurrentItem.Value?.Item.Last?.Inside is not { } inside)
        {
            return children.Select(child => (child, (LastTime?)null));
        }

        var now = new Dictionary<string, FileEntry>(StringComparer.Ordinal);
        foreach (FileEntry child in children)
        {
            now[child.Name] = child;
        }

        return inside.Select(item => (now.GetValueOrDefault(item.Entry.Name, item.Entry), item.Last));
    }

    /// <summary>Why a file whose name ends like a part's is neither copied nor synchronised.</summary>
    internal const string PartOfCopy = "a part of a copy that is not whole";

    internal static bool IsPartName(string name) => name.EndsWith(".shh-part", StringComparison.OrdinalIgnoreCase);

    private void Complete(Batch batch)
    {
        batch.Lost = batch.Gone && !_stopped && HasLost(batch.Server ?? _server);
        CopyReport report = batch.Report();
        if (!batch.ForEdit)
        {
            lock (_gate)
            {
                _totals.Add(report);
            }
        }

        batch.Done.TrySetResult(report);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Every exception is one file's failure; the rest of its folder goes on (PLAN.md 7.1).")]
    private async Task<bool> CopyEntryAsync(CopyItem item, Batch batch, CancellationToken askToken, LaneSet? lanes = null)
    {
        // Every file in the batch, at any depth, counts once, whatever its outcome; "file N" and "so far" on the
        // progress line come from here (PLAN.md 7.1).
        bool file = item.Work != FileWork.Delete && item.Entry.Kind != FileKind.Folder;
        if (file)
        {
            batch.NextFile();
        }

        bool stepsAside = false;
        int silences = batch.Silences;
        var state = new ItemState(item, CurrentItem.Value) { Lanes = lanes };
        CurrentItem.Value = state;
        if (lanes is not null)
        {
            state.Folder?.Began();
            state.AtEnd = () => EndFolder(state, batch);
        }

        try
        {
            if (item.NotRead is { } notRead)
            {
                (notRead.Skipped ? batch.Skipped : batch.Failed).Add(new CopyProblem(item.Entry.Name, notRead.Reason));
                return true;
            }

            if ((item.Direction is CopyDirection.ToServer or CopyDirection.OnThisPc) && FileNames.WindowsProblem(item.Entry.Name) is { } problem)
            {
                batch.Skipped.Add(new CopyProblem(item.Entry.Name, problem));
                return true;
            }

            if (item.Gone && !File.Exists(PathOf(item)))
            {
                batch.Failed.Add(new CopyProblem(item.Entry.Name, "it is not there any more · 7-Zip, for one, takes a file away as soon as it is dropped"));
                return true;
            }

            if (item.Work == FileWork.Delete)
            {
                if (batch.MayDelete())
                {
                    await DeleteEntryAsync(item, batch, askToken).ConfigureAwait(false);
                }

                return true;
            }

            if (IsOwnPartName(item, batch))
            {
                return true;
            }

            if (item.Entry.Kind != FileKind.Folder && IsPartName(item.ToName ?? item.Entry.Name))
            {
                // The neighbour's copy writes and removes that name itself, and a cut one would resume onto what is in
                // it.
                batch.Skipped.Add(new CopyProblem(item.Entry.Name, IsPartName(item.Entry.Name) ? PartOfCopy : "a name that ends in .shh-part is the copy's own"));
                return true;
            }

            if (item.Direction == CopyDirection.OnServer && !await GuardOnServerAsync(item, batch).ConfigureAwait(false))
            {
                return true;
            }

            if (item.Direction == CopyDirection.OnThisPc && !GuardOnThisPc(item, batch))
            {
                return true;
            }

            if (item.Direction is CopyDirection.ToHere or CopyDirection.ToServer && !await AskForFolderAsync(batch, () => GuardAcrossSidesAsync(item, batch)).ConfigureAwait(false))
            {
                return true;
            }

            if (item.Work == FileWork.Move)
            {
                await MoveEntryAsync(item, batch, askToken).ConfigureAwait(false);
                return true;
            }

            // A folder made or entered last time exists by now; what is still to come checks itself.
            if (item.Seen is not null && item.Last is null or { Made: false, Inside: null })
            {
                string toName = item.ToName ?? item.Entry.Name;
                if (item.Direction is CopyDirection.ToServer or CopyDirection.OnServer)
                {
                    await EnsureAsSeenAsync(item.Seen, remote: true, _server.Join(item.ToFolder, toName), askToken).ConfigureAwait(false);
                }
                else if (FileNames.WindowsProblem(toName) is null)
                {
                    await EnsureAsSeenAsync(item.Seen, remote: false, Path.Combine(item.ToFolder, toName), askToken).ConfigureAwait(false);
                }
            }

            if (item.Direction == CopyDirection.ToHere)
            {
                await CopyToHereAsync(item, batch, FileWork.Copy, item.Ask, askToken).ConfigureAwait(false);
            }
            else if (item.Direction == CopyDirection.ToServer)
            {
                await CopyToServerAsync(item, batch, FileWork.Copy, item.Ask, askToken).ConfigureAwait(false);
            }
            else if (item.Direction == CopyDirection.OnServer)
            {
                await CopyOnServerAsync(item, batch, askToken).ConfigureAwait(false);
            }
            else
            {
                await CopyOnThisPcAsync(item, batch, askToken).ConfigureAwait(false);
            }

            return true;
        }
        catch (AskInOrderException)
        {
            // Nothing was written: the file is copied again in order, after the small files in flight, and counted then
            // (CopyAllAsync).
            stepsAside = true;
            if (file)
            {
                batch.PreviousFile();
            }

            throw;
        }
        catch (OperationCanceledException) when (askToken.IsCancellationRequested && !state.Moved)
        {
            // Stopped before any byte moved, so it has not failed.
            return true;
        }
        catch (Exception ex)
        {
            string name = state.Over is { } there && (!state.OfSource || ex is IncompleteCopyException) ? there : item.Entry.Name;
            bool silent = IsSilence(ex);
            batch.Failed.Add(new CopyProblem(name, NameRefused(ex, item, state.Moved) ?? ReasonOf(ex)));
            return GoesOnAfter(ex, silent, item, state.Moved, batch);
        }
        finally
        {
            if (file && !stepsAside)
            {
                batch.AddDone(item.Entry.Size);
            }

            if (!stepsAside && lanes is null && state.NotCome() is { } notCome)
            {
                AddNotCome(notCome, state.Folder, batch);
            }

            // One of the folder's files may have had no answer, which is counted later.
            if (state is { Channel: not null, Silence: null } && batch.Silences == silences && (lanes is null || !_unanswered))
            {
                // Whatever became of it, the server answered. After Stop nothing else may show that.
                Moved();
                batch.Answered();
            }

            if (!HasCompany)
            {
                EndSilence(batch);
            }

            if (lanes is not null)
            {
                state.Ended();
            }
        }
    }

    /// <summary>The last of a folder that shared the lanes has ended.</summary>
    private void EndFolder(ItemState state, Batch batch)
    {
        if (state.Copied && !_stopped && !batch.Gone && !batch.LeftSome)
        {
            batch.AddFolder(copied: true, moved: false);
        }

        if (state.NotCome() is { } notCome)
        {
            AddNotCome(notCome, state.Folder, batch);
        }

        state.Folder?.Ended();
    }

    /// <summary>What a failure means for the copy channel and the items after it; false when the connection is gone.</summary>
    private bool GoesOnAfter(Exception ex, bool silent, CopyItem item, bool moved, Batch batch)
    {
        if (silent)
        {
            LeaveIfSilent(ex);
        }
        else if (!KeepsChannel(ex, item) || moved)
        {
            if (HasCompany)
            {
                // The other lanes use the channel, so it is dropped when they are done.
                _laneFailed = true;
            }
            else
            {
                DropChannel();
            }
        }

        if (!IsGone(ex, item))
        {
            return true;
        }

        batch.Gone = true;
        return false;
    }

    /// <summary>For a file whose size and time were just listed, because asking again would cost a request per file.</summary>
    private static Task<(long Size, DateTime Changed)?> NotAsked { get; } = Task.FromResult<(long Size, DateTime Changed)?>(null);

    /// <summary>The server files that some tab of the app is writing now, each with its account before it.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PlaceClaim> s_sending = new(StringComparer.Ordinal);

    /// <summary>SFTP's last second, in 2106.</summary>
    private static readonly DateTime s_lastTime = DateTime.UnixEpoch.AddSeconds(uint.MaxValue);

    /// <summary>The library's message when the server sent no text.</summary>
    private static readonly string s_failureWithoutText = new SftpException(StatusCode.Failure).Message;

    /// <summary>A server tells whole seconds, and writes what it still has a little after the line has dropped.</summary>
    private static readonly TimeSpan ClockSlack = TimeSpan.FromSeconds(5);
}
