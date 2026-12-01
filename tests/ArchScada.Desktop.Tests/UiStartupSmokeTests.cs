using Avalonia.Controls;
using Avalonia.Threading;
using ArchScada.Desktop.Services;
using ArchScada.Desktop.ViewModels;
using ArchScada.Desktop.Views;

namespace ArchScada.Desktop.Tests;

[Collection(AvaloniaUiTestCollection.Name)]
public class UiStartupSmokeTests
{
    private readonly AvaloniaHeadlessFixture _ui;

    public UiStartupSmokeTests(AvaloniaHeadlessFixture ui)
    {
        _ui = ui;
    }

    [Fact]
    public void SplashWindow_ShowsWithoutAnimationErrors()
    {
        _ui.RunOnUiThread(() =>
        {
            var splash = new SplashWindow(
                new SplashViewModel(new UnityBridgeService()),
                autoStart: false)
            {
                IsAutomatedCaptureMode = true
            };
            ShowAndClose(splash);
        });
    }

    private static void ShowAndClose(Window window)
    {
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
