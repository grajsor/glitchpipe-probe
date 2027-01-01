using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Renci.SshNet.Common;

namespace Ssh.App;

/// <summary>Shows this PC and the server side by side (PLAN.md 7.1).</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The window closes a tab through DisposeSession, which closes the queue and disposes the files off the UI thread.")]
public partial class FileView : UserControl, IAppTab, IFileDesk
{
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly LocalFiles _local = new();
    private readonly Dictionary<(FilePane Pane, bool Local), string> _remembered = [];
    private readonly Dictionary<(FilePane Pane, string Root), string> _driveFolders = [];
    private readonly Dictionary<FilePane, SideSwitch> _sideSwitches = [];
    private FilePane? _lastLocalPane;
    private FilePane? _lastServerPane;
    private IFileSide? _nameSide;
    private string? _promptShown;
    private RemoteFiles _files;
    private FilePane _activePane;
    private CopyQueue? _queue;
    private RemoteFiles? _queueFiles;

    // The uploads that a dropped connection cut are kept for the new queue after a reconnect (PLAN.md 7.1).
    private readonly ContinuedUploads _continued = new();
    private ServerEdits? _edits;
    private (string Text, string Brush)? _editStatus;
    private string _editSelection = string.Empty;

    /// <summary>What the status line says of a lost connection; null while connected, or until the loss is noticed.</summary>
    private (string Words, string Brush)? _lost;

    /// <summary>The question F8 asked, answered or not; the next F8 replaces it.</summary>
    private Question? _deleteAsked;

    private bool _copying;
    private bool _readingRow;
    private readonly List<ServerDrag> _drags = [];

    /// <summary>Dropped files still being read from their program, or null.</summary>
    private VirtualDrop? _virtualDrop;

    /// <summary>True while files move outside the queue, to Explorer or out of another program.</summary>
    private bool HasDrag => _drags.Count > 0 || _virtualDrop is not null;

    private FileWork _work = FileWork.Copy;

    /// <summary>The folder that the running copy downloads into on this PC.</summary>
    private string? _copyTargetFolder;

    public bool CopyingInto(string folder) =>
        _copying && _copyTargetFolder is { } target && string.Equals(target, folder, StringComparison.OrdinalIgnoreCase);

    /// <summary>Small files report thousands of times a second; the line is redrawn at most ten.</summary>
    private static readonly TimeSpan ProgressPaintInterval = TimeSpan.FromMilliseconds(100);

    private DateTime _lastProgressPaint;

    /// <summary>The last report the paint gate held back. It is painted when the 100 ms end, so a finished file shows 100 %.</summary>
    private CopyProgress? _heldProgress;

    private DispatcherTimer? _heldPaint;

    /// <summary>An edit's transfer shows only after this long, so that a quick save moves nothing on screen (PLAN.md 7.1).</summary>
    private static readonly TimeSpan EditShownAfter = TimeSpan.FromMilliseconds(500);

    /// <summary>An edit's transfer that is too new to show. It is painted once it is old enough, unless it ends first.</summary>
    private CopyProgress? _youngEdit;

    private DispatcherTimer? _youngEditPaint;

    /// <summary>Shows the work on the row again, with why it does not go on.</summary>
    private Action<string>? _workWaits;

    /// <summary>Shows the work asked for while the previous one was stopping, once that has ended.</summary>
    private Action? _workNext;

    /// <summary>The row shows an edit's transfer. When it ends, the row goes away or shows <see cref="_result"/> again.</summary>
    private bool _editRow;

    /// <summary>Shows the last result again; null once its × was pressed or the next copy began.</summary>
    private Action? _result;

    /// <summary>The copy that the connection cut, with the <see cref="_result"/> that reports it (<see cref="GoesOn"/>).</summary>
    private (Action Result, CopyReport Report)? _cut;

    /// <summary>The copy that goes on by itself when the files are back, while the row still shows its result.</summary>
    private CopyReport? GoesOn => _cut is { } cut && ReferenceEquals(cut.Result, _result) ? cut.Report : null;

    /// <summary>The percentage on the badge; null while it is not known.</summary>
    private int? _percent;

    /// <summary>The notices just took height from the panes (<see cref="KeepCursorInSight"/>).</summary>
    private bool _noticesGrew;

    /// <summary>Each pane's cursor: the row that last had its keyboard.</summary>
    private readonly Dictionary<FilePane, FilePane.FileRow> _cursors = [];

    private int _asks;

    /// <summary>The not-saved row is there (PLAN.md 7.1).</summary>
    private bool _notSaved;
    private TaskCompletionSource _active = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _isActive;

    private bool _isShown;
    private bool _consoleHadFocus;
    private bool _disposed;
    private bool _terminalClosed;
    private bool _reopening;
    private DateTime _retryAfter;
    private FilesState _lastState = FilesState.Connected;
    private string _failedStatus = string.Empty;
    private string _pillQuestion = string.Empty;
    private bool _naming;
    private bool _shownBefore;

    /// <summary>The day the panes' changed times are written for.</summary>
    private DateTime _day = DateTime.Now.Date;
    private bool _loadedOnce;
    private NameMode _nameMode;
    private FilePane? _namePane;
    private string _nameFolder = string.Empty;
    private FileEntry? _nameEntry;
    private ModalDialog? _copyDialog;
    private CopyDialogPage? _copyDialogPage;
    private CopyRequest? _copyRequest;
    private bool _copyDialogClosed;

    private sealed record CopyRequest(
        bool FromLocal,
        string FromFolder,
        bool ToLocal,
        string ToFolder,
        IReadOnlyList<FileEntry> Entries,
        FileWork Work,
        string PathAtOpen);

    private sealed class SideSwitch
    {
        public int Version;
    }

    private enum NameMode
    {
        Rename,
        NewFolder,
        NewFile,
    }

    public FileView(SessionView terminal, RemoteFiles files)
    {
        InitializeComponent();
        InitDivider();
        InitCompare();
        Terminal = terminal;
        Terminal.PropertyChanged += Terminal_PropertyChanged;
        _files = files;
        LeftPane.RemoteName = files.Name;
        RightPane.RemoteName = files.Name;
        LeftPane.Init(_local, local: true, "Local");
        RightPane.Init(files, local: false, "Remote");
        LeftPane.Owner = this;
        RightPane.Owner = this;
        LeftPane.RowsDropped += DropRows;
        RightPane.RowsDropped += DropRows;
        LeftPane.DropTaken += PutAwayMessage;
        RightPane.DropTaken += PutAwayMessage;
        LeftPane.PathsDropped += DropPaths;
        RightPane.PathsDropped += DropPaths;
        LeftPane.VirtualDropped += DropVirtual;
        RightPane.VirtualDropped += DropVirtual;
        LeftPane.SideRequested += (pane, remote) => _ = SwitchSideAsync(pane, remote);
        RightPane.SideRequested += (pane, remote) => _ = SwitchSideAsync(pane, remote);
        LeftPane.DriveRequested += (pane, root) => _ = OpenDriveAsync(pane, root);
        RightPane.DriveRequested += (pane, root) => _ = OpenDriveAsync(pane, root);
        LeftPane.SelectionChanged += _ => OnPaneChanged(LeftPane);
        RightPane.SelectionChanged += _ => OnPaneChanged(RightPane);
        LeftPane.RightUsed += OnRightUsed;
        RightPane.RightUsed += OnRightUsed;
        LeftPane.Activated += OnPaneActivated;
        RightPane.Activated += OnPaneActivated;
        LeftPane.DraggedOut += OnDraggedOut;
        RightPane.DraggedOut += OnDraggedOut;
        LeftPane.DragListing += OnDragListing;
        RightPane.DragListing += OnDragListing;
        LeftPane.FileOpened += (pane, entry, noFolder) => _ = ViewOpenedAsync(pane, entry, noFolder);
        RightPane.FileOpened += (pane, entry, noFolder) => _ = ViewOpenedAsync(pane, entry, noFolder);
        LeftPane.KeyRequested += RunKey;
        RightPane.KeyRequested += RunKey;
        LeftPane.RowRequested += RunKey;
        RightPane.RowRequested += RunKey;
        LeftPane.MenuClosed += () => _closingKeyHeld = true;
        RightPane.MenuClosed += () => _closingKeyHeld = true;
        LeftPane.FolderChanged += () => OnPaneFolderChanged(LeftPane);
        RightPane.FolderChanged += () => OnPaneFolderChanged(RightPane);
        Console.Init(this, StopCopies, () => Terminal.TerminalScheme);
        Console.Focused += () => _consoleHadFocus = true;
        Console.PaneRequested += () => _activePane?.FocusRowInSight();
        Console.PaneKey += RunKey;
        Console.ClipboardHeld += OnClipboardHeld;
        _heldTimer.Tick += (_, _) => EndHeld();
        LeftPane.Failed += ShowFailed;
        RightPane.Failed += ShowFailed;
        LeftPane.Warned += message => ShowStatus(message, "Warn");
        RightPane.Warned += message => ShowStatus(message, "Warn");
        LeftPane.LateChanged += SayOpening;
        RightPane.LateChanged += SayOpening;
        LeftPane.StarClicked += OpenFavourites;
        RightPane.StarClicked += OpenFavourites;
        InitFavourites();
        LeftPane.FolderCounted += OnFolderCounted;
        RightPane.FolderCounted += OnFolderCounted;
        PreviewKeyDown += OnPreviewKeyDown;
        RenameButton.Click += (_, _) => RunKey(KeyCommand.FileRename);
        ViewButton.Click += (_, _) => RunKey(KeyCommand.FileView);
        EditButton.Click += (_, _) => RunKey(KeyCommand.FileEdit);
        CopyButton.Click += (_, _) => RunKey(KeyCommand.FileCopy);
        MoveButton.Click += (_, _) => RunKey(KeyCommand.FileMove);
        NewFolderButton.Click += (_, _) => RunKey(KeyCommand.FileNewFolder);
        DeleteButton.Click += (_, _) => RunKey(KeyCommand.FileDelete);
        ShowKeys();

        // The width is not bound to the bar's width. A bar wider than the tab is laid out at its own width, so a wide
        // key row would never wrap.
        SizeChanged += (_, e) =>
        {
            KeyRow.Width = NameRow.Width = Math.Max(0, e.NewSize.Width - KeyBar.Margin.Left - KeyBar.Margin.Right);

            // There is still room to type the new name beside a long one.
            NameLabel.MaxWidth = Math.Min(300, NameRow.Width / 2);
        };
        NameField.KeyDown += NameField_KeyDown;
        NameField.LostKeyboardFocus += NameField_LostKeyboardFocus;

        // A question or a menu may take the keyboard and not give it back to the name field.
        AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (_naming && !ReferenceEquals(e.NewFocus, NameField) && !FilePane.ComesBack(NameField, e))
            {
                CancelName(focus: false);
            }

            LeftPane.LeaveFields(e);
            RightPane.LeaveFields(e);
        }), handledEventsToo: true);
        StatusLine.SizeChanged += (_, _) => ShowWholeLine();
        FindBar.Attach(Viewer);
        FindBar.OpenChanged += () => ViewerKeys.Visibility = FindBar.IsOpen ? Visibility.Collapsed : Visibility.Visible;
        CopyRow.CloseRequested += StopOrClear;
        CopyRow.RetryRequested += TryAgain;
        NotSaved.RetryRequested += () => _ = RetryFailedSavesAsync();
        NotSaved.CloseRequested += () => _edits?.DismissFailed();
        foreach (FilePane pane in new[] { LeftPane, RightPane })
        {
            pane.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
            {
                if (e.NewFocus is ListViewItem { DataContext: FilePane.FileRow row })
                {
                    _cursors[pane] = row;
                }
            }), handledEventsToo: true);
            pane.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) => KeepCursorInSight(pane, e)));
        }

        _activePane = RightPane;
        _watch.Tick += (_, _) => Faults.Quiet(WatchAsync(), "a file tab's watch");
        _watch.Start();
        Loaded += (_, _) => Faults.Watch(FirstShownAsync(), "reading the folders", this);
    }

    private async Task FirstShownAsync()
    {
        if (!_loadedOnce)
        {
            _loadedOnce = true;

            // Both panes are already home. They are read again so one pane's error still shows after the other has
            // loaded.
            await Task.WhenAll(LeftPane.ReloadAsync(), RightPane.ReloadAsync()).ConfigureAwait(true);
            ActivatePane(RightPane);
            UpdatePrompt();
            if (SelectionShown && !LeftPane.HasShown && LeftPane.LastFailure is { } reason)
            {
                // The right pane was slow, and `opening …` replaced the error.
                ShowFailed($"{LeftPane.Folder}: {reason}");
            }

            // Loading may have been slow, so the keyboard is not taken from the drawer or from a path being typed.
            if (Window.GetWindow(this) is not MainWindow { TabMayTakeKeyboard: false } &&
                !(Keyboard.FocusedElement is TextBox field && IsAncestorOf(field)))
            {
                RightPane.FocusList();
            }
        }

        DragTrace.Write("files loaded");
    }

    public SessionView Terminal { get; }

    /// <summary>
    /// True if Files (SFTP) on this terminal goes to this tab. It is false once the terminal is on another server or
    /// its files command has changed.
    /// </summary>
    internal bool IsFilesOf(SessionView terminal) =>
        ReferenceEquals(Terminal, terminal) && (!terminal.IsConnected || terminal.OpensFilesOf(_files));

    public UIElement Element => this;

    public string TabTitle => $"{(_files.CommandUser is { } user ? user + " " : string.Empty)}files · {Terminal.TabTitle}";

    public string PillTitle => TabTitle;

    public string TabAddress => Terminal.TabAddress;

    public string? PillTip => null;

    public string TabAutomationName => $"{TabTitle} tab";

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value)
            {
                return;
            }

            _isActive = value;
            if (value)
            {
                _active.TrySetResult();
                if (_shownBefore && !_disposed)
                {
                    _ = ShownAgainAsync();
                }

                _shownBefore = true;
            }
            else
            {
                _active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PillLook)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PillStatus)));
        }
    }

    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isShown == value)
            {
                return;
            }

            _isShown = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsShown)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(PillLook)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(PillStatus)));
        }
    }

    public string PillLook => IsActive ? "on" : IsShown ? "shown" : "off";

    /// <summary>This is on, shown or off, plus " · asks" while a question waits, or " · not saved" for its "!" mark.</summary>
    public string PillStatus => _asks > 0 ? $"{PillLook} · asks" : ShowsFailedMark ? $"{PillLook} · not saved" : PillLook;


    private void Terminal_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ColourName) or nameof(ColourBrush) or nameof(HasColour))
        {
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(e.PropertyName));
        }
        else if (e.PropertyName == nameof(SessionView.TerminalScheme))
        {
            Console.SchemeChanged();
        }
        else if (e.PropertyName == nameof(TabTitle))
        {
            // The pill shows the terminal's title, so renaming the session changes it and the automation name (PLAN.md
            // 7.1).
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(TabTitle)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(PillTitle)));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(TabAutomationName)));
        }
    }

    /// <summary>Stops following the terminal's colours and title.</summary>
    private void DetachTerminal() => Terminal.PropertyChanged -= Terminal_PropertyChanged;

    public string ColourName => Terminal.ColourName;

    public System.Windows.Media.Brush? ColourBrush => Terminal.ColourBrush;

    public bool HasColour => Terminal.HasColour;

    /// <summary>True while the name field of F2 or F7 is open. The panes then hold back their reads of a change.</summary>
    public bool IsNaming => _naming;

    /// <summary>
    /// Reads the server's folder again when the tab is shown, as the shell in the next tab may have changed it. This
    /// PC's folder is read if its watcher saw a change (PLAN.md 7.1).
    /// </summary>
    private async Task ShownAgainAsync()
    {
        bool connected = _lastState == FilesState.Connected && _files.IsConnected;
        Task[] reloads =
        [
            .. new[] { LeftPane, RightPane }.Select(pane =>
                pane.Side is LocalFiles ? pane.ReloadIfChangedAsync()
                : connected ? pane.ReloadAsync()
                : Task.CompletedTask),
        ];
        await Task.WhenAll(reloads).ConfigureAwait(true);
    }

    public string PillQuestion
    {
        get => _pillQuestion;
        set
        {
            _pillQuestion = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PillQuestion)));
        }
    }

    public bool ShowsQuestionMark => false;

    public bool ShowsBellMark => false;

    public bool ShowsActivityMarkNow => false;

    public bool ShowsInputToggle => false;

    public bool ReceivesInput => false;

    public bool ShowsLeftOutMark => false;

    public bool HasBadge => _copying || HasDrag;

    /// <summary>A waiting question shows the Warn "!" mark, not a badge (PLAN.md 7).</summary>
    public bool ShowsAsksMark => _asks > 0;

    /// <summary>True for a failed save that is not dealt with. A waiting question takes priority.</summary>
    public bool ShowsFailedMark => _notSaved && _asks == 0;

    public string BadgeText => _copying
            ? _work switch
            {
                FileWork.Move => WithPercent("moving"),
                FileWork.Delete => "deleting",
                _ => WithPercent("copying"),
            }
            : "copying";

    private string WithPercent(string word) => _percent is { } percent
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{word} {percent} %")
        : word;

    public Brush BadgeBrush => _copying || HasDrag ? (Brush)(TryFindResource("Acc") ?? Brushes.Gray) : Brushes.Gray;

    public string? CloseQuestion
    {
        get
        {
            string? copy = _copying
                ? _work switch
                {
                    FileWork.Move => $"stop the move and close {TabTitle}?",
                    FileWork.Delete => $"stop deleting and close {TabTitle}?",
                    _ => $"stop the copy and close {TabTitle}?",
                }
                : HasDrag
                    ? $"stop the copy and close {TabTitle}?"
                    : null;
            string? edit = UnsentCloseLine();
            string? question = edit is null ? copy : copy is null ? edit : $"{copy} {edit}";
            return OpenEditCount switch
            {
                0 => question,
                1 => $"1 file is open for editing{CloseQuestions.LaterSaves(_files.Name)} · {question ?? "close?"}",
                int open => $"{open} files are open for editing{CloseQuestions.LaterSaves(_files.Name)} · {question ?? "close?"}",
            };
        }
    }

    /// <summary>True if an edit has work the server has not been sent.</summary>
    public bool HasUnsentEdits => _edits?.HasUnsent == true;

    /// <summary>Returns false if an edit was left unsent.</summary>
    public Task<bool> SaveEditsBeforeCloseAsync() => _edits?.SaveUnsentAsync() ?? Task.FromResult(true);

    /// <summary>Used for the logoff notice.</summary>
    public IReadOnlyList<UnsentEdit> UnsentEdits => _edits?.UnsentEdits ?? [];

    /// <summary>The window and Open Layout count edits, not tabs.</summary>
    public int UnsentEditCount => _edits?.UnsentCount ?? 0;

    /// <summary>How many files opened with F4 an editor may still have, for the close questions.</summary>
    public int OpenEditCount => _edits?.OpenCount ?? 0;

    /// <summary>A save already failed or was cancelled in this run: the close questions then also offer Close Without Saving.</summary>
    public bool OffersCloseWithoutSaving => _edits?.UnsentAfterFailedSave == true;

    /// <summary>Called before Save and Close uploads.</summary>
    public void StopWork()
    {
        StopCopies();
        foreach (ServerDrag drag in _drags.ToArray())
        {
            drag.Stop();
        }
    }

    /// <summary>Says which edits would lose their work.</summary>
    private string? UnsentCloseLine()
    {
        if (_edits is not { } edits || edits.UnsentCount == 0)
        {
            return null;
        }

        return edits.UnsentCount == 1
            ? $"{edits.UnsentNames[0]} is not saved to {_files.Name} yet · save it and close the tab?"
            : $"{edits.UnsentCount} edits are not saved to {_files.Name} yet · save them and close the tab?";
    }

    public bool IsCopying => _copying || HasDrag;

    LocalFiles IFileDesk.Here => _local;

    RemoteFiles IFileDesk.Server => _files;

    string IFileDesk.HereFolder => SideFolder(local: true);

    string IFileDesk.ServerFolder => SideFolder(local: false);

    Task<string?> IFileDesk.GoHereAsync(string folder) => OnUiAsync(() => GoSideAsync(local: true, folder));

    Task<string?> IFileDesk.GoServerAsync(string folder) => OnUiAsync(() => GoSideAsync(local: false, folder));

    Task<CopyReport> IFileDesk.CopyAsync(IReadOnlyList<CopyItem> items) => OnUiAsync(() =>
    {
        if (_queue?.IsRunning != true)
        {
            _work = FileWork.Copy;
            _percent = null;
        }

        _copying = true;
        RaiseCopyState();
        return Queue().Add(items);
    });

    async Task IFileDesk.ChangedAsync(bool server)
    {
        if (_disposed)
        {
            return;
        }

        await Dispatcher.InvokeAsync(async () =>
        {
            await ReloadSideAsync(local: !server).ConfigureAwait(true);
        }).Task.Unwrap().ConfigureAwait(true);
    }

    void IFileDesk.Print(string text) => Console.Print(text);

    void IFileDesk.Clear() => Console.Clear();

    void IFileDesk.CloseTab() => Dispatcher.InvokeAsync(() => (Window.GetWindow(this) as MainWindow)?.CloseTabFromView(this));

    private async Task<T> OnUiAsync<T>(Func<Task<T>> work)
    {
        Task<T> task = await Dispatcher.InvokeAsync(work);
        return await task;
    }

    private void StopCopies()
    {
        _virtualDrop?.Stop();
        _queue?.Stop();
    }

    /// <summary>Set only when it changes: setting it redraws the command line's row, even during a command.</summary>
    private void UpdatePrompt()
    {
        string prompt = $"{(_files.CommandUser is { } user ? user + "@" : string.Empty)}{_files.Name}:{SideFolder(local: false)}> ";
        if (!string.Equals(prompt, _promptShown, StringComparison.Ordinal))
        {
            _promptShown = prompt;
            Console.Prompt = prompt;
        }
    }

    private static bool IsSide(IFileSide side, bool local) => (side is LocalFiles) == local;

    private static bool SameSide(IFileSide? left, IFileSide right) =>
        left is not null && (left is LocalFiles) == (right is LocalFiles);

    private void OnPaneFolderChanged(FilePane pane)
    {
        bool local = pane.Side is LocalFiles;
        _remembered[(pane, local)] = pane.Folder;
        if (local)
        {
            _lastLocalPane = pane;
            if (DriveOf(pane.Folder) is { Length: > 0 } root)
            {
                _driveFolders[(pane, root)] = pane.Folder;
            }
        }
        else
        {
            _lastServerPane = pane;
        }

        ShowStar(pane);
        UpdatePrompt();
    }

    /// <summary>The drive's root in upper case, such as <c>D:\</c>; null for the list of drives.</summary>
    private static string? DriveOf(string folder) => Path.GetPathRoot(folder)?.ToUpperInvariant();

    /// <summary>
    /// A drive picked in the pane's menu (PLAN.md 7.1) opens at the folder last used there, else at its root. The drive
    /// already shown goes to its root.
    /// </summary>
    private Task OpenDriveAsync(FilePane pane, string root)
    {
        string drive = root.ToUpperInvariant();
        bool shown = pane.Side is LocalFiles && DriveOf(pane.Folder) == drive;
        string folder = !shown && _driveFolders.TryGetValue((pane, drive), out string? last) ? last : root;
        return SwitchSideAsync(pane, toRemote: false, folder, fallback: root);
    }

    /// <summary>Returns the active pane if it shows that side, else the one last used, else any that shows it.</summary>
    private FilePane? ShownPane(bool local) =>
        new[] { _activePane, local ? _lastLocalPane : _lastServerPane, LeftPane, RightPane }
            .FirstOrDefault(pane => pane?.Side is { } side && IsSide(side, local));

    private string SideFolder(bool local)
    {
        if (ShownPane(local) is { } shown)
        {
            return shown.Folder;
        }

        FilePane? last = local ? _lastLocalPane : _lastServerPane;
        if (last is not null && _remembered.TryGetValue((last, local), out string? remembered) && remembered.Length > 0)
        {
            return remembered;
        }

        if (_activePane is not null && _remembered.TryGetValue((_activePane, local), out string? own) && own.Length > 0)
        {
            return own;
        }

        foreach (FilePane pane in new[] { LeftPane, RightPane })
        {
            if (_remembered.TryGetValue((pane, local), out string? folder) && folder.Length > 0)
            {
                return folder;
            }
        }

        return local ? _local.Home : _files.Home;
    }

    private async Task<bool> ReloadSideAsync(bool local, FilePane? selecting = null, string? newName = null)
    {
        if (selecting is not null && newName is not null && IsSide(selecting.Side, local))
        {
            selecting.SelectAfterReload(newName);
        }

        FilePane[] panes = [.. new[] { LeftPane, RightPane }.Where(pane => IsSide(pane.Side, local))];
        await Task.WhenAll(panes.Select(pane => pane.ReloadAsync())).ConfigureAwait(true);
        if (newName is not null && selecting?.HiddenAfter is { } hidden)
        {
            // Said after both panes have written their selection in the status.
            ShowStatus($"{FileWords.Visible(hidden)} is there · the filter hides it", "Warn");
        }

        return panes.Length > 0;
    }

    private async Task<string?> GoSideAsync(bool local, string folder)
    {
        if (ShownPane(local) is { } shown)
        {
            return await shown.GoAsync(folder).ConfigureAwait(true);
        }

        try
        {
            if (local)
            {
                _ = await _local.ListAsync(folder).ConfigureAwait(true);
            }
            else
            {
                _ = await _files.ListAsync(folder).ConfigureAwait(true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SshException or InvalidOperationException or
            ArgumentException or NotSupportedException or System.Net.Sockets.SocketException)
        {
            return OneLine(ex.Message);
        }

        FilePane holder = (local ? _lastLocalPane : _lastServerPane) ?? _activePane ?? LeftPane;
        _remembered[(holder, local)] = folder;
        if (!local)
        {
            UpdatePrompt();
        }

        return null;
    }

    private FilePane OtherPane(FilePane pane) => ReferenceEquals(pane, LeftPane) ? RightPane : LeftPane;

    private SideSwitch SwitchOf(FilePane pane)
    {
        if (!_sideSwitches.TryGetValue(pane, out SideSwitch? state))
        {
            state = new SideSwitch();
            _sideSwitches[pane] = state;
        }

        return state;
    }

    /// <summary>
    /// Opens <paramref name="folder"/>, else the folder the pane last had there. If that does not open, it tries
    /// <paramref name="fallback"/>, else home.
    /// </summary>
    private async Task SwitchSideAsync(FilePane pane, bool toRemote, string? folder = null, string? fallback = null)
    {
        if (_disposed)
        {
            return;
        }

        SideSwitch state = SwitchOf(pane);
        bool local = !toRemote;
        int version = ++state.Version;
        if (folder is null && _remembered.TryGetValue((pane, local), out string? remembered) && remembered.Length > 0)
        {
            folder = remembered;
        }
        else if (folder is null)
        {
            FilePane other = OtherPane(pane);
            folder = IsSide(other.Side, local) ? other.Folder : local ? _local.Home : _files.Home;
        }

        bool? ok = local
            ? await pane.ShowSideAsync(_local, folder).ConfigureAwait(true)
            : await ShowRemoteSideAsync(pane, folder).ConfigureAwait(true);
        if (ok is null)
        {
            // A newer switch or folder took over, and it decides what the pane shows.
            if (state.Version == version)
            {
                _sideSwitches.Remove(pane);
            }

            return;
        }

        if (state.Version != version)
        {
            return;
        }

        if (ok is false)
        {
            string home = fallback ?? (local ? _local.Home : _files.Home);
            string? reason = pane.LastFailure;
            bool opened = false;
            if (!string.Equals(folder, home, StringComparison.Ordinal))
            {
                bool? retried = local
                    ? await pane.ShowSideAsync(_local, home).ConfigureAwait(true)
                    : await ShowRemoteSideAsync(pane, home).ConfigureAwait(true);
                if (state.Version != version)
                {
                    return;
                }

                if (retried is null)
                {
                    _sideSwitches.Remove(pane);
                    return;
                }

                if (retried is true)
                {
                    opened = true;
                    ShowStatus($"{folder}: {reason ?? "it did not work"} · showing {fallback ?? "the home folder"}", "Warn");
                }
            }

            // A drive that did not open, perhaps after many seconds, leaves the keyboard where it is too.
            if (!IsSide(pane.Side, local) || (fallback is not null && !opened))
            {
                _sideSwitches.Remove(pane);
                return;
            }
        }

        _sideSwitches.Remove(pane);

        // A drive can take many seconds to open, so a user who has moved on keeps the keyboard.
        if (fallback is null || pane.IsKeyboardFocusWithin)
        {
            ActivatePane(pane);
            pane.FocusList();
        }
    }

    private async Task<bool?> ShowRemoteSideAsync(FilePane pane, string folder, FolderPlace? place = null, string? row = null)
    {
        while (true)
        {
            RemoteFiles target = _files;
            bool? ok = await pane.ShowSideAsync(target, folder, place, row).ConfigureAwait(true);
            if (ok is null || ReferenceEquals(target, _files))
            {
                return ok;
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Gives the keyboard back to the part that had it, a pane or the command line.</summary>
    public void RefreshFocus()
    {
        if (!IsActive || _disposed)
        {
            return;
        }

        UpdateLayout();
        if (_viewerOpen)
        {
            FocusViewer();
        }
        else if (_naming)
        {
            // A question or another program had the keyboard meanwhile.
            _ = NameField.Focus();
        }
        else if (_consoleHadFocus)
        {
            Console.FocusConsole();
        }
        else
        {
            _activePane.FocusRowInSight();
        }
    }

    public void MovedTo(Window window)
    {
        // Everything of a file tab is inside it, also an open viewer, so there is nothing to do.
    }

    public void SettingsChanged(AppSettings before, AppSettings after)
    {
        Console.SettingsChanged(before, after);
        if (before.TerminalFont != after.TerminalFont || before.TerminalFontSize != after.TerminalFontSize)
        {
            _viewerScrollShown = 0; // another font shows another share of the file
            Viewer.FontChanged();
        }

        if (!before.Keys.Equals(after.Keys))
        {
            ShowKeys();
        }
    }

    /// <summary>A command without a key shows only its name (PLAN.md 5).</summary>
    private void ShowKeys()
    {
        KeyMap keys = AppSettings.Current.KeyMap;
        RenameButton.Content = KeyButtonText(keys, KeyCommand.FileRename, "Rename…");
        ViewButton.Content = KeyButtonText(keys, KeyCommand.FileView, "View");
        EditButton.Content = KeyButtonText(keys, KeyCommand.FileEdit, "Edit");
        CopyButton.Content = KeyButtonText(keys, KeyCommand.FileCopy, "Copy…");
        MoveButton.Content = KeyButtonText(keys, KeyCommand.FileMove, "Move…");
        NewFolderButton.Content = KeyButtonText(keys, KeyCommand.FileNewFolder, "New Folder…");
        DeleteButton.Content = KeyButtonText(keys, KeyCommand.FileDelete, "Delete");
    }

    /// <summary>Gives <c>F5 Copy…</c>, or <c>Copy…</c> when the command has no key.</summary>
    private static string KeyButtonText(KeyMap keys, KeyCommand command, string name) =>
        keys.Text(command) is { Length: > 0 } key ? $"{key} {name}" : name;

    /// <summary>The copies and renamings of closed tabs that have not ended. Used only on the window's thread.</summary>
    private static Task s_ends = Task.CompletedTask;

    private static void AddEnd(Task end) => s_ends = s_ends.IsCompleted ? end : Task.WhenAll(s_ends, end);

    /// <summary>
    /// When the app ends, waits for closed tabs' work, so no half file or set-aside name remains (PLAN.md 7.1). Only
    /// the first call waits (a sign-out makes two). The work must never need the window's thread.
    /// </summary>
    internal static void WaitForEnds(TimeSpan most)
    {
        if (most > TimeSpan.Zero)
        {
            _ = Task.WaitAny([s_ends], most);
        }

        s_ends = Task.CompletedTask;
    }

    public void DisposeSession()
    {
        DetachTerminal();
        DropDialog();

        // Not Cancel, because the work would go on, and close its channel, on this thread.
        _ = _permissionsStop?.CancelAsync();
        StopSearch("stopped");
        _searchAfterViewer = false;
        _searchPage = null;
        _ = _comparing?.CancelAsync();
        StopRenames();
        AskLink(_activePane, null);
        if (_viewerOpen)
        {
            // A file is being viewed: its file or SFTP channel is released too.
            _viewerOpen = false;
            Viewer.StatusChanged -= OnViewerStatus;
            Viewer.Said -= ShowStatus;
            Viewer.Close();
        }

        if (_disposed)
        {
            return;
        }

        _disposed = true;
        FavouriteFolders.Shared.Changed -= ShowStars;
        _watch.Stop();
        _heldTimer.Stop();
        DropHeldProgress();
        LeftPane.StopWatching();
        RightPane.StopWatching();
        Console.Close();
        _virtualDrop?.Stop();
        ServerDrag[] drags = [.. _drags];
        _drags.Clear();
        foreach (ServerDrag drag in drags)
        {
            drag.Stop();
        }

        // It stays, closed: otherwise Queue() would start a new one for late work, and nobody would close that.
        CopyQueue queue = _queue ??= new CopyQueue(_local, _files, _continued);
        _queueFiles = _files;

        // The copy's last report must not bring the closed tab back.
        queue.Progressed -= OnQueueProgress;
        queue.Finished -= OnQueueFinished;

        RemoteFiles files = _files;
        Task renaming = _renameWork;
        UnsentEditStore.Add(UnsentEdits); // the close already asked, but an editor may have saved since then
        _edits?.Dispose();
        _edits = null;
        DeleteViewCopies([.. _viewCopies]);
        _viewCopies.Clear();
        Task closing = queue.CloseAsync();
        AddEnd(renaming);
        AddEnd(queue.Idle);
        _ = Task.Run(async () =>
        {
            await closing.ConfigureAwait(false);

            // The name being renamed, and one set aside for the others, still need the connection.
            await renaming.ConfigureAwait(false);
            await files.DisposeAsync().ConfigureAwait(false);
        });
    }

    private CopyQueue Queue()
    {
        if (_queue is null || !ReferenceEquals(_queueFiles, _files))
        {
            CopyQueue? old = _queue;
            if (old is not null)
            {
                AddEnd(old.Idle);
                _ = Task.Run(() => old.CloseAsync());
            }

            // The edits upload through this queue, so a new queue also gets its own owner window.
            _queue = new CopyQueue(_local, _files, _continued)
            {
                Owner = new WindowInteropHelper(Window.GetWindow(this)).Handle,
                AskExisting = AskExistingAsync,
            };
            _queueFiles = _files;
            _queue.Progressed += OnQueueProgress;
            _queue.Finished += OnQueueFinished;
        }

        return _queue;
    }

    private void OnQueueProgress(CopyProgress progress)
    {
        // The queue already posts on the UI thread, so running it here saves a second dispatcher operation per report.
        if (Dispatcher.CheckAccess())
        {
            OnProgress(progress);
            return;
        }

        _ = Dispatcher.InvokeAsync(() => OnProgress(progress));
    }

    private void OnQueueFinished(CopyReport report) => Dispatcher.InvokeAsync(() => OnFinished(report));

    /// <summary>One per tab. It works on after a reconnect, as it asks for the current files and queue each time (PLAN.md 7.1).</summary>
    private ServerEdits Edits() =>
        _edits ??= new ServerEdits(
            () => Dispatcher.InvokeAsync(() => (_files, Queue())).Task,
            _files.Name)
        {
            Ask = AskEditAsync,
            Status = OnEditStatus,
            FailedSavesChanged = failed => _ = Dispatcher.BeginInvoke(() => ShowFailedSaves(failed)),
        };

    /// <summary>
    /// Also flashes the taskbar when a save has just failed, as the user is in the editor and not looking here (PLAN.md
    /// 7.1).
    /// </summary>
    private void ShowFailedSaves(bool failed)
    {
        if (_disposed || _edits is not { } edits)
        {
            return;
        }

        IReadOnlyList<FailedSave> saves = edits.FailedSaves;
        bool hadKeyboard = NotSaved.IsKeyboardFocusWithin;
        NotSaved.Show(_files.Name, saves);
        if (hadKeyboard && saves.Count == 0)
        {
            RefreshFocus();
        }

        if (_notSaved != saves.Count > 0)
        {
            _notSaved = saves.Count > 0;
            RaiseCopyState();
        }

        if (!failed || saves.Count == 0)
        {
            return;
        }

        if (_editStatus is not null && _lastState == FilesState.Connected)
        {
            // An older save's "saved to" would contradict this row.
            _editStatus = null;
            UpdateStatus();
        }

        if (AppWindows.Holding(this) is { } window)
        {
            BellSignal.Attention(window);
        }
    }

    private async Task RetryFailedSavesAsync()
    {
        if (_edits is not { } edits || NotSaved.Busy)
        {
            return;
        }

        if (NotSaved.IsKeyboardFocusWithin)
        {
            // The button is about to be disabled while it has the keyboard.
            RefreshFocus();
        }

        NotSaved.Busy = true;
        try
        {
            await edits.RetryFailedAsync().ConfigureAwait(true);
        }
        finally
        {
            NotSaved.Busy = false;
        }
    }

    /// <summary>The status line belongs to the edit until the selection or the connection changes.</summary>
    private void OnEditStatus(string text, string? brush)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(() => OnEditStatus(text, brush));
            return;
        }

        _editStatus = (text, brush ?? "Dim");
        _editSelection = SelectionKey();
        (string words, string colour) = WithOlder(text, brush ?? "Dim");
        ShowStatus(words, colour);
    }

    /// <summary>A key for the active pane's folder and selection, which is what the edit's line is about.</summary>
    private string SelectionKey() =>
        _activePane is { } pane
            ? pane.Folder + "\u0001" + string.Join('\u0001', pane.Selected.Select(entry => entry.Name))
            : string.Empty;

    /// <summary>
    /// F4 on <paramref name="row"/> or the keyboard's row. A server file is edited as a local copy, and a file on this
    /// PC opens where it is.
    /// </summary>
    private async Task EditRowAsync(FileEntry? row)
    {
        FilePane pane = _activePane;
        if ((row ?? pane.KeyboardRow) is not { } entry)
        {
            ShowStatus("select a file to edit", "Warn");
            return;
        }

        if (entry.Kind is not (FileKind.File or FileKind.Link))
        {
            ShowStatus("only a file can be edited", "Warn");
            return;
        }

        await EditAsync(pane.Side, pane.Folder, entry).ConfigureAwait(true);
    }

    /// <summary>On this PC, returns true and says so if Windows would open a different file for this name.</summary>
    private static bool OpensNeighbour(IFileSide side, string folder, FileEntry entry, Action<string, string> say)
    {
        // A link's target can also be in such a folder.
        if (side is not LocalFiles ||
            folder.Split('\\').Append(entry.Name).FirstOrDefault(part => FileNames.LeadsToNeighbour(part) is not null) is not { } name)
        {
            return false;
        }

        say($"{FileWords.Visible(name)}: {FileNames.LeadsToNeighbour(name)}", "Bad");
        return true;
    }

    /// <summary>Does F4's work on one entry. A new file goes through it too.</summary>
    private async Task EditAsync(IFileSide side, string folder, FileEntry entry, bool madeNow = false)
    {
        if (OpensNeighbour(side, folder, entry, ShowStatus))
        {
            return;
        }

        if (entry.Kind == FileKind.Link)
        {
            (string Folder, FileEntry Entry)? target;
            try
            {
                target = await FollowLinkAsync(side, folder, entry).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is SshException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                ShowStatus($"{entry.Name}: {OneLine(ex.Message)}", "Bad");
                return;
            }

            if (_disposed)
            {
                // The tab closed while the link was followed, so nothing opens.
                return;
            }

            if (target is not { } followed)
            {
                ShowStatus("only a file can be edited", "Warn");
                return;
            }

            (folder, entry) = followed;
            if (OpensNeighbour(side, folder, entry, ShowStatus))
            {
                return;
            }
        }

        if (side is RemoteFiles)
        {
            _ = Edits().OpenAsync(folder, entry, madeNow);
            return;
        }

        if (entry.Kind is not FileKind.File)
        {
            ShowStatus("only a file can be edited", "Warn");
            return;
        }

        EditorLauncher.Open(Path.Combine(folder, entry.Name), OnEditorFailed);
    }

    /// <summary>Asks one of the edit's two questions in the tab's card.</summary>
    private async Task<bool> AskEditAsync(string question, string action)
    {
        if (!IsActive)
        {
            SetAsks(true);
            try
            {
                await WaitActiveAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                SetAsks(false);
            }
        }

        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new Question
        {
            Text = question,
            Action = action,
            Tab = this,
            Source = QuestionSource.App,
            OnYes = () => answer.TrySetResult(true),
            OnCancel = () => answer.TrySetResult(false),
        };
        bool added = false;
        await Dispatcher.InvokeAsync(() =>
        {
            added = (Window.GetWindow(this) as MainWindow)?.Ask(asked) ?? false;
        });
        return added && await answer.Task.ConfigureAwait(true);
    }

    private void OnEditorFailed(string reason) => ShowStatus($"the editor did not start: {reason}", "Bad");

    /// <summary>F5 or F6 copies or moves the active pane's selection to the other pane (PLAN.md 7.1).</summary>
    private void CopySelection(FileWork work)
    {
        FilePane from = _activePane;
        FilePane to = OtherPane(from);
        bool move = work == FileWork.Move;
        bool fromLocal = from.Side is LocalFiles;
        bool toLocal = to.Side is LocalFiles;
        if (fromLocal && from.Folder.Length == 0)
        {
            ShowStatus(move ? "a drive cannot be moved" : "a drive cannot be copied", "Warn");
            return;
        }

        if (toLocal && to.Folder.Length == 0)
        {
            ShowStatus(move ? "the drives cannot take a move" : "the drives cannot take a copy", "Warn");
            return;
        }

        IReadOnlyList<FileEntry> selected = from.Selected;
        if (selected.Count == 0)
        {
            ShowStatus("nothing selected", "Warn");
            return;
        }

        OpenCopyDialog(fromLocal, from.Folder, toLocal, to.Folder, [.. selected], work);
    }

    private void OpenCopyDialog(bool fromLocal, string fromFolder, bool toLocal, string toFolder, IReadOnlyList<FileEntry> entries, FileWork work)
    {
        if (Window.GetWindow(this) is not Window owner)
        {
            return;
        }

        if (_copyDialog is not null)
        {
            CloseCopyDialog(focus: false);
        }

        char separator = toLocal ? '\\' : '/';
        string folderPath = toFolder.EndsWith(separator) ? toFolder : toFolder + separator;
        string initialPath = entries.Count == 1 ? folderPath + entries[0].Name : folderPath;
        IFileSide targetSide = toLocal ? _local : _files;
        var page = new CopyDialogPage(targetSide, entries, work, initialPath);
        var dialog = new ModalDialog(owner, page, page.Title, "CopyDialog");
        var request = new CopyRequest(fromLocal, fromFolder, toLocal, toFolder, entries, work, page.TypedPath);
        _copyDialog = dialog;
        _copyDialogPage = page;
        _copyRequest = request;
        _copyDialogClosed = false;
        page.StartRequested += text => _ = StartCopyFromDialogAsync(text);
        page.CancelRequested += () => CloseCopyDialog();
        dialog.Cancelled += () => CloseCopyDialog();
        ShowDialog(dialog, () => CloseCopyDialog(focus: false));
    }

    private async Task StartCopyFromDialogAsync(string text)
    {
        CopyRequest? request = _copyRequest;
        CopyDialogPage? page = _copyDialogPage;
        ModalDialog? dialog = _copyDialog;
        if (request is null || page is null || dialog is null || _copyDialogClosed)
        {
            return;
        }

        if (!FileFilter.TryParse(page.Only, page.Skip, out FileFilter filter, out _))
        {
            return;
        }

        ExistingRule existing = page.Existing;
        string folder;
        string? toName;
        if (string.Equals(text, request.PathAtOpen, StringComparison.Ordinal))
        {
            folder = request.ToFolder;
            toName = null;
        }
        else
        {
            IFileSide target = request.ToLocal ? _local : _files;
            CopyTargetResult result;
            try
            {
                result = await CopyTarget.ReadAsync(
                    target,
                    text,
                    request.ToFolder,
                    request.Entries.Count == 1 ? request.Entries[0].Name : null).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SshException or InvalidOperationException or
                ArgumentException or NotSupportedException or System.Net.Sockets.SocketException or TimeoutException)
            {
                result = new CopyTargetResult(string.Empty, null, OneLine(ex.Message));
            }

            if (_copyDialogClosed || !ReferenceEquals(_copyDialog, dialog) || !ReferenceEquals(_copyRequest, request))
            {
                return;
            }

            if (result.Problem is { } problem)
            {
                page.ShowProblem(problem);
                return;
            }

            folder = result.Folder;
            toName = result.ToName;
        }

        if (_copyDialogClosed || !ReferenceEquals(_copyDialog, dialog) || !ReferenceEquals(_copyRequest, request))
        {
            return;
        }

        CopyDirection direction = request.FromLocal
            ? (request.ToLocal ? CopyDirection.OnThisPc : CopyDirection.ToServer)
            : (request.ToLocal ? CopyDirection.ToHere : CopyDirection.OnServer);
        var items = request.Entries
            .Select(entry => new CopyItem(direction, request.FromFolder, entry, folder, toName, Work: request.Work, Ask: true))
            .ToList();
        int count = request.Entries.Count(entry => filter.Takes(entry.Name, entry.Kind == FileKind.Folder));
        StartItems(items, count, request.Work, new CopyOptions(filter, existing));
        CloseCopyDialog();
    }

    private void CloseCopyDialog(bool focus = true)
    {
        ModalDialog? dialog = _copyDialog;
        if (dialog is null)
        {
            return;
        }

        _copyDialogClosed = true;
        _copyDialog = null;
        _copyDialogPage = null;
        _copyRequest = null;
        TakeDialog(dialog);
        if (focus)
        {
            RefreshFocus();
        }
    }

    private void StartCopy(
        FilePane from,
        FilePane to,
        IFileSide fromSide,
        string fromFolder,
        IFileSide toSide,
        string toFolder,
        IReadOnlyList<FileEntry> selected,
        FileWork work)
    {
        bool move = work == FileWork.Move;
        bool fromLocal = fromSide is LocalFiles;
        bool toLocal = toSide is LocalFiles;
        if (fromLocal && fromFolder.Length == 0)
        {
            ShowStatus(move ? "a drive cannot be moved" : "a drive cannot be copied", "Warn");
            return;
        }

        if (toLocal && toFolder.Length == 0)
        {
            ShowStatus(move ? "the drives cannot take a move" : "the drives cannot take a copy", "Warn");
            return;
        }

        if (selected.Count == 0)
        {
            ShowStatus("nothing selected", "Warn");
            return;
        }

        CopyDirection direction = fromLocal
            ? (toLocal ? CopyDirection.OnThisPc : CopyDirection.ToServer)
            : (toLocal ? CopyDirection.ToHere : CopyDirection.OnServer);
        var items = selected.Select(entry => new CopyItem(direction, fromFolder, entry, toFolder, Work: work, Ask: true)).ToList();
        StartItems(items, selected.Count, work);
    }

    private void StartItems(List<CopyItem> items, int count, FileWork work, CopyOptions? options = null)
    {
        if (items.Count == 0)
        {
            return;
        }

        // The pane that shows this folder reads it less often while the file grows.
        _copyTargetFolder = items[0].Direction is CopyDirection.ToHere or CopyDirection.OnThisPc ? items[0].ToFolder : null;
        BeginWork(work, $"{(work == FileWork.Move ? "moving" : "copying")} {count}…");
        _ = Queue().Add(items, options);
    }

    /// <summary>The row's Try Again copies only what did not arrive, and the queue checks all of it again (PLAN.md 7.1).</summary>
    private void TryAgain(IReadOnlyList<CopyAgain> notCome) => TryAgain(notCome, byItself: false);

    private void TryAgain(IReadOnlyList<CopyAgain> notCome, bool byItself)
    {
        CopyItem first = notCome[0].Items[0];
        bool move = first.Work == FileWork.Move;
        if (!_files.IsConnected && notCome.Any(copy => copy.Items.Any(item => item.Direction != CopyDirection.OnThisPc)))
        {
            ShowStatus($"not connected to {_files.Name} · nothing {(move ? "moved" : "copied")}", "Warn");
            return;
        }

        if (CopyRow.IsKeyboardFocusWithin)
        {
            // The button that has the keyboard is about to go away.
            RefreshFocus();
        }

        _copyTargetFolder = first.Direction is CopyDirection.ToHere or CopyDirection.OnThisPc ? first.ToFolder : null;
        BeginWork(first.Work, move ? "moving again…" : "copying again…");
        Queue().AddAgain(notCome, wentOn: byItself);
    }

    /// <summary>Starts the user's own work. The badge appears, and the row says what was asked until the first report.</summary>
    private void BeginWork(FileWork work, string text)
    {
        _work = work;
        _copying = true;
        _percent = null;
        _result = null;
        _editRow = false;
        _readingRow = false;
        RaiseCopyState();
        CopyRow.ShowText(text, canStop: true);
        Action<string> waiting = waits => CopyRow.ShowText($"{text} · {waits}", canStop: true);
        _workNext = null;
        if (_queue?.StoppingFor is null)
        {
            _workWaits = waiting;
        }
        else
        {
            // This work starts once the one before it has ended, and that one is what is stopping.
            _workNext = () =>
            {
                _workWaits = waiting;
                CopyRow.ShowText(text, canStop: true);
            };
        }
    }

    private void DropRows(
        FilePane source,
        FilePane target,
        IFileSide fromSide,
        IFileSide toSide,
        string fromFolder,
        IReadOnlyList<FileEntry> entries,
        string toFolder,
        bool move)
    {
        if (!ReferenceEquals(source.Owner, target.Owner) || ReferenceEquals(source, target))
        {
            return;
        }

        Dispatcher.BeginInvoke(() => StartCopy(source, target, fromSide, fromFolder, toSide, toFolder, entries, move ? FileWork.Move : FileWork.Copy));
    }

    private void DropPaths(FilePane target, IFileSide targetSide, string toFolder, IReadOnlyList<string> paths)
    {
        if (targetSide is not RemoteFiles)
        {
            return;
        }

        _ = Dispatcher.InvokeAsync(async () =>
        {
            if (paths.Any(path => string.Equals(Path.GetPathRoot(path), path, StringComparison.OrdinalIgnoreCase)))
            {
                ShowStatus("a drive cannot be copied", "Warn");
            }

            // The dropped files are read off the UI thread, because a share can be slow.
            List<CopyItem> items = await Task.Run(() => paths
                .Where(path => !string.Equals(Path.GetPathRoot(path), path, StringComparison.OrdinalIgnoreCase))
                .Select(path =>
                {
                    // 7-Zip unpacks into a folder of its own and removes that as soon as the drop has returned.
                    FileEntry? entry = LocalFiles.Entry(path);
                    return new CopyItem(
                        CopyDirection.ToServer,
                        Path.GetDirectoryName(path) ?? string.Empty,
                        entry ?? new FileEntry(Path.GetFileName(path), FileKind.File, 0, DateTime.MinValue, false),
                        toFolder,
                        Work: FileWork.Copy,
                        Ask: true) { Gone = entry is null };
                })
                .ToList()).ConfigureAwait(true);
            StartItems(items, items.Count, FileWork.Copy);
        });
    }

    /// <summary>
    /// Dropped files are on no disk and are offered only until the drop returns, so this waits for them while the
    /// window keeps working (PLAN.md 7.1).
    /// </summary>
    private void DropVirtual(FilePane target, IFileSide targetSide, string toFolder, System.Runtime.InteropServices.ComTypes.IDataObject data)
    {
        if (targetSide is not RemoteFiles || VirtualDrop.IsBusy || _disposed)
        {
            return;
        }

        var waits = new DispatcherFrame();
        VirtualDrop.IsBusy = true;
        try
        {
            _ = TakeVirtualAsync(new VirtualDrop(data, toFolder)).ContinueWith(_ => waits.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(waits);
        }
        finally
        {
            VirtualDrop.IsBusy = false;
        }
    }

    private async Task TakeVirtualAsync(VirtualDrop drop)
    {
        _virtualDrop = drop;
        _result = null;
        RaiseCopyState();
        ShowReading(drop);
        var row = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(200) };
        row.Tick += (_, _) => ShowReading(drop);
        row.Start();
        drop.Start();
        bool read = await drop.Reading.ConfigureAwait(true);
        string? problem = read ? drop.Problem : null;
        row.Stop();
        _virtualDrop = null;
        if (read && problem is null && !_disposed)
        {
            _copyTargetFolder = null;
            BeginWork(FileWork.Copy, $"copying {drop.Items.Count}…");
            AddEnd(drop.DeleteAfterAsync(Queue().Add(drop.Items)));
            return;
        }

        if (read && problem is null)
        {
            AddEnd(drop.DeleteAfterAsync(Task.CompletedTask));
        }

        if (_disposed)
        {
            return;
        }

        if (_readingRow)
        {
            ClearRow();
        }

        if (problem is not null)
        {
            ShowStatus($"{problem} · nothing was copied", "Bad");
        }
        else if (!_copying && !_editRow && _result is null)
        {
            _result = () => CopyRow.ShowResult(new CopyReport(0, [], [], Stopped: true));
            ShowLastResult();
            CopyRow.Announce();
        }

        RaiseCopyState();
    }

    /// <summary>It does not overwrite a running copy or a newer result.</summary>
    private void ShowReading(VirtualDrop drop)
    {
        if (_copying || _editRow || _result is not null)
        {
            return;
        }

        _readingRow = true;
        CopyRow.ShowText(drop.Words, canStop: true);
    }

    private void BeginDelete()
    {
        if (Window.GetWindow(this) is not MainWindow window)
        {
            return;
        }

        if (_deleteAsked is { } asked)
        {
            // The old question is about an old selection, and its Delete would do nothing now.
            _deleteAsked = null;
            window.RemoveQuestion(asked, keepsKeyboard: true);
        }

        FilePane pane = _activePane;
        if (pane.Side is LocalFiles && pane.Folder.Length == 0)
        {
            ShowStatus("a drive cannot be deleted", "Warn");
            return;
        }

        IReadOnlyList<FileEntry> selected = pane.Selected;
        if (selected.Count == 0)
        {
            ShowStatus("nothing selected", "Warn");
            return;
        }

        string folder = pane.Folder;
        IFileSide side = pane.Side;
        string host = side is RemoteFiles remote ? remote.Name + (remote.CommandUser is { } user ? $" as {user}" : string.Empty) : string.Empty;
        _deleteAsked = new Question
        {
            Text = DeleteQuestion(side, selected, host),
            Action = "Delete",
            OnYes = () => ConfirmDelete(pane, side, folder, selected),
            Tab = this,
        };
        _ = window.Ask(_deleteAsked);
    }

    private static string DeleteQuestion(IFileSide side, IReadOnlyList<FileEntry> selected, string host)
    {
        if (side is LocalFiles)
        {
            return selected.Count == 1
                ? $"move {FileWords.Visible(selected[0].Name)} to the Recycle Bin?"
                : $"move {selected.Count} selected to the Recycle Bin?";
        }

        if (selected.Count > 1)
        {
            return $"delete {selected.Count} selected from {host}, folders with everything in them? it cannot be undone";
        }

        FileEntry entry = selected[0];
        string name = FileWords.Visible(entry.Name);
        return entry.Kind == FileKind.Folder
            ? $"delete {name} and everything in it from {host}? it cannot be undone"
            : $"delete {name} from {host}? it cannot be undone";
    }

    private void ConfirmDelete(FilePane pane, IFileSide side, string folder, IReadOnlyList<FileEntry> selected)
    {
        string[] before = selected.Select(entry => entry.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        string[] now = pane.Selected.Select(entry => entry.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        if (!SameSide(pane.Side, side) || !string.Equals(pane.Folder, folder, StringComparison.Ordinal) || !before.SequenceEqual(now, StringComparer.Ordinal))
        {
            ShowStatus("the selection changed · nothing deleted", "Warn");
            return;
        }

        CopyDirection direction = side is LocalFiles ? CopyDirection.ToServer : CopyDirection.ToHere;
        var items = selected.Select(entry => new CopyItem(direction, folder, entry, string.Empty, Work: FileWork.Delete)).ToList();
        BeginWork(FileWork.Delete, $"deleting {selected.Count}…");
        _ = Queue().Add(items);
    }

    private async Task<ExistingAnswer> AskExistingAsync(ExistingFile existing, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return ExistingAnswer.Stop;
        }

        if (!IsActive)
        {
            SetAsks(true);
            try
            {
                await WaitActiveAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return ExistingAnswer.Stop;
            }
            finally
            {
                SetAsks(false);
            }
        }

        if (token.IsCancellationRequested)
        {
            return ExistingAnswer.Stop;
        }

        // Within one minute both times would read the same without their seconds.
        bool seconds = Minute(existing.Changed) == Minute(existing.ChangedThere);
        var answer = new TaskCompletionSource<ExistingAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var question = new Question
        {
            Text = $"{FileWords.Visible(existing.Name)} is already in {FileWords.Visible(existing.Folder)}\n" +
                $"there: {SizeAndTime(existing.SizeThere, existing.ChangedThere, seconds)}\n" +
                $"new: {SizeAndTime(existing.Size, existing.Changed, seconds)}{Age(existing)}",
            Action = "Overwrite",
            Tab = this,
            Source = QuestionSource.App,
            OnYes = () => answer.TrySetResult(ExistingAnswer.Overwrite),
            OnCancel = () => answer.TrySetResult(ExistingAnswer.Stop),
            More =
            [
                new QuestionChoice("Skip", () => answer.TrySetResult(ExistingAnswer.Skip)),
                new QuestionChoice("Overwrite All", () => answer.TrySetResult(ExistingAnswer.OverwriteAll)),
                new QuestionChoice("Skip All", () => answer.TrySetResult(ExistingAnswer.SkipAll)),
                new QuestionChoice("Overwrite Older", () => answer.TrySetResult(ExistingAnswer.OverwriteOlder)),
            ],
        };
        MainWindow? window = null;
        bool added = false;
        await Dispatcher.InvokeAsync(() =>
        {
            window = Window.GetWindow(this) as MainWindow;
            if (window is not null)
            {
                added = window.Ask(question);
            }
        });
        if (!added)
        {
            answer.TrySetResult(ExistingAnswer.Stop);
            return await answer.Task.ConfigureAwait(false);
        }

        using CancellationTokenRegistration registration = token.Register(() =>
        {
            // Not Invoke, because at the app's end the window's thread waits for the copy that asked.
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (Window.GetWindow(this) is MainWindow owner)
                {
                    owner.RemoveQuestion(question);
                }
            });
            answer.TrySetResult(ExistingAnswer.Stop);
        });
        return await answer.Task.ConfigureAwait(false);
    }

    /// <summary>A server may not tell the time.</summary>
    private static string SizeAndTime(long size, DateTime changed, bool seconds) => changed == DateTime.MinValue
        ? FileText.Size(size)
        : $"{FileText.Size(size)} · {Minute(changed)}{(seconds ? changed.ToLocalTime().ToString(":ss", System.Globalization.CultureInfo.InvariantCulture) : string.Empty)}";

    private static string Minute(DateTime changed) =>
        changed.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Says newer, older or same, as Overwrite Older judges it, or nothing if a time is not known.</summary>
    private static string Age(ExistingFile existing) =>
        existing.Changed == DateTime.MinValue || existing.ChangedThere == DateTime.MinValue ? string.Empty
        : CopyQueue.IsNewer(existing.Changed, existing.ChangedThere) ? " · newer"
        : CopyQueue.IsNewer(existing.ChangedThere, existing.Changed) ? " · older"
        : " · same time";

    /// <summary>Not Invoke, for the same reason as above.</summary>
    private void SetAsks(bool on) => _ = Dispatcher.InvokeAsync(() =>
    {
        _asks = Math.Max(0, _asks + (on ? 1 : -1));
        RaiseCopyState();
        if (on && Window.GetWindow(this) is { } window)
        {
            BellSignal.Attention(window);
        }
    });

    private async Task WaitActiveAsync(CancellationToken token)
    {
        while (!IsActive)
        {
            Task active = _active.Task;
            await active.WaitAsync(token).ConfigureAwait(false);
        }
    }

    private void OnProgress(CopyProgress progress)
    {
        if (_disposed)
        {
            return;
        }

        if (progress.ForEdit)
        {
            // An edit is not a copy to the user, so the badge stays as it is.
            if (HoldYoungEdit(progress))
            {
                return;
            }
        }
        else
        {
            DropYoungEdit();
            int? percent = FileText.CopyPercent(progress);
            if (_work != progress.Work)
            {
                _work = progress.Work;
                _percent = percent;
                RaiseCopyState();
            }
            else if (_percent != percent)
            {
                _percent = percent;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BadgeText)));
            }
        }

        // Small files can report thousands of times a second. A held report is painted when the interval ends unless a
        // newer one came, and the summary comes last.
        DateTime now = DateTime.UtcNow;
        TimeSpan since = now - _lastProgressPaint;
        if (since < ProgressPaintInterval)
        {
            _heldProgress = progress;
            _heldPaint ??= NewHeldPaint();
            if (!_heldPaint.IsEnabled)
            {
                _heldPaint.Interval = ProgressPaintInterval - since;
                _heldPaint.Start();
            }

            return;
        }

        PaintProgress(progress, now);
    }

    private DispatcherTimer NewHeldPaint()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_heldProgress is { } held && !_disposed)
            {
                PaintProgress(held, DateTime.UtcNow);
            }
        };
        return timer;
    }

    private void PaintProgress(CopyProgress progress, DateTime now)
    {
        _heldProgress = null;
        _lastProgressPaint = now;
        _readingRow = false;
        _editRow = progress.ForEdit;
        if (!progress.ForEdit)
        {
            _result = null;
        }

        _workWaits = waits => ShowWork(progress with { Waits = waits });
        ShowWork(StoppingWords() is { } words ? progress with { Waits = words } : progress);
    }

    private void ShowWork(CopyProgress progress)
    {
        if (progress.Work == FileWork.Delete)
        {
            CopyRow.ShowText($"deleting {FileWords.Visible(progress.Name)}{(progress.Waits is { } waits ? $" · {waits}" : string.Empty)}", canStop: true);
            return;
        }

        CopyRow.ShowProgress(progress);
    }

    /// <summary>
    /// Stopping can take some seconds on a slow or silent server. Returns null if nothing is stopping or for under a
    /// second.
    /// </summary>
    private string? StoppingWords() =>
        (int?)_queue?.StoppingFor?.TotalSeconds is > 0 and int seconds ? $"stopping · {seconds} s" : null;

    /// <summary>
    /// True while an edit's transfer has not run long enough to show. The report says how long, so one save after
    /// another does not add up.
    /// </summary>
    private bool HoldYoungEdit(CopyProgress progress)
    {
        DropYoungEdit();
        if (progress.Waits is not null)
        {
            return false; // the wait can last a minute, so it shows at once
        }

        TimeSpan ran = progress.BytesPerSecond > 0
            ? TimeSpan.FromSeconds(Math.Min(progress.Done / progress.BytesPerSecond, EditShownAfter.TotalSeconds))
            : TimeSpan.Zero;
        if (ran >= EditShownAfter)
        {
            return false;
        }

        if (progress.Total > 0 && progress.Done >= progress.Total)
        {
            // The transfer is over, and it was quick.
            return true;
        }

        // Shown once it is old enough even without a report, because a hanging transfer must be seen.
        _youngEdit = progress;
        if (_youngEditPaint is null)
        {
            _youngEditPaint = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
            _youngEditPaint.Tick += (_, _) =>
            {
                CopyProgress? young = _youngEdit;
                DropYoungEdit();
                if (young is not null && !_disposed)
                {
                    PaintProgress(young, DateTime.UtcNow);
                }
            };
        }

        _youngEditPaint.Interval = EditShownAfter - ran;
        _youngEditPaint.Start();
        return true;
    }

    private void DropYoungEdit()
    {
        _youngEditPaint?.Stop();
        _youngEdit = null;
    }

    /// <summary>What is on the row now is final: no held report is painted over it.</summary>
    private void DropHeldProgress()
    {
        _heldPaint?.Stop();
        _heldProgress = null;
        DropYoungEdit();
    }

    /// <summary>A drag is listing the server folder <paramref name="folder"/>, or has finished if it is null.</summary>
    private void OnDragListing(string? folder)
    {
        if (_copying || _editRow)
        {
            return;
        }

        if (folder is null)
        {
            // The reading line goes now, although Explorer may still be reading (the drag is then in _drags).
            if (_readingRow)
            {
                ClearRow();
            }

            return;
        }

        _readingRow = true;
        _result = null;
        CopyRow.ShowText($"reading {FileWords.Visible(folder)}…", canStop: false);
    }

    /// <summary>Explorer started reading a drag, so the tab counts as copying until it ends.</summary>
    private void OnDraggedOut(ServerDrag drag)
    {
        drag.Ended += () => Dispatcher.InvokeAsync(() => OnDragEnded(drag));
        if (drag.IsReading)
        {
            _drags.Add(drag);
        }
        else
        {
            // The drag ended before the pane told us, so its report is shown now.
            ShowDragReport(drag);
        }

        RaiseCopyState();
    }

    private void OnDragEnded(ServerDrag drag)
    {
        if (_disposed)
        {
            return;
        }

        bool reading = _drags.Remove(drag);
        if (reading)
        {
            ShowDragReport(drag);
        }

        RaiseCopyState();
    }

    /// <summary>
    /// Shows the skipped names, unless a copy is running and has its own words. A drag over the cap copied nothing, and
    /// that is always shown in Bad.
    /// </summary>
    private void ShowDragReport(ServerDrag drag)
    {
        if (drag.CappedName is { } capped)
        {
            ShowStatus(
                string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"{FileWords.Visible(capped)}: over {ServerDrag.MaxDragItems:N0} files · too many to drag out · nothing was copied"),
                "Bad");
            return;
        }

        if (_copying)
        {
            return;
        }

        IReadOnlyList<CopyProblem> skipped = drag.Skipped;
        if (skipped.Count == 0)
        {
            return;
        }

        string? reason = skipped[0].Reason;
        string text = skipped.All(problem => problem.Reason == reason)
            ? $"{skipped.Count} skipped ({FileWords.Visible(reason ?? string.Empty)})"
            : $"{skipped.Count} skipped";
        _result = () => CopyRow.ShowSkipped(text, skipped);
        if (!_editRow)
        {
            // Otherwise it is shown when the edit's transfer is done.
            ShowLastResult();
            CopyRow.Announce();
        }
    }

    private void ShowLastResult()
    {
        _readingRow = false;
        _editRow = false;
        _result?.Invoke();
    }

    /// <summary>If one of the row's buttons had the keyboard, it goes back to the panes.</summary>
    private void ClearRow()
    {
        bool hadKeyboard = CopyRow.IsKeyboardFocusWithin;
        _readingRow = false;
        _editRow = false;
        _result = null;
        CopyRow.Clear();
        if (hadKeyboard)
        {
            RefreshFocus();
        }
    }

    private void OnFinished(CopyReport report)
    {
        if (_disposed)
        {
            return;
        }

        DropHeldProgress();
        _copying = _queue?.IsRunning == true;
        if (!_copying)
        {
            _copyTargetFolder = null;
            _workNext = null;
        }

        _percent = null;
        RaiseCopyState();
        if (!report.Nothing)
        {
            _result = () => CopyRow.ShowResult(
                report,
                ReferenceEquals(GoesOn, report) ? $"goes on when {Terminal.TabTitle} is connected again" : null);

            // No endless retries: the last automatic one must have copied something.
            bool goesOn = report.Lost && report.NotCome.Count > 0 && (!report.WentOn || report.GotOn) && State() != FilesState.Gone;
            _cut = goesOn ? (_result, report) : null;
            ShowLastResult();
            CopyRow.Announce();
        }
        else if (_editRow)
        {
            // Only edits ran, so the row shows its earlier result again, or goes away.
            if (_result is null)
            {
                ClearRow();
            }
            else
            {
                ShowLastResult();
            }
        }

        _ = ReadAfterWorkAsync(report.NothingDeleted);
    }

    private async Task ReadAfterWorkAsync(bool nothingDeleted)
    {
        // This is said now, because a silent server makes the panes wait, and again afterwards, because a pane that
        // reads again writes its selection over it.
        SayNothingDeleted();
        await Task.WhenAll(LeftPane.ReloadAsync(), RightPane.ReloadAsync()).ConfigureAwait(true);
        SayNothingDeleted();

        void SayNothingDeleted()
        {
            if (nothingDeleted && !_disposed)
            {
                ShowStatus("nothing deleted: not everything was copied", "Warn");
            }
        }
    }

    /// <summary>
    /// The row's × stops the work shown, also an edit's transfer, or puts a result away. A save running unseen behind a
    /// result goes on.
    /// </summary>
    private void StopOrClear()
    {
        if (CopyRow.CanStop && _virtualDrop is { } drop)
        {
            drop.Stop();
            if (_queue?.IsRunning != true)
            {
                return;
            }
        }

        if (CopyRow.CanStop && _queue?.IsRunning == true)
        {
            _queue.Stop();
            if (_workNext is not null)
            {
                // The work was stopped before it began, so the row only says that.
                _workNext = () => CopyRow.ShowText("stopped", canStop: false);
            }

            return;
        }

        _heldPaint?.Stop();
        _heldProgress = null;
        ClearRow();
    }

    private void PanesArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double most = Math.Floor(e.NewSize.Height / 3);
        NotSaved.ListMaxHeight = most;
        CopyRow.ListMaxHeight = most;
    }

    private void Notices_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        KeepPanesInSight();
        if (e.NewSize.Height > e.PreviousSize.Height)
        {
            // The panes' lists report their new height at the end of this same layout.
            _noticesGrew = true;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => _noticesGrew = false);
        }
    }

    /// <summary>A new notice covers the pane's last rows. If that hides the cursor's row, the list scrolls just enough.</summary>
    private void KeepCursorInSight(FilePane pane, ScrollChangedEventArgs e)
    {
        if (!_noticesGrew || !ReferenceEquals(pane, _activePane) || e.ViewportHeightChange >= 0 || e.OriginalSource is not ScrollViewer scroller)
        {
            return;
        }

        int at = CursorIndex(pane);
        double top = e.VerticalOffset - e.VerticalChange;

        // The list scrolls by whole rows, so its offset and height count rows.
        if (at >= top && at < top + e.ViewportHeight - e.ViewportHeightChange && at + 1 > e.VerticalOffset + e.ViewportHeight)
        {
            scroller.ScrollToVerticalOffset(Math.Ceiling(at + 1 - e.ViewportHeight));
        }
    }

    /// <summary>The row the keyboard was on last, found by name after a reload, else the selected row.</summary>
    private int CursorIndex(FilePane pane)
    {
        ItemCollection rows = pane.List.Items;
        if (_cursors.TryGetValue(pane, out FilePane.FileRow? cursor))
        {
            int at = rows.IndexOf(cursor);
            for (int i = 0; at < 0 && i < rows.Count; i++)
            {
                if (rows[i] is FilePane.FileRow row && string.Equals(row.Entry.Name, cursor.Entry.Name, StringComparison.Ordinal))
                {
                    at = i;
                }
            }

            if (at >= 0)
            {
                return at;
            }
        }

        return pane.List.SelectedIndex;
    }

    private void RaiseCopyState()
    {
        foreach (string name in new[] { nameof(HasBadge), nameof(BadgeText), nameof(BadgeBrush), nameof(CloseQuestion), nameof(PillStatus), nameof(ShowsAsksMark), nameof(ShowsFailedMark) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        OnCopyStateForPermissions();
    }

    /// <summary>The terminal tab that opened this file tab has closed (PLAN.md 7.1).</summary>
    internal void TerminalClosed()
    {
        _terminalClosed = true;
        DragTrace.Write("files terminal closed");
    }

    private FilesState State() => FilesConnection.Next(
        _files.IsConnected,
        _terminalClosed,
        Terminal.IsConnected,
        Terminal.OpensFilesOf(_files));

    private async Task WatchAsync()
    {
        if (_disposed)
        {
            return;
        }

        DateTime now = DateTime.Now;
        if (_day != now.Date)
        {
            _day = now.Date;
            LeftPane.SayChangedTimes(now);
            RightPane.SayChangedTimes(now);
            _searchPage?.SayChangedTimes(now);
        }

        if (CopyRow.CanStop && StoppingWords() is { } words)
        {
            // This is asked here on the UI thread. From the queue it could come after the summary and stay.
            _workWaits?.Invoke(words);
        }
        else if (CopyRow.CanStop && _workNext is { } next && _queue?.StoppingFor is null)
        {
            _workNext = null;
            next();
        }

        FilesState state = State();
        if (state != FilesState.Connected && _lastState == FilesState.Connected)
        {
            foreach (FilePane pane in new[] { LeftPane, RightPane })
            {
                if (pane.Side is RemoteFiles)
                {
                    pane.FolderSizes.Stop();
                }
            }
        }

        switch (state)
        {
            case FilesState.Connected:
                if (_lastState != FilesState.Connected)
                {
                    // The connection is back, so the edit's line is replaced by "connected".
                    _lost = null;
                    _editStatus = null;
                    UpdateStatus();
                }

                if (!_reopening && !_copying && GoesOn is { } cut)
                {
                    TryAgain(cut.NotCome, byItself: true);
                }

                break;
            case FilesState.Waiting:
                // A dropped terminal gets a new chance, so an earlier refusal, perhaps from a reopen while the terminal
                // still looked connected, must not delay it 15 s.
                _retryAfter = DateTime.MinValue;
                ShowLost($"connection lost · waiting for {Terminal.TabTitle} to reconnect", "Warn");
                break;
            case FilesState.Gone:
                ShowLost(!_terminalClosed && Terminal.IsOnServerOf(_files)
                    ? "connection lost · the session's files command has changed · open Files (SFTP) again"
                    : "connection lost · open Files (SFTP) from a connected tab", "Bad");
                if (GoesOn is not null)
                {
                    _cut = null;
                    if (!_editRow)
                    {
                        ShowLastResult(); // with Try Again
                    }
                }

                break;
            case FilesState.Reopen:
                if (!_reopening && DateTime.UtcNow >= _retryAfter)
                {
                    await ReopenAsync().ConfigureAwait(true);
                    if (_files.IsConnected)
                    {
                        // Its line stays, and a channel that ends right after counts as news again.
                        state = FilesState.Connected;
                    }
                }
                else if (!_reopening && _lastState == FilesState.Connected && !ShowsFailed)
                {
                    ShowLost($"connection lost · {_files.WhyEnded}", "Warn");
                }

                break;
        }

        _lastState = state;
    }

    /// <summary>A lost connection is announced only when the words change, so that command messages stay readable (PLAN.md 7.1).</summary>
    private void ShowLost(string words, string brush)
    {
        if (_lost?.Words != words)
        {
            bool news = _lost is null;
            _lost = (words, brush);
            _editStatus = null;
            UpdateStatus();
            if (news)
            {
                // A loss is announced only once.
                Live.Announce(StatusLine);
            }
        }
    }

    private async Task ReopenAsync()
    {
        _reopening = true;
        RemoteFiles before = _files;
        try
        {
            string? refusal = null;
            string command = _files.Command;
            RemoteFiles? files = await Task.Run(() => Terminal.OpenFiles(command, out refusal));
            if (_disposed)
            {
                if (files is not null)
                {
                    await files.DisposeAsync().ConfigureAwait(true);
                }

                return;
            }

            if (files is null)
            {
                // The terminal is back but the server refuses files, so ask again in 15 s.
                _retryAfter = DateTime.UtcNow.AddSeconds(15);
                ShowLost($"connection lost · {refusal}", "Warn");
                return;
            }

            // A server that ends every channel at once, or answers wrongly, is also asked only every 15 s.
            _retryAfter = DateTime.UtcNow.AddSeconds(15);
            RemoteFiles old = _files;

            // Only the channel ended, so a pane's failure message is still news.
            string? failed = ShowsFailed && old.HasConnection ? _failedStatus : null;
            CopyQueue? queue = _queue;
            _files = files;
            _lost = null;
            _queueFiles = files;
            LeftPane.RemoteName = files.Name;
            RightPane.RemoteName = files.Name;
            if (queue is not null)
            {
                await queue.ReattachAsync(files).ConfigureAwait(true);
            }

            string? wentHome = null;
            foreach (FilePane pane in new[] { LeftPane, RightPane })
            {
                if (pane.Side is not RemoteFiles)
                {
                    continue;
                }

                string folder = pane.Folder;
                pane.Reattach(files);
                if (await pane.GoAsync(folder, quiet: true).ConfigureAwait(true) is { } gone && files.IsConnected &&
                    ReferenceEquals(pane.Side, files) && string.Equals(pane.Folder, folder, StringComparison.Ordinal))
                {
                    // The folder did not come back, so the pane goes home, and its rows and prompt follow.
                    await pane.GoAsync(files.Home).ConfigureAwait(true);
                    wentHome = $"{folder}: {gone} · showing the home folder";
                }
            }

            _ = Task.Run(async () => await old.DisposeAsync().ConfigureAwait(false));
            if (!files.IsConnected)
            {
                ShowLost($"connection lost · {files.WhyEnded}", "Warn");
            }
            else if (wentHome is not null)
            {
                ShowStatus(wentHome, "Warn");
            }
            else if (failed is not null)
            {
                ShowFailed(failed);
            }
            else
            {
                // The connection is back, so the edit's line is replaced by "connected".
                _editStatus = null;
                UpdateStatus();
            }
        }
        catch (Exception) when (!ReferenceEquals(_files, before))
        {
            // Half on the new channel: without it the tab counts as lost, and the next look opens another.
            RemoteFiles half = _files;
            ShowLost($"connection lost · {Faults.Words(null)}", "Warn");
            _ = Task.Run(async () =>
            {
                await half.DisposeAsync().ConfigureAwait(false);
                await before.DisposeAsync().ConfigureAwait(false);
            });
            throw;
        }
        finally
        {
            _reopening = false;
        }
    }

    private void ActivatePane(FilePane pane)
    {
        bool other = !ReferenceEquals(pane, _activePane);
        _activePane = pane;
        _consoleHadFocus = false;
        if (pane.Side is LocalFiles)
        {
            _lastLocalPane = pane;
        }
        else
        {
            _lastServerPane = pane;
        }

        LeftPane.IsActive = ReferenceEquals(pane, LeftPane);
        RightPane.IsActive = ReferenceEquals(pane, RightPane);
        UpdatePrompt();
        _holdHint &= !other;
        if (other && SelectionShown)
        {
            // The status line names this pane's row now.
            UpdateStatus();
        }
    }

    private void OnPaneActivated(FilePane pane)
    {
        if (!IsActive && !IsShown)
        {
            // A hidden tab's panes must not take the keyboard from the new tab. A pane visible beside the active tab is
            // pressed before its tab becomes active.
            return;
        }

        ActivatePane(pane);
    }

    private void OnPaneChanged(FilePane pane)
    {
        _holdHint &= pane.Reloading;
        if ((pane.Reloading || !ReferenceEquals(pane, _activePane)) && !SelectionShown)
        {
            // Nothing was selected in the active pane, so a command's or an edit's message stays readable (PLAN.md
            // 7.1).
            return;
        }

        // A selection the user moved takes the line back, but a reload that restores the same selection does not
        // (PLAN.md 7.1).
        if (_editStatus is not null && !pane.Reloading &&
            !string.Equals(SelectionKey(), _editSelection, StringComparison.Ordinal))
        {
            _editStatus = null;
        }

        if (!_viewerOpen)
        {
            // With the viewer open, closing it writes the line.
            UpdateStatus();
        }
    }

    private bool _viewerOpen;
    private bool _viewerOpening;
    private FilePane? _viewerPane;

    /// <summary>The folder and entry a link leads to if that is a file, else null. Throws if the link cannot be read.</summary>
    private static async Task<(string Folder, FileEntry Entry)?> FollowLinkAsync(IFileSide side, string folder, FileEntry link)
    {
        if (side is RemoteFiles remote)
        {
            string path = remote.Join(folder, link.Name);
            if (await remote.ResolveLinkAsync(path, link, _ => { }).ConfigureAwait(true) is not { } resolved)
            {
                return null;
            }

            // This is the target's path, even if its folder cannot be read.
            string target = resolved.Path;
            int slash = target.LastIndexOf('/');
            string name = slash >= 0 ? target[(slash + 1)..] : target;
            string parent = slash <= 0 ? "/" : target[..slash];
            return (parent, resolved.Entry with { Name = name });
        }

        return await Task.Run<(string Folder, FileEntry Entry)?>(() =>
        {
            // The link may point to a share, so it is looked up off the UI thread.
            string final = LocalCopy.FinalPath(Path.Combine(folder, link.Name));
            if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            {
                final = @"\\" + final[8..];
            }
            else if (final.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                final = final[4..];
            }

            return LocalFiles.Entry(final) is { Kind: FileKind.File } entry
                ? (Path.GetDirectoryName(final) ?? string.Empty, entry)
                : null;
        }).ConfigureAwait(true);
    }

    /// <summary>F3 views <paramref name="row"/>, else the keyboard's row, whatever is marked (PLAN.md 7.1).</summary>
    private async Task ViewRowAsync(FileEntry? row)
    {
        if (_viewerOpen || _viewerOpening)
        {
            return;
        }

        FilePane pane = row is not null ? _activePane
            : LeftPane.IsKeyboardFocusWithin ? LeftPane
            : RightPane.IsKeyboardFocusWithin ? RightPane
            : _activePane;
        if ((row ?? pane.KeyboardRow) is not { } entry)
        {
            ShowStatus("select a file to view", "Warn");
            return;
        }

        if (entry.Kind is not (FileKind.File or FileKind.Link))
        {
            ShowStatus("only a file can be viewed", "Warn");
            return;
        }

        await ViewAsync(pane, pane.Side, pane.Folder, entry, ShowStatus, () => !_disposed).ConfigureAwait(true);
    }

    /// <summary>
    /// Enter or a double-click on a row that did not open as a folder does what F3 does. For a link, the reason comes
    /// with it (PLAN.md 7.1).
    /// </summary>
    private async Task ViewOpenedAsync(FilePane pane, FileEntry entry, string? noFolder)
    {
        if (_viewerOpen || _viewerOpening)
        {
            return;
        }

        if (entry.Kind is not (FileKind.File or FileKind.Link))
        {
            ShowStatus("only a file can be viewed", "Warn");
            return;
        }

        await ViewAsync(pane, pane.Side, pane.Folder, entry, ShowStatus, () => !_disposed, noFolder).ConfigureAwait(true);
    }

    /// <summary>
    /// Messages go to <paramref name="say"/> as a text and a colour. Nothing opens once <paramref name="wanted"/> is
    /// false. If a link did not open as a folder and leads to no file either, the message is
    /// <paramref name="noFolder"/>.
    /// </summary>
    private async Task ViewAsync(
        FilePane pane,
        IFileSide side,
        string folder,
        FileEntry entry,
        Action<string, string> say,
        Func<bool> wanted,
        string? noFolder = null)
    {
        if (OpensNeighbour(side, folder, entry, say))
        {
            return;
        }

        if (entry.Kind == FileKind.Link)
        {
            // Following the link can be slow, so a second F3 meanwhile does nothing.
            (string Folder, FileEntry Entry)? target;
            _viewerOpening = true;
            try
            {
                target = await FollowLinkAsync(side, folder, entry).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is SshException or System.Net.Sockets.SocketException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                say($"{entry.Name}: {OneLine(ex.Message)}", "Bad");
                return;
            }
            finally
            {
                _viewerOpening = false;
            }

            if (!wanted())
            {
                // The tab or the search window closed meanwhile, so nothing opens.
                return;
            }

            if (target is not { } followed)
            {
                if (noFolder is null)
                {
                    say("only a file can be viewed", "Warn");
                }
                else
                {
                    say($"{entry.Name}: {noFolder}", "Bad");
                }

                return;
            }

            (folder, entry) = followed;
            if (OpensNeighbour(side, folder, entry, say))
            {
                return;
            }
        }

        OpenSelected(pane, side, folder, entry, say, wanted);
    }

    /// <summary>The file opens in the app's viewer, or in the program set in Settings.</summary>
    private void OpenSelected(FilePane pane, IFileSide side, string folder, FileEntry entry, Action<string, string> say, Func<bool> wanted)
    {
        if (AppSettings.Current.Viewer.Trim() is { Length: > 0 } viewer)
        {
            _ = OpenWithViewerAsync(side, folder, entry, viewer, say, wanted);
            return;
        }

        // The server takes time to open the file. A second F3 meanwhile must not open the viewer twice, which would
        // leave one set of window handlers behind.
        _viewerOpening = true;
        _ = OpenSourceAsync(pane, side, folder, entry, say, wanted);
    }

    private async Task OpenSourceAsync(FilePane pane, IFileSide side, string folder, FileEntry entry, Action<string, string> say, Func<bool> wanted)
    {
        IViewSource source;
        try
        {
            source = side is LocalFiles
                ? await LocalViewSource.OpenAsync(Path.Combine(folder, entry.Name)).ConfigureAwait(true)
                : await RemoteViewSource.OpenAsync(side as RemoteFiles ?? _files, side.Join(folder, entry.Name)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SshException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            say($"{entry.Name}: {OneLine(ex.Message)}", "Bad");
            return;
        }
        finally
        {
            _viewerOpening = false;
        }

        if (!wanted())
        {
            // The window closed during the open, so nothing is shown. Dispose waits for the server, so it runs off the
            // UI thread.
            _ = Task.Run(() =>
            {
                try
                {
                    source.Dispose();
                }
                catch (Exception ex) when (ex is SshException or System.Net.Sockets.SocketException or InvalidOperationException or IOException)
                {
                    // The lost connection has already taken the source away.
                }
            });
            return;
        }

        await OpenViewerAsync(pane, source).ConfigureAwait(true);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1859:Use concrete types when possible",
        Justification = "Task 7b passes a server source through the same method.")]
    private async Task OpenViewerAsync(FilePane pane, IViewSource source)
    {
        _viewerOpening = false;
        LeaveSearchForViewer();
        _viewerOpen = true;
        _viewerPane = pane;
        ViewerArea.Visibility = Visibility.Visible;
        UpdateLayout(); // the viewer reads as many rows as it has room for
        Viewer.StatusChanged += OnViewerStatus;
        Viewer.Said += ShowStatus;

        // The viewer takes the keyboard first. Otherwise the command line's terminal would go on typing and running
        // behind the file.
        _ = Viewer.Focus();
        Console.Visibility = Visibility.Hidden;
        _viewerScrollShown = 0;
        try
        {
            await Viewer.OpenAsync(source).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"{source.Name}: {OneLine(ex.Message)}", "Bad");
            return;
        }

        OnViewerStatus();
        if (!FindBar.FieldHasKeyboard)
        {
            // This is not done if a find bar was opened while the file was loading.
            _ = Viewer.Focus();
        }
    }

    private void OnViewerStatus()
    {
        if (_viewerOpen)
        {
            (string words, string brush) = WithOlder(Viewer.StatusText, Viewer.HasFailed ? "Bad" : "Dim");
            WriteStatus(words, brush);

            // These are also the buttons' names for a screen reader.
            ViewerWrap.Content = Viewer.Wrap ? "W Unwrap" : "W Wrap";
            ViewerEncoding.Content = $"E {Viewer.Encoding.ToString().ToLowerInvariant()}";

            // The bar counts bytes, using the first screen's amount so the thumb keeps its length. A file that fits
            // does not scroll.
            if (_viewerScrollShown <= 0 && Viewer.ShownBytes > 0)
            {
                _viewerScrollShown = Viewer.ShownBytes;
            }

            long shown = Math.Max(1, _viewerScrollShown);
            double most = Math.Max(0, Viewer.Length - shown);
            _viewerScrollSync = true;
            ViewerScroll.Maximum = most;
            // In a big file the thumb would be a pixel or two, so the viewport is enlarged for a 56 px thumb, like
            // other scroll bars.
            double track = ViewerScroll.ActualHeight;
            double least = track > 2 * 56 ? 56 * most / (track - 56) : 0;
            ViewerScroll.ViewportSize = Math.Max(shown, least);
            ViewerScroll.LargeChange = shown;
            if (!ViewerScroll.IsMouseCaptureWithin)
            {
                // The thumb is not moved while the user drags it.
                ViewerScroll.Value = Math.Min(most, Viewer.Top);
            }
            ViewerScroll.Visibility = most > 0 ? Visibility.Visible : Visibility.Collapsed;
            _viewerScrollSync = false;
        }
    }

    private bool _viewerScrollSync;
    private long _viewerScrollShown;

    /// <summary>The thumb's least length depends on the bar's height.</summary>
    private void ViewerScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _viewerScrollShown = 0; // another height shows another share of the file
        OnViewerStatus();
    }

    private void ViewerScroll_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_viewerScrollSync && _viewerOpen)
        {
            Viewer.GoTo((long)e.NewValue);
        }
    }

    private void CloseViewer()
    {
        if (!_viewerOpen)
        {
            return;
        }

        _viewerOpen = false;
        Viewer.StatusChanged -= OnViewerStatus;
        Viewer.Said -= ShowStatus;
        FindBar.Close();
        Viewer.Close();
        Console.Visibility = Visibility.Visible;
        _viewerPane?.FocusRowInSight();
        _viewerPane = null;
        ViewerArea.Visibility = Visibility.Collapsed;
        UpdateStatus();
        ReturnToSearch();
    }

    /// <summary>Up to this size a file for a program is asked for all at once, which saves round trips on a far line.</summary>
    private const long FetchedWhole = 1024 * 1024;

    /// <summary>The folder is SSH_VIEW_DIR, else <c>view</c> in this PC's folder (PLAN.md 4.7).</summary>
    public static string ViewRoot =>
        Environment.GetEnvironmentVariable("SSH_VIEW_DIR") is { Length: > 0 } given
            ? given
            : Path.Combine(AppFolders.Local, "view");

    /// <summary>
    /// A server file's copy for the viewer program. <c>Written</c> is its size and time as the app saved it, or null if
    /// it did not come whole. <c>Ticks</c> says when it was made.
    /// </summary>
    private sealed record ViewCopy(string Path, (long Length, DateTime LastWriteUtc)? Written, long Ticks);

    /// <summary>Deleted when the tab closes.</summary>
    private readonly List<ViewCopy> _viewCopies = [];

    /// <summary>A program gets this long to start and open its copy.</summary>
    private static readonly TimeSpan ViewerStarts = TimeSpan.FromSeconds(10);

    /// <summary>Deletes off the UI thread. The app's end waits for all copies except those a program may still be about to open.</summary>
    private static void DeleteViewCopies(IReadOnlyCollection<ViewCopy> copies)
    {
        long old = Environment.TickCount64 - (long)ViewerStarts.TotalMilliseconds;
        foreach (IGrouping<bool, ViewCopy> group in copies.GroupBy(copy => copy.Ticks > old))
        {
            Task deleting = Task.Run(async () =>
            {
                if (group.Key)
                {
                    await Task.Delay(ViewerStarts).ConfigureAwait(false);
                }

                foreach (ViewCopy copy in group)
                {
                    DeleteViewCopy(copy);
                }
            });
            if (!group.Key)
            {
                AddEnd(deleting);
            }
        }
    }

    /// <summary>Deletes only a copy that is unchanged and that no program has open. The clean-up at start takes the rest.</summary>
    private static void DeleteViewCopy(ViewCopy copy)
    {
        try
        {
            // This opens only when nobody else has the file open, and nobody else can open it until it is gone.
            using (var stream = new FileStream(copy.Path, FileMode.Open, FileAccess.Read, FileShare.Delete))
            {
                if (copy.Written is { } written && (stream.Length, File.GetLastWriteTimeUtc(stream.SafeFileHandle)) != written)
                {
                    return;
                }

                File.Delete(copy.Path);
            }

            Directory.Delete(Path.GetDirectoryName(copy.Path)!); // this fails if somebody put something else in the folder
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file is open, or gone already.
        }
    }

    /// <summary>The server files being fetched for the viewer program.</summary>
    private readonly HashSet<string> _fetching = [];

    /// <summary>Hands the file to the viewer program on F3 (PLAN.md 5, 7.1).</summary>
    private async Task OpenWithViewerAsync(IFileSide side, string folder, FileEntry entry, string viewer, Action<string, string> say, Func<bool> wanted)
    {
        string program = Path.GetFileName(viewer);
        if (side is not LocalFiles && FileNames.WindowsProblem(entry.Name) is { } problem)
        {
            say($"{entry.Name}: {problem}", "Bad");
            return;
        }

        if (side is LocalFiles)
        {
            EditorLauncher.OpenViewer(viewer, Path.Combine(folder, entry.Name), message => say(message, "Bad"));
            say($"viewing {entry.Name} in {program}", "Dim");
            return;
        }

        if (entry.Size >= 64L * 1024 * 1024)
        {
            say($"{entry.Name}: 64 MB or more · too big to view in a program", "Bad");
            return;
        }

        RemoteFiles remote = side as RemoteFiles ?? _files;
        string remotePath = remote.Join(folder, entry.Name);
        say($"fetching {entry.Name} …", "Dim");
        if (!_fetching.Add(remotePath))
        {
            // The file is already on its way.
            return;
        }

        string viewFolder = Path.Combine(ViewRoot, Guid.NewGuid().ToString("N")[..8]);
        string target = Path.Combine(viewFolder, entry.Name);
        (long, DateTime)? written = null;
        try
        {
            Directory.CreateDirectory(viewFolder);
            written = await Task.Run(() =>
            {
                using Renci.SshNet.SftpClient channel = remote.OpenCopyChannel();
                using (FileStream stream = File.Create(target))
                {
                    if (entry.Size <= FetchedWhole)
                    {
                        channel.DownloadFile(remotePath, stream);
                    }
                    else
                    {
                        using MeasuredReads file = MeasuredReads.Alone(channel.OpenRead(remotePath));
                        file.CopyTo(stream);
                    }
                }

                var info = new FileInfo(target);
                return (info.Length, info.LastWriteTimeUtc);
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or SshException or System.Net.Sockets.SocketException)
        {
            say($"{entry.Name}: {OneLine(ex.Message)}", "Bad");
            return;
        }
        finally
        {
            _ = _fetching.Remove(remotePath);
            var copy = new ViewCopy(target, written, Environment.TickCount64);
            if (_disposed)
            {
                DeleteViewCopies([copy]); // the tab closed while it came
            }
            else
            {
                _viewCopies.Add(copy);
            }
        }

        if (!wanted())
        {
            // The window closed while the copy came, so nothing opens.
            return;
        }

        EditorLauncher.OpenViewer(viewer, target, message => say(message, "Bad"));
        say($"viewing {entry.Name} in {program}", "Dim");
    }

    /// <summary>
    /// Handles the viewer's keys from anywhere in the tab, the find bar's first. Letters typed in its field stay there,
    /// or q would close the viewer and w and e change it.
    /// </summary>
    private bool ViewerKey(KeyEventArgs e)
    {
        if (FindBar.HandleKey(e))
        {
            return true;
        }

        if (FindBar.FieldHasKeyboard && e.Key is < Key.F1 or > Key.F24)
        {
            return false;
        }

        KeyMap keys = AppSettings.Current.KeyMap;
        bool viewKey = keys.Matches(KeyCommand.FileView, e);
        if (viewKey && IsHeld(e))
        {
            // The F3 that opened the viewer is still held.
            return true;
        }

        if (e.Key is Key.Escape or Key.Q || viewKey)
        {
            CloseViewer();
            return true;
        }

        if ((e.Key == Key.F && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Control) || keys.Matches(KeyCommand.Find, e))
        {
            FindBar.Open();
            return true;
        }

        return Viewer.HandleKey(e);
    }

    /// <summary>A pane or the command line, hidden under the viewer, has the keyboard.</summary>
    private bool CoveredHasKeyboard =>
        LeftPane.IsKeyboardFocusWithin || RightPane.IsKeyboardFocusWithin || Console.IsKeyboardFocusWithin;

    /// <summary>The keyboard goes to the find field if the bar is open, else to the viewer's text.</summary>
    private void FocusViewer() => _ = FindBar.IsOpen ? FindBar.FocusField() : Viewer.Focus();

    internal void OpenFind()
    {
        if (_viewerOpen)
        {
            FindBar.Open();
        }
    }

    private void ViewerFindOpen_Click(object sender, RoutedEventArgs e) => FindBar.Open();

    private void ViewerClose_Click(object sender, RoutedEventArgs e) => CloseViewer();

    private void ViewerWrap_Click(object sender, RoutedEventArgs e)
    {
        Viewer.Wrap = !Viewer.Wrap;
        OnViewerStatus();
    }

    private void ViewerEncoding_Click(object sender, RoutedEventArgs e)
    {
        Viewer.Encoding = ViewerText.Next(Viewer.Encoding);
        OnViewerStatus();
    }

    private void UpdateStatus()
    {
        if ((_activePane.LateFolder ?? OtherPane(_activePane).LateFolder) is { } late)
        {
            // Shown instead of anything else until the folder is there, the active pane's first.
            WriteStatus($"opening {(late.Length == 0 ? "the drives" : late)} …", "Dim");
            _selectionStatus = StatusLine.Text;
            return;
        }

        if (_viewerOpen && _lost is null && _files.IsConnected)
        {
            OnViewerStatus(); // the line is the open file's
            return;
        }

        // While a server file is edited its line stays, and a reload of the panes must not put "connected" back.
        if (_edits is { AnyOpen: true } && _editStatus is { Text.Length: > 0 } edit)
        {
            (string text, string colour) = WithOlder(edit.Text, edit.Brush);
            WriteStatus(text, colour);
            return;
        }

        (string words, string brush) = _lost ??
            (_files.IsConnected ? WithOlder($"connected · {_files.Name}", "Dim") : ($"connection lost · {_files.WhyEnded}", "Warn"));
        WriteStatus(words + SelectionWords(_activePane) + (_holdHint ? " · hold the right button for the menu" : string.Empty), brush);
        _selectionStatus = StatusLine.Text;
    }

    /// <summary>
    /// Adds the warning about older algorithms (PLAN.md 7.1), because this tab may be all that is left of the
    /// connection.
    /// </summary>
    private (string Text, string Brush) WithOlder(string text, string brush) =>
        _files is { IsConnected: true, OlderWarning: { Length: > 0 } older } ? (text + older, brush == "Bad" ? brush : "Warn") : (text, brush);

    private void ShowFailed(string message)
    {
        ShowStatus(message, "Bad");
        _failedStatus = StatusLine.Text;
    }

    /// <summary>The line still shows a pane's failure.</summary>
    private bool ShowsFailed => _failedStatus.Length > 0 && StatusLine.Text == _failedStatus;

    /// <summary>A screen reader hears messages that are Warn or Bad.</summary>
    private void ShowStatus(string text, string brush)
    {
        WriteStatus(text, brush);
        if (brush is "Warn" or "Bad")
        {
            Live.Announce(StatusLine);
        }
    }

    /// <summary>Says nothing to a screen reader, because routine lines change with every row the keyboard passes.</summary>
    private void WriteStatus(string text, string brush)
    {
        // This line is newer than the clipboard warning, which does not come back over it.
        _heldTimer.Stop();
        _underHeld = null;
        string line = FileWords.Visible(text);
        if (StatusLine.Text != line)
        {
            // The old message has left the line, so it is announced again if it returns.
            Live.Announce(StatusLine, routine: true);
        }

        StatusLine.Text = line;
        StatusLine.Foreground = (Brush)(TryFindResource(brush) ?? Brushes.Gray);
        ShowWholeLine();
    }

    /// <summary>The key row, the keyboard, the command line and the menu all call this.</summary>
    public void RunKey(KeyCommand command) => RunKey(command, null);

    /// <summary>The menu commands of the active pane, for the list of all commands (PLAN.md 7).</summary>
    internal IEnumerable<MenuItem> CommandItems() => _activePane.CommandItems();

    /// <summary>
    /// True for the commands <see cref="RunKey(KeyCommand)"/> does. The tab's other keys only move the keyboard or mark
    /// a row.
    /// </summary>
    internal static bool Runs(KeyCommand command) => RowCommands.Contains(command) || MoreCommands.Contains(command);

    /// <summary>Why no command can run: the viewer covers the panes.</summary>
    internal string? CommandsHeld => _viewerOpen ? "the viewer is open" : null;

    /// <summary>Returns the viewer's version of a terminal menu command and why it cannot run now, or null if it has none.</summary>
    internal (string? Why, Action Run)? InViewer(string id) => !_viewerOpen ? null : id switch
    {
        "TabMenuCopy" => (Viewer.HasSelection ? null : "nothing selected", Viewer.Copy),
        "TabMenuFind" => (null, OpenFind),
        _ => null,
    };

    /// <summary>The last command's message has had its time (PLAN.md 7.1).</summary>
    private void PutAwayMessage()
    {
        if (!SelectionShown && !_viewerOpen)
        {
            UpdateStatus();
        }
    }

    private readonly DispatcherTimer _heldTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    /// <summary>What the line said before the clipboard warning, while the warning is shown.</summary>
    private (string Text, Brush Brush)? _underHeld;

    /// <summary>
    /// Shows what the command line could not copy or paste for a few seconds, as a terminal tab does. Null means a copy
    /// or paste has worked.
    /// </summary>
    private void OnClipboardHeld(string? undone)
    {
        if (undone is null)
        {
            EndHeld();
            return;
        }

        var under = _underHeld ?? (StatusLine.Text, StatusLine.Foreground);
        ShowStatus("another program holds the clipboard · " + undone, "Warn");
        _underHeld = under;
        _heldTimer.Start();
    }

    private void EndHeld()
    {
        if (!_disposed && _underHeld is var (text, brush))
        {
            ShowStatus(text, "Dim");
            StatusLine.Foreground = brush;
            if (SelectionShown && !_viewerOpen)
            {
                UpdateStatus(); // shows the selection or opening folder as it is now, not as before
            }
        }
    }

    /// <summary><paramref name="row"/> is the row of the row menu, which View and Edit use wherever the keyboard is.</summary>
    private void RunKey(KeyCommand command, FileEntry? row)
    {
        if (_naming)
        {
            return;
        }

        PutAwayMessage();

        if (ActsOnRows(command))
        {
            // Also from the path field, because the command is about the rows and the heading must name their folder.
            _activePane.ShowPath();
        }

        switch (command)
        {
            case KeyCommand.FileRename:
                BeginName(NameMode.Rename);
                return;
            case KeyCommand.FileView:
                _ = ViewRowAsync(row);
                return;
            case KeyCommand.FileEdit:
                _ = EditRowAsync(row);
                return;
            case KeyCommand.FileCopy:
                CopySelection(FileWork.Copy);
                return;
            case KeyCommand.FileMove:
                CopySelection(FileWork.Move);
                return;
            case KeyCommand.FileNewFolder:
                BeginName(NameMode.NewFolder);
                return;
            case KeyCommand.FileDelete:
                BeginDelete();
                return;
            case KeyCommand.FileLeftSide:
                LeftPane.OpenSideMenuByKey();
                return;
            case KeyCommand.FileRightSide:
                RightPane.OpenSideMenuByKey();
                return;
            case KeyCommand.FileSwapSides:
                SwapSides();
                return;
            case KeyCommand.FileSameFolder:
                _ = ShowSameFolderAsync();
                return;
            case KeyCommand.FileBack:
                _ = GoInHistoryAsync(_activePane, back: true);
                return;
            case KeyCommand.FileForward:
                _ = GoInHistoryAsync(_activePane, back: false);
                return;
            case KeyCommand.FileMarkPattern:
                OpenPattern(mark: true);
                return;
            case KeyCommand.FileUnmarkPattern:
                OpenPattern(mark: false);
                return;
            case KeyCommand.FileInvertMarks:
                _activePane.InvertMarks();
                return;
            case KeyCommand.FileCopyName:
                CopyNames(paths: false);
                return;
            case KeyCommand.FileCopyPath:
                CopyNames(paths: true);
                return;
            case KeyCommand.FileNameToLine:
                NamesToLine();
                return;
            case KeyCommand.FileNewFile:
                BeginName(NameMode.NewFile);
                return;
            case KeyCommand.FileSearch:
                OpenSearch(_activePane);
                return;
            case KeyCommand.FileSynchronise:
                OpenSynchronise();
                return;
            case KeyCommand.FileOpenTerminal:
                OpenTerminalHere(_activePane);
                return;
            case KeyCommand.FileReload:
                _ = Task.WhenAll(LeftPane.ReloadAsync(), RightPane.ReloadAsync());
                return;
            case KeyCommand.FileFilter:
                _activePane.OpenFilter();
                return;
            case KeyCommand.FilePermissions:
                OpenPermissions(_activePane);
                return;
            case KeyCommand.FileFavourites:
                OpenFavourites(_activePane);
                return;
            case KeyCommand.FileCompare:
                _ = CompareAsync();
                return;
        }
    }

    /// <summary>The keys without a button; they work anywhere in the tab.</summary>
    private static readonly KeyCommand[] MoreCommands =
    [
        KeyCommand.FileLeftSide,
        KeyCommand.FileRightSide,
        KeyCommand.FileReload,
        KeyCommand.FileSwapSides,
        KeyCommand.FileSameFolder,
        KeyCommand.FileBack,
        KeyCommand.FileForward,
        KeyCommand.FileCopyName,
        KeyCommand.FileCopyPath,
        KeyCommand.FileNameToLine,
        KeyCommand.FileNewFile,
        KeyCommand.FileFilter,
        KeyCommand.FileFavourites,
        KeyCommand.FileCompare,
        KeyCommand.FilePermissions,
        KeyCommand.FileSearch,
        KeyCommand.FileSynchronise,
        KeyCommand.FileOpenTerminal,
    ];

    /// <summary>
    /// These run once however long the key is held, or a swap would end on either side, names repeat on the command
    /// line and F4 open editor after editor.
    /// </summary>
    internal static bool OncePerPress(KeyCommand command) => command is not (KeyCommand.FileBack or KeyCommand.FileForward);

    /// <summary>
    /// Uses Windows' flag, as WPF only knows its own windows. A command-line key can still be down here, and one
    /// released in another program, such as an F4 editor, is up.
    /// </summary>
    internal static bool IsHeld(KeyEventArgs e)
    {
        const int KeyDownMessage = 0x0100;
        const int SysKeyDownMessage = 0x0104;
        MSG pressed = ComponentDispatcher.CurrentKeyboardMessage;
        return pressed.message is KeyDownMessage or SysKeyDownMessage ? ((long)pressed.lParam & (1L << 30)) != 0 : e.IsRepeat;
    }

    /// <summary>These act on the selected rows or make a new one, so they are ignored in the filter field.</summary>
    private static bool ActsOnRows(KeyCommand command) =>
        RowCommands.Contains(command) || command is KeyCommand.FileCopyName or KeyCommand.FileCopyPath or
            KeyCommand.FileNameToLine or KeyCommand.FileNewFile or KeyCommand.FilePermissions;

    /// <summary>The commands of the key row, in its order.</summary>
    private static readonly KeyCommand[] RowCommands =
    [
        KeyCommand.FileRename,
        KeyCommand.FileView,
        KeyCommand.FileEdit,
        KeyCommand.FileCopy,
        KeyCommand.FileMove,
        KeyCommand.FileNewFolder,
        KeyCommand.FileDelete,
    ];

    private void BeginName(NameMode mode)
    {
        FilePane pane = _activePane;
        if (pane.Side is LocalFiles && pane.Folder.Length == 0)
        {
            ShowStatus(
                mode switch
                {
                    NameMode.Rename => "a drive cannot be renamed",
                    NameMode.NewFolder => "the drives cannot take a folder",
                    _ => "the drives cannot take a file",
                },
                "Warn");
            return;
        }

        FileEntry? entry = null;
        if (mode == NameMode.Rename)
        {
            IReadOnlyList<FileEntry> selected = pane.Selected;
            if (selected.Count > 1)
            {
                OpenRenames(pane);
                return;
            }

            if (selected.Count == 0)
            {
                ShowStatus("select one file to rename", "Warn");
                return;
            }

            entry = selected[0];
            if (pane.Side is LocalFiles && FileNames.WindowsProblem(entry.Name) is { } oldProblem)
            {
                ShowStatus($"{FileWords.Visible(entry.Name)}: {oldProblem}", "Bad");
                return;
            }
        }

        _nameMode = mode;
        _namePane = pane;
        _nameFolder = pane.Folder;
        _nameEntry = entry;
        _nameSide = pane.Side;
        _naming = true;
        KeyRow.Visibility = Visibility.Collapsed;
        NameRow.Visibility = Visibility.Visible;
        if (mode == NameMode.Rename)
        {
            string name = entry!.Name;
            NameLabel.Text = $"rename {FileWords.Visible(name)} to";
            NameField.Text = name;
            int dot = name.LastIndexOf('.');
            if (entry.Kind == FileKind.Folder || dot <= 0)
            {
                NameField.SelectAll();
            }
            else
            {
                NameField.Select(0, dot);
            }
        }
        else
        {
            NameLabel.Text = $"new {(mode == NameMode.NewFile ? "file" : "folder")} in {FileWords.Visible(pane.Folder)}";
            NameField.Text = string.Empty;
        }

        NameField.Focus();
    }

    private async Task CommitNameAsync()
    {
        if (!_naming)
        {
            return;
        }

        FilePane pane = _namePane!;
        string folder = _nameFolder;
        string newName = NameField.Text;
        if (newName.Length == 0)
        {
            ShowStatus("the name is empty", "Warn");
            return;
        }

        NameMode mode = _nameMode;
        FileEntry? entry = _nameEntry;

        // The server side as it is now, because the tab may have reconnected while the name was typed.
        IFileSide side = _nameSide is RemoteFiles ? _files : _nameSide ?? pane.Side;
        _naming = false;
        NameRow.Visibility = Visibility.Collapsed;
        KeyRow.Visibility = Visibility.Visible;
        if (mode == NameMode.NewFile)
        {
            await MakeAndEditAsync(pane, side, folder, newName).ConfigureAwait(true);
            return;
        }

        // At once: by the time the server answers, the user may be typing in the filter.
        pane.FocusList();
        try
        {
            if (mode == NameMode.Rename)
            {
                await side.RenameAsync(folder, entry!.Name, newName).ConfigureAwait(true);
                FollowRename(side, side.Join(folder, entry.Name), side.Join(folder, newName));
            }
            else
            {
                await side.MakeFolderAsync(folder, newName).ConfigureAwait(true);
            }

            // The name is selected only if the pane still shows, or is opening, that folder.
            await ReloadSideAsync(local: side is LocalFiles, pane.Shows(side is LocalFiles, folder) ? pane : null, newName).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SshException or ObjectDisposedException or InvalidOperationException)
        {
            // "already there" is about the new name, and other errors may be about either name.
            string reason = OneLine(ex.Message);
            string about = mode == NameMode.Rename && reason != "already there" ? $"{entry!.Name} to {newName}" : newName;
            ShowStatus($"{about}: {reason}", "Bad");
            NameAgain(pane, side, folder, mode, entry, newName);
        }
    }

    /// <summary>Puts a refused name back in its field, unless the user has moved on.</summary>
    private void NameAgain(FilePane pane, IFileSide side, string folder, NameMode mode, FileEntry? entry, string name)
    {
        if (_disposed || _naming || _viewerOpen || !ReferenceEquals(_activePane, pane) || !pane.List.IsKeyboardFocusWithin ||
            !pane.Shows(side is LocalFiles, folder) ||
            (entry is not null && !(pane.Selected is [var selected] && string.Equals(selected.Name, entry.Name, StringComparison.Ordinal))))
        {
            return;
        }

        BeginName(mode);
        if (_naming)
        {
            NameField.Text = name;
            NameField.CaretIndex = name.Length;
        }
    }

    /// <summary>A pane that shows, or is opening, the renamed folder or one inside it goes to the new path.</summary>
    private void FollowRename(IFileSide side, string was, string now)
    {
        bool local = side is LocalFiles;
        foreach (FilePane pane in new[] { LeftPane, RightPane }.Where(pane => IsSide(pane.Side, local)))
        {
            if (pane.GoesTo is { } folder && IsInFolder(local, folder, was))
            {
                _ = pane.GoAsync(now + folder[was.Length..]);
            }
        }
    }

    /// <summary>Gives up the name. <paramref name="focus"/> gives the pane the keyboard, else it is already somewhere.</summary>
    private void CancelName(bool focus)
    {
        if (!_naming)
        {
            return;
        }

        _naming = false;
        NameRow.Visibility = Visibility.Collapsed;
        KeyRow.Visibility = Visibility.Visible;
        if (focus)
        {
            _namePane?.FocusList();
        }
    }

    private void NameField_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape))
        {
            return;
        }

        e.Handled = true;
        if (IsHeld(e))
        {
            // The key is still held from a question or another program, and one press does one thing.
            return;
        }

        if (e.Key == Key.Enter)
        {
            _ = CommitNameAsync();
        }
        else
        {
            CancelName(focus: true);
        }
    }

    private void NameField_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!FilePane.ComesBack(NameField, e))
        {
            CancelName(focus: false);
        }
    }

    private static string OneLine(string message)
    {
        string line = FileWords.Reason(message);
        return line.Length == 0 ? "it did not work" : line;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_favourites is { IsOpen: true } || LeftPane.MenuIsOpen || RightPane.MenuIsOpen)
        {
            // An open menu's keys come through the tab first, so Escape closes the menu and stops no copy.
            return;
        }

        if (_naming)
        {
            // The name field has the keyboard, so Escape cancels the name and not a copy.
            return;
        }

        if (StillCloses(e))
        {
            e.Handled = true;
            return;
        }

        if (_viewerOpen)
        {
            if (!ViewerKey(e) && (e.Key == Key.System || !CoveredHasKeyboard))
            {
                return;
            }

            // Unused keys are swallowed too, or a pane behind the viewer would go up a folder on Backspace.

            e.Handled = true;
            return;
        }

        // This comes before a copy's Escape, because it shows the filtered-out rows again (PLAN.md 7.1).
        if (LeftPane.FilterKey(e) || RightPane.FilterKey(e))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && RowButtonHasKeyboard)
        {
            // One press does one thing, so the next Escape stops a copy.
            e.Handled = true;
            _activePane.FocusRowInSight();
            return;
        }

        // The keys are those of the Keyboard page (PLAN.md 5), but Escape and the command line's Tab are fixed.
        KeyMap keys = AppSettings.Current.KeyMap;
        bool inFilter = LeftPane.FilterHasKeyboard || RightPane.FilterHasKeyboard;
        bool inConsole = Console.IsKeyboardFocusWithin;
        if (keys.Matches(KeyCommand.FilePanes, e))
        {
            e.Handled = true;
            _activePane.FocusRowInSight();
            return;
        }

        if (keys.Matches(KeyCommand.FileCommandLine, e))
        {
            e.Handled = true;
            Console.FocusConsole();
            return;
        }

        foreach (KeyCommand command in RowCommands.Concat(MoreCommands))
        {
            if (keys.Matches(command, e))
            {
                if ((inFilter || (e.Key == Key.Delete && e.OriginalSource is TextBox)) && ActsOnRows(command))
                {
                    // The key, such as Delete, belongs to the filter or path field and not to the files.
                    return;
                }

                e.Handled = true;
                if (!(IsHeld(e) && OncePerPress(command)))
                {
                    RunKey(command);
                }

                return;
            }
        }

        if (e.Key == Key.Escape && inConsole)
        {
            // The command line's own Escape empties its line.
            return;
        }

        // This comes before a copy's Escape, as the folder being opened was asked for last. In a path field only its
        // own pane's folder is given up.
        if (e.Key == Key.Escape && !e.IsRepeat && !(e.OriginalSource is DependencyObject at && Console.IsAncestorOf(at)) &&
            (_activePane.GiveUpOpening() || (e.OriginalSource is not TextBox && OtherPane(_activePane).GiveUpOpening())))
        {
            e.Handled = true;
            return;
        }

        // A key held from closing a filter does nothing. A field and the command line, where WPF has no focus, keep
        // their Escape. A copy is stopped before a permission change.
        if (e.Key == Key.Escape && (_copying || _virtualDrop is not null || _permissionsDone is not null) && !e.IsRepeat && e.OriginalSource is not TextBox &&
            !(e.OriginalSource is DependencyObject from && Console.IsAncestorOf(from)))
        {
            e.Handled = true;
            if (_copying)
            {
                StopCopies();
            }
            else if (_virtualDrop is { } drop)
            {
                drop.Stop();
            }
            else
            {
                StopChangingPermissions();
            }

            return;
        }

        if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && inConsole)
        {
            // Tab completes on the command line.
            return;
        }

        if (keys.Matches(KeyCommand.FileOtherPane, e))
        {
            e.Handled = true;
            StepKeyboard(back: false);
        }
        else if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.Shift && !inConsole && RowButtons().Length > 0)
        {
            e.Handled = true;
            StepKeyboard(back: true);
        }
    }

    /// <summary>A button above the key row has the keyboard.</summary>
    internal bool RowButtonHasKeyboard => Notices.IsKeyboardFocusWithin;

    /// <summary>
    /// The pressable buttons above the key row, in screen order. The copy row's × is left out until its list is open,
    /// or typed-ahead Tab and Enter could stop the copy or close the row unread. A row with only a × is left out, or
    /// Tab would stop there between the panes.
    /// </summary>
    private Button[] RowButtons()
    {
        static IEnumerable<Button> In(DependencyObject part) => LogicalTreeHelper.GetChildren(part).OfType<DependencyObject>()
            .SelectMany(child => child is Button button ? [button] : In(child));
        return [.. Notices.Children.OfType<UserControl>().SelectMany(row =>
        {
            Button[] shown = [.. In(row)
                .Where(button => button is { IsVisible: true, IsEnabled: true } && (CopyRow.ListArea.IsVisible || !ReferenceEquals(button, CopyRow.CloseButton)))
                .OrderBy(button => button.TranslatePoint(default, row).X)];
            return shown is [{ Content: "×" }] ? [] : shown;
        })];
    }

    /// <summary>The keyboard goes round the left pane, the right pane and the row buttons (PLAN.md 7.1).</summary>
    private void StepKeyboard(bool back)
    {
        Button[] buttons = RowButtons();
        int button = Array.IndexOf(buttons, Keyboard.FocusedElement);
        int at = button >= 0 ? 2 + button : ReferenceEquals(_activePane, LeftPane) ? 0 : 1;
        int stops = 2 + buttons.Length;
        int to = (at + (back ? stops - 1 : 1)) % stops;
        if (to >= 2)
        {
            _ = buttons[to - 2].Focus();
            return;
        }

        ActivatePane(to == 0 ? LeftPane : RightPane);
        _activePane.FocusRowInSight();
    }
}
