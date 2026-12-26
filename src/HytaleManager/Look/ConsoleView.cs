using System.Runtime.InteropServices;
using System.Text;

namespace HytaleManager;

/// <summary>The text of a console. It follows new lines, unless the user scrolled up to read something.</summary>
internal sealed class ConsoleView : RichTextBox
{
    private const int MostCharacters = 2_000_000;

    public ConsoleView()
    {
        (ReadOnly, DetectUrls, BorderStyle, ScrollBars, Font, BackColor, ForeColor, HideSelection, WordWrap) =
            (true, false, BorderStyle.None, RichTextBoxScrollBars.Vertical, Theme.Mono, Theme.CardDark, Theme.Second, true, true);
        AccessibleName = T("Console");
    }

    public static Color ColourOf(LineLevel level) => level switch
    {
        LineLevel.Command => Theme.GoldLight,
        LineLevel.Manager => Color.FromArgb(0xB9, 0x9A, 0xFF),
        LineLevel.Warning => Theme.Amber,
        LineLevel.Error => Theme.Red,
        _ => Theme.Second,
    };

    public void AddLines(IEnumerable<ConsoleLine> lines, bool follow = false)
    {
        follow |= IsAtEnd;
        var place = Point.Empty;
        _ = SendMessage(Handle, SetRedraw, 0, 0);
        _ = SendMessage(Handle, GetScrollPos, 0, ref place);
        var (start, length) = (SelectionStart, SelectionLength);
        // Lines of one colour go in together: one at a time is slow.
        var text = new StringBuilder();
        LineLevel? level = null;
        foreach (var line in lines)
        {
            if (level != line.Level && text.Length > 0) Write();
            level = line.Level;
            text.Append(line.Text).Append('\n');
        }
        if (text.Length > 0) Write();
        if (TextLength > MostCharacters)
        {
            Select(0, GetFirstCharIndexFromLine(GetLineFromCharIndex(TextLength / 2)));
            ReadOnly = false; // or nothing can be taken out
            SelectedText = "";
            ReadOnly = true;
            follow = true;
        }
        if (follow)
        {
            Select(TextLength, 0);
            ScrollToEnd();
        }
        else
        {
            Select(start, length);
            _ = SendMessage(Handle, SetScrollPos, 0, ref place);
        }
        _ = SendMessage(Handle, SetRedraw, 1, 0);
        Invalidate();

        void Write()
        {
            Select(TextLength, 0);
            SelectionColor = ColourOf(level!.Value);
            SelectedText = text.ToString();
            text.Clear();
        }
    }

    private void ScrollToEnd() => _ = SendMessage(Handle, VerticalScroll, ToBottom, 0);

    /// <summary>Another width breaks the lines differently: at the end it stays at the end.</summary>
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == PositionChanging) _wasAtEnd = IsHandleCreated && IsAtEnd;
        base.WndProc(ref m);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (_wasAtEnd && IsHandleCreated) ScrollToEnd();
    }

    private bool _wasAtEnd = true;

    private bool IsAtEnd => TextLength == 0 || GetPositionFromCharIndex(TextLength).Y <= ClientSize.Height + Font.Height;

    private const int PositionChanging = 0x0046, VerticalScroll = 0x0115, ToBottom = 7, SetRedraw = 0x000B, GetScrollPos = 0x04DD, SetScrollPos = 0x04DE;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint first, nint second);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, int message, nint first, ref Point second);
}
