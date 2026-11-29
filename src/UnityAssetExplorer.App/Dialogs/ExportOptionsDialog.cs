using System.Globalization;
using UnityAssetExplorer.App.Settings;
using UnityAssetExplorer.App.Ui;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.App.Dialogs;

/// <summary>
/// Only existing Core options are exposed. Labels stay short; the full explanation lives in a
/// tooltip with explicit semantic line breaks so the page remains compact. Routing values are
/// policies, never data quotas.
/// </summary>
internal sealed class ExportOptionsDialog : Form
{
    private static readonly ExportLayout[] LayoutValues =
        [ExportLayout.ByTypeName, ExportLayout.ByContainerPath, ExportLayout.BySourceFileName, ExportLayout.Flat];

    private readonly ComboBox _layout = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly CheckBox _restore = new() { Text = "Restore TextAsset suffix", AutoSize = true };
    private readonly CheckBox _autoMemory = new() { Text = "Auto reclaim", AutoSize = true };
    private readonly CheckBox _aggressiveMemory = new() { Text = "Trim working set", AutoSize = true };
    private readonly CheckBox _bind = new() { Text = "Bind AnimationClip", AutoSize = true };
    private readonly ComboBox _modelTextures = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox _animatorFormat = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly CheckBox _audioWav = new() { Text = "Convert to WAV", AutoSize = true };
    private readonly ComboBox _bcDecoder = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly CheckBox _hdr = new() { Text = "Preserve HDR", AutoSize = true };
    private readonly TextBox _parallel = Field();
    private readonly TextBox _assemblies = Field();
    private readonly TextBox _root = Field();
    private readonly TextBox _blockSize = Field();
    private readonly TextBox _readStreams = Field();
    private readonly TextBox _writeLanes = Field();
    private readonly ToolTip _tips = new()
    {
        AutoPopDelay = 20000,
        InitialDelay = 350,
        ReshowDelay = 100,
        ShowAlways = true,
    };
    private readonly AppSettings _settings;

    public ExportOptionsDialog(AppSettings settings)
    {
        _settings = settings;
        Icon = AppIcon.Value;
        Text = "Loading and Export options";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(780, 610);
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1, RowCount = 2 };
        panel.RowStyles.Add(new(SizeType.Percent, 100)); panel.RowStyles.Add(new(SizeType.AutoSize));
        _layout.Items.AddRange(["By type name", "By container path", "By source file name", "Flat (no grouping)"]);
        _modelTextures.Items.AddRange(["External files (default)", "Embedded in GLB"]);
        _animatorFormat.Items.AddRange(["glTF/GLB (default)", "FBX binary"]);
        _bcDecoder.Items.AddRange(["Built-in (default)", "AssetRipper"]);

        var general = Group("General");
        AddRow(general, "Grouping", _layout,
            "Export folder grouping.\n\n" +
            "- 'By type name' groups assets by their Unity type\n" +
            "- 'By container path' preserves the bundle/container layout\n" +
            "- 'By source file name' groups each asset under the root input file name\n" +
            "- 'Flat (no grouping)' writes files directly under the export root");
        AddRow(general, "Parallelism", _parallel,
            "Load and export worker count.\n\n" +
            "Positive integer sets the worker count\n" +
            "Value -1 uses TPL's automatic CPU-count choice\n" +
            "Controls concurrency, never a data or asset limit");
        AddRow(general, "Managed dir", PathField(_assemblies, "Select the Managed folder"),
            "Managed assemblies used for MonoBehaviour layouts and MonoScript source.\n\n" +
            "Assemblies are opened as read-only metadata/IL\n" +
            "No game code is executed");
        AddRow(general, string.Empty, _restore,
            "Restore original TextAsset extensions.\n\n" +
            "Uses the asset name when the extension is known\n" +
            "Raw export always keeps the original bytes");

        var memory = Group("Memory");
        AddCheckPair(memory, _autoMemory, _aggressiveMemory,
            "Run managed GC after large operations.\n\n" +
            "Off by default to avoid visible pauses\n" +
            "Reclaim only; it is not a cache limit",
            "Aggressive reclaim behavior.\n\n" +
            "Also trims the Windows working set\n" +
            "Applies to automatic and manual 'Reclaim memory'\n" +
            "Failure is non-fatal");

        var models = Group("Models");
        AddPairRow(models, "Animator format", _animatorFormat, "GLB textures", _modelTextures,
            "Animator export format.\n\n" +
            "- glTF/GLB is the default\n" +
            "- FBX binary is optional and uses the bundled native exporter\n" +
            "Both use the same Unity bind-pose conversion",
            "Texture storage for GLB models.\n\n" +
            "- External: shared PNG files beside the GLB (default)\n" +
            "- Embedded: texture data inside the GLB\n" +
            "Changes packaging only, not decoding quality");
        AddCheckPair(models, _bind, null,
            "Bind AnimationClips when exporting Animators.\n\n" +
            "Off by default\n" +
            "Binding is a convenience layer, not part of the Unity Animator asset",
            null);

        var audio = Group("AudioClip");
        AddCheckPair(audio, _audioWav, null,
            "AudioClip export format.\n\n" +
            "Off: keep the original encoded payload; the file extension follows the real container " +
            "(FSB4/FSB5, ISOBMFF/MP4, WAV, Ogg, MP3)\n" +
            "On: convert FSB4/FSB5 to WAV with managed NAudio codecs\n" +
            "No audio device is opened",
            null);

        var textures = Group("Textures");
        AddPairRow(textures, "BCn backend", _bcDecoder, string.Empty, _hdr,
            "Decoder for BC1/BC3/BC4/BC5/BC7.\n\n" +
            "- Built-in: the validated BCnEncoder.Net default\n" +
            "- AssetRipper: alternative managed implementation for comparison\n" +
            "BC6H always keeps the built-in tonemapped path\n" +
            "Applies to the next load",
            "HDR output policy for standalone Texture2D.\n\n" +
            "On (default): RGBAHalf and ASTC HDR export as Radiance .hdr\n" +
            "Off: export as 8-bit PNG\n" +
            "Radiance stores RGB only; alpha is not preserved\n" +
            "Model/Spine/Live2D texture payloads stay PNG\n" +
            "Raw export is unaffected\n" +
            "Applies to the next load");

        var cacheGeneral = Group("General");
        AddRow(cacheGeneral, "Directory", PathField(_root, "Select the temporary cache directory"),
            "Temporary decoded-data cache directory.\n\n" +
            "Cache content is runtime-only\n" +
            "Never reused across sessions");

        var vfs = Group("VFS");
        AddRow(vfs, "Block rollover", _blockSize,
            "VFS write block rollover size.\n\n" +
            "Larger temporary files are split into sequential blocks\n" +
            "An I/O policy, not a data limit");
        AddRow(vfs, "Read streams", _readStreams,
            "VFS read stream count.\n\n" +
            "0 reuses the block handle\n" +
            "Positive values increase parallel reads\n" +
            "Controls concurrency, not resource size");
        AddRow(vfs, "Write lanes", _writeLanes,
            "VFS write lane count.\n\n" +
            "Positive concurrency count\n" +
            "Does not limit how much data can be written");

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(Page("General", Stack(general, memory)));
        tabs.TabPages.Add(Page("Export", Stack(models, audio, textures)));
        tabs.TabPages.Add(Page("Cache", Stack(cacheGeneral, vfs)));
        panel.Controls.Add(tabs, 0, 0);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = "OK", AutoSize = true }; ok.Click += (_, _) => Apply();
        var defaults = new Button { Text = "Reset defaults", AutoSize = true }; defaults.Click += (_, _) => LoadValues(new());
        buttons.Controls.AddRange([cancel, ok, defaults]); panel.Controls.Add(buttons, 0, 1);
        AcceptButton = ok; CancelButton = cancel;
        Controls.Add(panel); LoadValues(settings);
    }

    private static TextBox Field() => new() { Dock = DockStyle.Fill, Font = UiFonts.Mono };
    private static TabPage Page(string title, Control content)
    {
        var page = new TabPage(title) { Padding = new Padding(8), AutoScroll = true };
        content.Dock = DockStyle.Top;
        content.AutoSize = true;
        page.Controls.Add(content);
        return page;
    }
    private static TableLayoutPanel Stack(params Control[] groups)
    {
        var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
        stack.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (var i = 0; i < groups.Length; i++)
        {
            var row = stack.RowCount++;
            stack.RowStyles.Add(new(SizeType.AutoSize));
            groups[i].Margin = new Padding(0, 0, 0, i == groups.Length - 1 ? 0 : 6);
            stack.Controls.Add(groups[i], 0, row);
        }
        return stack;
    }
    private static GroupBox Group(string title)
    {
        var group = new GroupBox { Text = title, Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8) };
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0) };
        table.ColumnStyles.Add(new(SizeType.AutoSize)); table.ColumnStyles.Add(new(SizeType.Percent, 100));
        group.Controls.Add(table); return group;
    }
    private void AddRow(GroupBox group, string label, Control control, string tip)
    {
        var table = (TableLayoutPanel)group.Controls[0];
        var row = table.RowCount++;
        table.RowStyles.Add(new(SizeType.AutoSize));
        var caption = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 8, 3) };
        control.Margin = new Padding(0, 1, 0, 1);
        table.Controls.Add(caption, 0, row);
        table.Controls.Add(control, 1, row);
        _tips.SetToolTip(caption, tip);
        _tips.SetToolTip(control, tip);
    }
    private void AddCheckPair(GroupBox group, CheckBox first, CheckBox? second, string firstTip, string? secondTip)
    {
        var table = (TableLayoutPanel)group.Controls[0];
        var row = table.RowCount++;
        table.RowStyles.Add(new(SizeType.AutoSize));
        var pair = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0),
        };
        first.Margin = new Padding(0, 1, 28, 1);
        pair.Controls.Add(first);
        _tips.SetToolTip(first, firstTip);
        if (second is not null)
        {
            second.Margin = new Padding(0, 1, 0, 1);
            pair.Controls.Add(second);
            if (secondTip is not null) _tips.SetToolTip(second, secondTip);
        }

        table.Controls.Add(pair, 0, row);
        table.SetColumnSpan(pair, 2);
    }
    private void AddPairRow(GroupBox group, string label1, Control control1,
        string label2, Control control2, string firstTip, string secondTip)
    {
        var table = (TableLayoutPanel)group.Controls[0];
        var row = table.RowCount++;
        table.RowStyles.Add(new(SizeType.AutoSize));
        var pair = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0),
        };
        pair.ColumnStyles.Add(new(SizeType.AutoSize));
        pair.ColumnStyles.Add(new(SizeType.Percent, 50));
        pair.ColumnStyles.Add(new(SizeType.AutoSize));
        pair.ColumnStyles.Add(new(SizeType.Percent, 50));
        pair.RowStyles.Add(new(SizeType.AutoSize));
        var caption1 = new Label { Text = label1, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 8, 3) };
        var caption2 = new Label { Text = label2, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(12, 3, 8, 3) };
        control1.Margin = new Padding(0, 1, 0, 1);
        control2.Margin = new Padding(0, 1, 0, 1);
        pair.Controls.Add(caption1, 0, 0);
        pair.Controls.Add(control1, 1, 0);
        pair.Controls.Add(caption2, 2, 0);
        pair.Controls.Add(control2, 3, 0);
        table.Controls.Add(pair, 0, row);
        table.SetColumnSpan(pair, 2);
        _tips.SetToolTip(caption1, firstTip);
        _tips.SetToolTip(control1, firstTip);
        if (label2.Length > 0) _tips.SetToolTip(caption2, secondTip);
        _tips.SetToolTip(control2, secondTip);
    }
    private TableLayoutPanel PathField(TextBox text, string title)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
        };
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        text.Dock = DockStyle.Fill;
        text.Margin = new Padding(0, 0, 6, 0);
        var browse = new Button { Text = "Browse...", Dock = DockStyle.Fill, AutoSize = false, Width = 78, Margin = new Padding(0) };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                SelectedPath = text.Text,
                ShowNewFolderButton = true,
            };
            if (dialog.ShowDialog(this) == DialogResult.OK) text.Text = dialog.SelectedPath;
        };
        panel.Controls.Add(text, 0, 0);
        panel.Controls.Add(browse, 1, 0);
        return panel;
    }

    private void LoadValues(AppSettings settings)
    {
        _layout.SelectedIndex = Array.IndexOf(LayoutValues, settings.Layout);
        if (_layout.SelectedIndex < 0) _layout.SelectedIndex = 0;
        _restore.Checked = settings.RestoreTextAssetExtension;
        _autoMemory.Checked = settings.AutoMemoryReclaim;
        _aggressiveMemory.Checked = settings.AggressiveMemoryReclaim;
        _parallel.Text = settings.MaxDegreeOfParallelism.ToString(CultureInfo.InvariantCulture);
        _assemblies.Text = settings.AssemblyDirectory ?? string.Empty;
        _bind.Checked = settings.BindAnimatorAnimationClips;
        _modelTextures.SelectedIndex = settings.ModelTextureStorage == ModelTextureStorage.Embedded ? 1 : 0;
        _animatorFormat.SelectedIndex = settings.AnimatorExportFormat == AnimatorExportFormat.FbxBinary ? 1 : 0;
        _audioWav.Checked = settings.AudioClipExportFormat == AudioClipExportFormat.Wav;
        _bcDecoder.SelectedIndex = settings.BcDecoder == BcDecoderBackend.AssetRipper ? 1 : 0;
        _hdr.Checked = settings.PreserveHdrTextures;
        _root.Text = settings.Cache.Root;
        _blockSize.Text = settings.Cache.DiskBlockRolloverSize.ToString(CultureInfo.InvariantCulture);
        _readStreams.Text = settings.Cache.ReadStreamCount.ToString(CultureInfo.InvariantCulture);
        _writeLanes.Text = settings.Cache.WriteLaneCount.ToString(CultureInfo.InvariantCulture);
    }
    private static long RoutingValue(TextBox text)
    {
        if (!long.TryParse(text.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < 0)
            throw new ArgumentException("Byte counts must be nonnegative 64-bit values.");
        return value;
    }
    private void Apply()
    {
        try
        {
            if (!int.TryParse(_parallel.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parallelism) ||
                (parallelism <= 0 && parallelism != -1))
                throw new ArgumentException("Parallelism must be a positive integer, or TPL's -1.");
            if (string.IsNullOrWhiteSpace(_root.Text)) throw new ArgumentException("Cache directory cannot be empty.");
            if (!int.TryParse(_readStreams.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var readStreams) ||
                readStreams < 0)
                throw new ArgumentException("VFS read stream count must be a nonnegative integer (0 uses the block handle).");
            if (!int.TryParse(_writeLanes.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var writeLanes) || writeLanes <= 0)
                throw new ArgumentException("VFS write lane count must be a positive integer. It controls concurrency, not data size.");
            var cache = new CacheOptions
            {
                Root = Path.GetFullPath(_root.Text.Trim()),
                DiskBlockRolloverSize = RoutingValue(_blockSize),
                ReadStreamCount = readStreams,
                WriteLaneCount = writeLanes,
            };
            if (cache.DiskBlockRolloverSize == 0) throw new ArgumentException("VFS rollover point must be positive. It is not a maximum entry size.");
            if (_layout.SelectedIndex < 0) throw new ArgumentException("Select an export grouping mode.");
            _settings.Layout = LayoutValues[_layout.SelectedIndex];
            _settings.RestoreTextAssetExtension = _restore.Checked; _settings.MaxDegreeOfParallelism = parallelism;
            _settings.AutoMemoryReclaim = _autoMemory.Checked;
            _settings.AggressiveMemoryReclaim = _aggressiveMemory.Checked;
            _settings.AssemblyDirectory = string.IsNullOrWhiteSpace(_assemblies.Text) ? null : _assemblies.Text.Trim();
            _settings.BindAnimatorAnimationClips = _bind.Checked; _settings.Cache = cache;
            _settings.ModelTextureStorage = _modelTextures.SelectedIndex == 1
                ? ModelTextureStorage.Embedded : ModelTextureStorage.External;
            _settings.AnimatorExportFormat = _animatorFormat.SelectedIndex == 1
                ? AnimatorExportFormat.FbxBinary : AnimatorExportFormat.Gltf;
            _settings.AudioClipExportFormat = _audioWav.Checked
                ? AudioClipExportFormat.Wav : AudioClipExportFormat.OriginalPayload;
            _settings.BcDecoder = _bcDecoder.SelectedIndex == 1
                ? BcDecoderBackend.AssetRipper : BcDecoderBackend.BuiltIn;
            _settings.PreserveHdrTextures = _hdr.Checked;
            DialogResult = DialogResult.OK; Close();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }
}
