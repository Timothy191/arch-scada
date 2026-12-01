using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using ArchScada.Desktop;
using ArchScada.Desktop.Services;
using ArchScada.Desktop.ViewModels;
using ArchScada.Desktop.Views;

namespace ArchScada.Desktop.Tests;

public class UiStartupSmokeTests
{
    [Fact]
    public void SplashWindow_ShowsWithoutAnimationErrors()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<App>()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions())
                    .SetupWithoutStarting();

                var splash = new SplashWindow(
                    new SplashViewModel(new UnityBridgeService()),
                    autoStart: false)
                {
                    IsAutomatedCaptureMode = true
                };
                ShowAndClose(splash);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        })
        {
            IsBackground = true,
            Name = "Avalonia headless UI smoke"
        };

        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Avalonia headless UI smoke test timed out.");
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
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
