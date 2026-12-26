namespace HytaleManager;

/// <summary>Shown by the new version while it takes the place of the old one, if that takes more than a moment: without it nothing at all is on the screen then.</summary>
internal sealed class UpdateWindow : Form
{
    private static readonly TimeSpan Moment = TimeSpan.FromSeconds(1.5);
    private bool _done;

    private UpdateWindow()
    {
        (Text, Font, BackColor, ForeColor) = (T("Updating Hytale Manager"), Theme.Body, Theme.Base, Theme.Text);
        (AutoScaleMode, FormBorderStyle, StartPosition, ControlBox) = (AutoScaleMode.None, FormBorderStyle.FixedDialog, FormStartPosition.CenterScreen, false);
        ClientSize = new Size(Theme.U(440), Theme.U(130));
        var stack = new Stack
        {
            Dock = DockStyle.Fill, Gap = 14, BackColor = Theme.Base, Padding = new Padding(Theme.U(24)),
            Controls = { new Note(T("Updating Hytale Manager"), Theme.Heading, Theme.Text), new Note(T("The previous version is closing. The new one opens by itself in a moment.")) },
        };
        Controls.Add(stack);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.Dress(this); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_done && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; // it closes when the work is done
        base.OnFormClosing(e);
    }

    /// <summary>Does the work on another thread and returns when it is done. If it takes long, the window is on the screen until the work calls the action it is given.</summary>
    public static void While(Action<Action> work)
    {
        using var opens = new ManualResetEventSlim();
        var doing = Task.Run(() =>
        {
            try { work(opens.Set); }
            finally { opens.Set(); }
        });
        if (!opens.Wait(Moment))
        {
            using var window = new UpdateWindow();
            using var timer = new System.Windows.Forms.Timer { Interval = 100 };
            timer.Tick += (_, _) =>
            {
                if (!opens.IsSet) return;
                timer.Stop();
                window._done = true;
                window.Close();
            };
            timer.Start();
            Application.Run(window);
        }
        doing.GetAwaiter().GetResult();
    }
}
