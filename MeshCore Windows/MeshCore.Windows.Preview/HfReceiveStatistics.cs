using MeshCore.Windows.Core;

namespace MeshCore.Windows.Preview;

internal sealed class HfReceiveStatistics : TableLayoutPanel
{
    private readonly Label _mode, _slots, _frames, _lastDecode, _snr, _offset;
    private long _slotCount, _frameCount;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal DateTimeOffset? LastDecode { get; private set; }

    internal HfReceiveStatistics()
    {
        Name = "hfLinkReceiveStatistics";
        Dock = DockStyle.Fill;
        Margin = new Padding(8, 0, 0, 0);
        ColumnCount = 2;
        RowCount = 7;
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < RowCount; row++)
            RowStyles.Add(new RowStyle(SizeType.Percent, 100f / RowCount));

        var title = new Label { Text = "Receive statistics", AutoSize = true, Anchor = AnchorStyles.Left };
        Controls.Add(title, 0, 0);
        SetColumnSpan(title, 2);
        _mode = AddMetric("JS8 mode", "Mode", 1);
        _slots = AddMetric("RX slots", "Slots", 2);
        _frames = AddMetric("Decoded frames", "Frames", 3);
        _lastDecode = AddMetric("Last decode (UTC)", "LastDecode", 4);
        _snr = AddMetric("Best SNR", "Snr", 5);
        _offset = AddMetric("Audio offset", "Offset", 6);
        Reset(null);
    }

    private Label AddMetric(string title, string name, int row)
    {
        Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        var value = new Label
        {
            Name = $"hfLinkRxStats{name}", AccessibleName = title, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
        };
        Controls.Add(value, 1, row);
        return value;
    }

    internal void Reset(int? speed, bool multi = false)
    {
        _mode.Text = speed is { } mode
            ? multi ? $"MULTI RX · {HfJs8SettingsDialog.SpeedName(mode)} TX"
                : $"{HfJs8SettingsDialog.SpeedName(mode)} · {new Js8ReceiveSlots(mode).PeriodSeconds} s" : "—";
        _slotCount = _frameCount = 0;
        LastDecode = null;
        _slots.Text = _frames.Text = "0";
        _lastDecode.Text = _snr.Text = _offset.Text = "—";
    }

    internal void Observe(DateTimeOffset slotEnd, IReadOnlyList<Js8PhyFrame> frames)
    {
        _slots.Text = (++_slotCount).ToString("N0");
        if (frames.Count == 0) return;
        _frameCount += frames.Count;
        _frames.Text = _frameCount.ToString("N0");
        if (LastDecode > slotEnd) return;
        LastDecode = slotEnd.ToUniversalTime();
        _lastDecode.Text = slotEnd.ToUniversalTime().ToString("HH:mm:ss");
        var best = frames.MaxBy(frame => frame.Snr)!;
        _snr.Text = $"{best.Snr:+0;-0;0} dB";
        _offset.Text = $"{best.OffsetHz:0} Hz";
    }
}
