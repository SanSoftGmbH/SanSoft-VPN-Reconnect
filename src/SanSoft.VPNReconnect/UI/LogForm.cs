using System.Text;

namespace SanSoft.VPNReconnect.UI;

/// <summary>Zeigt das Protokoll aus dem Arbeitsspeicher an und aktualisiert sich laufend.</summary>
internal sealed class LogForm : Form
{
    private readonly LogBuffer _log;
    private readonly ListView _list;
    private long _lastId;

    public LogForm(LogBuffer log, Icon icon)
    {
        _log = log;
        Text = $"{AppInfo.Name} – Protokoll";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(LogicalToDeviceUnits(820), LogicalToDeviceUnits(440));
        MinimumSize = new Size(LogicalToDeviceUnits(480), LogicalToDeviceUnits(240));
        Font = SystemFonts.MessageBoxFont ?? Font;

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            HideSelection = false,
        };
        _list.Columns.Add("Zeit", LogicalToDeviceUnits(120));
        _list.Columns.Add("Stufe", LogicalToDeviceUnits(70));
        _list.Columns.Add("Meldung", LogicalToDeviceUnits(560));

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(6),
        };
        var close = new Button { Text = "Schließen", AutoSize = true };
        close.Click += (_, _) => Close();
        var clear = new Button { Text = "Leeren", AutoSize = true };
        clear.Click += (_, _) => _log.Clear();
        var copy = new Button { Text = "In Zwischenablage kopieren", AutoSize = true };
        copy.Click += (_, _) => CopyToClipboard();
        buttons.Controls.AddRange(new Control[] { close, clear, copy });

        var hint = new Label
        {
            Text = $"Nur im Arbeitsspeicher, die letzten {LogBuffer.MaxEntries} Einträge. Geht beim Beenden verloren.",
            Dock = DockStyle.Bottom,
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Padding = new Padding(8, 4, 8, 0),
        };

        Controls.Add(_list);
        Controls.Add(hint);
        Controls.Add(buttons);
        CancelButton = close;

        Resize += (_, _) => FitLastColumn();
        _log.EntryAdded += OnEntryAdded;
        _log.Cleared += OnCleared;
        FormClosed += (_, _) =>
        {
            _log.EntryAdded -= OnEntryAdded;
            _log.Cleared -= OnCleared;
        };

        _list.BeginUpdate();
        foreach (var entry in _log.Snapshot()) AddItem(entry);
        _list.EndUpdate();
        ScrollToEnd();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        FitLastColumn();
        ScrollToEnd();
    }

    private void OnEntryAdded(LogEntry entry)
    {
        AddItem(entry);
        while (_list.Items.Count > LogBuffer.MaxEntries) _list.Items.RemoveAt(0);
        ScrollToEnd();
    }

    private void OnCleared()
    {
        _list.Items.Clear();
    }

    private void AddItem(LogEntry entry)
    {
        if (entry.Id <= _lastId) return;
        _lastId = entry.Id;
        var item = new ListViewItem(new[] { entry.Time.ToString("dd.MM. HH:mm:ss"), LevelText(entry.Level), entry.Message })
        {
            ForeColor = entry.Level switch
            {
                LogLevel.Error => Color.FromArgb(190, 30, 30),
                LogLevel.Warning => Color.FromArgb(170, 100, 0),
                _ => SystemColors.WindowText,
            },
        };
        _list.Items.Add(item);
    }

    private void ScrollToEnd()
    {
        if (_list.Items.Count > 0) _list.EnsureVisible(_list.Items.Count - 1);
    }

    private void FitLastColumn()
    {
        if (_list.Columns.Count == 3)
        {
            int rest = _list.ClientSize.Width - _list.Columns[0].Width - _list.Columns[1].Width;
            _list.Columns[2].Width = Math.Max(LogicalToDeviceUnits(200), rest);
        }
    }

    private void CopyToClipboard()
    {
        var sb = new StringBuilder();
        foreach (var e in _log.Snapshot())
            sb.AppendLine($"{e.Time:yyyy-MM-dd HH:mm:ss}\t{LevelText(e.Level)}\t{e.Message}");
        if (sb.Length > 0) Clipboard.SetText(sb.ToString());
    }

    private static string LevelText(LogLevel level) => level switch
    {
        LogLevel.Warning => "Warnung",
        LogLevel.Error => "Fehler",
        _ => "Info",
    };
}
