using System.ComponentModel;

namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// Shared floating progress panel for long background work. Each tab owns an independent
/// instance, so Asset List filtering and Scene Hierarchy building never share state.
/// </summary>
internal sealed class ProgressOverlay : Panel
{
    public const int ProgressMaximum = 1000;
    private const int OverlayMargin = 12;
    private readonly Label _label;
    private readonly ProgressBar _progress;
    private readonly Button _cancel;

    public ProgressOverlay()
    {
        Size = new Size(440, 58);
        BackColor = SystemColors.Control;
        BorderStyle = BorderStyle.FixedSingle;
        Visible = false;

        _label = new Label
        {
            Location = new Point(9, 5),
            Size = new Size(420, 18),
            AutoEllipsis = true,
            Text = AppI18n.T("app.status.working"),
        };
        _progress = new ProgressBar
        {
            Location = new Point(9, 27),
            Size = new Size(348, 20),
            Minimum = 0,
            Maximum = ProgressMaximum,
            Style = ProgressBarStyle.Continuous,
        };
        _cancel = new Button
        {
            Location = new Point(366, 26),
            Size = new Size(66, 23),
            Text = AppI18n.T("common.cancel"),
            TabStop = false,
        };
        _cancel.Click += (_, _) => CancelRequested?.Invoke(this, EventArgs.Empty);
        Controls.AddRange([_label, _progress, _cancel]);
    }

    public event EventHandler? CancelRequested;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string LabelText
    {
        get => _label.Text;
        set => _label.Text = value;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int ProgressValue
    {
        get => _progress.Value;
        set => _progress.Value = Math.Clamp(value, 0, ProgressMaximum);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool CancelEnabled
    {
        get => _cancel.Enabled;
        set => _cancel.Enabled = value;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string CancelText
    {
        get => _cancel.Text;
        set => _cancel.Text = value;
    }

    /// <summary>Pins the panel to the lower-right corner of the owning page.</summary>
    public void PositionWithin(Control host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var x = Math.Max(OverlayMargin, host.ClientSize.Width - Width - OverlayMargin);
        var y = Math.Max(OverlayMargin, host.ClientSize.Height - Height - OverlayMargin);
        Location = new Point(x, y);
    }

    public void ShowWithin(Control host)
    {
        PositionWithin(host);
        Visible = true;
        BringToFront();
    }

    public void HideOverlay() => Visible = false;
}
