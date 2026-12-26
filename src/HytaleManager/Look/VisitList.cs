namespace HytaleManager;

/// <summary>A table of texts, in the colours of the app.</summary>
internal sealed class VisitList : ListView
{
    public VisitList(params string[] columns)
    {
        (View, OwnerDraw, FullRowSelect, BorderStyle, BackColor, ForeColor, Font, HeaderStyle, DoubleBuffered) =
            (View.Details, true, true, BorderStyle.None, Theme.CardDark, Theme.Text, Theme.Body, ColumnHeaderStyle.Nonclickable, true);
        foreach (var column in columns) Columns.Add(column);
        SmallImageList = new ImageList { ImageSize = new Size(1, Theme.U(30)) }; // gives the rows their height
        Disposed += (_, _) => SmallImageList?.Dispose();
    }

    /// <summary>How high it is on a page that scrolls.</summary>
    public int Tall { get; init; }

    public override Size GetPreferredSize(Size proposed) => Tall > 0 ? new Size(proposed.Width, Theme.U(Tall)) : base.GetPreferredSize(proposed);

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        using var back = new SolidBrush(Theme.CardDark);
        e.Graphics.FillRectangle(back, new Rectangle(e.Bounds.X, e.Bounds.Y, Math.Max(e.Bounds.Width, ClientSize.Width), e.Bounds.Height));
        Theme.Write(e.Graphics, e.Header!.Text, Theme.Bold, Inside(e.Bounds), Theme.Muted);
    }

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        using var back = new SolidBrush(e.Item!.Selected ? Theme.Card : Theme.CardDark);
        e.Graphics.FillRectangle(back, e.Bounds);
        Theme.Write(e.Graphics, e.SubItem!.Text, Font, Inside(e.Bounds), e.SubItem.ForeColor);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg is not (0x000F or 0x0318) || View != View.Details) return; // painted, on the screen or into a picture: Windows draws lines between the columns under the last row
        var top = Items.Count > 0 ? Items[^1].Bounds.Bottom : Theme.U(30);
        if (top >= ClientSize.Height) return;
        using var g = m.Msg == 0x0318 ? Graphics.FromHdc(m.WParam) : Graphics.FromHwnd(Handle);
        using var back = new SolidBrush(BackColor);
        g.FillRectangle(back, 0, Math.Max(0, top), ClientSize.Width, ClientSize.Height - top);
    }

    private static Rectangle Inside(Rectangle r) => new(r.X + Theme.U(8), r.Y, Math.Max(0, r.Width - Theme.U(12)), r.Height);

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Fit(); }

    /// <summary>All columns share the width.</summary>
    public void Fit()
    {
        if (Columns.Count == 0) return;
        var width = (ClientSize.Width - Theme.U(2)) / Columns.Count;
        foreach (ColumnHeader column in Columns) if (column.Width != width) column.Width = width;
    }
}
