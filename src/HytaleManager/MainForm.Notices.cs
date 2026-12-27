namespace HytaleManager;

// What needs attention, above every page: a sign-in with its code, a server that isn't authorized, an install that is running.
internal sealed partial class MainForm
{
    private LoginPrompt? _installPrompt, _shownPrompt;
    private ServerInstance? _unauthorized;
    private LoginPrompt? _accountPrompt;
    private CancellationTokenSource? _signIn; // while the user signs in

    private readonly Note _codeAbout = new(), _code = new("", Theme.Code, Theme.GoldLight), _loginText = new(), _elsewhere = new(), _installText = new(), _javaText = new();
    private readonly PushButton _openSignIn = new(T("Open Sign-in Page"), Glyphs.Open, ButtonLook.Gold), _copyCode = new(T("Copy Code"), Glyphs.Copy), _copyLink = new(T("Copy Link"), Glyphs.Copy),
        _authorize = new(T("Authorize"), Glyphs.Key, ButtonLook.Gold), _cancelInstall = new(T("Cancel")), _cancelSignIn = new(T("Cancel")), _installJava = new(T($"Install Java {JavaFinder.Needed}"), Glyphs.Download, ButtonLook.Gold), _cancelJava = new(T("Cancel")), _getJava = new(T("Download Page"), Glyphs.Open), _haveJava = new(T("Choose..."));
    private readonly ProgressLine _progress = new();
    private Box _codeBox = null!, _loginBox = null!, _installBox = null!, _javaBox = null!;

    private void BuildNotices()
    {
        _notices.Padding = new Padding(Theme.U(28), Theme.U(16), Theme.U(28), 0);
        _codeBox = new Box(T("Sign in to Hytale"), Glyphs.Key, new Stack
        {
            Gap = 10,
            Controls =
            {
                _codeAbout,
                new Row(_code, _openSignIn, _copyLink, _copyCode, _cancelSignIn) { Gap = 16 },
                new Note(T("Check that the sign-in page shows exactly this code, and approve only if it does. If the code is different, close the page: that request isn't from this app.")),
                _elsewhere,
            },
        }) { EdgeColour = Theme.Gold };
        _loginBox = new Box("", "", new Row(_loginText, _authorize) { Fill = _loginText }) { EdgeColour = Theme.Gold };
        var bar = new Stack { Gap = 8, BackColor = Theme.Card, Controls = { _installText, _progress } };
        _installBox = new Box("", "", new Row(bar, _cancelInstall) { Fill = bar });
        _javaBox = new Box("", "", new Row(_javaText, _installJava, _getJava, _haveJava, _cancelJava) { Fill = _javaText }) { EdgeColour = Theme.Amber };
        _javaText.Set(NoJava);
        _installJava.Click += async (_, _) => await OfferJavaAsync();
        _cancelJava.Click += (_, _) => _javaWork?.Cancel();
        _notices.Controls.AddRange([_codeBox, _installBox, _javaBox, _loginBox]);
        foreach (Control box in _notices.Controls) Stack.Show(box, false, layOut: false);

        _openSignIn.Click += (_, _) => { if (_shownPrompt != null) OpenPage(_shownPrompt.Url); };
        _copyLink.Click += (_, _) => { if (_shownPrompt != null) Copy(_shownPrompt.Url); };
        _copyCode.Click += (_, _) => { if (_shownPrompt != null) Copy(_shownPrompt.Code); };
        _authorize.Click += async (_, _) => { if (_unauthorized is { } server) await AuthorizeAsync(server); };
        _cancelSignIn.Click += (_, _) => { if (_installPrompt != null) _install?.Cancel(); else _signIn?.Cancel(); };
        _account.Changed += () => OnUi(RefreshAll);
        _cancelInstall.Click += (_, _) => _install?.Cancel();
        _getJava.Click += (_, _) => OpenPage(JavaFinder.DownloadPage);
        _haveJava.Click += async (_, _) => await ChooseJavaAsync();
        _downloader.LoginPrompted += p => OnUi(() => { if (_installAlone) { _installNeedsLogin = true; _install?.Cancel(); return; } _installPrompt = _install == null ? null : p; RefreshAll(); });
        _downloader.LoginDone += () => OnUi(() => { if (_installPrompt == null) return; _installPrompt = null; RefreshAll(); });
    }

    /// <summary>A sign-in by itself does nothing for a server that runs already, but one that nobody can join may as well start again.</summary>
    private async Task AuthorizeAsync(ServerInstance server)
    {
        if (server.LostLogin && !server.UsesAccount) { await RestartServerAsync(server); return; } // its own sign-in may still be good
        if (_account.IsSignedIn) { await UseAccountAsync(server); return; }
        if (!await SignInAsync()) return;
        foreach (var waiting in _servers.All.Where(s => s is { NeedsLogin: true, Runner.State: ServerState.Running }).ToList()) _ = UseAccountAsync(waiting);
    }

    private async Task UseAccountAsync(ServerInstance server)
    {
        server.Settings.UseAccount = true;
        Save();
        await RestartServerAsync(server);
    }

    /// <summary>Signs in for all servers. False if it didn't work or was cancelled.</summary>
    private async Task<bool> SignInAsync()
    {
        if (_signIn != null) return false;
        using var signIn = _signIn = new CancellationTokenSource();
        RefreshAll();
        try
        {
            await _account.SignInAsync(p => OnUi(() => { if (_signIn == signIn) { _accountPrompt = p; RefreshAll(); } }), profiles =>
            {
                var chosen = new TaskCompletionSource<HytaleProfile?>();
                OnUi(() =>
                {
                    var names = profiles.Take(6).Select(p => p.Name).ToList();
                    var answer = Ask.Choose(this, T("Which profile?"), T("Your account has several profiles. Choose the one the servers run for."), [.. names, T("Cancel")], names.Count);
                    chosen.SetResult(answer < names.Count ? profiles[answer] : null);
                });
                return chosen.Task;
            }, signIn.Token);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (HytaleAccountException ex)
        {
            if (!_closing) Ask.Tell(this, T("Signing in didn't work"), ex.Message);
            return false;
        }
        finally
        {
            (_signIn, _accountPrompt) = (null, null);
            RefreshAll();
        }
    }

    private async Task KeepAccountAsync()
    {
        while (!IsDisposed)
        {
            await Task.Run(_account.KeepAliveAsync);
            await Task.Delay(TimeSpan.FromHours(6));
        }
    }

    private string _installStep = "";

    private void ShowProgress(InstallProgress progress)
    {
        if (_install == null) return; // the last word of one that has ended
        if (progress.Text != _installStep) AppLog.Write($"“{_installName}”: {_installStep = progress.Text}"); // tells later where it stood still
        _installText.Set($"“{_installName}”: {progress.Text}" + (progress.Percent is { } percent ? $" {percent:0}%" : progress.Detail.Length > 0 ? $" {progress.Detail}" : ""));
        _progress.Set(progress.Percent);
    }

    private void RefreshNotices()
    {
        // The server that is shown comes first; another one can wait for a sign-in too.
        var inOrder = _servers.All.OrderByDescending(s => s == Server).ToList();
        var waiting = inOrder.Find(s => s.Prompt != null);
        _shownPrompt = _installPrompt ?? _accountPrompt ?? waiting?.Prompt;
        if (_shownPrompt != null)
        {
            _code.Set(_shownPrompt.ReadableCode);
            _elsewhere.Set(T($"You can also sign in on another PC or a phone: use Copy Link, and open it in a browser there. This window goes on by itself once you have approved it.\n{_shownPrompt.Url}"));
            _codeAbout.Set(_installPrompt != null ? T($"To download “{_installName}”, Hytale wants to know who you are. The download waits until you have approved this code.")
                : _accountPrompt != null ? T("This authorizes your servers, so that players can join them. You only do it once: Hytale Manager keeps the sign-in, for new servers too.")
                : T($"This authorizes “{waiting!.Settings.Name}”, so that players can join it."));
            Stack.Show(_cancelSignIn, _shownPrompt == _accountPrompt || _shownPrompt == _installPrompt, layOut: false);
        }
        _unauthorized = inOrder.Find(s => (s is { NeedsLogin: true, Prompt: null } || s.LostLogin) && s.Runner.State == ServerState.Running);
        if (_unauthorized != null)
        {
            var name = _unauthorized.Settings.Name;
            var again = _account.IsSignedIn || _unauthorized.LostLogin && !_unauthorized.UsesAccount;
            _loginText.Set(_unauthorized.LostLogin ? T($"“{name}” couldn't renew its authorization, so nobody else can join it.") + " " + (again ? T("Restart it to authorize it again.") : T("Sign in to Hytale, and then restart it."))
                : again ? T($"“{name}” isn't authorized, so nobody can join it. Restart it to authorize it with your Hytale account.")
                : T($"“{name}” isn't authorized, so nobody can join it. Sign in with your Hytale account once, for this server and all others here."));
            (_authorize.Text, _authorize.Enabled) = (again ? T("Restart") : T("Authorize"), _signIn == null);
        }
        var before = _notices.Controls.Cast<Control>().Select(Stack.IsShown).ToList();
        Stack.Show(_codeBox, _shownPrompt != null, layOut: false);
        Stack.Show(_installBox, _install != null && _installPrompt == null, layOut: false); // while it waits for a sign-in, that is all there is to see
        foreach (var button in new[] { _installJava, _getJava, _haveJava }) Stack.Show(button, _javaWork == null, layOut: false);
        Stack.Show(_cancelJava, _javaWork != null && !_javaInstalling, layOut: false);
        _javaText.Parent?.PerformLayout();
        Stack.Show(_javaBox, _javaLooked && _java == null, layOut: false);
        Stack.Show(_loginBox, _unauthorized != null && _shownPrompt == null, layOut: false);
        if (!before.SequenceEqual(_notices.Controls.Cast<Control>().Select(Stack.IsShown))) PerformLayout();
    }
}
