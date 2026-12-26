namespace HytaleManager.Tests;

public sealed class ConsoleTests
{
    [Fact]
    public void LinesGetTheirLevelAndThoseWithoutOneThatOfTheLineAbove()
    {
        var log = new ConsoleLog();
        log.AddOutput("[2026/12/26 14:55:00 SEVERE]  [World|default] Something went wrong");
        log.AddOutput("    at com.hypixel.Example");
        log.AddOutput("[2026/12/26 14:55:01   WARN]  [HytaleServer] Careful");
        log.AddOutput("[2026/12/26 14:55:01 SEVERE]                       [SERR] Reallocate: 131072 to 1179648"); // harmless, at every start
        log.AddOutput("[2026/12/26 14:55:02   INFO]  [CommandManager] who");
        log.AddOutput("default (0): : (empty)");
        long next = 0;
        Assert.Equal([LineLevel.Error, LineLevel.Error, LineLevel.Warning, LineLevel.Info, LineLevel.Info, LineLevel.Info], log.Read(ref next).Select(l => l.Level));
        Assert.Equal(6, next);
        Assert.Empty(log.Read(ref next));
    }

    [Fact]
    public void OnlyTheLastLinesAreKeptAndNoneIsReadTwice()
    {
        var log = new ConsoleLog(most: 3);
        long next = 0;
        log.Add("1", LineLevel.Info);
        Assert.Equal("1", Assert.Single(log.Read(ref next)).Text);
        for (var i = 2; i <= 6; i++) log.Add($"{i}", LineLevel.Info);
        Assert.Equal(["4", "5", "6"], log.Read(ref next).Select(l => l.Text));
        log.Add("7", LineLevel.Info);
        Assert.Equal("7", Assert.Single(log.Read(ref next)).Text);
    }

    [Fact]
    public void TheFilterLooksAtLevelAndText()
    {
        var filter = new ConsoleFilter(LineLevel.Warning, "world");
        Assert.True(filter.Shows(new("The World broke", LineLevel.Error)));
        Assert.False(filter.Shows(new("The World is fine", LineLevel.Info)));
        Assert.False(filter.Shows(new("Something else", LineLevel.Error)));
    }
}

public sealed class RunningCopyTests
{
    [Fact]
    public void StartingItAgainShowsTheOneThatRuns()
    {
        var name = $@"Local\Hytale-Manager-Test-{Guid.NewGuid():N}";
        Assert.False(RunningCopy.Show(name));
        using var shown = new AutoResetEvent(false);
        using (RunningCopy.Listen(() => shown.Set(), name))
            for (var i = 0; i < 2; i++)
            {
                Assert.True(RunningCopy.Show(name));
                Assert.True(shown.WaitOne(5000));
            }
    }
}

public sealed class AskTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AQuestionOpensWithTheRightButtonReady(int standard)
    {
        Exception? wrong = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var ask = new Ask("Exit?", "Text", ["Yes", "No"], ButtonLook.Danger, standard, cancel: 1, fields: []);
                Assert.Equal(new[] { "Yes", "No" }[standard], ask.ActiveControl!.Text);
                Assert.Same(ask.ActiveControl, ask.AcceptButton);
                Assert.Equal(1, ask.Answer); // Esc
                var name = new Field();
                for (var i = 0; i < 2; i++) // asked again after something wrong
                {
                    using var withField = new Ask("Name?", "Text", ["Yes", "No"], ButtonLook.Gold, 0, cancel: 1, fields: [("Name", name)]);
                    withField.CreateControl();
                    Assert.True(name.Input.FindForm() == withField);
                    name.Input.Text = "typed";
                }
                Assert.False(name.Input.IsDisposed);
                Assert.Equal("typed", name.Input.Text);
            }
            catch (Exception ex) { wrong = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(wrong);
    }
}
