using System;
using System.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using ArchScada.Desktop.Services;
using ArchScada.Desktop.ViewModels;

namespace ArchScada.Desktop.Views
{
    public partial class SplashWindow : Window
    {
        private readonly SplashViewModel _viewModel;
        private readonly CancellationTokenSource _lifecycleCts = new();
        private bool _isClosed;
        private bool _isAutomatedCaptureMode;
        private bool _hasOpened;

        public SplashViewModel ViewModel => _viewModel;
        public bool IsClosed => _isClosed;

        public SplashWindow()
            : this(new SplashViewModel(new UnityBridgeService()), autoStart: true)
        {
        }

        public SplashWindow(SplashViewModel viewModel, bool autoStart = true)
        {
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            InitializeComponent();
            DataContext = _viewModel;

            // Honor accessibility preferences: when the platform reports a reduced-motion
            // or high-contrast setting, add a class that disables looping decorative
            // animations (see MacOSLightStyles.axaml "splash-reduced-motion" selectors).
            if (IsReducedMotionRequested())
            {
                Classes.Add("splash-reduced-motion");
            }

            _viewModel.Completed += OnViewModelCompleted;
            KeyDown += OnSplashKeyDown;

            if (autoStart)
            {
                _ = _viewModel.RunStartupSequenceAsync(_lifecycleCts.Token);
            }
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            if (_hasOpened || _isClosed)
            {
                return;
            }

            _hasOpened = true;
            PlayFadeIn();
        }

        private static bool IsReducedMotionRequested()
        {
            try
            {
                var settings = Application.Current?.PlatformSettings;
                if (settings is null)
                {
                    return false;
                }

                // High-contrast themes are a strong signal the user wants minimal motion.
                return settings.GetColorValues().ContrastPreference
                    != Avalonia.Platform.ColorContrastPreference.NoPreference;
            }
            catch
            {
                return false;
            }
        }

        private void PlayFadeIn()
        {
            // The automated capture path renders a single deterministic frame, so it
            // must not depend on a running animation clock. Skip the fade there.
            if (IsAutomatedCaptureMode || Classes.Contains("splash-reduced-motion"))
            {
                // Jump immediately to final frame for deterministic capture
                Opacity = 1.0;
                return;
            }

            Opacity = 0;
            var fadeIn = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(420),
                FillMode = FillMode.Forward,
                Easing = new CubicEaseOut(),
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0.0),
                        Setters = { new Setter(Visual.OpacityProperty, 0.0) }
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1.0),
                        Setters = { new Setter(Visual.OpacityProperty, 1.0) }
                    }
                }
            };

            _ = fadeIn.RunAsync(this, _lifecycleCts.Token);
        }

        /// <summary>
        /// Set by <see cref="App"/> when the splash is being driven by the
        /// <c>--capture-splash</c> automation hook, so decorative motion is suppressed
        /// for deterministic screenshot output.
        /// </summary>
        public bool IsAutomatedCaptureMode
        {
            get => _isAutomatedCaptureMode;
            set
            {
                _isAutomatedCaptureMode = value;
                if (value)
                {
                    Opacity = 1.0;
                }
            }
        }

        private void OnViewModelCompleted(object? sender, bool e)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => OnViewModelCompleted(sender, e));
                return;
            }

            if (_isClosed)
            {
                return;
            }

            if (Application.Current is App app && app.IsManagedSplash(this))
            {
                app.OnSplashCompleted();
                return;
            }

            Close();
        }

        private void OnSplashKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                _viewModel.SkipSplashCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && _viewModel.IsComplete)
            {
                _viewModel.ContinueToAppCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.R && _viewModel.IsComplete)
            {
                _viewModel.RerunChecksCommand.Execute(null);
                e.Handled = true;
            }
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }

        protected override void OnClosed(EventArgs e)
        {
            _isClosed = true;
            try
            {
                _lifecycleCts.Cancel();
                _lifecycleCts.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }

            _viewModel.Completed -= OnViewModelCompleted;
            KeyDown -= OnSplashKeyDown;

            if (Application.Current is App app && app.IsManagedSplash(this))
            {
                app.OnSplashCompleted();
            }

            base.OnClosed(e);
        }
    }
}
