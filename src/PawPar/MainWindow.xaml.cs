using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using PawPar.Models;
using PawPar.Services;

namespace PawPar;

public partial class MainWindow : Window
{
    private enum BannerKind
    {
        Success,
        Warning,
        Error,
        Info
    }

    private sealed record RepairCleanupContext(
        string Directory,
        string Par2Path,
        HashSet<string> ExistingBackups,
        bool DeleteBackups,
        bool DeleteVolumes,
        bool UseRecycleBin);

    private readonly AppSettings _settings;
    private readonly ObservableCollection<TargetEntry> _entries = new();
    private readonly ObservableCollection<VerifyTargetEntry> _verifyTargets = new();
    private readonly ObservableCollection<QueueTask> _queue = new();
    private readonly Par2Runner _runner = new();
    private CancellationTokenSource? _cts;
    private bool _running;
    private bool _queueLoopActive;
    private bool _initializing;
    private bool _settingOutputPath;
    private bool _outputPathEdited;
    private bool _syncingNumbers;
    private int _runGeneration;
    private int _activeRunGeneration;
    private int _mode;
    private string _lastPar2Path = "";
    private string _backendVersion = "";
    private int _uniformRecoveryIndex;
    private bool _syncingRecoveryFiles;
    private int _entriesVersion;
    private int _scannedEntriesVersion = -1;
    private List<SourceFileItem> _scannedSources = new();

    private bool IsBusy => _running || _queueLoopActive;

    public MainWindow(AppSettings settings, string[]? initialPaths = null)
    {
        _settings = settings;
        _initializing = true;
        InitializeComponent();

        FileListView.ItemsSource = _entries;
        VerifyTargetListView.ItemsSource = _verifyTargets;
        QueueListView.ItemsSource = _queue;
        _entries.CollectionChanged += (_, _) => _entriesVersion++;

        ThemeCombo.SelectedIndex = ThemeManager.Current switch
        {
            AppTheme.Light => 1,
            AppTheme.Dark => 2,
            _ => 0
        };
        LanguageCombo.SelectedIndex = Loc.IsEnglish ? 1 : 0;
        AddRecoveryFileOptions(RecoveryFilesCombo);
        AddRecoveryFileOptions(DefaultRecoveryFilesCombo);

        var initialRedundancy = Math.Clamp(_settings.Redundancy, 1, 100);
        var initialBlockSize = Math.Clamp(_settings.BlockSizeIndex, 0, BlockSizeCombo.Items.Count - 1);
        var initialRecoveryFileIndex = _settings.RecoveryFileCount is >= 1 and <= 31
            ? _settings.RecoveryFileCount
            : 0;

        RedundancyBox.Text = initialRedundancy.ToString();
        RedundancySlider.Value = initialRedundancy;
        BlockSizeCombo.SelectedIndex = initialBlockSize;
        _uniformRecoveryIndex = initialRecoveryFileIndex;
        RecoveryFilesCombo.SelectedIndex = 0;
        SizingCombo.SelectedIndex = 0;
        PercentModeRadio.IsChecked = true;
        BaseDirBox.TextChanged += (_, _) => UpdateEstimate();

        DefaultRedundancyBox.Text = initialRedundancy.ToString();
        DefaultBlockSizeCombo.SelectedIndex = initialBlockSize;
        DefaultRecoveryFilesCombo.SelectedIndex = initialRecoveryFileIndex;
        CleanupBackupsCheck.IsChecked = _settings.CleanupBackups;
        CleanupVolumesCheck.IsChecked = _settings.CleanupRecoveryVolumes;
        CleanupRecycleCheck.IsChecked = _settings.CleanupUseRecycleBin;
        VerifyAutoRepairCheck.IsChecked = _settings.VerifyAutoRepair;
        VerifyAfterRepairCheck.IsChecked = _settings.VerifyAfterRepair;

        ThemeManager.EffectiveThemeChanged += ThemeManager_EffectiveThemeChanged;

        CreateNav.IsChecked = true;
        _initializing = false;
        RefreshCreateSummary();
        RefreshVerifyTargets();
        UpdateQueueControls();
        UpdateQueueNavText();

        if (initialPaths is { Length: > 0 })
        {
            var existing = initialPaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
            if (existing.Length > 0)
            {
                AddPaths(existing);
            }
        }
    }

    // ---------- Window lifecycle ----------

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;

        // Fit the default window inside the work area (DPI and taskbar aware).
        var workArea = DwmHelper.GetWorkAreaInDips(hwnd);
        Width = Math.Min(1220, Math.Max(MinWidth, workArea.Width - 24));
        Height = Math.Min(760, Math.Max(MinHeight, workArea.Height - 24));
        Left = workArea.Left + (workArea.Width - Width) / 2;
        Top = workArea.Top + (workArea.Height - Height) / 2;

        DwmHelper.ApplyTheme(this, ThemeManager.IsDark);
        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmSettingChange = 0x001A;
        if (msg == WmSettingChange && ThemeManager.Current == AppTheme.System)
        {
            Dispatcher.BeginInvoke(new Action(ThemeManager.Refresh));
        }

        return IntPtr.Zero;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _initializing = false;
        _backendVersion = await BackendLocator.GetVersionAsync() ?? "";
        UpdateBackendInfo();
    }

    private void UpdateBackendInfo()
    {
        if (string.IsNullOrWhiteSpace(_backendVersion))
        {
            BackendInfoText.Text = Loc.T("L.BackendMissing");
        }
        else
        {
            BackendInfoText.Text = Loc.T("L.BackendPrefix") +
                _backendVersion.Replace(" version ", " v", StringComparison.OrdinalIgnoreCase);
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var pendingCount = _queue.Count(t => t.State == QueueTaskState.Pending);
        if (pendingCount > 0)
        {
            var choice = MessageBox.Show(
                this,
                Loc.T("L.ConfirmExitPending", pendingCount),
                Loc.T("L.ConfirmExitTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (choice != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }

        _settings.Theme = ThemeManager.Current.ToString();
        _settings.Language = Loc.Language;
        SettingsService.Save(_settings);

        ThemeManager.EffectiveThemeChanged -= ThemeManager_EffectiveThemeChanged;

        if (_running)
        {
            try
            {
                _cts?.Cancel();
            }
            catch
            {
                // Ignore.
            }
        }
    }

    // ---------- Theme ----------

    private void ThemeManager_EffectiveThemeChanged(bool dark)
    {
        Dispatcher.BeginInvoke(new Action(() => DwmHelper.ApplyTheme(this, dark)));
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        var theme = ThemeCombo.SelectedIndex switch
        {
            1 => AppTheme.Light,
            2 => AppTheme.Dark,
            _ => AppTheme.System
        };

        _settings.Theme = theme.ToString();
        ThemeManager.Apply(theme);
        SettingsService.Save(_settings);
    }

    // ---------- Language & settings page ----------

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || LanguageCombo is null)
        {
            return;
        }

        var language = LanguageCombo.SelectedIndex == 1 ? Loc.English : Loc.Chinese;
        if (string.Equals(language, Loc.Language, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _settings.Language = language;
        Loc.Apply(language);
        SettingsService.Save(_settings);
        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        HideAllBanners();
        QueueResultView.RefreshLanguage();
        foreach (var task in _queue)
        {
            task.RefreshText();
        }

        UpdateQueueNavText();
        UpdateBackendInfo();
        UpdateEstimate();
        if (!_running)
        {
            StatusText.Text = Loc.T("L.StatusReady");
        }

        SetLogVisible(LogPanel.Visibility == Visibility.Visible);
    }

    private void SettingsDefaults_Changed(object? sender, RoutedEventArgs e)
    {
        if (_initializing || DefaultRedundancyBox is null)
        {
            return;
        }

        var changed = false;

        if (int.TryParse(DefaultRedundancyBox.Text.Trim(), out var redundancy) && redundancy is >= 1 and <= 100)
        {
            if (_settings.Redundancy != redundancy)
            {
                _settings.Redundancy = redundancy;
                changed = true;
            }
        }

        if (DefaultBlockSizeCombo.SelectedIndex >= 0 && _settings.BlockSizeIndex != DefaultBlockSizeCombo.SelectedIndex)
        {
            _settings.BlockSizeIndex = DefaultBlockSizeCombo.SelectedIndex;
            changed = true;
        }

        var recoverySelection = DefaultRecoveryFilesCombo.SelectedIndex is >= 1 and <= 31
            ? DefaultRecoveryFilesCombo.SelectedIndex
            : 0;
        if (_settings.RecoveryFileCount != recoverySelection)
        {
            _settings.RecoveryFileCount = recoverySelection;
            changed = true;
        }

        if (changed)
        {
            SettingsService.Save(_settings);
            ApplyDefaultsToCreatePage();
        }
    }

    private void ApplyDefaultsToCreatePage()
    {
        var wasInitializing = _initializing;
        _initializing = true;
        _syncingNumbers = true;

        var redundancy = Math.Clamp(_settings.Redundancy, 1, 100);
        RedundancyBox.Text = redundancy.ToString();
        RedundancySlider.Value = redundancy;
        BlockSizeCombo.SelectedIndex = Math.Clamp(_settings.BlockSizeIndex, 0, BlockSizeCombo.Items.Count - 1);
        _uniformRecoveryIndex = _settings.RecoveryFileCount is >= 1 and <= 31
            ? _settings.RecoveryFileCount
            : 0;
        if (SizingCombo.SelectedIndex == 1)
        {
            _syncingRecoveryFiles = true;
            RecoveryFilesCombo.SelectedIndex = _uniformRecoveryIndex;
            _syncingRecoveryFiles = false;
        }

        _syncingNumbers = false;
        _initializing = wasInitializing;
        UpdateEstimate();
    }

    private void SettingsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing || CleanupBackupsCheck is null)
        {
            return;
        }

        _settings.CleanupBackups = CleanupBackupsCheck.IsChecked == true;
        _settings.CleanupRecoveryVolumes = CleanupVolumesCheck.IsChecked == true;
        _settings.CleanupUseRecycleBin = CleanupRecycleCheck.IsChecked == true;
        SettingsService.Save(_settings);
    }

    private void VerifyAutoRepairCheck_Changed(object? sender, RoutedEventArgs e)
    {
        if (_initializing || VerifyAutoRepairCheck is null)
        {
            return;
        }

        var value = VerifyAutoRepairCheck.IsChecked == true;
        if (_settings.VerifyAutoRepair == value)
        {
            return;
        }

        _settings.VerifyAutoRepair = value;
        SettingsService.Save(_settings);
    }

    private void VerifyAfterRepairCheck_Changed(object? sender, RoutedEventArgs e)
    {
        if (_initializing || VerifyAfterRepairCheck is null)
        {
            return;
        }

        var value = VerifyAfterRepairCheck.IsChecked == true;
        if (_settings.VerifyAfterRepair == value)
        {
            return;
        }

        _settings.VerifyAfterRepair = value;
        SettingsService.Save(_settings);
    }

    // ---------- Navigation ----------

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (CreatePanel is null)
        {
            return;
        }

        _mode = CreateNav.IsChecked == true ? 0
            : VerifyNav.IsChecked == true ? 1
            : QueueNav.IsChecked == true ? 2
            : 3;
        CreatePanel.Visibility = _mode == 0 ? Visibility.Visible : Visibility.Collapsed;
        VerifyPanel.Visibility = _mode == 1 ? Visibility.Visible : Visibility.Collapsed;
        QueuePanel.Visibility = _mode == 2 ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = _mode == 3 ? Visibility.Visible : Visibility.Collapsed;
        if (_mode == 3)
        {
            HideDragOverlay();
        }
        else if (_mode == 2)
        {
            ShowSelectedQueueDetail();
        }

        if (DragOverlay.Visibility == Visibility.Visible)
        {
            UpdateDragOverlayText();
        }
    }

    // ---------- Keyboard shortcuts ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        var ctrl = modifiers.HasFlag(ModifierKeys.Control);
        var shift = modifiers.HasFlag(ModifierKeys.Shift);
        var alt = modifiers.HasFlag(ModifierKeys.Alt);

        if (key == Key.Escape && _running)
        {
            CancelButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (alt)
        {
            return;
        }

        if (ctrl && key is >= Key.D1 and <= Key.D4)
        {
            var target = key switch
            {
                Key.D1 => CreateNav,
                Key.D2 => VerifyNav,
                Key.D3 => QueueNav,
                _ => SettingsNav
            };
            if (target.IsEnabled)
            {
                target.IsChecked = true;
            }

            e.Handled = true;
            return;
        }

        if (key == Key.F5)
        {
            if (_running)
            {
                return;
            }

            e.Handled = true;
            switch (_mode)
            {
                case 0:
                    CreateRunButton_Click(this, new RoutedEventArgs());
                    break;
                case 1:
                    VerifyRunButton_Click(this, new RoutedEventArgs());
                    break;
                case 2:
                    if (StartQueueButton.IsEnabled)
                    {
                        StartQueueButton_Click(this, new RoutedEventArgs());
                    }

                    break;
            }

            return;
        }

        if (ctrl && key == Key.O)
        {
            if (_running)
            {
                return;
            }

            e.Handled = true;
            if (shift)
            {
                switch (_mode)
                {
                    case 0:
                        AddFolderButton_Click(this, new RoutedEventArgs());
                        break;
                    case 1:
                        VerifyAddFolderButton_Click(this, new RoutedEventArgs());
                        break;
                }
            }
            else
            {
                switch (_mode)
                {
                    case 0:
                        AddFilesButton_Click(this, new RoutedEventArgs());
                        break;
                    case 1:
                        VerifyAddFilesButton_Click(this, new RoutedEventArgs());
                        break;
                }
            }

            return;
        }

        if (key == Key.Delete && !_running && Keyboard.FocusedElement is not TextBoxBase)
        {
            if (_mode == 0 && FileListView.IsKeyboardFocusWithin)
            {
                RemoveButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (_mode == 1 && VerifyTargetListView.IsKeyboardFocusWithin)
            {
                VerifyRemoveButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (_mode == 2 && QueueListView.IsKeyboardFocusWithin)
            {
                RemoveQueueButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
        }
    }

    // ---------- Drag & drop ----------

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (!_running && (_mode == 0 || _mode == 1) && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            ShowDragOverlay();
        }
        else
        {
            e.Effects = DragDropEffects.None;
            HideDragOverlay();
        }

        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        HideDragOverlay();
    }

    private void UpdateDragOverlayText()
    {
        if (DragOverlayText is null)
        {
            return;
        }

        DragOverlayText.Text = _mode == 0 ? Loc.T("L.DragCreate") : Loc.T("L.DragVerify");
    }

    private void ShowDragOverlay()
    {
        if (DragOverlay is null || DragOverlayText is null)
        {
            return;
        }

        UpdateDragOverlayText();
        DragOverlay.Visibility = Visibility.Visible;
    }

    private void HideDragOverlay()
    {
        if (DragOverlay is not null)
        {
            DragOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        HideDragOverlay();
        if (_running || (_mode != 0 && _mode != 1))
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
        {
            return;
        }

        if (_mode == 0)
        {
            AddPaths(paths);
        }
        else
        {
            HideBanner(VerifyBanner);
            if (AddVerifyPaths(paths) == 0)
            {
                ShowBanner(VerifyBanner, VerifyBannerText, BannerKind.Warning, Loc.T("L.WarnNoPar2InDrop"));
            }
        }
    }

    private static readonly Regex VolumeNameRegex = new(@"\.vol\d+[+-]\d+$", RegexOptions.IgnoreCase);

    private static bool IsVolumePar2(string path) =>
        VolumeNameRegex.IsMatch(Path.GetFileNameWithoutExtension(path));

    private static List<string> FindMainPar2InFolder(string folder)
    {
        var result = new List<string>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.par2", SearchOption.TopDirectoryOnly))
            {
                if (!IsVolumePar2(file))
                {
                    result.Add(file);
                }
            }
        }
        catch
        {
            // Ignore unreadable folders.
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    // ---------- Create page: file list ----------

    private void AddPaths(IEnumerable<string> paths)
    {
        var changed = false;

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                var fullFolder = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (_entries.Any(x => string.Equals(x.FullPath, fullFolder, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                _entries.Add(new TargetEntry
                {
                    FullPath = fullFolder,
                    IsFolder = true,
                    SizeBytes = GetFolderSize(fullFolder)
                });
                changed = true;
            }
            else if (File.Exists(path))
            {
                var fullPath = Path.GetFullPath(path);
                if (_entries.Any(x => string.Equals(x.FullPath, fullPath, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                long size = 0;
                try
                {
                    size = new FileInfo(fullPath).Length;
                }
                catch
                {
                    // Size is only informational.
                }

                _entries.Add(new TargetEntry
                {
                    FullPath = fullPath,
                    IsFolder = false,
                    SizeBytes = size
                });
                changed = true;
            }
        }

        if (changed && !_outputPathEdited)
        {
            ApplyDefaultOutputPath();
        }

        RefreshCreateSummary();
    }

    private static long GetFolderSize(string folder)
    {
        try
        {
            long total = 0;
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch
                {
                    // Skip inaccessible files.
                }
            }

            return total;
        }
        catch
        {
            return 0;
        }
    }

    private void ApplyDefaultOutputPath()
    {
        if (_entries.Count == 0)
        {
            return;
        }

        var first = _entries[0];
        string? directory;
        string baseName;

        if (first.IsFolder)
        {
            directory = Path.GetDirectoryName(first.FullPath);
            baseName = new DirectoryInfo(first.FullPath).Name;
            if (string.IsNullOrEmpty(baseName))
            {
                baseName = "recovery";
            }
        }
        else
        {
            directory = Path.GetDirectoryName(first.FullPath);
            baseName = Path.GetFileNameWithoutExtension(first.FullPath);
        }

        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        _settingOutputPath = true;
        OutputPathBox.Text = Path.Combine(directory, baseName + ".par2");
        _settingOutputPath = false;
        _outputPathEdited = false;
    }

    private void UpdateEmptyState()
    {
        if (EmptyHint is null)
        {
            return;
        }

        EmptyHint.Visibility = _entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_running)
        {
            RemoveButton.IsEnabled = _entries.Count > 0;
            ClearButton.IsEnabled = _entries.Count > 0;
        }
    }

    private void RefreshCreateSummary()
    {
        UpdateEmptyState();
        UpdateEstimate();
    }

    private void AddFilesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.T("L.DialogSelectFiles"),
            Multiselect = true,
            CheckFileExists = true
        };

        if (Directory.Exists(_settings.LastDirectory))
        {
            dialog.InitialDirectory = _settings.LastDirectory;
        }

        if (dialog.ShowDialog(this) == true)
        {
            AddPaths(dialog.FileNames);
            var dir = Path.GetDirectoryName(dialog.FileNames[0]);
            if (!string.IsNullOrEmpty(dir))
            {
                _settings.LastDirectory = dir;
            }
        }
    }

    private void AddFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.T("L.DialogSelectFolder"),
            Multiselect = false
        };

        if (Directory.Exists(_settings.LastDirectory))
        {
            dialog.InitialDirectory = _settings.LastDirectory;
        }

        if (dialog.ShowDialog(this) == true && !string.IsNullOrEmpty(dialog.FolderName))
        {
            AddPaths(new[] { dialog.FolderName });
            _settings.LastDirectory = dialog.FolderName;
        }
    }

    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = FileListView.SelectedItems.Cast<TargetEntry>().ToList();
        if (selected.Count == 0)
        {
            return;
        }

        foreach (var entry in selected)
        {
            _entries.Remove(entry);
        }

        if (_entries.Count == 0)
        {
            _settingOutputPath = true;
            OutputPathBox.Text = "";
            _settingOutputPath = false;
            _outputPathEdited = false;
        }
        else if (!_outputPathEdited)
        {
            ApplyDefaultOutputPath();
        }

        RefreshCreateSummary();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        _entries.Clear();
        _settingOutputPath = true;
        OutputPathBox.Text = "";
        _settingOutputPath = false;
        _outputPathEdited = false;
        RefreshCreateSummary();
    }

    private void OutputPathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingOutputPath)
        {
            _outputPathEdited = true;
        }

        if (EstimateText is not null)
        {
            UpdateEstimate();
        }
    }

    private void BrowseOutputButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = Loc.T("L.DialogSavePar2"),
            Filter = Loc.T("L.FilterPar2"),
            DefaultExt = ".par2",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = Path.GetFileName(OutputPathBox.Text).Trim()
        };

        if (string.IsNullOrEmpty(dialog.FileName) || dialog.FileName == ".par2")
        {
            dialog.FileName = "recovery.par2";
        }

        var currentDir = Path.GetDirectoryName(OutputPathBox.Text.Trim().Trim('"'));
        if (!string.IsNullOrEmpty(currentDir) && Directory.Exists(currentDir))
        {
            dialog.InitialDirectory = currentDir;
        }
        else if (Directory.Exists(_settings.LastDirectory))
        {
            dialog.InitialDirectory = _settings.LastDirectory;
        }

        if (dialog.ShowDialog(this) == true)
        {
            OutputPathBox.Text = dialog.FileName;
            _outputPathEdited = true;
        }
    }

    // ---------- Create page: options & estimate ----------

    private void RedundancyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingNumbers || RedundancySlider is null)
        {
            return;
        }

        if (int.TryParse(RedundancyBox.Text.Trim(), out var value) && value is >= 1 and <= 100)
        {
            if (Math.Abs(RedundancySlider.Value - value) > 0.01)
            {
                _syncingNumbers = true;
                RedundancySlider.Value = value;
                _syncingNumbers = false;
            }
        }

        UpdateEstimate();
    }

    private void RedundancySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing || _syncingNumbers || RedundancyBox is null)
        {
            return;
        }

        var value = (int)Math.Round(RedundancySlider.Value);
        _syncingNumbers = true;
        RedundancyBox.Text = value.ToString();
        _syncingNumbers = false;
        UpdateEstimate();
    }

    private void RedundancyPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var value))
        {
            RedundancyBox.Text = value.ToString();
            UpdateEstimate();
        }
    }

    private void RecoveryBlocksBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (EstimateText is not null)
        {
            UpdateEstimate();
        }
    }

    private void AdvancedToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (AdvancedPanel is null)
        {
            return;
        }

        AdvancedPanel.Visibility = AdvancedToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RecoveryMode_Changed(object sender, RoutedEventArgs e)
    {
        if (PercentPanel is null)
        {
            return;
        }

        var percentMode = PercentModeRadio.IsChecked == true;
        PercentPanel.Visibility = percentMode ? Visibility.Visible : Visibility.Collapsed;
        RecoveryBlockPanel.Visibility = percentMode ? Visibility.Collapsed : Visibility.Visible;
        UpdateEstimate();
    }

    private void SizingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecoveryFilesCombo is null)
        {
            return;
        }

        ApplySizingModeUi();
        UpdateEstimate();
    }

    private void ApplySizingModeUi()
    {
        var uniform = SizingCombo.SelectedIndex == 1;
        RecoveryFilesCombo.IsEnabled = uniform;
        var targetIndex = uniform ? _uniformRecoveryIndex : 0;
        if (RecoveryFilesCombo.SelectedIndex != targetIndex)
        {
            _syncingRecoveryFiles = true;
            RecoveryFilesCombo.SelectedIndex = targetIndex;
            _syncingRecoveryFiles = false;
        }
    }

    private void EstimateOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!_syncingRecoveryFiles && SizingCombo.SelectedIndex == 1 && RecoveryFilesCombo.SelectedIndex is >= 0 and <= 31)
        {
            _uniformRecoveryIndex = RecoveryFilesCombo.SelectedIndex;
        }

        if (EstimateText is not null)
        {
            UpdateEstimate();
        }
    }

    private void UpdateEstimate()
    {
        if (EstimateText is null || FileSummaryText is null || OutputPathBox is null)
        {
            return;
        }

        var outputRaw = OutputPathBox.Text.Trim().Trim('"');
        var outputForExclusion = Path.Combine(Path.GetTempPath(), "__pawpar_none__.par2");
        if (outputRaw.Length > 0)
        {
            try
            {
                outputForExclusion = Path.GetFullPath(
                    outputRaw.EndsWith(".par2", StringComparison.OrdinalIgnoreCase) ? outputRaw : outputRaw + ".par2");
            }
            catch
            {
                // Keep fallback.
            }
        }

        if (_scannedEntriesVersion != _entriesVersion)
        {
            _scannedSources = SourceFileCollector.ScanEntries(_entries);
            _scannedEntriesVersion = _entriesVersion;
        }

        var included = _scannedSources
            .Where(item => !SourceFileCollector.IsExcludedByOutput(item.FullPath, outputForExclusion))
            .ToList();
        long totalSize = 0;
        long maxFile = 0;
        var sizes = new List<long>(included.Count);
        foreach (var item in included)
        {
            sizes.Add(item.Length);
            totalSize += item.Length;
            if (item.Length > maxFile)
            {
                maxFile = item.Length;
            }
        }

        if (_entries.Count == 0)
        {
            FileSummaryText.Text = Loc.T("L.NoFiles");
            EstimateText.Text = Loc.T("L.EstimateEmpty");
            return;
        }

        FileSummaryText.Text = Loc.T("L.SummaryFormat", _entries.Count, included.Count,
            TargetEntry.FormatSize(totalSize), TargetEntry.FormatSize(maxFile));

        if (included.Count == 0)
        {
            EstimateText.Text = Loc.T("L.EstimateNoUsableSource");
            return;
        }

        var blockSize = GetSelectedBlockSize();
        if (blockSize == 0)
        {
            blockSize = CreatePlanResolver.ResolveAutoBlockSize(sizes, totalSize, maxFile);
        }

        var sourceBlocks = CreatePlanResolver.CountSourceBlocks(sizes, blockSize);
        if (sourceBlocks > CreatePlanResolver.MaxSourceBlocks)
        {
            EstimateText.Text = Loc.T(
                "L.EstimateTooManyBlocks",
                sourceBlocks.ToString("N0"),
                CreatePlanResolver.MaxSourceBlocks.ToString("N0"));
            return;
        }

        var recoveryBlocks = 0;
        var inputValid = true;

        if (PercentModeRadio.IsChecked == true)
        {
            if (int.TryParse(RedundancyBox.Text.Trim(), out var redundancy) && redundancy is >= 1 and <= 100)
            {
                recoveryBlocks = CreatePlanResolver.ComputeRedundancyRecoveryBlocks((int)sourceBlocks, redundancy);
            }
            else
            {
                inputValid = false;
            }
        }
        else
        {
            if (int.TryParse(RecoveryBlocksBox.Text.Trim(), out var blocks) &&
                CreatePlanResolver.IsValidRecoveryBlockCount(blocks))
            {
                recoveryBlocks = blocks;
            }
            else
            {
                inputValid = false;
            }
        }

        if (!inputValid)
        {
            EstimateText.Text = PercentModeRadio.IsChecked == true
                ? Loc.T("L.EstimateInvalidRedundancy")
                : Loc.T("L.EstimateInvalidBlocks");
            return;
        }

        var recoveryBytes = (long)recoveryBlocks * blockSize;
        var sizingIndex = Math.Max(0, SizingCombo.SelectedIndex);
        var recoveryBlockInt = Math.Max(1, recoveryBlocks);
        var largestSourceBlocks = maxFile > 0
            ? (int)Math.Min(int.MaxValue, (maxFile - 1) / blockSize + 1)
            : 1;

        int[] volumeBlocks;
        string volumePart;
        if (sizingIndex == 2)
        {
            volumeBlocks = CreatePlanResolver.GetLimitedVolumeBlocks(recoveryBlockInt, largestSourceBlocks);
            volumePart = Loc.T("L.VolumeLimited");
        }
        else if (sizingIndex == 1)
        {
            var recoverySelection = RecoveryFilesCombo.SelectedIndex is >= 1 and <= 31
                ? RecoveryFilesCombo.SelectedIndex
                : 0;
            var autoRecoveryFiles = recoverySelection == 0;
            var effectiveRecoveryFiles = autoRecoveryFiles
                ? CreatePlanResolver.ResolveAutoRecoveryFileCount(
                    totalSize, sourceBlocks, recoveryBlockInt, blockSize, included.Count)
                : Math.Min(recoverySelection, recoveryBlockInt);
            effectiveRecoveryFiles = Math.Max(1, effectiveRecoveryFiles);
            volumeBlocks = CreatePlanResolver.GetUniformVolumeBlocks(recoveryBlockInt, effectiveRecoveryFiles);
            var perVolume = TargetEntry.FormatSize((long)(recoveryBytes / Math.Max(1, effectiveRecoveryFiles)));
            volumePart = autoRecoveryFiles
                ? Loc.T("L.VolumeAutoCount", effectiveRecoveryFiles, perVolume)
                : Loc.T("L.VolumeCount", effectiveRecoveryFiles, perVolume);
        }
        else
        {
            volumeBlocks = CreatePlanResolver.GetVariableVolumeBlocks(recoveryBlockInt);
            var perVolume = TargetEntry.FormatSize((long)(recoveryBytes / Math.Max(1, volumeBlocks.Length)));
            volumePart = Loc.T("L.VolumeVariableCount", volumeBlocks.Length, perVolume);
        }

        var efficiency = CreatePlanResolver.EstimateEfficiencyWithVolumes(
            totalSize, sourceBlocks, recoveryBlocks, blockSize, included.Count, volumeBlocks);

        EstimateText.Text = Loc.T("L.EstimateFormat",
            sourceBlocks.ToString("N0"),
            TargetEntry.FormatSize(blockSize),
            recoveryBlocks.ToString("N0"),
            TargetEntry.FormatSize(recoveryBytes),
            volumePart,
            Loc.T("L.EfficiencyEstimate", efficiency));
    }

    private static long GetPar2SetTotalBytes(string par2Path)
    {
        if (string.IsNullOrEmpty(par2Path))
        {
            return 0;
        }

        var directory = Path.GetDirectoryName(par2Path);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return 0;
        }

        long total = 0;
        try
        {
            if (File.Exists(par2Path))
            {
                total += new FileInfo(par2Path).Length;
            }
        }
        catch
        {
            // Ignore unreadable files.
        }

        var baseName = Path.GetFileNameWithoutExtension(par2Path);
        try
        {
            foreach (var volume in Directory.EnumerateFiles(
                         directory, baseName + ".vol*.par2", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    total += new FileInfo(volume).Length;
                }
                catch
                {
                    // Ignore unreadable files.
                }
            }
        }
        catch
        {
            // Ignore directory enumeration errors.
        }

        return total;
    }

    private void BrowseBaseDirButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.T("L.DialogSelectBaseDir"),
            Multiselect = false
        };

        var current = BaseDirBox.Text.Trim().Trim('"');
        if (current.Length > 0 && Directory.Exists(current))
        {
            dialog.InitialDirectory = current;
        }
        else if (Directory.Exists(_settings.LastDirectory))
        {
            dialog.InitialDirectory = _settings.LastDirectory;
        }

        if (dialog.ShowDialog(this) == true && !string.IsNullOrEmpty(dialog.FolderName))
        {
            BaseDirBox.Text = dialog.FolderName;
            UpdateEstimate();
        }
    }

    // ---------- Create ----------

    private void CreateRunButton_Click(object sender, RoutedEventArgs e) => SubmitCreate(true);

    private void CreateQueueButton_Click(object sender, RoutedEventArgs e) => SubmitCreate(false);

    private void SubmitCreate(bool runNow)
    {
        if (IsBusy)
        {
            return;
        }

        HideBanner(CreateBanner);
        VerifyCreatedButton.Visibility = Visibility.Collapsed;

        if (!EnsureBackend(CreateBanner, CreateBannerText))
        {
            return;
        }

        if (_entries.Count == 0)
        {
            ShowBanner(CreateBanner, CreateBannerText, BannerKind.Warning, Loc.T("L.WarnSelectFilesFirst"));
            return;
        }

        var percentMode = PercentModeRadio.IsChecked == true;
        var redundancy = 0;
        var recoveryBlockCount = 0;

        if (percentMode)
        {
            if (!int.TryParse(RedundancyBox.Text.Trim(), out redundancy) || redundancy is < 1 or > 100)
            {
                ShowBanner(CreateBanner, CreateBannerText, BannerKind.Warning, Loc.T("L.WarnEnterRedundancy"));
                return;
            }
        }
        else
        {
            if (!int.TryParse(RecoveryBlocksBox.Text.Trim(), out recoveryBlockCount) ||
                !CreatePlanResolver.IsValidRecoveryBlockCount(recoveryBlockCount))
            {
                ShowBanner(CreateBanner, CreateBannerText, BannerKind.Warning, Loc.T("L.WarnEnterBlocks"));
                return;
            }
        }

        var sizingIndex = Math.Max(0, SizingCombo.SelectedIndex);
        var recoveryFiles = 0;
        var autoRecoveryFiles = false;
        if (sizingIndex == 1)
        {
            var recoverySelection = RecoveryFilesCombo.SelectedIndex;
            if (recoverySelection is < 0 or > 31)
            {
                ShowBanner(CreateBanner, CreateBannerText, BannerKind.Warning, Loc.T("L.WarnEnterRecoveryFiles"));
                return;
            }

            if (recoverySelection == 0)
            {
                autoRecoveryFiles = true;
            }
            else
            {
                recoveryFiles = recoverySelection;
            }
        }

        if (!TryParseOptionalInt(MemoryBox.Text, 1, 1048576, out var memoryMb, out var error) ||
            !TryParseOptionalInt(ThreadsBox.Text, 1, 256, out var threads, out error) ||
            !TryParseOptionalInt(HashThreadsBox.Text, 1, 256, out var hashThreads, out error))
        {
            ShowBanner(CreateBanner, CreateBannerText, BannerKind.Warning, error);
            return;
        }

        var output = OutputPathBox.Text.Trim().Trim('"');
        if (output.Length == 0)
        {
            ShowBanner(CreateBanner, CreateBannerText, BannerKind.Warning, Loc.T("L.WarnEnterOutput"));
            return;
        }

        if (!output.EndsWith(".par2", StringComparison.OrdinalIgnoreCase))
        {
            output += ".par2";
        }

        string outputFull;
        try
        {
            outputFull = Path.GetFullPath(output);
        }
        catch (Exception ex)
        {
            ShowBanner(CreateBanner, CreateBannerText, BannerKind.Error, Loc.T("L.ErrInvalidOutput") + ex.Message);
            return;
        }

        var outputDir = Path.GetDirectoryName(outputFull);
        if (string.IsNullOrEmpty(outputDir))
        {
            ShowBanner(CreateBanner, CreateBannerText, BannerKind.Error, Loc.T("L.ErrInvalidOutputPath"));
            return;
        }

        if (File.Exists(outputFull) || Directory.Exists(outputFull))
        {
            ShowBanner(CreateBanner, CreateBannerText, BannerKind.Warning, Loc.T("L.ErrOutputExists") + outputFull);
            return;
        }

        if (_queue.Any(t =>
                t.Kind == QueueTaskKind.Create &&
                t.State == QueueTaskState.Pending &&
                string.Equals(t.Par2Path, outputFull, StringComparison.OrdinalIgnoreCase)))
        {
            ShowBanner(CreateBanner, CreateBannerText, BannerKind.Warning, Loc.T("L.WarnOutputQueued") + outputFull);
            return;
        }

        var sourceItems = SourceFileCollector.ExpandItems(_entries, outputFull);
        if (sourceItems.Count == 0)
        {
            ShowBanner(CreateBanner, CreateBannerText, BannerKind.Warning, Loc.T("L.WarnNoUsableSource"));
            return;
        }

        var files = sourceItems.Select(item => item.FullPath).ToList();
        long sourceBytes = 0;
        long maxFileSize = 0;
        var fileSizes = new List<long>(sourceItems.Count);
        foreach (var item in sourceItems)
        {
            fileSizes.Add(item.Length);
            sourceBytes += item.Length;
            if (item.Length > maxFileSize)
            {
                maxFileSize = item.Length;
            }
        }

        var runBlockSize = GetSelectedBlockSize();
        if (runBlockSize == 0)
        {
            runBlockSize = CreatePlanResolver.ResolveAutoBlockSize(fileSizes, sourceBytes, maxFileSize);
        }

        var sourceBlocksForRun = CreatePlanResolver.CountSourceBlocks(fileSizes, runBlockSize);
        if (sourceBlocksForRun > CreatePlanResolver.MaxSourceBlocks)
        {
            ShowBanner(
                CreateBanner,
                CreateBannerText,
                BannerKind.Warning,
                Loc.T(
                    "L.WarnTooManySourceBlocks",
                    CreatePlanResolver.MaxSourceBlocks.ToString("N0")));
            return;
        }

        var expectedRecoveryBlocks = percentMode
            ? CreatePlanResolver.ComputeRedundancyRecoveryBlocks((int)sourceBlocksForRun, redundancy)
            : recoveryBlockCount;
        if (sizingIndex == 1)
        {
            if (autoRecoveryFiles)
            {
                recoveryFiles = CreatePlanResolver.ResolveAutoRecoveryFileCount(
                    sourceBytes,
                    sourceBlocksForRun,
                    expectedRecoveryBlocks,
                    runBlockSize,
                    files.Count);
            }
            else if (recoveryFiles > 0)
            {
                recoveryFiles = Math.Min(recoveryFiles, Math.Max(1, expectedRecoveryBlocks));
            }
        }

        var customBase = BaseDirBox.Text.Trim().Trim('"');
        string? baseDir;
        if (customBase.Length > 0)
        {
            try
            {
                baseDir = Path.GetFullPath(customBase);
            }
            catch (Exception ex)
            {
                ShowBanner(CreateBanner, CreateBannerText, BannerKind.Error, Loc.T("L.ErrInvalidBaseDir") + ex.Message);
                return;
            }

            if (!Directory.Exists(baseDir))
            {
                ShowBanner(CreateBanner, CreateBannerText, BannerKind.Error, Loc.T("L.ErrBaseDirNotExist") + baseDir);
                return;
            }

            var outside = files.FirstOrDefault(f => !SourceFileCollector.IsSameOrChild(f, baseDir));
            if (outside is not null)
            {
                ShowBanner(CreateBanner, CreateBannerText, BannerKind.Warning, Loc.T("L.WarnFilesOutsideBase") + outside);
                return;
            }
        }
        else
        {
            baseDir = SourceFileCollector.FindCommonRoot(files);
            if (string.IsNullOrEmpty(baseDir))
            {
                ShowBanner(CreateBanner, CreateBannerText, BannerKind.Error, Loc.T("L.ErrSameDrive"));
                return;
            }
        }

        try
        {
            Directory.CreateDirectory(outputDir);
        }
        catch (Exception ex)
        {
            ShowBanner(CreateBanner, CreateBannerText, BannerKind.Error, Loc.T("L.ErrCreateOutputDir") + ex.Message);
            return;
        }

        var args = new List<string> { "create" };
        if (percentMode)
        {
            args.Add("-r" + redundancy);
        }
        else
        {
            args.Add("-c" + recoveryBlockCount);
        }

        // Always pass the resolved block size, including in Auto mode, so the backend
        // uses the same block size that the estimate and plan were based on.
        args.Add("-s" + runBlockSize);

        // Variable is par2's default scheme and must not pass -n: par2cmdline forces the
        // uniform scheme whenever an explicit recovery file count is supplied.
        if (sizingIndex == 1)
        {
            args.Add("-u");
            if (recoveryFiles > 0)
            {
                args.Add("-n" + recoveryFiles);
            }
        }
        else if (sizingIndex == 2)
        {
            args.Add("-l");
        }

        if (memoryMb > 0)
        {
            args.Add("-m" + memoryMb);
        }

        if (threads > 0)
        {
            args.Add("-t" + threads);
        }

        if (hashThreads > 0)
        {
            args.Add("-T" + hashThreads);
        }

        if (customBase.Length > 0)
        {
            args.Add("-B" + baseDir);
        }

        args.Add("--");
        args.Add(outputFull);
        foreach (var file in files)
        {
            args.Add(SourceFileCollector.FormatRelativeArgument(Path.GetRelativePath(baseDir, file)));
        }

        var request = new Par2RunRequest
        {
            Operation = Par2Operation.Create,
            BackendPath = BackendLocator.Par2Path,
            WorkingDirectory = baseDir,
            Arguments = args
        };

        var task = new QueueTask
        {
            Kind = QueueTaskKind.Create,
            Request = request,
            Par2Path = outputFull,
            Title = Path.GetFileName(outputFull),
            SourceBytes = sourceBytes
        };

        if (runNow)
        {
            InsertPendingTaskFirst(task);
            QueueNav.IsChecked = true;
            UpdateQueueControls();
            UpdateQueueNavText();
            _ = RunTasksAsync(new[] { task });
            return;
        }

        _queue.Add(task);

        var outputName = Path.GetFileName(outputFull);
        var pending = CountPendingTasks();
        ShowBanner(
            CreateBanner,
            CreateBannerText,
            BannerKind.Success,
            Loc.T("L.CreateQueuedBanner", outputName, pending));
        UpdateQueueControls();
        UpdateQueueNavText();
    }

    private static bool TryParseOptionalInt(string text, int min, int max, out int value, out string error)
    {
        value = 0;
        error = "";
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return true;
        }

        if (!int.TryParse(trimmed, out value) || value < min || value > max)
        {
            error = Loc.T("L.ErrOptionalIntFormat", min, max);
            return false;
        }

        return true;
    }

    private static void AddRecoveryFileOptions(ComboBox combo)
    {
        for (var i = 1; i <= 31; i++)
        {
            combo.Items.Add(i.ToString());
        }
    }

    private long GetSelectedBlockSize() => BlockSizeCombo.SelectedIndex switch
    {
        1 => 4096,
        2 => 16384,
        3 => 65536,
        4 => 262144,
        5 => 1048576,
        6 => 4194304,
        7 => 16777216,
        _ => 0
    };

    // ---------- Verify / repair page ----------

    private int AddVerifyPaths(IEnumerable<string> paths)
    {
        var added = 0;
        var changed = false;

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                foreach (var file in FindMainPar2InFolder(path))
                {
                    if (AddVerifyTarget(file))
                    {
                        added++;
                        changed = true;
                    }
                }
            }
            else if (File.Exists(path) && path.EndsWith(".par2", StringComparison.OrdinalIgnoreCase))
            {
                if (AddVerifyTarget(path))
                {
                    added++;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            RefreshVerifyTargets();
        }

        return added;
    }

    private bool AddVerifyTarget(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch
        {
            return false;
        }

        if (_verifyTargets.Any(x => string.Equals(x.FullPath, full, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        _verifyTargets.Add(new VerifyTargetEntry { FullPath = full });
        return true;
    }

    private void RefreshVerifyTargets()
    {
        if (VerifyEmptyHint is null)
        {
            return;
        }

        VerifyEmptyHint.Visibility = _verifyTargets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_running)
        {
            VerifyRemoveButton.IsEnabled = _verifyTargets.Count > 0;
            VerifyClearButton.IsEnabled = _verifyTargets.Count > 0;
        }
    }

    private void VerifyAddFilesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.T("L.DialogSelectPar2"),
            Filter = Loc.T("L.FilterPar2All"),
            Multiselect = true,
            CheckFileExists = true
        };

        if (Directory.Exists(_settings.LastDirectory))
        {
            dialog.InitialDirectory = _settings.LastDirectory;
        }

        if (dialog.ShowDialog(this) == true)
        {
            var dir = Path.GetDirectoryName(dialog.FileNames[0]);
            if (!string.IsNullOrEmpty(dir))
            {
                _settings.LastDirectory = dir;
            }

            HideBanner(VerifyBanner);
            if (AddVerifyPaths(dialog.FileNames) == 0)
            {
                ShowBanner(VerifyBanner, VerifyBannerText, BannerKind.Warning, Loc.T("L.WarnNoPar2InDrop"));
            }
        }
    }

    private void VerifyAddFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.T("L.DialogSelectVerifyFolder"),
            Multiselect = false
        };

        if (Directory.Exists(_settings.LastDirectory))
        {
            dialog.InitialDirectory = _settings.LastDirectory;
        }

        if (dialog.ShowDialog(this) == true && !string.IsNullOrEmpty(dialog.FolderName))
        {
            _settings.LastDirectory = dialog.FolderName;
            HideBanner(VerifyBanner);
            var found = FindMainPar2InFolder(dialog.FolderName);
            if (found.Count == 0)
            {
                ShowBanner(VerifyBanner, VerifyBannerText, BannerKind.Warning, Loc.T("L.WarnNoPar2InFolder"));
                return;
            }

            if (AddVerifyPaths(found) == 0)
            {
                ShowBanner(VerifyBanner, VerifyBannerText, BannerKind.Warning, Loc.T("L.WarnNoNewPar2"));
            }
        }
    }

    private void VerifyRemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            return;
        }

        var selected = VerifyTargetListView.SelectedItems.Cast<VerifyTargetEntry>().ToList();
        foreach (var entry in selected)
        {
            _verifyTargets.Remove(entry);
        }

        if (selected.Count > 0)
        {
            HideBanner(VerifyBanner);
        }

        RefreshVerifyTargets();
    }

    private void VerifyClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            return;
        }

        _verifyTargets.Clear();
        HideBanner(VerifyBanner);
        RefreshVerifyTargets();
    }

    private void VerifyRunButton_Click(object sender, RoutedEventArgs e) => SubmitVerify(true);

    private void VerifyQueueButton_Click(object sender, RoutedEventArgs e) => SubmitVerify(false);

    private void SubmitVerify(bool runNow)
    {
        if (IsBusy)
        {
            return;
        }

        HideBanner(VerifyBanner);
        if (!EnsureBackend(VerifyBanner, VerifyBannerText))
        {
            return;
        }

        if (_verifyTargets.Count == 0)
        {
            ShowBanner(VerifyBanner, VerifyBannerText, BannerKind.Warning, Loc.T("L.WarnSelectPar2First"));
            return;
        }

        var autoRepair = VerifyAutoRepairCheck.IsChecked == true;
        var batch = new List<QueueTask>();
        var missing = 0;
        foreach (var target in _verifyTargets.ToList())
        {
            var directory = Path.GetDirectoryName(target.FullPath);
            if (string.IsNullOrEmpty(directory) || !File.Exists(target.FullPath))
            {
                missing++;
                continue;
            }

            batch.Add(new QueueTask
            {
                Kind = QueueTaskKind.Verify,
                Request = new Par2RunRequest
                {
                    Operation = Par2Operation.Verify,
                    BackendPath = BackendLocator.Par2Path,
                    WorkingDirectory = directory,
                    Arguments = new List<string> { "verify", "--", Path.GetFileName(target.FullPath) }
                },
                Par2Path = target.FullPath,
                Title = target.Name,
                AutoRepair = autoRepair
            });

            _verifyTargets.Remove(target);
        }

        RefreshVerifyTargets();

        if (batch.Count == 0)
        {
            ShowBanner(VerifyBanner, VerifyBannerText, BannerKind.Error, Loc.T("L.ErrPar2NotFound"));
            return;
        }

        if (runNow)
        {
            InsertPendingBatchFirst(batch);
            QueueNav.IsChecked = true;
            UpdateQueueControls();
            UpdateQueueNavText();
            _ = RunTasksAsync(batch);
            return;
        }

        foreach (var task in batch)
        {
            _queue.Add(task);
        }

        UpdateQueueControls();
        UpdateQueueNavText();

        if (missing > 0)
        {
            ShowBanner(VerifyBanner, VerifyBannerText, BannerKind.Warning, Loc.T("L.ErrPar2NotFound"));
        }
        else
        {
            var pending = CountPendingTasks();
            ShowBanner(VerifyBanner, VerifyBannerText, BannerKind.Success, Loc.T("L.VerifyQueuedBanner", batch.Count, pending));
        }
    }

    private void InsertPendingTaskFirst(QueueTask task)
    {
        var index = -1;
        for (var i = 0; i < _queue.Count; i++)
        {
            if (_queue[i].State == QueueTaskState.Pending)
            {
                index = i;
                break;
            }
        }

        if (index >= 0)
        {
            _queue.Insert(index, task);
        }
        else
        {
            _queue.Add(task);
        }
    }

    private void InsertPendingBatchFirst(IReadOnlyList<QueueTask> tasks)
    {
        var index = -1;
        for (var i = 0; i < _queue.Count; i++)
        {
            if (_queue[i].State == QueueTaskState.Pending)
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            foreach (var task in tasks)
            {
                _queue.Add(task);
            }
        }
        else
        {
            for (var i = 0; i < tasks.Count; i++)
            {
                _queue.Insert(index + i, tasks[i]);
            }
        }
    }

    /// <summary>Build a repair task for a damaged verify result and place it as the next pending task.</summary>
    private QueueTask? TryCreateRepairTask(QueueTask source)
    {
        var repair = CreateRepairTask(source);
        if (repair is not null)
        {
            InsertPendingTaskFirst(repair);
        }

        return repair;
    }

    /// <summary>Build a repair task for a damaged verify result without touching the queue.</summary>
    private static QueueTask? CreateRepairTask(QueueTask source)
    {
        var directory = Path.GetDirectoryName(source.Par2Path);
        if (string.IsNullOrEmpty(directory) || !File.Exists(source.Par2Path))
        {
            return null;
        }

        return new QueueTask
        {
            Kind = QueueTaskKind.Repair,
            Request = new Par2RunRequest
            {
                Operation = Par2Operation.Repair,
                BackendPath = BackendLocator.Par2Path,
                WorkingDirectory = directory,
                Arguments = new List<string> { "repair", "--", Path.GetFileName(source.Par2Path) }
            },
            Par2Path = source.Par2Path,
            Title = source.Title
        };
    }

    /// <summary>Build a follow-up verify task for a successful repair and place it as the next pending task.</summary>
    private QueueTask? TryCreateVerifyTask(QueueTask source)
    {
        var directory = Path.GetDirectoryName(source.Par2Path);
        if (string.IsNullOrEmpty(directory) || !File.Exists(source.Par2Path))
        {
            return null;
        }

        var verify = new QueueTask
        {
            Kind = QueueTaskKind.Verify,
            Request = new Par2RunRequest
            {
                Operation = Par2Operation.Verify,
                BackendPath = BackendLocator.Par2Path,
                WorkingDirectory = directory,
                Arguments = new List<string> { "verify", "--", Path.GetFileName(source.Par2Path) }
            },
            Par2Path = source.Par2Path,
            Title = source.Title,
            AutoRepair = false
        };

        InsertPendingTaskFirst(verify);
        return verify;
    }

    // ---------- Queue page ----------

    private int CountPendingTasks() => _queue.Count(t => t.State == QueueTaskState.Pending);

    private void UpdateQueueNavText()
    {
        if (QueueNavText is null)
        {
            return;
        }

        var active = _queue.Count(t => t.State is QueueTaskState.Pending or QueueTaskState.Running);
        QueueNavText.Text = active > 0 ? Loc.T("L.NavQueueCount", active) : Loc.T("L.NavQueue");
    }

    private void UpdateQueueControls()
    {
        if (QueueListView is null || QueueEmptyHint is null)
        {
            return;
        }

        var hasPending = _queue.Any(t => t.State == QueueTaskState.Pending);
        var hasFinished = _queue.Any(t => t.State != QueueTaskState.Pending && t.State != QueueTaskState.Running);
        var selected = GetSelectedQueueTasks();

        QueueEmptyHint.Visibility = _queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StartQueueButton.IsEnabled = !IsBusy && hasPending;
        RemoveQueueButton.IsEnabled = !IsBusy && selected.Any(t => t.State != QueueTaskState.Running);
        ClearFinishedButton.IsEnabled = !IsBusy && hasFinished;

        QueueRepairNowButton.IsEnabled = !IsBusy && selected.Any(IsRepairableVerify);
    }

    private List<QueueTask> GetSelectedQueueTasks()
    {
        var result = new List<QueueTask>();
        if (QueueListView?.SelectedItems is null)
        {
            return result;
        }

        foreach (var item in QueueListView.SelectedItems)
        {
            if (item is QueueTask task)
            {
                result.Add(task);
            }
        }

        return result;
    }

    private static bool IsRepairableVerify(QueueTask? task) =>
        task is { Kind: QueueTaskKind.Verify, State: QueueTaskState.Warning } &&
        !string.IsNullOrEmpty(task.Par2Path) &&
        File.Exists(task.Par2Path);

    private void QueueListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (QueueListView is null || QueueResultView is null)
        {
            return;
        }

        ShowSelectedQueueDetail();
        UpdateQueueControls();
    }

    private void ShowSelectedQueueDetail()
    {
        if (QueueResultView is null)
        {
            return;
        }

        if (QueueListView?.SelectedItem is QueueTask task &&
            task.Report is { } report &&
            (report.Files.Count > 0 || report.TotalDataBlocks > 0))
        {
            QueueResultView.ShowReport(report);
        }
        else
        {
            QueueResultView.Clear();
        }
    }

    private void RemoveQueueButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy)
        {
            return;
        }

        var toRemove = GetSelectedQueueTasks()
            .Where(t => t.State != QueueTaskState.Running)
            .ToList();
        foreach (var item in toRemove)
        {
            _queue.Remove(item);
        }

        UpdateQueueControls();
        UpdateQueueNavText();
    }

    private void ClearFinishedButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy)
        {
            return;
        }

        foreach (var task in _queue
                     .Where(t => t.State != QueueTaskState.Pending && t.State != QueueTaskState.Running)
                     .ToList())
        {
            _queue.Remove(task);
        }

        UpdateQueueControls();
        UpdateQueueNavText();
    }

    private void QueueRepairNowButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy)
        {
            return;
        }

        var selected = new HashSet<QueueTask>(GetSelectedQueueTasks());
        var sources = _queue
            .Where(t => selected.Contains(t) && IsRepairableVerify(t))
            .ToList();
        if (sources.Count == 0)
        {
            return;
        }

        var repairs = new List<QueueTask>();
        foreach (var source in sources)
        {
            var repair = CreateRepairTask(source);
            if (repair is not null)
            {
                repairs.Add(repair);
            }
        }

        if (repairs.Count == 0)
        {
            return;
        }

        InsertPendingBatchFirst(repairs);
        QueueListView.SelectedItem = repairs[0];
        QueueListView.ScrollIntoView(repairs[0]);
        UpdateQueueControls();
        UpdateQueueNavText();
        _ = RunTasksAsync(repairs);
    }

    private void StartQueueButton_Click(object sender, RoutedEventArgs e)
    {
        _ = StartQueueAsync();
    }

    private sealed record TaskRunOutcome(bool Canceled, QueueTask? FollowUp);

    private async Task StartQueueAsync()
    {
        if (_running || _queueLoopActive)
        {
            return;
        }

        if (!_queue.Any(t => t.State == QueueTaskState.Pending))
        {
            UpdateQueueControls();
            return;
        }

        _queueLoopActive = true;
        try
        {
            while (true)
            {
                var task = _queue.FirstOrDefault(t => t.State == QueueTaskState.Pending);
                if (task is null)
                {
                    break;
                }

                QueueListView.SelectedItem = task;
                QueueListView.ScrollIntoView(task);
                var outcome = await ExecuteTaskAsync(task);
                if (outcome.Canceled)
                {
                    break;
                }
            }
        }
        finally
        {
            _queueLoopActive = false;
            UpdateQueueControls();
            UpdateQueueNavText();
        }
    }

    /// <summary>
    /// Run only the given tasks (used by "run now" / "repair selected"); other waiting
    /// queue tasks stay pending. Auto-repair tasks land at the front of the local order.
    /// </summary>
    private async Task RunTasksAsync(IReadOnlyList<QueueTask> tasks)
    {
        if (_running || _queueLoopActive || tasks.Count == 0)
        {
            UpdateQueueControls();
            return;
        }

        _queueLoopActive = true;
        try
        {
            var pending = new Queue<QueueTask>(tasks);
            while (pending.Count > 0)
            {
                var task = pending.Dequeue();
                if (task.State != QueueTaskState.Pending || !_queue.Contains(task))
                {
                    continue;
                }

                QueueListView.SelectedItem = task;
                QueueListView.ScrollIntoView(task);
                var outcome = await ExecuteTaskAsync(task);
                if (outcome.Canceled)
                {
                    break;
                }

                if (outcome.FollowUp is { State: QueueTaskState.Pending } followUp && _queue.Contains(followUp))
                {
                    var rest = pending.ToArray();
                    pending.Clear();
                    pending.Enqueue(followUp);
                    foreach (var item in rest)
                    {
                        pending.Enqueue(item);
                    }
                }
            }
        }
        finally
        {
            _queueLoopActive = false;
            UpdateQueueControls();
            UpdateQueueNavText();
        }
    }

    private async void VerifyCreatedButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || string.IsNullOrEmpty(_lastPar2Path) || !File.Exists(_lastPar2Path))
        {
            return;
        }

        var par2 = _lastPar2Path;
        var directory = Path.GetDirectoryName(par2);
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        _queue.Add(new QueueTask
        {
            Kind = QueueTaskKind.Verify,
            Request = new Par2RunRequest
            {
                Operation = Par2Operation.Verify,
                BackendPath = BackendLocator.Par2Path,
                WorkingDirectory = directory,
                Arguments = new List<string> { "verify", "--", Path.GetFileName(par2) }
            },
            Par2Path = par2,
            Title = Path.GetFileName(par2)
        });

        QueueNav.IsChecked = true;
        UpdateQueueNavText();
        await StartQueueAsync();
    }

    // ---------- Task execution ----------

    private async Task<TaskRunOutcome> ExecuteTaskAsync(QueueTask task)
    {
        var request = task.Request;
        var operation = request.Operation;
        var runGeneration = ++_runGeneration;
        _activeRunGeneration = runGeneration;

        task.ExitCode = null;
        task.Report = null;
        task.SetState(QueueTaskState.Running, "L.QStatusRunning");
        task.SetDetailText("");

        SetRunning(true);
        HideAllBanners();
        HideDragOverlay();
        VerifyCreatedButton.Visibility = Visibility.Collapsed;
        QueueResultView.Clear();

        SetLogVisible(false);
        LogTextBox.Clear();
        TaskProgress.IsIndeterminate = true;
        TaskProgress.Value = 0;
        PercentText.Text = "";
        StatusText.Text = Loc.T("L.StatusStarting");

        RepairCleanupContext? cleanupContext = null;
        if (request.Operation == Par2Operation.Repair &&
            (_settings.CleanupBackups || _settings.CleanupRecoveryVolumes))
        {
            var par2Name = request.Arguments.Count > 0 ? request.Arguments[^1] : "";
            var par2Full = Path.GetFullPath(Path.Combine(request.WorkingDirectory, par2Name));
            cleanupContext = new RepairCleanupContext(
                request.WorkingDirectory,
                par2Full,
                _settings.CleanupBackups
                    ? CleanupService.SnapshotBackupLikeFiles(request.WorkingDirectory)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                _settings.CleanupBackups,
                _settings.CleanupRecoveryVolumes,
                _settings.CleanupUseRecycleBin);
        }

        HashSet<string>? existingSetFiles = null;
        if (request.Operation == Par2Operation.Create)
        {
            existingSetFiles = new HashSet<string>(
                CleanupService.FindRecoveryVolumes(task.Par2Path), StringComparer.OrdinalIgnoreCase);
        }

        Par2RunResult result;
        var preflight = CreatePreflight.Check(request);
        if (preflight is not null)
        {
            result = new Par2RunResult
            {
                ExitCode = -1,
                PreflightKey = preflight.DetailKey,
                PreflightArgs = preflight.Args
            };
        }
        else
        {
            _cts = new CancellationTokenSource();
            try
            {
                result = await _runner.RunAsync(
                    request,
                    line => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (runGeneration == _runGeneration)
                        {
                            AppendLog(line);
                        }
                    })),
                    progress => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (runGeneration == _activeRunGeneration)
                        {
                            ApplyProgress(progress, task);
                        }
                    })),
                    _cts.Token);
            }
            catch (Exception ex)
            {
                result = new Par2RunResult { ExitCode = -1, Error = ex.Message };
            }
            finally
            {
                _cts?.Dispose();
                _cts = null;
            }
        }

        // Stop late progress callbacks from overwriting the final outcome.
        _activeRunGeneration = 0;

        // A hard-killed create cannot run par2cmdline's own incomplete-file cleanup.
        if (result.Canceled && request.Operation == Par2Operation.Create && existingSetFiles is not null)
        {
            var partialFiles = CleanupService.FindNewRecoveryFiles(task.Par2Path, existingSetFiles);
            if (partialFiles.Count > 0)
            {
                CleanupService.DeleteFiles(partialFiles, useRecycleBin: false);
            }
        }

        QueueTask? followUp = null;
        try
        {
            followUp = ApplyTaskOutcome(task, result, cleanupContext);
        }
        finally
        {
            SetRunning(false);
            UpdateQueueControls();
            UpdateQueueNavText();
            ShowSelectedQueueDetail();
        }

        return new TaskRunOutcome(result.Canceled || task.State == QueueTaskState.Canceled, followUp);
    }

    private void SetRunning(bool running)
    {
        _running = running;

        CreateRunButton.IsEnabled = !running;
        CreateQueueButton.IsEnabled = !running;
        AddFilesButton.IsEnabled = !running;
        AddFolderButton.IsEnabled = !running;
        BrowseOutputButton.IsEnabled = !running;
        VerifyAddFilesButton.IsEnabled = !running;
        VerifyAddFolderButton.IsEnabled = !running;
        VerifyQueueButton.IsEnabled = !running;
        VerifyRunButton.IsEnabled = !running;
        VerifyAutoRepairCheck.IsEnabled = !running;
        VerifyAfterRepairCheck.IsEnabled = !running;
        CreateNav.IsEnabled = !running;
        VerifyNav.IsEnabled = !running;
        QueueNav.IsEnabled = !running;
        SettingsNav.IsEnabled = !running;
        VerifyCreatedButton.IsEnabled = !running;
        QueueRepairNowButton.IsEnabled = !running;

        CancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;

        if (running)
        {
            OpenOutputFolderButton.IsEnabled = false;
            RemoveButton.IsEnabled = false;
            ClearButton.IsEnabled = false;
            VerifyRemoveButton.IsEnabled = false;
            VerifyClearButton.IsEnabled = false;
        }
        else
        {
            TaskProgress.IsIndeterminate = false;
            OpenOutputFolderButton.IsEnabled = !string.IsNullOrEmpty(_lastPar2Path);
        }

        UpdateEmptyState();
        RefreshVerifyTargets();
        UpdateQueueControls();
    }

    private void ApplyProgress(Par2Progress progress, QueueTask task)
    {
        StatusText.Text = progress.Phase;
        if (progress.Percent is double percent)
        {
            TaskProgress.IsIndeterminate = false;
            TaskProgress.Value = percent;
            PercentText.Text = percent.ToString("0") + "%";
            task.SetDetailText(percent.ToString("0") + "%");
        }
        else
        {
            TaskProgress.IsIndeterminate = true;
            PercentText.Text = "";
            task.SetDetailText(progress.Phase);
        }
    }

    private void AppendLog(string line)
    {
        if (LogTextBox.Text.Length > 250_000)
        {
            LogTextBox.Text = LogTextBox.Text[^100_000..];
        }

        LogTextBox.AppendText(line + Environment.NewLine);
        LogTextBox.ScrollToEnd();
    }

    private QueueTask? ApplyTaskOutcome(QueueTask task, Par2RunResult result, RepairCleanupContext? cleanupContext)
    {
        QueueTask? followUp = null;
        TaskProgress.IsIndeterminate = false;
        task.ExitCode = result.Canceled ? null : result.ExitCode;

        if (result.Canceled)
        {
            task.SetState(QueueTaskState.Canceled, "L.QStatusCanceled");
            task.SetDetailText("");
            StatusText.Text = Loc.T("L.StatusCanceled");
            return null;
        }

        if (!string.IsNullOrEmpty(result.PreflightKey))
        {
            task.ExitCode = null;
            var (statusKey, statusTextKey) = task.Kind switch
            {
                QueueTaskKind.Create => ("L.QStatusFailed", "L.StatusCreateFailed"),
                QueueTaskKind.Verify => ("L.QStatusVerifyError", "L.StatusVerifyError"),
                _ => ("L.QStatusRepairError", "L.StatusRepairError")
            };
            task.SetState(QueueTaskState.Error, statusKey);
            task.SetDetailKey(result.PreflightKey!, result.PreflightArgs);
            StatusText.Text = Loc.T(statusTextKey);
            return null;
        }

        if (!string.IsNullOrEmpty(result.Error))
        {
            task.SetState(QueueTaskState.Error, "L.QStatusFailed");
            task.SetDetailText(result.Error);
            StatusText.Text = Loc.T("L.StatusStartFailed");
            SetLogVisible(true);
            AppendLog(Loc.T("L.ErrBackendStart") + result.Error);
            return null;
        }

        VerifyReport? report = null;
        if (task.Kind != QueueTaskKind.Create)
        {
            report = Par2OutputParser.ParseReport(result.Log);
            task.Report = report;
        }

        switch (task.Kind)
        {
            case QueueTaskKind.Create:
                if (result.ExitCode == 0)
                {
                    _lastPar2Path = task.Par2Path;
                    StatusText.Text = Loc.T("L.StatusCreateDone");
                    TaskProgress.Value = 100;
                    PercentText.Text = "100%";

                    var detail = Loc.T("L.QDetailCreateDone");
                    var stats = Par2OutputParser.ParseCreateStats(result.Log);
                    if (task.SourceBytes > 0 && stats is { SourceBlockCount: > 0, RecoveryBlockCount: > 0 })
                    {
                        var totalPar2Bytes = GetPar2SetTotalBytes(task.Par2Path);
                        if (totalPar2Bytes > 0)
                        {
                            var effectiveBytes = stats.RecoveryBlockCount *
                                ((double)task.SourceBytes / stats.SourceBlockCount);
                            var efficiency = Math.Clamp(effectiveBytes / totalPar2Bytes * 100.0, 0, 100);
                            detail += " · " + Loc.T("L.QDetailEfficiency", efficiency);
                        }
                    }

                    task.SetState(QueueTaskState.Success, "L.QStatusCreated");
                    task.SetDetailText(detail);
                    VerifyCreatedButton.Visibility = Visibility.Visible;
                }
                else
                {
                    if (string.Equals(_lastPar2Path, task.Par2Path, StringComparison.OrdinalIgnoreCase))
                    {
                        _lastPar2Path = "";
                    }

                    task.SetState(QueueTaskState.Error, "L.QStatusFailed");
                    if ((result.Log ?? "").Contains("already exists", StringComparison.OrdinalIgnoreCase))
                    {
                        task.SetDetailKey("L.QDetailOutputExists");
                    }
                    else
                    {
                        task.SetDetailKey("L.QDetailExitCode", result.ExitCode);
                    }

                    StatusText.Text = Loc.T("L.StatusCreateFailed");
                    SetLogVisible(true);
                }

                break;

            case QueueTaskKind.Verify:
                switch (result.ExitCode)
                {
                    case 0:
                        task.SetState(QueueTaskState.Success, "L.QStatusVerifyOk");
                        StatusText.Text = Loc.T("L.StatusVerifyDone");
                        TaskProgress.Value = 100;
                        PercentText.Text = "100%";
                        break;
                    case 1:
                        task.SetState(QueueTaskState.Warning, "L.QStatusNeedsRepair");
                        StatusText.Text = Loc.T("L.StatusNeedsRepair");
                        break;
                    case 2:
                        task.SetState(QueueTaskState.Error, "L.QStatusUnrepairable");
                        StatusText.Text = Loc.T("L.StatusUnrepairable");
                        SetLogVisible(true);
                        break;
                    default:
                        task.SetState(QueueTaskState.Error, "L.QStatusVerifyError");
                        StatusText.Text = Loc.T("L.StatusVerifyError");
                        SetLogVisible(true);
                        break;
                }

                if (report is not null && (report.Files.Count > 0 || report.TotalDataBlocks > 0))
                {
                    task.SetDetailKey("L.QDetailVerifySummary", report.OkCount, report.DamagedCount, report.MissingCount);
                }
                else
                {
                    task.SetDetailKey("L.QDetailExitCode", result.ExitCode);
                }

                if (!string.IsNullOrEmpty(task.PendingVolumeCleanupPar2Path))
                {
                    var cleanupSummary = RunVolumeCleanup(
                        task.PendingVolumeCleanupPar2Path, task.PendingVolumeCleanupUseRecycleBin);
                    if (cleanupSummary.Length > 0)
                    {
                        task.SetDetailText(task.Detail + " · " + cleanupSummary);
                    }
                }

                if (result.ExitCode == 1 && task.AutoRepair)
                {
                    followUp = TryCreateRepairTask(task);
                }

                break;

            case QueueTaskKind.Repair:
                if (result.ExitCode == 0)
                {
                    var detail = Loc.T("L.QDetailRepairDone");

                    // Create the follow-up verify first so volume cleanup can be deferred until
                    // after verification (deleting the .par2 set now would break the verify task).
                    QueueTask? verify = null;
                    if (_settings.VerifyAfterRepair)
                    {
                        verify = TryCreateVerifyTask(task);
                    }

                    if (cleanupContext is not null && report is not null)
                    {
                        var parts = new List<string>();
                        if (cleanupContext.DeleteBackups)
                        {
                            var backupSummary = RunBackupCleanup(cleanupContext, report);
                            if (backupSummary.Length > 0)
                            {
                                parts.Add(backupSummary);
                            }
                        }

                        var deferVolumes = cleanupContext.DeleteVolumes && verify is not null;
                        if (cleanupContext.DeleteVolumes && !deferVolumes)
                        {
                            var volumeSummary = RunVolumeCleanup(cleanupContext.Par2Path, cleanupContext.UseRecycleBin);
                            if (volumeSummary.Length > 0)
                            {
                                parts.Add(volumeSummary);
                            }
                        }

                        if (deferVolumes)
                        {
                            verify!.PendingVolumeCleanupPar2Path = cleanupContext.Par2Path;
                            verify.PendingVolumeCleanupUseRecycleBin = cleanupContext.UseRecycleBin;
                            parts.Add(Loc.T("L.CleanupDeferred"));
                        }

                        if (parts.Count > 0)
                        {
                            detail += " · " + string.Join(" · ", parts);
                        }
                    }

                    task.SetState(QueueTaskState.Success, "L.QStatusRepaired");
                    task.SetDetailText(detail);
                    StatusText.Text = Loc.T("L.StatusRepairDone");
                    TaskProgress.Value = 100;
                    PercentText.Text = "100%";
                    followUp = verify;
                }
                else if (result.ExitCode == 2)
                {
                    task.SetState(QueueTaskState.Error, "L.QStatusRepairFailed");
                    task.SetDetailKey("L.QDetailExitCode", result.ExitCode);
                    StatusText.Text = Loc.T("L.StatusUnrepairable");
                    SetLogVisible(true);
                }
                else
                {
                    task.SetState(QueueTaskState.Error, "L.QStatusRepairError");
                    task.SetDetailKey("L.QDetailExitCode", result.ExitCode);
                    StatusText.Text = Loc.T("L.StatusRepairError");
                    SetLogVisible(true);
                }

                break;
        }

        if (ReferenceEquals(QueueListView.SelectedItem, task))
        {
            ShowSelectedQueueDetail();
        }

        return followUp;
    }

    private static string RunBackupCleanup(RepairCleanupContext context, VerifyReport report)
    {
        var backups = CleanupService.FindNewBackups(
            context.Directory,
            report.Files.Select(f => f.Name),
            context.ExistingBackups);
        return DeleteAndSummarize(backups, context.UseRecycleBin);
    }

    private static string RunVolumeCleanup(string par2Path, bool useRecycleBin) =>
        DeleteAndSummarize(CleanupService.FindRecoveryVolumes(par2Path), useRecycleBin);

    private static string DeleteAndSummarize(IEnumerable<string> toDelete, bool useRecycleBin)
    {
        var distinct = toDelete.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count == 0)
        {
            return "";
        }

        var (deleted, failed) = CleanupService.DeleteFiles(distinct, useRecycleBin);
        if (deleted == 0 && failed == 0)
        {
            return "";
        }

        var key = (deleted > 0, failed > 0, useRecycleBin) switch
        {
            (_, true, true) => "L.CleanupDoneRecycledFailed",
            (_, true, false) => "L.CleanupDoneFailed",
            (_, false, true) => "L.CleanupDoneRecycled",
            _ => "L.CleanupDone"
        };

        return failed > 0
            ? Loc.T(key, deleted, failed)
            : Loc.T(key, deleted);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        StatusText.Text = Loc.T("L.StatusCanceling");
    }

    private void LogToggleButton_Click(object sender, RoutedEventArgs e)
    {
        SetLogVisible(LogPanel.Visibility != Visibility.Visible);
    }

    private void SetLogVisible(bool visible)
    {
        if (LogPanel is null || LogToggleButton is null)
        {
            return;
        }

        LogPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        LogToggleButton.Content = Loc.T(visible ? "L.LogHide" : "L.LogShow");
    }

    // ---------- Banners / helpers ----------

    private bool EnsureBackend(Border banner, TextBlock text)
    {
        if (BackendLocator.Exists)
        {
            return true;
        }

        ShowBanner(banner, text, BannerKind.Error, Loc.T("L.ErrBackendMissing"));
        return false;
    }

    private static void ShowBanner(Border banner, TextBlock text, BannerKind kind, string message)
    {
        var (backgroundKey, foregroundKey) = kind switch
        {
            BannerKind.Success => ("SuccessBgBrush", "SuccessBrush"),
            BannerKind.Warning => ("WarningBgBrush", "WarningBrush"),
            BannerKind.Error => ("DangerBgBrush", "DangerBrush"),
            _ => ("SurfaceAltBrush", "TextSecondaryBrush")
        };

        banner.Visibility = Visibility.Visible;
        banner.SetResourceReference(Border.BackgroundProperty, backgroundKey);
        banner.SetResourceReference(Border.BorderBrushProperty, foregroundKey);
        text.SetResourceReference(TextBlock.ForegroundProperty, foregroundKey);
        text.Text = message;
    }

    private static void HideBanner(Border banner) => banner.Visibility = Visibility.Collapsed;

    private void HideAllBanners()
    {
        CreateBanner.Visibility = Visibility.Collapsed;
        VerifyBanner.Visibility = Visibility.Collapsed;
    }

    private void OpenOutputFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_lastPar2Path))
        {
            return;
        }

        try
        {
            if (File.Exists(_lastPar2Path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastPar2Path}\"")
                {
                    UseShellExecute = true
                });
            }
            else
            {
                var dir = Path.GetDirectoryName(_lastPar2Path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                }
            }
        }
        catch
        {
            // Opening Explorer is best-effort.
        }
    }

    private void CopyLogButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(LogTextBox.Text);
        }
        catch
        {
            // Clipboard may be busy; ignore.
        }
    }
}