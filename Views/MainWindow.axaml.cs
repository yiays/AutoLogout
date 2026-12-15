using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NetCoreAudio;
using Semver;
using System;

namespace AutoLogout;

public partial class MainWindow : Window
{
    private Player player = new();
    private UserIntent? _lastIntent = null;
    private int? lastRemainingTime = null;
    LockoutWindow? lockoutWindow;
    readonly DispatcherTimer Timer = new()
    {
        Interval = TimeSpan.FromSeconds(1)
    };
    public MainWindow()
    {
        InitializeComponent();
        Reposition();

        // System events
        ScalingChanged += (o, e) => Reposition();
        Screens.Changed += (o, e) => Reposition();

        // Internal events
        Timer.Tick += State.Current.Tick;
        Timer.Tick += Timer_Tick;
        Timer.Start();
        State.Current.Changed += OnChanged;
        State.Current.UpdateAvailable += OnUpdateAvailable;
    }
    private async void Window_Loaded(object? sender, RoutedEventArgs e)
    {
        // Allow state to load components that depend on Avalonia
        State.Current.OnReady();

        // Fire and forget update check
        CheckUpdate();

        // Show FirstTimeSetup as early as possible if needed
        if (State.Current.Intent == UserIntent.Setup)
        {
            // We are in setup mode, immediately open FirstTimeSetup
            var setup = new FirstTimeSetup();
            await setup.ShowDialog(this);

            // After setup is done, we're either running the timer or exiting
            if (State.Current.Intent == UserIntent.Exit)
                Close();
        }

        // Set up sync if needed
        if (State.Current.Store.Online)
            API.Current.syncTimer.Start();
    }
    /// <summary>
    /// State has changed, reflect this in the UI
    /// </summary>
    private void OnChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(OnChanged);
            return;
        }

        if (State.Current.Paused)
        {
            PauseButtonText.Text = "Resume";
            PauseButtonIcon.IsVisible = false;
            ResumeButtonIcon.IsVisible = true;
            lockoutWindow ??= new LockoutWindow(this);
            lockoutWindow.Show();
        }
        else
        {
            lockoutWindow?.Hide();
            PauseButtonText.Text = "Pause";
            PauseButtonIcon.IsVisible = true;
            ResumeButtonIcon.IsVisible = false;
            LabelTimer.Opacity = 1;
            Topmost = false;
            OS.Current.UnMute();
            if (State.Current.RemainingTime is null)
            {
                LabelTimer.Text = "Unlimited";
            }
            else
            {
                if(State.Current.RemainingTime == State.Current.TimeUntilBedtime)
                    LabelTitle.Text = "Time until bedtime";
                else
                    LabelTitle.Text = "Time limit";
                var timeSpan = TimeSpan.FromSeconds((int)State.Current.RemainingTime);
                LabelTimer.Text = string.Format("{0:D2}:{1:D2}.{2:D2}", timeSpan.Hours, timeSpan.Minutes, timeSpan.Seconds);

                // Notify the user when time drops drastically because of downtime or resuming
                if (lastRemainingTime > 0 && lastRemainingTime - State.Current.RemainingTime > 60)
                {
                    OS.Current.Notify(
                        "Time limit warning",
                        "Your time has shortened."
                    );
                }
                lastRemainingTime = State.Current.RemainingTime;
            }
            if (State.Current.RemainingTime == 600)
            {
                OS.Current.Notify(
                    "Time limit warning",
                    "Your time is up in 10 minutes!"
                );
                _ = player.Play("Resources/alarm.wav");
            }
            else if (State.Current.RemainingTime == 30 && State.Current.Intent != UserIntent.Grace)
            {
                var alert = new AlertDialog(
                    "Your time is up in 30 seconds!",
                    "Time limit warning"
                );
                _ = alert.ShowDialog(this);
                _ = player.Play("Resources/alarm.wav");
                State.Current.Intent = UserIntent.Grace;
            }
            else if (State.Current.RemainingTime <= 0)
            {
                // User is out of time
                var pastBedtime = State.Current.TimeUntilBedtime is not null && State.Current.TimeUntilBedtime <= 0;
                if (State.Current.Intent != UserIntent.Grace)
                {
                    var alert = new AlertDialog(
                        pastBedtime ?
                            "It's past your bedtime! Shutting down in 30 seconds."
                        :
                            "You're out of time for today! Logging out in 30 seconds.",
                        "AutoLogout"
                    );
                    _ = alert.ShowDialog(this);
                    State.Current.Intent = UserIntent.Grace;
                    State.Current.tempTimeLimit = State.Current.Store.usedTime + 30;
                }
                else
                {
                    if (pastBedtime)
                        Shutdown();
                    else
                        Logoff();
                }
            }
        }
        InvalidateVisual();
        if (State.Current.Store.syncAuthor.HasValue)
        {
            OS.Current.Notify(
                "Time limit changed",
                "Your time limit rules have been changed remotely."
            );
            // Shut down / sign out warnings should be reset after limits are changed
            State.Current.tempTimeLimit = null;
            if(State.Current.Intent == UserIntent.Grace)
                State.Current.Intent = UserIntent.None;

            State.Current.Store.syncAuthor = null;
        }
    }
    private void Timer_Tick(object? sender, EventArgs e)
    {
        // Show the timer flashing when paused
        if (State.Current.Paused)
        {
            // Don't mute the audio when the user has locked the screen or switched users
            if(State.Current.Interactive)
                OS.Current.Mute();
            LabelTimer.Opacity = LabelTimer.Opacity == 1 ? 0 : 1;
            LabelTimer.InvalidateVisual();
        }
    }
    /// <summary>
    /// Reset the position of the main window to the default location
    /// </summary>
    private void Reposition()
    {
        if (Screens.All.Count > 0)
        {
            var primary = Screens.All[0];
            var width = (int)(Width * DesktopScaling);
            var height = (int)(Height * DesktopScaling);
            Position = new PixelPoint(primary.WorkingArea.Right - width, primary.WorkingArea.Bottom - height);
        }
    }
    /// <summary>
    /// Check the API for the latest official release
    /// </summary>
    private async void CheckUpdate()
    {
        var result = await API.Current.UpdateCheck();
        var latest = SemVersion.Parse(result.version);
        var current = SemVersion.Parse(State.Current.Version);
        var precedence = latest.ComparePrecedenceTo(current);
        if(precedence == 1)
        {
            Console.WriteLine($"AutoLogout update available! Installed: {State.Current.Version}, Available: {result.version}");
            State.Current.Update = UpdateUrgency.Feature;
            State.Current.UpdateName = result.version;
        }
        else if(precedence == 0)
            Console.WriteLine("AutoLogout is up to date.");
        else
            Console.WriteLine("This appears to be an AutoLogout build from the future.");
    }
    /// <summary>
    /// If an update is critical, inform the user
    /// </summary>
    private async void OnUpdateAvailable()
    {
        if(State.Current.Update == UpdateUrgency.Critical) {
            var alert = new AlertDialog(
                "An AutoLogout update may be required in order for online features to continue working. " +
                "The parent/supervisor can find out how to update in Settings.",
                "AutoLogout update checker"
            );
            await alert.ShowDialog(this);
        }
    }

    private void AboutButton_Click(object? sender, RoutedEventArgs e)
    {
        var aboutWindow = new AboutWindow();
        aboutWindow.Show();
    }
    private void PauseButton_Click(object? sender, RoutedEventArgs e)
    {
        State.Current.TogglePause();
    }
    private async void SettingsButton_Click(object? sender, RoutedEventArgs e)
    {
        var prompt = new PromptDialog(
            "Enter the parent password to continue", "AutoLogout Settings", true
        );
        await prompt.ShowDialog(this);
        if (prompt.Result is not null)
            AuthenticateSettings_Callback(prompt.Result);
    }
    public async void AuthenticateSettings_Callback(string password)
    {
        if (!State.Current.CheckPassword(password))
        {
            if(State.Current.Intent == UserIntent.Exit)
            {
                Close();
                return;
            }
            var alert = new AlertDialog("The parent password you provided is incorrect.", "ControlPanel");
            _ = alert.ShowDialog(this);
            return;
        }

        // Change userIntent to parent to show that the parent is authorized
        _lastIntent = State.Current.Intent;
        State.Current.Intent = UserIntent.Parent;

        var controlPanel = new ControlPanel();
        await controlPanel.ShowDialog(this);

        // When ControlPanel closes revert Intent, unless ControlPanel requested immediate exit
        if (State.Current.Intent == UserIntent.Exit)
            Close();
        // Shut down / sign out warnings should be reset after the parent has opened settings
        State.Current.tempTimeLimit = null;
        State.Current.Intent = UserIntent.None;
        // Restore Intent, unless it's grace
        if (_lastIntent is not null && _lastIntent is not UserIntent.Grace)
        {
            State.Current.Intent = (UserIntent)_lastIntent;
        }
    }
    private void LogoffButton_Click(object? sender, RoutedEventArgs e)
    {
        Logoff();
    }
    private void Logoff()
    {
        OS.Current.SaveState();
        Timer.Stop();
        State.Current.Intent = UserIntent.Exit;
        OS.Current.Logoff();
        Close();
    }
    private void ShutdownButton_Click(object? sender, RoutedEventArgs e)
    {
        Shutdown();
    }
    private void Shutdown()
    {
        OS.Current.SaveState();
        Timer.Stop();
        State.Current.Intent = UserIntent.Exit;
        OS.Current.Shutdown();
        Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (State.Current.Intent != UserIntent.Exit)
            e.Cancel = true;
        else
        {
            // Release any held resources before closing
        }
    }
}