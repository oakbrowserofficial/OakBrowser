namespace OakBB;

/// <summary>
/// Asks for confirmation before a download starts — the first gate, before the
/// file even touches disk. After it finishes, DownloadScanner runs Microsoft
/// Defender over the file as the second gate.
/// </summary>
public sealed class DownloadDialog : Form
{
    public DownloadDialog(string fileName, string host, string path)
    {
        Text = "Oak Browser — Download";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Bg;
        ForeColor = Theme.TextBright;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(Ui.S(560), Ui.S(244));

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = Theme.Bg, ColumnCount = 2, RowCount = 5,
            Padding = new Padding(Ui.S(20), Ui.S(16), Ui.S(20), Ui.S(8))
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(70)));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 5; i++) table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var icon = new Label
        {
            Text = "⬇", Font = new Font("Segoe UI", Ui.Sf(28f)), ForeColor = Theme.Accent,
            AutoSize = true, BackColor = Theme.Bg, Margin = new Padding(0, Ui.S(2), 0, 0)
        };
        var title = new Label
        {
            Text = "Download this file?", Font = new Font("Segoe UI", Ui.Sf(14f), FontStyle.Bold),
            ForeColor = Theme.TextBright, AutoSize = true, BackColor = Theme.Bg, Margin = new Padding(0, Ui.S(6), 0, Ui.S(8))
        };
        var file = new Label
        {
            Text = string.IsNullOrWhiteSpace(fileName) ? "(unknown file)" : fileName,
            Font = new Font("Segoe UI", Ui.Sf(10.5f)), ForeColor = Theme.TextBright,
            AutoSize = true, BackColor = Theme.Bg, Margin = new Padding(0, 2, 0, 2)
        };
        var from = new Label
        {
            Text = $"from  {host}", ForeColor = Theme.TextDim, AutoSize = true,
            BackColor = Theme.Bg, Margin = new Padding(0, 2, 0, 2)
        };
        var to = new Label
        {
            Text = $"to  {path}", ForeColor = Theme.TextDim, AutoSize = false, AutoEllipsis = true,
            Height = Ui.S(22), Dock = DockStyle.Fill, BackColor = Theme.Bg, Margin = new Padding(0, 2, 0, 2)
        };
        var note = new Label
        {
            Text = "It will be scanned with Microsoft Defender as soon as it finishes.",
            ForeColor = Theme.TextDim, AutoSize = true, BackColor = Theme.Bg, Margin = new Padding(0, Ui.S(10), 0, 0)
        };

        table.Controls.Add(icon, 0, 0);
        table.SetRowSpan(icon, 4);
        table.Controls.Add(title, 1, 0);
        table.Controls.Add(file, 1, 1);
        table.Controls.Add(from, 1, 2);
        table.Controls.Add(to, 1, 3);
        table.Controls.Add(note, 1, 4);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
            BackColor = Theme.Bg, Padding = new Padding(Ui.S(12), Ui.S(6), Ui.S(12), Ui.S(12))
        };
        var ok = new Button
        {
            Text = "⬇  Download", DialogResult = DialogResult.OK, AutoSize = true,
            FlatStyle = FlatStyle.Flat, BackColor = Theme.TabIdle, ForeColor = Theme.Accent,
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            Padding = new Padding(Ui.S(10), Ui.S(4), Ui.S(10), Ui.S(4)), Margin = new Padding(6, 4, 6, 4)
        };
        ok.FlatAppearance.BorderSize = 0;
        var no = new Button
        {
            Text = "✕  Cancel", DialogResult = DialogResult.Cancel, AutoSize = true,
            FlatStyle = FlatStyle.Flat, BackColor = Theme.TabIdle, ForeColor = Theme.TextBright,
            Font = new Font("Segoe UI", 10f),
            Padding = new Padding(Ui.S(10), Ui.S(4), Ui.S(10), Ui.S(4)), Margin = new Padding(6, 4, 6, 4)
        };
        no.FlatAppearance.BorderSize = 0;
        buttons.Controls.AddRange(new Control[] { ok, no });

        AcceptButton = ok;
        CancelButton = no;

        Controls.Add(table);
        Controls.Add(buttons);
    }

    /// <summary>True = download proceeds, false = canceled before anything is written.</summary>
    public static bool Confirm(IWin32Window owner, string fileName, string host, string path)
    {
        using var dlg = new DownloadDialog(fileName, host, path);
        return dlg.ShowDialog(owner) == DialogResult.OK;
    }
}
