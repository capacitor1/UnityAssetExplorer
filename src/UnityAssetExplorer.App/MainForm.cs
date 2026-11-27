using UnityAssetExplorer.App.Preview;
using UnityAssetExplorer.App.Settings;
using UnityAssetExplorer.App.Ui;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.App;

/// <summary>
/// WinForms shell. It owns session lifetime, menu/command wiring and preview presentation only;
/// parsing, indexing and export logic stay in Core.
/// </summary>
public sealed partial class MainForm : Form
{
    private readonly AppSettings _settings;
    private readonly Core.Diagnostics.DiagnosticBag _hostDiagnostics = new();
    private readonly string _titleBase;
    private readonly System.Windows.Forms.Timer _filterTimer;
    private readonly System.Windows.Forms.Timer _selectionTimer;
    private readonly System.Windows.Forms.Timer _loadProgressTimer;
    private ProgressMailbox<AssetLoadProgress>? _loadProgressMailbox;
    private readonly BackgroundWorkScope _loadWork = new();
    private BackgroundWorkScope _previewWork = new();
    private readonly HashSet<Task> _presentations = [];
    private TaskCompletionSource? _operationFinished;
    private bool _allowClose;
    private bool _managedReleased;

    private MenuStrip _menu = null!;
    private SplitContainer _split = null!;
    private TabControl _leftTabs = null!;
    private TabControl _rightTabs = null!;
    private TabPage _hierarchyPage = null!;
    private TabPage _assetListPage = null!;
    private TabPage _classesPage = null!;
    private TabPage _previewPage = null!;
    private TabPage _dumpPage = null!;
    private TextBox _listSearch = null!;
    private Button _searchModeButton = null!;
    private TextBox _treeSearch = null!;
    private ListView _assetListView = null!;
    private ProgressOverlay _listFilterOverlay = null!;
    private ProgressOverlay _hierarchyOverlay = null!;
    private ToolTip _searchToolTip = null!;
    private ListView _classesListView = null!;
    private VirtualTreeView _sceneTreeView = null!;
    private Panel _progressPanel = null!;
    private ProgressBar _progressBar = null!;
    private StatusStrip _statusStrip = null!;
    private ToolStripStatusLabel _statusLabel = null!;
    private Label _previewMessage = null!;
    private Label _dumpMessage = null!;
    private ImageViewer _imageViewer = null!;
    private TextViewer _textViewer = null!;
    private TextViewer _dumpViewer = null!;
    private FontSampleView _fontView = null!;
    private ModelViewer _modelViewer = null!;
    private AudioViewer _audioViewer = null!;
    private VideoViewer _videoViewer = null!;
    private Panel _previewProgressPanel = null!;
    private ProgressBar _previewProgressBar = null!;
    private Label _previewProgressLabel = null!;
    private Button _previewCancelButton = null!;

    private ToolStripMenuItem _abortMenuItem = null!;
    private ToolStripMenuItem _filterTypeMenu = null!;
    private ToolStripMenuItem _allTypesItem = null!;
    private ToolStripMenuItem _previewEnabledItem = null!;
    private ToolStripMenuItem _displayInfoItem = null!;
    private ToolStripMenuItem _showAllTypesItem = null!;
    private bool _showAllTypes;
    private readonly Dictionary<int, ToolStripMenuItem> _typeMenuItems = [];
    private readonly HashSet<int> _selectedTypes = [];
    private (int ClassId, string TypeName, int Count)[] _allTypes = [];
    private AssetTypeSupport _typeSupport = AssetTypeSupport.Default;

    private AssetSession? _session;
    private AssetCatalog? _catalog;
    private PreviewService? _previewService;
    private AssetRow[] _allRows = [];
    private AssetRow[] _supportedRows = [];
    private IReadOnlyList<AssetRow> _visibleRows = [];
    private AssetSearchMode _searchMode = AssetSearchMode.Literal;
    private AssetEntry? _lastSelectedEntry;
    private string? _previewInfoText;

    private CancellationTokenSource? _operationCts;
    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _filterCts;
    private CancellationTokenSource? _hierarchyCts;
    private CancellationTokenSource? _treeSearchCts;
    private int _previewGeneration;
    private int _filterGeneration;
    private int _hierarchyGeneration;
    private bool _listFilterSyntaxError;
    private int _sortColumn = -1;
    private bool _sortReverse;
    private bool _busy;
    private bool _previewEnabled;
    private bool _displayAssetInfo;
    private bool _updatingTypeMenu;
    private bool _closing;
    private bool _hierarchyBuilt;
    private bool _managedAssemblyPromptDeclined;
    private HierarchyPlan? _hierarchyPlan;
    private int _memoryReclaimGeneration;

    public MainForm()
    {
        using (var iconStream = typeof(MainForm).Assembly.GetManifestResourceStream("UnityAssetExplorer.Unity.ico"))
        {
            if (iconStream is not null) Icon = new Icon(iconStream);
        }
        _settings = AppSettingsStore.Load(AppSettingsStore.SettingsPath, out var configurationWarning);
        if (configurationWarning is not null)
            _hostDiagnostics.Warning(configurationWarning, AppSettingsStore.SettingsPath);
        _previewEnabled = _settings.PreviewEnabled;
        _displayAssetInfo = _settings.DisplayAssetInfo;
        _titleBase = $"UnityAssetExplorer v{Application.ProductVersion}";
        _filterTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _filterTimer.Tick += OnFilterTimerTick;
        _selectionTimer = new System.Windows.Forms.Timer { Interval = 75 };
        _selectionTimer.Tick += (_, _) =>
        {
            _selectionTimer.Stop();
            if (_lastSelectedEntry is { } selected && !_closing) { ShowPreview(selected); UpdateDump(selected); }
        };
        _loadProgressTimer = new System.Windows.Forms.Timer { Interval = 50 };
        _loadProgressTimer.Tick += (_, _) => DrainLoadProgress();

        BuildUi();

        Text = _titleBase;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1582, 853);
        MinimumSize = new Size(620, 372);
        KeyPreview = true;
        AllowDrop = true;
        DragEnter += OnDragEnter;
        DragDrop += OnDragDropAsync;
        FormClosing += OnFormClosing;
        if (configurationWarning is not null) _statusLabel.Text = configurationWarning;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (_split.Width >= 200 + 400 + _split.SplitterWidth)
        {
            _split.Panel1MinSize = 200;
            _split.Panel2MinSize = 400;
        }

        var minimum = _split.Panel1MinSize;
        var maximum = _split.Width - _split.Panel2MinSize - _split.SplitterWidth;
        if (maximum >= minimum)
        {
            _split.SplitterDistance = Math.Clamp((int)(_split.Width * 0.38), minimum, maximum);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_managedReleased)
        {
            _managedReleased = true;
            _closing = true;
            _filterTimer.Dispose();
            _selectionTimer.Dispose();
            _loadProgressTimer.Dispose();
            _searchToolTip?.Dispose();
            _loadProgressMailbox?.Retire();
            _operationCts?.Cancel();
            _operationCts?.Dispose();
            _operationCts = null;
            CancelPreview();
            _filterCts?.Cancel();
            _filterCts?.Dispose();
            _filterCts = null;
            _hierarchyCts?.Cancel();
            _hierarchyCts?.Dispose();
            _hierarchyCts = null;
            _treeSearchCts?.Cancel();
            _treeSearchCts?.Dispose();
            _treeSearchCts = null;
            // Dispose() cannot await. Direct disposal must not close sources being used by a
            // worker; normal window closing awaits this same cleanup before closing the form.
            _ = ReleaseAfterDirectDisposeAsync();
        }

        base.Dispose(disposing);
    }

    private CancellationToken BeginOperation(bool indeterminate = true)
    {
        if (_closing) throw new OperationCanceledException("The window is closing.");
        // Operations are serialized by _busy. Should that ever change, the previous token must be
        // cancelled (not merely disposed) so a lingering worker stops instead of running on.
        var previous = _operationCts;
        _operationCts = new CancellationTokenSource();
        _operationFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (previous is not null)
        {
            try
            {
                previous.Cancel();
            }
            catch (AggregateException ex)
            {
                _hostDiagnostics.Error("Operation cancellation callback failed: " + ex.Message, exception: ex);
            }
            finally
            {
                previous.Dispose();
            }
        }

        SetBusy(true, indeterminate);
        return _operationCts.Token;
    }

    private void EndOperation()
    {
        var source = _operationCts;
        _operationCts = null;
        source?.Dispose();
        if (!IsDisposed) SetBusy(false);
        _operationFinished?.TrySetResult();
    }

    private void SetBusy(bool busy, bool indeterminate = true)
    {
        _busy = busy;
        _abortMenuItem.Enabled = busy;
        if (busy && indeterminate)
        {
            _progressBar.Style = ProgressBarStyle.Marquee;
            _progressBar.MarqueeAnimationSpeed = 30;
        }
        else
        {
            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.MarqueeAnimationSpeed = 0;
            if (!busy)
            {
                _progressBar.Value = 0;
            }
        }
    }

    private void BeginLoadProgress(int totalFiles)
    {
        _loadProgressMailbox?.Retire();
        _loadProgressMailbox = new(static (left, right) =>
        {
            var stage = ((int)left.Stage).CompareTo((int)right.Stage);
            if (stage != 0) return stage;
            if (left.Sequence > 0 && right.Sequence > 0) return left.Sequence.CompareTo(right.Sequence);
            return left.Completed.CompareTo(right.Completed);
        });
        _progressBar.Style = ProgressBarStyle.Continuous;
        _progressBar.MarqueeAnimationSpeed = 0;
        _progressBar.Minimum = 0;
        _progressBar.Maximum = LoadProgressMaximum;
        _progressBar.Value = 0;
        ReportLoadProgress(new(AssetLoadStage.Opening, 0, totalFiles));
        _loadProgressTimer.Start();
    }

    // Fixed display segments avoid mixing root-file, expanded-file and object counts or
    // overflowing a WinForms Int32 range. Each segment uses its phase's actual completed units.
    private const int LoadProgressSegment = 1000;
    private const int LoadProgressMaximum = 7 * LoadProgressSegment;

    private void DrainLoadProgress()
    {
        if (_loadProgressMailbox?.TryRead(out var value) == true) ReportLoadProgress(value);
    }

    private void ReportLoadProgress(AssetLoadProgress progress)
    {
        if (IsDisposed || _closing || !_busy) return;
        var total = Math.Max(1, progress.Total);
        var completed = Math.Clamp(progress.Completed, 0, total);
        var stage = progress.Stage switch
        {
            AssetLoadStage.Opening => 0,
            AssetLoadStage.BuildingCatalog => 1,
            AssetLoadStage.ResolvingDependencies => 2,
            AssetLoadStage.MappingContainers => 3,
            AssetLoadStage.EnrichingCatalog => 4,
            AssetLoadStage.ReadingAssetNames => 5,
            AssetLoadStage.PreparingAssetList => 6,
            _ => 0,
        };
        var value = stage * LoadProgressSegment + (int)((long)completed * LoadProgressSegment / total);
        // A completion report can arrive before control binding. Only EndLoadProgress can
        // mark the whole load complete; intermediate or out-of-order reports cannot reach 100%.
        _progressBar.Value = Math.Max(_progressBar.Value, Math.Min(value, LoadProgressMaximum - 1));
        var name = progress.Item is null ? string.Empty : $" {progress.Item}";
        var phase = progress.PhaseName is null ? string.Empty : $" ({progress.PhaseName})";
        _statusLabel.Text = progress.Stage switch
        {
            AssetLoadStage.Opening => $"Opening {completed}/{total}{name}",
            AssetLoadStage.BuildingCatalog => $"Building catalog {completed}/{total}{name}",
            AssetLoadStage.ResolvingDependencies => $"Resolving references {completed}/{total}{name}",
            AssetLoadStage.MappingContainers => $"Mapping containers {completed}/{total}{name}",
            AssetLoadStage.EnrichingCatalog => $"Enriching catalog{phase} {completed}/{total}{name}",
            AssetLoadStage.ReadingAssetNames => $"Reading asset names {completed}/{total}{name}",
            AssetLoadStage.PreparingAssetList => $"Preparing asset list {completed}/{total}{name}",
            _ => _statusLabel.Text,
        };
    }

    private void EndLoadProgress(bool completed)
    {
        _loadProgressTimer.Stop();
        _loadProgressMailbox?.Retire();
        _loadProgressMailbox = null;
        if (IsDisposed) return;
        _progressBar.Style = ProgressBarStyle.Continuous;
        _progressBar.MarqueeAnimationSpeed = 0;
        _progressBar.Value = completed ? _progressBar.Maximum : 0;
    }

    private void SaveSettings()
    {
        try
        {
            AppSettingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _statusLabel.Text = $"Could not save settings: {ex.Message}";
        }
    }

    private void ShowError(string title, string message) =>
        MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);

    private void UpdateTitle(AssetSession session, string displayName)
    {
        var first = session.Files.Count > 0 ? session.Files[0] : null;
        Text = first is null
            ? $"{_titleBase} - {displayName}"
            : $"{_titleBase} - {displayName} - {first.UnityVersion.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)} - {first.TargetPlatform}";
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _statusLabel.Text = "Canceling...";
        _operationCts?.Cancel();
        _ = CloseWhenIdleAsync();
    }

    private async Task CloseWhenIdleAsync()
    {
        // Return from the first canceled FormClosing event before issuing the final Close.
        await Task.Yield();
        try
        {
            CancelPreview();
            _filterTimer.Stop();
            _selectionTimer.Stop();
            _filterCts?.Cancel();
            _hierarchyCts?.Cancel();
            _treeSearchCts?.Cancel();
            var operation = _operationCts is null ? Task.CompletedTask : _operationFinished!.Task;
            await Task.WhenAll(_previewWork.DisposeAsync().AsTask(), _loadWork.DisposeAsync().AsTask());
            await operation;
            await Task.WhenAll(_presentations.ToArray());
            await StopViewReadsAsync();
            await DetachSessionAsync();
            await Task.WhenAll(_presentations.ToArray());
            _managedReleased = true;
            _filterTimer.Dispose();
            _selectionTimer.Dispose();
            _loadProgressTimer.Dispose();
            _loadProgressMailbox?.Retire();
            _loadProgressMailbox = null;
        }
        catch (Exception ex)
        {
            if (!IsDisposed) ShowError("Closing failed", ex.Message);
            _closing = false;
            return;
        }
        if (IsDisposed) return;
        _allowClose = true;
        Close();
    }

    private async Task StopPreviewWorkAsync()
    {
        CancelPreview();
        _filterCts?.Cancel();
        _hierarchyCts?.Cancel();
        _treeSearchCts?.Cancel();
        await _previewWork.DisposeAsync().ConfigureAwait(true);
        await Task.WhenAll(_presentations.ToArray());
        await StopViewReadsAsync();
    }

    private void RetirePreview()
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = null;
        ClearPreviewContent();
    }

    internal void RecordUnobservedTaskException(Exception exception)
        => _hostDiagnostics.Error("Unobserved task exception: " + exception.Message, exception: exception);

    private void TrackPresentation(Task task)
    {
        _presentations.Add(task);
        _ = ObservePresentationAsync(task);
    }

    /// <summary>Observes every tracked task so a background failure becomes a diagnostic, not a dropped exception.</summary>
    private async Task ObservePresentationAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _hostDiagnostics.Error("Background presentation failed: " + ex.Message, exception: ex);
        }
        finally
        {
            _presentations.Remove(task);
        }
    }

    private async Task ReleaseAfterDirectDisposeAsync()
    {
        await Task.WhenAll(_previewWork.DisposeAsync().AsTask(), _loadWork.DisposeAsync().AsTask()).ConfigureAwait(false);
        await Task.WhenAll(_imageViewer.WhenIdleAsync(), _textViewer.WhenIdleAsync(), _dumpViewer.WhenIdleAsync(),
            _videoViewer.WhenIdleAsync()).ConfigureAwait(false);
        await Task.WhenAll(_presentations.ToArray()).ConfigureAwait(false);
        await Task.Run(() =>
        {
            _currentPreview?.Dispose();
            _currentDump?.Dispose();
            _previewService?.Dispose();
            _session?.Dispose();
        }).ConfigureAwait(false);
    }

    private Task StopViewReadsAsync()
    {
        _imageViewer.SetSource(null);
        _textViewer.Clear();
        _fontView.Clear();
        ClearInteractiveViewers();
        _dumpViewer.Clear();
        ClearDumpContent();
        return Task.WhenAll(_imageViewer.WhenIdleAsync(), _textViewer.WhenIdleAsync(), _dumpViewer.WhenIdleAsync(),
            _videoViewer.WhenIdleAsync());
    }
}

