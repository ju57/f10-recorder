using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using System.Globalization;

namespace F10Recorder;

internal sealed class SettingsPanel : UserControl
{
    internal bool StartupControlEnabled => _startup.IsEnabled;
    internal NoticeActions Notices
    {
        get;
    }
    readonly IWindowsRecorder _recorder;
    readonly NumericUpDown _minutes = Number("ReplayMinutes", 1, 30), _bitrate = Number("BitrateMbps", 5, 100), _display = Number("DisplayIndex", -1, 31);
    readonly ComboBox _fps = new()
    {
        Name = "FramesPerSecond",
        ItemsSource = Settings.SupportedFrameRates
    }, _codec = new()
    {
        Name = "VideoCodec",
        MinWidth = 260
    };
    readonly ComboBox _captureMode = new()
    {
        Name = "CaptureMode",
        ItemsSource = new[]
        {
            "Monitor",
            "Application window · experimental"
        }
    }, _window = new()
    {
        Name = "CaptureWindow",
        HorizontalAlignment = HorizontalAlignment.Stretch,
        MinHeight = 40,
        PlaceholderText = "Refresh windows to choose an application"
    };
    readonly StackPanel _windowSelection = new() { Spacing = 8 };
    readonly List<WindowPickerItem> _windowChoices = [];
    readonly TextBlock _resolution = Ui.Label("", 13, Ui.Muted), _targetPolicy = Ui.Label("", 12, Ui.Muted), _screenshotPolicy = Ui.Label("", 12, Ui.Muted);
    readonly Button _quickSave, _quickScreenshot;
    string _selectedExecutable, _selectedClass, _codecDraft;
    readonly CheckBox _onlyNewFootage = new() { Name = "OnlyNewFootage", Content = "Only new footage" };
    readonly StackPanel _replayRequests = new()
    {
        Spacing = 6,
        MaxWidth = 340,
        HorizontalAlignment = HorizontalAlignment.Left
    };
    ReplayRequestStatus[] _shownRequests = [];
    readonly HashSet<Guid> _pendingCancels = [];
    readonly CheckBox _audio = new()
    {
        Name = "SystemAudio",
        Content = "Capture system audio"
    }, _startup = new()
    {
        Name = "StartWithWindows",
        Content = "Start buffering at Windows sign-in"
    };
    readonly TextBox _clips = new() { Name = "OutputDirectory" }, _screenshots = new() { Name = "ScreenshotDirectory" };
    readonly TextBox _cacheFolder = new() { Name = "ReplayCacheDirectory" }, _cacheBudget = new() { Name = "ReplayCacheBudgetGB" };
    readonly TextBlock _budgetError = Ui.Label("", 12, Ui.Warning), _cacheUsage = Ui.Label("", 12, Ui.Muted), _outputDemandStatus = Ui.Label("", 12, Ui.Muted);
    readonly Dictionary<TextBox, TextBlock> _folderErrors = [];
    readonly Func<string, string, Task<string>> _selectFolder;
    readonly Button _reset;
    bool _loadingStorage;
    readonly ShortcutEditor _saveShortcut = new("Save", false), _overlayShortcut = new("Overlay", true), _screenshotShortcut = new("Screenshot", true);
    readonly ToggleSwitch _recording = new() { Name = "RecordingEnabled", OnContent = "On", OffContent = "Off" };
    readonly TextBlock _state = Ui.Label("Paused", 15, Ui.Warning, FontWeight.SemiBold), _stateDetail = Ui.Label("", 12, Ui.Muted), _estimate = Ui.Label("", 12, Ui.Muted), _error = Ui.Label("", 13, Ui.Warning), _codecStatus = Ui.Label("Check the recording engine to load video choices.", 12, Ui.Muted);
    readonly TextBlock _profileStatus = Ui.Label("", 13, Ui.Warning);
    readonly TextBlock _profileHeading = Ui.Label("", 14, new SolidColorBrush(Color.Parse("#F2F2F2")), FontWeight.SemiBold);
    readonly Border _profileCard = new()
    {
        Name = "ProfileEntryPresentation",
        Background = new SolidColorBrush(Color.Parse("#1E1E1E")),
        BorderBrush = new SolidColorBrush(Color.Parse("#3D3D3D")),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(16)
    };
    readonly Button _reviewPreferences = Ui.Button("Review preferences");
    readonly TextBlock _audioFormat = Ui.Label("", 13, Ui.Muted);
    readonly ComboBox _audioTracks = new()
    {
        Name = "AudioTracks",
        ItemsSource = new[] { "One mixed track", "Two separate tracks" },
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    readonly TextBlock _trackWarning = Ui.Label(
        "Two tracks require a matching storage calibration for this playback device.",
        13,
        Ui.Muted);
    readonly TextBlock _appliedTracks = Ui.Label("", 13, Ui.Muted);
    readonly TextBlock _microphoneShortcut = Ui.Label("", 14);
    readonly PlaybackSelector _playback = new();
    readonly MicrophoneSelector _microphone;
    bool _microphoneBusy;
    string _microphoneError;
    readonly Button _apply;
    readonly Button _repairEngine = Ui.Button("Repair recording engine"), _recheckEngine = Ui.Button("Check engine again");
    readonly TextBlock _engineStatus = Ui.Label("Recording engine not checked.", 12, Ui.Muted);
    readonly ContentControl _page = new() { Name = "ProfileEditor" };
    readonly List<StackPanel> _pages = [];
    readonly List<Button> _navigation = [];
    bool _updating, _loaded, _probing, _hasProfileDraft;
    string _lastProfileHeading;
    string _capabilityContext;
    bool _probeInvalidated;
    public Action CloseRequested;
    internal Settings Submitted
    {
        get; private set;
    }
    internal string Error => _error.Text;
    internal bool CodecCheckFinished => !_probing;
    internal string EngineStatus => _engineStatus.Text;
    internal int SelectedPage
    {
        get; private set;
    }

    public SettingsPanel(IWindowsRecorder session, Func<string, string, Task<string>> folderPicker = null)
    {
        Background = Ui.Background;
        _recorder = session;
        _selectFolder = folderPicker ?? PickFolderAsync;
        _hasProfileDraft = ProfileEntry.Describe(session).CanEdit;
        if (session is WorkerRecorder { Microphone: not null } worker)
        {
            _microphone = new();
            _microphone.Requested += async command =>
            {
                if (_microphoneBusy)
                {
                    return;
                }
                _microphoneBusy = true;
                _microphone.IsEnabled = false;
                try
                {
                    await worker.SetMicrophoneAsync(command);
                }
                catch (Exception ex)
                {
                    _error.Text = ex.Message;
                }
                finally
                {
                    _microphoneBusy = false;
                    RefreshMicrophone();
                }
            };
        }
        LoadDraft(ProfileEntry.HasUsableConfig(session.Config) ? session.Config : new Settings());
        _startup.IsEnabled = !RecorderHost.Development;
        _startup.IsChecked = WindowsStartup.Enabled;
        _estimate.Name = "RollingCacheEstimate";
        _audioFormat.Name = "AudioFormat";
        ToolTip.SetTip(
            _estimate,
            "Estimate from the selected duration and bitrates, including 10 seconds of cache headroom. Actual disk usage varies.");
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(28, 24) };
        var heading = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(0, 0, 0, 22)
        };
        var title = new StackPanel { Spacing = 5 };
        title.Children.Add(Ui.Label("F10 Recorder", 27, null, FontWeight.SemiBold));
        title.Children.Add(Ui.Label("Keep the moment. Save it when it matters.", 13, Ui.Muted));
        heading.Children.Add(title);
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        _quickScreenshot = Ui.Button(
            "Screenshot",
            () =>
            {
                if (CanUseCaptureActions() && !_recorder.ScreenshotInProgress)
                {
                    _recorder.TakeScreenshot();
                }
            });
        _quickScreenshot.Name = "QuickScreenshot";
        actions.Children.Add(_quickScreenshot);
        _quickSave = Ui.Button(
            "Save replay",
            () =>
            {
                if (CanUseCaptureActions() && _recorder.CanSave)
                {
                    _recorder.SaveReplay();
                }
            },
            true);
        _quickSave.Name = "QuickSaveReplay";
        actions.Children.Add(_quickSave);
        Grid.SetColumn(actions, 1);
        heading.Children.Add(actions);
        root.Children.Add(heading);
        var header = new StackPanel { Spacing = 18 };
        var statusGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var statusText = new StackPanel { Spacing = 5 };
        statusText.Children.Add(_state);
        statusText.Children.Add(_stateDetail);
        statusGrid.Children.Add(statusText);
        _recording.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(_recording, "Replay recording");
        Grid.SetColumn(_recording, 1);
        statusGrid.Children.Add(_recording);
        header.Children.Add(
            new Border
            {
                Background = Ui.Surface,
                BorderBrush = Ui.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(18, 16),
                Child = statusGrid
            });
        Notices = new NoticeActions(_recorder);
        header.Children.Add(Notices);
        _profileStatus.Name = "ProfileCompatibility";
        _profileStatus.Foreground = new SolidColorBrush(Color.Parse("#B8B8B8"));
        AutomationProperties.SetName(_profileStatus, "Recording profile compatibility");
        _profileHeading.Name = "ProfileEntryHeading";
        _reviewPreferences.Name = "ReviewProfilePreferences";
        _reviewPreferences.HorizontalAlignment = HorizontalAlignment.Left;
        _reviewPreferences.Background = new SolidColorBrush(Color.Parse("#262626"));
        _reviewPreferences.BorderBrush = new SolidColorBrush(Color.Parse("#686868"));
        _reviewPreferences.Foreground = new SolidColorBrush(Color.Parse("#F2F2F2"));
        _reviewPreferences.CornerRadius = new CornerRadius(8);
        _reviewPreferences.MinHeight = 36;
        AutomationProperties.SetName(_reviewPreferences, "Review recording preferences");
        ToolTip.SetTip(_reviewPreferences, "Open Capture preferences without applying changes.");
        _reviewPreferences.Click += (_, _) =>
        {
            if (ProfileEntry.Describe(_recorder).CanEdit)
            {
                SelectPage(0);
            }
        };
        var profileBody = new StackPanel { Spacing = 8 };
        profileBody.Children.Add(_profileHeading);
        profileBody.Children.Add(_profileStatus);
        profileBody.Children.Add(_reviewPreferences);
        _profileCard.Child = profileBody;
        header.Children.Add(_profileCard);
        var tabs = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 0, 0, 8)
        };
        foreach (string name in new[] { "Capture", "Audio", "Controls", "Storage" })
        {
            int index = _navigation.Count;
            var button = Ui.Button(name, () =>
                {
                    if (ProfileEntry.Describe(_recorder).CanEdit)
                    {
                        SelectPage(index);
                    }
                });
            button.Name = name + "Tab";
            button.MinHeight = 42;
            button.Padding = new Thickness(18, 10);
            button.BorderThickness = new Thickness(1);
            AutomationProperties.SetName(button, name + " settings");
            _navigation.Add(button);
            tabs.Children.Add(button);
        }
        header.Children.Add(tabs);
        _pages.Add(CapturePage());
        _pages.Add(AudioPage());
        _pages.Add(ControlsPage());
        _pages.Add(StoragePage());
        // Status and navigation scroll with the form in short work areas;
        // the title and footer retain their space without shrinking controls.
        var body = new StackPanel();
        body.Children.Add(header);
        body.Children.Add(_page);
        var scroll = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        var footer = new StackPanel { Spacing = 10, Margin = new Thickness(0, 14, 0, 0) };
        footer.Children.Add(_error);
        var footerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(_estimate);
        var logs = Ui.Button(
            "Diagnostic logs",
            () =>
            {
                try
                {
                    RecorderHost.OpenFolder(_recorder.DataDirectory);
                }
                catch (Exception ex)
                {
                    _error.Text = ex.Message;
                }
            });
        logs.Padding = new Thickness(0);
        logs.Background = Brushes.Transparent;
        logs.Foreground = Ui.Muted;
        info.Children.Add(logs);
        footerGrid.Children.Add(info);
        var close = Ui.Button("Close", () => CloseRequested?.Invoke());
        Grid.SetColumn(close, 1);
        footerGrid.Children.Add(close);
        _reset = Ui.Button("Reset edits", ResetEdits);
        _reset.Name = "ResetStorageEdits";
        _reset.HorizontalAlignment = HorizontalAlignment.Left;
        footer.Children.Insert(0, _reset);
        _apply = Ui.Button("Apply changes", primary: true);
        _apply.Name = "ApplySettings";
        _apply.Click += async (_, _) => await ApplyAsync();
        Grid.SetColumn(_apply, 2);
        footerGrid.Children.Add(_apply);
        _repairEngine.Name = "RepairRecordingEngine";
        _recheckEngine.Name = "RecheckRecordingEngine";
        _engineStatus.Name = "RecordingEngineStatus";
        _repairEngine.Click += async (_, _) => await RepairEngineAsync();
        _recheckEngine.Click += async (_, _) => await ProbeAsync();
        footer.Children.Add(footerGrid);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        Content = root;
        _recording.PropertyChanged += (_, e) =>
        {
            if (!_updating && e.Property == ToggleButton.IsCheckedProperty && ProfileEntry.Describe(_recorder).CanEdit && !_recorder.Applying && _recorder.ProfileStatus?.RequiresCorrection == false)
            {
                _recorder.Pause(_recording.IsChecked != true);
            }
        };
        _minutes.PropertyChanged += (_, e) =>
        {
            if (e.Property == NumericUpDown.ValueProperty)
            {
                Estimate();
            }
        };
        _bitrate.PropertyChanged += (_, e) =>
        {
            if (e.Property == NumericUpDown.ValueProperty)
            {
                Estimate();
            }
        };
        _audio.PropertyChanged += (_, e) =>
        {
            if (e.Property == ToggleButton.IsCheckedProperty)
            {
                UpdateAudioSummary();
            }
        };
        _audioTracks.SelectionChanged += (_, _) => UpdateAudioSummary();
        _captureMode.SelectionChanged += (_, _) =>
        {
            if (_captureMode.SelectedIndex != 1)
            {
                ClearWindowChoice();
            }
            UpdateSourceSummary();
        };
        _codec.SelectionChanged += (_, _) =>
        {
            if (!_probing && ProfileEntry.Describe(_recorder).CanEdit && _codec.SelectedItem is EncoderOption chosen)
            {
                _codecDraft = chosen.Codec;
            }
        };
        _window.SelectionChanged += (_, _) => UpdateSourceSummary();
        DetachedFromVisualTree += (_, _) => ClearWindowChoice();
        foreach (var field in new[] { _clips, _screenshots, _cacheFolder, _cacheBudget })
        {
            field.TextChanged += (_, _) =>
            {
                if (!_loadingStorage)
                {
                    ClearStorageErrors();
                    Estimate();
                    UpdateState();
                }
            };
        }
        UpdateSourceSummary();
        SelectPage(0);
        UpdateAudioSummary();
        UpdateState();
        AttachedToVisualTree += async (_, _) => await EnterAsync();
    }
    void RefreshMicrophone(bool reset = false)
    {
        if (_microphone == null || _recorder is not WorkerRecorder worker)
        {
            return;
        }
        _microphone.IsEnabled = !_microphoneBusy && !worker.Applying && worker.Microphone != null &&
            worker.Phase is not (CapturePhase.Reconnecting or CapturePhase.Unknown);
        var shortcut = worker.Phase is CapturePhase.Reconnecting or CapturePhase.Unknown || worker.Applying
            ? MicrophoneShortcutStatus.Inactive : worker.MicrophoneShortcut;
        _microphoneShortcut.Text = shortcut switch
        {
            MicrophoneShortcutStatus.Ready => "Alt+F2",
            MicrophoneShortcutStatus.Conflict => "Alt+F2 is assigned to another F10 action.",
            MicrophoneShortcutStatus.Unavailable => "Alt+F2 unavailable. Use the microphone button in Audio.",
            _ => "Alt+F2 · inactive"
        };
        _microphoneShortcut.Foreground = shortcut switch
        {
            MicrophoneShortcutStatus.Ready => Ui.Text,
            MicrophoneShortcutStatus.Inactive => Ui.Muted,
            _ => Ui.Warning
        };
        AutomationProperties.SetHelpText(_microphoneShortcut, _microphoneShortcut.Text);
        _microphone.ShortcutReady = shortcut == MicrophoneShortcutStatus.Ready;
        if (worker.Microphone != null)
        {
            _microphone.Load(worker.Microphone, worker.MicrophoneDevices ?? [], reset);
        }
        if (_microphoneError != null && _error.Text == _microphoneError)
        {
            _error.Text = "";
        }
        _microphoneError = worker.MicrophoneError;
        if (_microphoneError != null)
        {
            _error.Text = _microphoneError;
        }
    }

    void LoadDraft(Settings config)
    {
        ClearWindowChoice();
        _onlyNewFootage.IsChecked = config.OnlyNewFootage;
        _minutes.Value = config.ReplayMinutes;
        _bitrate.Value = config.BitrateMbps;
        _display.Value = config.DisplayIndex;
        _fps.SelectedItem = config.FramesPerSecond;
        _selectedExecutable = config.WindowExecutable;
        _selectedClass = config.WindowClass;
        _captureMode.SelectedIndex = config.CaptureMode == "window" ? 1 : 0;
        _codecDraft = config.VideoCodec;
        _playback.Load(config);
        _audioTracks.SelectedIndex = config.AudioTracks == "separate" ? 1 : 0;
        RefreshMicrophone(reset: true);
        _audio.IsChecked = config.SystemAudio;
        _clips.Text = config.OutputDirectory;
        _screenshots.Text = config.ScreenshotDirectory;
        _loadingStorage = true;
        _cacheFolder.Text = config.ReplayCacheDirectory.Length == 0 ? ReplayCacheLocations.Default(_recorder.DataDirectory) : config.ReplayCacheDirectory;
        _cacheBudget.Text = (config.ReplayCacheBudgetBytes / 1_000_000_000m).ToString("0.#########", CultureInfo.CurrentCulture);
        _loadingStorage = false;
        _saveShortcut.Load(config.SaveKey, config.SaveModifiers);
        _overlayShortcut.Load(config.OverlayKey, config.OverlayModifiers);
        _screenshotShortcut.Load(config.ScreenshotKey, config.ScreenshotModifiers);
    }
    internal async Task EnterAsync()
    {
        if (_loaded)
        {
            return;
        }
        _loaded = true;
        if (ProfileEntry.Describe(_recorder).AutoCheckEngine)
        {
            await ProbeAsync();
        }
    }
    bool CanUseCaptureActions() => ProfileEntry.Describe(_recorder).CanEdit && _recorder.ProfileStatus?.ActivationRequired == false && !_recorder.Applying;
    static NumericUpDown Number(string name, decimal minimum, decimal maximum) => new()
    {
        Name = name,
        Minimum = minimum,
        Maximum = maximum,
        Increment = 1,
        FormatString = "0",
        HorizontalAlignment = HorizontalAlignment.Stretch
    };
    static StackPanel Page(string title, string description)
    {
        var body = new StackPanel { Spacing = 0, Margin = new Thickness(0, 8, 12, 8) };
        body.Children.Add(Ui.Label(title, 21, null, FontWeight.SemiBold));
        var hint = Ui.Label(description, 13, Ui.Muted);
        hint.Margin = new Thickness(0, 7, 0, 16);
        body.Children.Add(hint);
        return body;
    }
    static void Row(StackPanel body, string title, string description, Control control)
    {
        AutomationProperties.SetName(control, title);
        AutomationProperties.SetHelpText(control, description);
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,280"),
            ColumnSpacing = 20,
            Margin = new Thickness(0, 14)
        };
        var labels = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(Ui.Label(title, 14, null, FontWeight.SemiBold));
        labels.Children.Add(Ui.Label(description, 12, Ui.Muted));
        grid.Children.Add(labels);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        body.Children.Add(
            new Border
            {
                BorderBrush = Ui.Border,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = grid
            });
    }
    StackPanel CapturePage()
    {
        var body = Page("Capture", "Choose replay length, save behavior and recording quality.");
        Row(body, "Video source", "Record a display or one application window.", _captureMode);
        _windowSelection.Children.Add(_window);
        var refresh = Ui.Button("Refresh windows", RefreshWindows);
        refresh.HorizontalAlignment = HorizontalAlignment.Left;
        _windowSelection.Children.Add(refresh);
        _targetPolicy.Name = "WindowCapturePolicy";
        _windowSelection.Children.Add(_targetPolicy);
        body.Children.Add(_windowSelection);
        body.Children.Add(_screenshotPolicy);
        Row(body, "Replay saves", "Start after the last replay saved in this recording session.", _onlyNewFootage);
        body.Children.Add(_replayRequests);
        Row(body, "Replay length", "Last 1–30 minutes; the cache uses disk storage.", _minutes);
        Row(body, "Video codec", "Only encoders that initialize on your GPU are offered.", _codec);
        body.Children.Add(_codecStatus);
        Row(body, "Output frame rate", "Configured FPS for saved video, not a live capture measurement.", _fps);
        Row(body, "Video bitrate", "5–100 Mbps. Higher values need more cache space.", _bitrate);
        Row(body, "Capture display", "−1 selects the primary display; 0–31 are adapter output indices.", _display);
        _resolution.Name = "NativeResolutionPolicy";
        Row(body, "Resolution", "Automatic for the selected capture source.", _resolution);
        return body;
    }
    StackPanel AudioPage()
    {
        var body = Page("Audio", "Apply changes to update recording.");
        Row(body, "System audio", "Record sound from one playback device.", _audio);
        Row(body, "Playback device", "F10 keeps this device when the Windows default changes.", _playback);
        if (_microphone != null)
        {
            Row(body, "Microphone", "Apply the device selection before enabling it.", _microphone);
        }
        _appliedTracks.Name = "AppliedAudioTracks";
        Row(
            body,
            "Audio tracks",
            "Separate tracks put system audio first and the microphone second. The microphone track stays silent when off.",
            new StackPanel { Spacing = 5, Children = { _audioTracks, _audioFormat, _appliedTracks, _trackWarning } });
        return body;
    }
    StackPanel ControlsPage()
    {
        var body = Page("Controls", "Global shortcuts remain available while another application has focus.");
        Row(body, "Save replay", "Save the buffered footage as an MP4.", _saveShortcut);
        Row(body, "Open overlay", "Open replay controls over desktop or borderless fullscreen apps.", _overlayShortcut);
        Row(
            body,
            "Take screenshot",
            "Save a PNG of the applied capture source. Window mode needs a visible, unambiguous target.",
            _screenshotShortcut);
        if (_microphone != null)
        {
            _microphoneShortcut.Name = "MicrophoneShortcut";
            Row(body, "Mute or unmute microphone", "Enable the microphone in Audio first.", _microphoneShortcut);
        }
        body.Children.Add(_startup);
        _startup.Margin = new Thickness(0, 24, 0, 0);
        return body;
    }
    StackPanel StoragePage()
    {
        var body = Page("Storage", "Saved clips and screenshots remain separate from the rolling cache.");
        StorageFolder(body, "Recordings", _clips);
        StorageFolder(body, "Screenshots", _screenshots);
        StorageFolder(body, "Replay cache", _cacheFolder);
        var budgetTitle = Ui.Label("Replay cache budget", 14, null, FontWeight.SemiBold);
        budgetTitle.Margin = new Thickness(0, 18, 0, 8);
        body.Children.Add(budgetTitle);
        AutomationProperties.SetName(_cacheBudget, "Replay cache budget in GB");
        AutomationProperties.SetHelpText(_cacheBudget, "Decimal gigabytes. Existing exact byte values are preserved.");
        var budgetRow = new Grid { ColumnDefinitions = new ColumnDefinitions("180,Auto"), ColumnSpacing = 10 };
        _cacheBudget.Padding = new Thickness(12, 8);
        _cacheBudget.MinHeight = 40;
        _cacheBudget.CornerRadius = new CornerRadius(8);
        _cacheBudget.Background = new SolidColorBrush(Color.Parse("#262626"));
        _cacheBudget.BorderBrush = new SolidColorBrush(Color.Parse("#686868"));
        budgetRow.Children.Add(_cacheBudget);
        var unit = Ui.Label("GB", 14, Ui.Muted);
        unit.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(unit, 1);
        budgetRow.Children.Add(unit);
        body.Children.Add(budgetRow);
        _budgetError.Name = "ReplayCacheBudgetError";
        body.Children.Add(_budgetError);
        _cacheUsage.Name = "ReplayCacheUsage";
        _cacheUsage.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(_cacheUsage);
        _outputDemandStatus.Name = "ReplayOutputDemandStatus";
        _outputDemandStatus.Margin = new Thickness(0, 6, 0, 0);
        _outputDemandStatus.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetName(_outputDemandStatus, "Replay storage status");
        body.Children.Add(_outputDemandStatus);
        body.Children.Add(
            Ui.Label(
                "Changing folders affects future work. Existing recordings, screenshots and retained cache files stay where they are.",
                12,
                Ui.Muted));
        var engine = Ui.Label("Recording engine", 15, null, FontWeight.SemiBold);
        engine.Margin = new Thickness(0, 26, 0, 6);
        body.Children.Add(engine);
        body.Children.Add(
            Ui.Label(
                "F10 uses only its approved, verified recording engine. Repair replaces missing or rejected engine files and preserves your preferences and saved media. An internet connection may be needed.",
                12,
                Ui.Muted));
        body.Children.Add(_engineStatus);
        var engineActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0)
        };
        engineActions.Children.Add(_recheckEngine);
        engineActions.Children.Add(_repairEngine);
        body.Children.Add(engineActions);
        return body;
    }
    void StorageFolder(StackPanel body, string title, TextBox text)
    {
        var label = Ui.Label(title + " folder", 14, null, FontWeight.SemiBold);
        label.Margin = new Thickness(0, 16, 0, 8);
        body.Children.Add(label);
        AutomationProperties.SetName(text, title + " folder");
        text.Padding = new Thickness(12, 8, 48, 8);
        text.MinHeight = 40;
        text.BorderThickness = new Thickness(0);
        text.Background = Brushes.Transparent;
        var grid = new Grid();
        grid.Children.Add(text);
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(
                "M245,110.64A16,16,0,0,0,232,104H216V88a16,16,0,0,0-16-16H130.67L102.94,51.2a16.14,16.14,0,0,0-9.6-3.2H40A16,16,0,0,0,24,64V208h0a8,8,0,0,0,8,8H211.1a8,8,0,0,0,7.59-5.47l28.49-85.47A16.05,16.05,0,0,0,245,110.64ZM93.34,64,123.2,86.4A8,8,0,0,0,128,88h72v16H69.77a16,16,0,0,0-15.18,10.94L40,158.7V64Z"),
            Fill = new SolidColorBrush(Color.Parse("#F2F2F2")),
            Stretch = Stretch.Uniform,
            Width = 20,
            Height = 20
        };
        var browse = new Button
        {
            Name = text.Name + "Picker",
            Content = icon,
            Width = 36,
            Height = 36,
            MinHeight = 36,
            Padding = new Thickness(8),
            Margin = new Thickness(0, 2, 2, 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent
        };
        AutomationProperties.SetName(browse, "Choose " + title.ToLowerInvariant() + " folder");
        ToolTip.SetTip(browse, "Choose " + title.ToLowerInvariant() + " folder");
        grid.Children.Add(browse);
        var message = Ui.Label("", 12, Ui.Warning);
        message.Name = text.Name + "Error";
        _folderErrors[text] = message;
        body.Children.Add(
            new Border
            {
                Child = grid,
                Background = new SolidColorBrush(Color.Parse("#262626")),
                BorderBrush = new SolidColorBrush(Color.Parse("#686868")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8)
            });
        body.Children.Add(message);
        browse.Click += async (_, _) =>
        {
            if (!ProfileEntry.Describe(_recorder).CanEdit || _recorder.Applying)
            {
                return;
            }
            try
            {
                string selected = await _selectFolder("Choose " + title.ToLowerInvariant() + " folder", text.Text);
                if (!ProfileEntry.Describe(_recorder).CanEdit || _recorder.Applying)
                {
                    return;
                }
                if (selected != null)
                {
                    ValidateFolder(selected);
                    text.Text = selected;
                }
            }
            catch (Exception ex)
            {
                message.Text = ex.Message;
            }
        };
    }
    async Task<string> PickFolderAsync(string title, string current)
    {
        var provider = TopLevel.GetTopLevel(this)?.StorageProvider ?? throw new IOException("Open Settings in a window to choose a folder.");
        var selected = await provider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                SuggestedStartLocation = await provider.TryGetFolderFromPathAsync(current)
            });
        return selected.Count == 0 ? null : selected[0].TryGetLocalPath() ?? throw new IOException("Choose a local filesystem folder.");
    }
    static void ValidateFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("Choose an absolute folder path.");
        }
        Path.GetFullPath(path);
    }
    void ClearStorageErrors()
    {
        foreach (var message in _folderErrors.Values)
        {
            message.Text = "";
        }
        _budgetError.Text = "";
    }
    void ResetEdits()
    {
        if (!ProfileEntry.Describe(_recorder).CanEdit || _recorder.Applying)
        {
            return;
        }
        _loadingStorage = true;
        LoadDraft(_recorder.Config);
        _startup.IsChecked = WindowsStartup.Enabled;
        _codec.SelectedItem = (_codec.ItemsSource as IEnumerable<EncoderOption>)?.FirstOrDefault(item => item.Codec == _recorder.Config.VideoCodec);
        ClearStorageErrors();
        _error.Text = "";
        _loadingStorage = false;
        UpdateSourceSummary();
        UpdateAudioSummary();
        UpdateState();
    }
    long StorageBudget()
    {
        if (!decimal.TryParse(
            _cacheBudget.Text,
            NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
            CultureInfo.CurrentCulture,
            out decimal gb)
            || gb <= 0 || gb > long.MaxValue / 1_000_000_000m || decimal.Truncate(gb * 1_000_000_000m) != gb * 1_000_000_000m)
        {
            throw new ArgumentException("Enter a positive budget in GB, with at most nine decimal places.");
        }
        return checked((long)(gb * 1_000_000_000m));
    }
    public void SelectPage(int index)
    {
        SelectedPage = index;
        _page.Content = _pages[index];
        for (int i = 0; i < _navigation.Count; i++)
        {
            bool selected = i == index;
            var button = _navigation[i];
            button.Background = selected ? Ui.Input : Brushes.Transparent;
            button.Foreground = selected ? Ui.Text : Ui.Muted;
            button.BorderBrush = selected ? Ui.Accent : Brushes.Transparent;
            button.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
            AutomationProperties.SetHelpText(button, selected ? "Current settings section." : "Open this settings section.");
        }
    }
    internal async Task ProbeAsync()
    {
        var entry = ProfileEntry.Describe(_recorder);
        if (!entry.CanEdit || _recorder.Applying || _recorder.Phase == CapturePhase.Recovering)
        {
            _error.Text = entry.Reason;
            return;
        }
        string selected = _codecDraft;
        _probing = true;
        _codec.ItemsSource = Array.Empty<EncoderOption>();
        _codec.SelectedItem = null;
        _capabilityContext = null;
        _probeInvalidated = false;
        string checkingContext = _recorder.EngineCapabilityContext;
        _codecStatus.Text = _engineStatus.Text = "Checking approved engine and GPU initialization…";
        UpdateState();
        try
        {
            var receipt = await _recorder.ProbeMediaAsync();
            var choices = receipt.Encoders;
            UpdateState();
            if (_probeInvalidated || checkingContext != _recorder.EngineCapabilityContext)
            {
                throw new IOException("Recording engine state changed during the check. Check again.");
            }
            _capabilityContext = _recorder.EngineCapabilityContext;
            var savedChoice = choices.FirstOrDefault(c => c.Codec == selected);
            bool retainUnavailable = selected == _recorder.Config.VideoCodec && savedChoice == null && choices.Length > 0 && _recorder.ProfileStatus.ActivationRequired && _recorder.ProfileStatus.RequiresCorrection && _recorder.ProfileStatus.CanWrite
                && !_recorder.ProfileStatus.Issues.Any(i => i.StartsWith("VideoCodec:", StringComparison.Ordinal));
            if (retainUnavailable)
            {
                savedChoice = new EncoderOption
                {
                    Codec = selected,
                    Name = selected.Replace("_nvenc", "").ToUpperInvariant() + " · saved preference, unavailable"
                };
            }
            _codec.ItemsSource = retainUnavailable ? choices.Append(savedChoice).ToArray() : choices;
            _codec.SelectedItem = savedChoice;
            _codecStatus.Text = choices.Length > 0 ? "Initialized: " + string.Join(" / ", choices.Select(c => c.Codec.Replace("_nvenc", "").ToUpperInvariant())) + ". Generated 256×256 frame at 30 FPS; other capture settings require their own checks." : "No GPU encoder initialized. Check the NVIDIA driver, then check again.";
            if (retainUnavailable)
            {
                _codecStatus.Text += " Corrections keep your unavailable saved codec; replay remains paused until you explicitly resume.";
            }
            else if (choices.Length > 0 && _codec.SelectedItem == null)
            {
                _codecStatus.Text += " Your " + selected.Replace("_nvenc", "").ToUpperInvariant() + " choice is unavailable. Check again or explicitly choose another codec.";
            }
            _engineStatus.Text = "Approved engine " + receipt.PackageVersion + " verified at " + receipt.CheckedUtc + ". " + _codecStatus.Text;
        }
        catch (Exception ex)
        {
            _codec.ItemsSource = Array.Empty<EncoderOption>();
            _codec.SelectedItem = null;
            _codecStatus.Text = _engineStatus.Text = ex.Message;
        }
        finally
        {
            _probing = false;
            UpdateState();
        }
    }
    internal async Task RepairEngineAsync()
    {
        if (_probing || _recorder.Applying || !ProfileEntry.Describe(_recorder).CanEdit || _recorder.Phase == CapturePhase.Recovering)
        {
            return;
        }
        _probing = true;
        _codec.ItemsSource = Array.Empty<EncoderOption>();
        _codec.SelectedItem = null;
        _codecStatus.Text = _engineStatus.Text = "Repairing recording engine…";
        _error.Text = "";
        UpdateState();
        try
        {
            await _recorder.RepairMediaAsync();
            await ProbeAsync();
        }
        catch (Exception ex)
        {
            _error.Text = _codecStatus.Text = _engineStatus.Text = ex.Message;
        }
        finally
        {
            _probing = false;
            UpdateState();
        }
    }
    public void UpdateState()
    {
        RefreshMicrophone();
        UpdateAppliedTracks();
        if (_probing && (!ProfileEntry.Describe(_recorder).CanEdit || _recorder.Applying || _recorder.Phase is CapturePhase.Recovering or CapturePhase.Reconnecting or CapturePhase.Unknown))
        {
            _probeInvalidated = true;
        }
        if (!_probing && _capabilityContext != null && (_capabilityContext != _recorder.EngineCapabilityContext || _recorder.Applying || _recorder.Phase is CapturePhase.Recovering or CapturePhase.Reconnecting or CapturePhase.Unknown))
        {
            _capabilityContext = null;
            _codec.ItemsSource = Array.Empty<EncoderOption>();
            _codec.SelectedItem = null;
            _codecStatus.Text = _engineStatus.Text = "Recording engine state changed. Check again before choosing a codec.";
        }
        _updating = true;
        _recording.IsChecked = !_recorder.Paused;
        _updating = false;
        var entry = ProfileEntry.Describe(_recorder);
        if (!_hasProfileDraft && entry.CanEdit)
        {
            LoadDraft(_recorder.Config);
            _hasProfileDraft = true;
            UpdateSourceSummary();
            UpdateAudioSummary();
        }
        if (entry.Kind != ProfileEntryKind.Unavailable)
        {
            _lastProfileHeading = entry.Heading;
        }
        _profileHeading.Text = entry.Kind == ProfileEntryKind.Unavailable ? _lastProfileHeading ?? entry.Heading : entry.Heading;
        _profileStatus.Text = entry.Reason;
        _profileStatus.IsVisible = true;
        _profileCard.IsVisible = entry.AttentionVisible;
        _reviewPreferences.IsVisible = entry.CanEdit;
        _reviewPreferences.IsEnabled = entry.CanEdit;
        _page.IsVisible = entry.CanEdit;
        foreach (var button in _navigation)
        {
            button.IsEnabled = entry.CanEdit;
        }
        var status = Ui.DescribeReplay(_recorder);
        _state.Text = entry.CanEdit ? status.Heading : "Recording status unavailable";
        _state.Foreground = entry.CanEdit && status.Healthy && _recorder.SaveRegistered ? Ui.Accent : Ui.Warning;
        _stateDetail.Text = entry.CanEdit ? status.Detail : "Recording readiness cannot be confirmed while this profile needs attention.";
        if (entry.CanEdit && (status.Healthy || status.Paused))
        {
            var playbackMetrics = _recorder.Metrics;
            if (playbackMetrics?.PlaybackFormatMismatch == true)
            {
                _stateDetail.Text += " Playback format incompatible. " + (status.Paused
                    ? "Choose a supported format before resuming."
                    : "Recording uses silence for system audio. Retrying the selected device.");
            }
            else if (playbackMetrics?.PlaybackUnavailable == true)
            {
                _stateDetail.Text += " Playback device unavailable. " + (status.Paused
                    ? "Check your device before resuming."
                    : "Recording continues with silence for system audio.");
            }
        }
        var requests = _recorder.ReplayRequests;
        if (!requests.SequenceEqual(_shownRequests))
        {
            _shownRequests = requests;
            _replayRequests.Children.Clear();
            if (requests.Length > 0)
            {
                int waiting = requests.Count(r => r.State == "Queued");
                _replayRequests.Children.Add(Ui.Label($"{waiting} of {ReplayCache.WaitingCapacity} waiting", 13, Ui.Muted));
            }
            foreach (var request in requests)
            {
                string when = request.RequestedUtc?.ToLocalTime().ToString("HH:mm:ss.fff") ?? request.RequestId.ToString("N")[..8];
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
                var details = Ui.Label($"{request.State} · {when}", 13, Ui.Muted);
                details.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(details);
                if (request.State is "Queued" or "Exporting")
                {
                    var cancel = Ui.Button("Cancel");
                    cancel.Foreground = Ui.Text;
                    cancel.Background = Ui.Input;
                    cancel.CornerRadius = new CornerRadius(6);
                    cancel.Padding = new Thickness(10, 4);
                    cancel.MinHeight = 28;
                    cancel.IsEnabled = !_pendingCancels.Contains(request.RequestId);
                    AutomationProperties.SetName(cancel, $"Cancel {request.State.ToLowerInvariant()} replay requested at {when}");
                    cancel.Click += async (_, _) =>
                    {
                        if (!_pendingCancels.Add(request.RequestId))
                        {
                            return;
                        }
                        cancel.IsEnabled = false;
                        try
                        {
                            await _recorder.CancelReplayAsync(request.RequestId);
                        }
                        catch (Exception ex)
                        {
                            _error.Text = $"Could not confirm cancellation for {when}. {ex.Message}";
                        }
                        finally
                        {
                            _pendingCancels.Remove(request.RequestId);
                            UpdateCancelButtons();
                        }
                    };
                    cancel.Tag = request.RequestId;
                    Grid.SetColumn(cancel, 1);
                    row.Children.Add(cancel);
                }
                _replayRequests.Children.Add(row);
            }
        }
        _quickSave.IsEnabled = status.CanSave && CanUseCaptureActions();
        _quickScreenshot.IsEnabled = CanUseCaptureActions() && !_recorder.ScreenshotInProgress;
        _apply.IsEnabled = entry.CanEdit && !_probing && _codec.SelectedItem != null && !_recorder.Applying;
        _codec.IsEnabled = entry.CanEdit && !_probing && !_recorder.Applying;
        _recheckEngine.IsEnabled = _repairEngine.IsEnabled = entry.CanEdit && !_probing && !_recorder.Applying && _recorder.Phase != CapturePhase.Recovering;
        _repairEngine.Content = _recorder.Applying ? "Working…" : "Repair recording engine";
        _apply.Content = _recorder.Applying ? "Applying…" : "Apply changes";
        _recording.IsEnabled = entry.CanEdit && !_recorder.Applying && _recorder.ProfileStatus?.RequiresCorrection == false;
        if (_reset != null)
        {
            _reset.IsEnabled = entry.CanEdit && !_recorder.Applying;
        }
        var metrics = _recorder.Metrics;
        if (_cacheUsage != null)
        {
            bool cacheKnown = metrics?.CacheBytes >= 0 && !string.IsNullOrEmpty(metrics.CacheBytesObservedUtc);
            _cacheUsage.Text = cacheKnown ? "Cache used (last checked): " + (metrics.CacheBytes / 1_000_000_000m).ToString("0.###", CultureInfo.CurrentCulture) + " GB" : "Cache used: unavailable";
            ToolTip.SetTip(_cacheUsage, cacheKnown ? "Last checked: " + metrics.CacheBytesObservedUtc : null);
        }
        bool known = metrics != null && _recorder.Phase is not (CapturePhase.Unknown or CapturePhase.Reconnecting);
        _outputDemandStatus.Text = !known ? "Replay output estimate: unavailable." : metrics.ReplayOutputDemandKind switch
        {
            "CalibratedEstimate" => "Replay output estimate: calibrated for the last replay selection.",
            "SourceBound" => "Replay output estimate: verified for the last replay selection.",
            _ => "Replay output estimate: unmeasured. " + (metrics.ReplayOutputDemandReason ?? "No qualified estimate is available.")
        };
        if (known && !string.IsNullOrEmpty(metrics.ReplayStorageError))
        {
            _outputDemandStatus.Text += Environment.NewLine + metrics.ReplayStorageError;
        }
        if (known && metrics.ReplayStorageSafetyHeld)
        {
            _outputDemandStatus.Text += Environment.NewLine + "Recording stopped for storage. " + metrics.ReplayStorageSafetyReason
            + " Use Resume after the storage checks pass.";
        }
        else if (known && metrics.ReplayStorageSafetyWarning)
        {
            _outputDemandStatus.Text += Environment.NewLine + "Low storage. " + metrics.ReplayStorageSafetyReason;
        }
        else if (known && metrics.ReplayStorageSafetyKind == "Unmeasured")
        {
            _outputDemandStatus.Text += Environment.NewLine + "Capture growth: unmeasured.";
        }
        _outputDemandStatus.Foreground = known && (!string.IsNullOrEmpty(metrics.ReplayStorageError)
            || metrics.ReplayStorageSafetyHeld || metrics.ReplayStorageSafetyWarning) ? Ui.Warning : Ui.Muted;
    }
    internal void ClearWindowChoice()
    {
        _window.ItemsSource = null;
        foreach (var item in _windowChoices)
        {
            item.Dispose();
        }
        _windowChoices.Clear();
    }

    internal void LoadWindowChoices(IEnumerable<WindowCaptureChoice> choices)
    {
        ClearWindowChoice();
        foreach (var choice in choices)
        {
            _windowChoices.Add(new WindowPickerItem(choice));
        }
        _window.ItemsSource = _windowChoices;
        UpdateSourceSummary();
    }

    void RefreshWindows()
    {
        if (!ProfileEntry.Describe(_recorder).CanEdit)
        {
            return;
        }
        try
        {
            LoadWindowChoices(WindowCaptureTarget.List());
        }
        catch (Exception ex)
        {
            ClearWindowChoice();
            _error.Text = "Windows could not be listed: " + ex.Message;
        }
    }
    void UpdateSourceSummary()
    {
        bool selectedWindow = _captureMode.SelectedIndex == 1;
        _display.IsEnabled = !selectedWindow;
        _windowSelection.IsVisible = selectedWindow;
        _resolution.Text = selectedWindow ? "Initial client area · fit on resize" : "Native · no resizing";
        _targetPolicy.Text = _window.SelectedItem is WindowPickerItem ? "Apply to record only this window. Restoring it starts a fresh buffer."
            : string.IsNullOrEmpty(_selectedExecutable) ? "Choose a window and apply changes. F10 will never switch to the desktop."
            : "Saved app · " + Path.GetFileNameWithoutExtension(_selectedExecutable) + ". Choose a window again after it closes or the recorder restarts.";
        _screenshotPolicy.Text = selectedWindow ? "Experimental window capture. System audio includes all sound on the selected playback device."
            : "Monitor capture can interrupt NVIDIA Instant Replay when F10 controls are shown on this PC.";
    }
    void UpdateAudioSummary()
    {
        bool enabled = _audio.IsChecked == true;
        _audioTracks.IsEnabled = enabled && _recorder is WorkerRecorder;
        _trackWarning.IsVisible = enabled && _audioTracks.SelectedIndex == 1;
        _audioFormat.Text = !enabled ? "Off · no audio track" : "AAC · stereo · 48 kHz · 192 kbps" +
            (_audioTracks.SelectedIndex == 1 ? " per track" : "");
        _playback.Enable(enabled);
        Estimate();
    }
    void UpdateAppliedTracks()
    {
        var saved = _recorder.Config;
        _appliedTracks.Text = !ProfileEntry.HasUsableConfig(saved) ? "No applied profile" :
            !saved.SystemAudio ? "Applied · no audio track" : saved.AudioTracks == "separate"
                ? "Applied · two separate tracks" : "Applied · one mixed track";
    }
    void Estimate()
    {
        decimal audioMbps = _audio.IsChecked != true ? 0 : _audioTracks.SelectedIndex == 1 ? 0.384m : 0.192m;
        decimal megabytes = ((_minutes.Value ?? 5) * 60 + 10) * ((_bitrate.Value ?? 20) + audioMbps) / 8;
        _estimate.Text = "Estimated cache ≈ " + megabytes.ToString("0") + " MB";
    }
    void UpdateCancelButtons()
    {
        foreach (var row in _replayRequests.Children.OfType<Grid>())
        {
            foreach (var button in row.Children.OfType<Button>())
            {
                if (button.Tag is Guid id)
                {
                    button.IsEnabled = !_pendingCancels.Contains(id);
                }
            }
        }
    }

    internal async Task<bool> ApplyAsync()
    {
        var entry = ProfileEntry.Describe(_recorder);
        if (!entry.CanEdit || _recorder.Applying)
        {
            _error.Text = entry.Reason;
            return false;
        }
        try
        {
            if (_probing || _codec.SelectedItem is not EncoderOption chosen)
            {
                throw new InvalidOperationException("Wait for an available GPU encoder.");
            }
            ClearStorageErrors();
            foreach (var field in new[] { _clips, _screenshots, _cacheFolder })
            {
                try
                {
                    ValidateFolder(field.Text);
                }
                catch (Exception ex)
                {
                    _folderErrors[field].Text = ex.Message;
                    throw;
                }
            }
            long budget;
            try
            {
                budget = StorageBudget();
            }
            catch (Exception ex)
            {
                _budgetError.Text = ex.Message;
                throw;
            }
            var next = new Settings
            {
                CaptureMode = _captureMode.SelectedIndex == 1 ? "window" : "monitor",
                WindowExecutable = _selectedExecutable,
                WindowClass = _selectedClass,
                ReplayMinutes = (int)(_minutes.Value ?? 5),
                OnlyNewFootage = _onlyNewFootage.IsChecked == true,
                BitrateMbps = (int)(_bitrate.Value ?? 20),
                DisplayIndex = (int)(_display.Value ?? -1),
                FramesPerSecond = (int)_fps.SelectedItem,
                VideoCodec = chosen.Codec,
                SystemAudio = _audio.IsChecked == true,
                OutputDirectory = _clips.Text,
                ScreenshotDirectory = _screenshots.Text,
                SaveKey = _saveShortcut.Key,
                SaveModifiers = _saveShortcut.Modifiers,
                OverlayKey = _overlayShortcut.Key,
                OverlayModifiers = _overlayShortcut.Modifiers,
                ScreenshotKey = _screenshotShortcut.Key,
                ScreenshotModifiers = _screenshotShortcut.Modifiers
            };
            _playback.Store(next);
            next.AudioTracks = _audioTracks.SelectedIndex == 1 ? "separate" : "mixed";
            MicrophoneChoice.From(_recorder.Config, _recorder.ProfileStatus.RequiresCorrection).Store(next);
            next.ReplayCacheBudgetBytes = budget;
            next.ReplayCacheDirectory = string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(_cacheFolder.Text)),
                Path.TrimEndingDirectorySeparator(ReplayCacheLocations.Default(_recorder.DataDirectory)),
                StringComparison.OrdinalIgnoreCase) ? "" : _cacheFolder.Text;
            if ((_minutes.Value ?? 5) * 60m * (_bitrate.Value ?? 20) * 1_000_000 / 8 > budget)
            {
                _budgetError.Text = "This budget cannot hold even the selected video history. Increase it or change replay length/bitrate.";
                throw new ArgumentException(_budgetError.Text);
            }
            WindowSelection selection = null;
            if (next.CaptureMode == "window" && _window.SelectedItem is WindowPickerItem item)
            {
                selection = item.Selection;
                next.WindowExecutable = item.Choice.Executable;
                next.WindowClass = item.Choice.ClassName;
            }
            else if (next.CaptureMode == "window" && _recorder.Config.CaptureMode != "window")
            {
                throw new IOException("Refresh windows and choose a window before applying.");
            }
            next.Validate();
            _error.Text = "";
            CaptureVisibility.Configure(null);
            if (_microphone?.Pending == true && _recorder is WorkerRecorder worker)
            {
                if (_microphoneBusy || !_microphone.IsEnabled || selection != null)
                {
                    throw new InvalidOperationException("Check the microphone selection before applying.");
                }
                next.MicrophoneEndpointId = _microphone.SelectedId;
                await worker.ApplyMicrophoneAsync(next, _startup.IsChecked == true, _microphone.Revision);
                MicrophoneChoice.From(worker.Config).Store(next);
                RefreshMicrophone(reset: true);
            }
            else
            {
                await _recorder.ApplyAsync(next, _startup.IsChecked == true, selection);
            }
            CaptureVisibility.Configure(_recorder.Config, _recorder.CaptureModeKnown);
            _selectedExecutable = next.WindowExecutable;
            _selectedClass = next.WindowClass;
            ClearWindowChoice();
            UpdateSourceSummary();
            Submitted = next;
            CloseRequested?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            CaptureVisibility.Configure(_recorder.Config, _recorder.CaptureModeKnown);
            _error.Text = ex.Message;
            if (ex.Message.Contains("budget", StringComparison.OrdinalIgnoreCase))
            {
                _budgetError.Text = ex.Message;
            }
            else if (ex.Message.Contains("cache", StringComparison.OrdinalIgnoreCase))
            {
                _folderErrors[_cacheFolder].Text = ex.Message;
            }
            return false;
        }
    }
}

internal sealed class ShortcutEditor : StackPanel
{
    readonly ComboBox _key;
    readonly CheckBox _ctrl, _alt, _shift;
    readonly bool _letters;
    public int Key => _key.SelectedIndex < 12 ? 112 + _key.SelectedIndex : 65 + _key.SelectedIndex - 12;
    public int Modifiers => (_ctrl.IsChecked == true ? 2 : 0) | (_alt.IsChecked == true ? 1 : 0) | (_shift.IsChecked == true ? 4 : 0);
    public ShortcutEditor(string name, bool allowLetters)
    {
        _letters = allowLetters;
        Spacing = 7;
        _key = new ComboBox
        {
            Name = name + "Key",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = Enumerable.Range(1, 12).Select(i => "F" + i).Concat(allowLetters ? Enumerable.Range(65, 26).Select(i => ((char)i).ToString()) : []).ToArray()
        };
        Children.Add(_key);
        var modifiers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        _ctrl = new CheckBox { Content = "Ctrl", Name = name + "Ctrl" };
        _alt = new CheckBox { Content = "Alt", Name = name + "Alt" };
        _shift = new CheckBox { Content = "Shift", Name = name + "Shift" };
        modifiers.Children.Add(_ctrl);
        modifiers.Children.Add(_alt);
        modifiers.Children.Add(_shift);
        Children.Add(modifiers);
    }
    public void Load(int virtualKey, int modifiers)
    {
        _key.SelectedIndex = virtualKey >= 112 ? virtualKey - 112 : _letters ? virtualKey - 65 + 12 : 0;
        _ctrl.IsChecked = (modifiers & 2) != 0;
        _alt.IsChecked = (modifiers & 1) != 0;
        _shift.IsChecked = (modifiers & 4) != 0;
    }
}
