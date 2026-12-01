using System;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Threading;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Xunit;

namespace ArchScada.Desktop.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AvaloniaUiTestCollection : ICollectionFixture<AvaloniaHeadlessFixture>
{
    public const string Name = "AvaloniaUI";
}

public sealed class AvaloniaHeadlessFixture : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _uiThread;

    public AvaloniaHeadlessFixture()
    {
        Exception? initError = null;
        using var ready = new ManualResetEventSlim(false);

        _uiThread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    AppBuilder.Configure<App>()
                        .UseHeadless(new AvaloniaHeadlessPlatformOptions())
                        .SetupWithoutStarting();
                }
            }
            catch (Exception ex)
            {
                initError = ex;
            }
            finally
            {
                ready.Set();
            }

            if (initError is not null)
            {
                return;
            }

            while (!_queue.IsCompleted)
            {
                if (_queue.TryTake(out var work, 25))
                {
                    work();
                }

                Dispatcher.UIThread.RunJobs();
            }
        })
        {
            IsBackground = true,
            Name = "Avalonia headless UI fixture"
        };

        _uiThread.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("Timed out initializing Avalonia headless UI fixture.");
        }

        if (initError is not null)
        {
            ExceptionDispatchInfo.Capture(initError).Throw();
        }
    }

    public void RunOnUiThread(Action action)
    {
        Exception? failure = null;
        using var done = new ManualResetEventSlim(false);

        _queue.Add(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                done.Set();
            }
        });

        if (!done.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("Avalonia headless UI action timed out.");
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _uiThread.Join(TimeSpan.FromSeconds(5));
        _queue.Dispose();
    }
}
