using MailDog.UI.Services;
using MailDog.UI.ViewModels;

namespace MailDog.UI.Tests;

public sealed class CliCallsViewModelTests
{
    [Fact]
    public void RefreshKeepsSelectedCallWhenNewRecordArrives()
    {
        var first = Record("list", DateTimeOffset.UtcNow.AddMinutes(-2));
        var second = Record("show", DateTimeOffset.UtcNow.AddMinutes(-1));
        var latest = Record("search", DateTimeOffset.UtcNow);

        var records = new List<CliCallRecord> { second, first };
        var viewModel = new CliCallsViewModel([], () => records);
        viewModel.SelectedCall = viewModel.Calls[1];

        records = [latest, second, first];
        viewModel.RefreshCalls();

        Assert.Equal(3, viewModel.Calls.Count);
        Assert.NotNull(viewModel.SelectedCall);
        Assert.Equal("list", viewModel.SelectedCall.Command);
        Assert.Equal(first.Time, viewModel.SelectedCall.Time);
    }

    [Fact]
    public void RefreshDoesNotRebuildWhenRecordsUnchanged()
    {
        var records = new List<CliCallRecord>
        {
            Record("show", DateTimeOffset.UtcNow.AddMinutes(-1))
        };
        var viewModel = new CliCallsViewModel([], () => records);
        var selected = viewModel.SelectedCall;
        var changes = 0;
        viewModel.Calls.CollectionChanged += (_, _) => changes++;

        viewModel.RefreshCalls();

        Assert.Equal(0, changes);
        Assert.Same(selected, viewModel.SelectedCall);
    }

    [Fact]
    public void RefreshFallsBackToFirstCallWhenSelectedRecordIsGone()
    {
        var first = Record("list", DateTimeOffset.UtcNow.AddMinutes(-2));
        var second = Record("show", DateTimeOffset.UtcNow.AddMinutes(-1));
        var records = new List<CliCallRecord> { second, first };
        var viewModel = new CliCallsViewModel([], () => records);
        viewModel.SelectedCall = viewModel.Calls[1];

        var replacement = Record("send", DateTimeOffset.UtcNow);
        records = [replacement];
        viewModel.RefreshCalls();

        Assert.NotNull(viewModel.SelectedCall);
        Assert.Equal("send", viewModel.SelectedCall.Command);
    }

    private static CliCallRecord Record(string command, DateTimeOffset time)
        => new()
        {
            Time = time,
            Version = "0.3.26",
            Command = command,
            ExitCode = 0,
            DurationMs = 12,
            JsonRequested = false
        };
}
