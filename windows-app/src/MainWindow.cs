using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AntigravitySwitcher
{
    public class MainWindow : Window
    {
        private AppSettings _settings;
        private List<AccountEntry> _accounts = new List<AccountEntry>();
        private Dictionary<string, AccountQuotaSnapshot> _quotas = new Dictionary<string, AccountQuotaSnapshot>(StringComparer.OrdinalIgnoreCase);
        private ContextWindowTelemetry _latestTelemetry;
        private FloatingHudWindow _hudWindow;
        private DispatcherTimer _pollTimer;

        // Header controls
        private TextBlock _activeAccountBadge;
        private TextBlock _lsStatusBadge;
        private Ellipse _lsStatusDot;
        private ToggleButton _monitorToggleBtn;
        private ToggleButton _hudToggleBtn;
        private ToggleButton _overlayModeToggleBtn;

        // Tab switching
        private Button _tabAccountsBtn;
        private Button _tabContextBtn;
        private Grid _accountsView;
        private Grid _contextView;

        // Accounts view controls
        private StackPanel _accountsStack;
        private Border _unsavedBanner;
        private TextBlock _unsavedBannerText;
        private TextBlock _accountsFooterStatus;

        // Context view controls
        private ComboBox _conversationCombo;
        private CheckBox _autoFollowCheck;
        private bool _updatingCombo;
        private TextBlock _ctxModelLabel;
        private TextBlock _ctxTokensLabel;
        private TextBlock _ctxPercentLabel;
        private Grid _ctxBarTrack;
        private Border _ctxBarFill;
        private TextBlock _ctxFreshVal;
        private TextBlock _ctxCacheVal;
        private TextBlock _ctxOutputVal;
        private TextBlock _ctxSpeedVal;
        private Button _compactNowBtn;
        private TextBlock _compactFeedbackText;
        private ToggleButton _autoCompactToggleBtn;
        private Button _acModePctBtn;
        private Button _acModeTokBtn;
        private TextBox _acCustomValBox;
        private StackPanel _acPresetsPanel;
        private TextBlock _acSummaryText;
        private StackPanel _perTaskStack;
        private TextBlock _perTaskCountBadge;

        private static readonly Brush BgMain = BrushFrom("#0B0F19");
        private static readonly Brush BgCard = BrushFrom("#131B2E");
        private static readonly Brush BgSubCard = BrushFrom("#0F172A");
        private static readonly Brush BorderSubtle = BrushFrom("#1E293B");
        private static readonly Brush TextPrimary = BrushFrom("#F8FAFC");
        private static readonly Brush TextMuted = BrushFrom("#94A3B8");
        private static readonly Brush AccentBlue = BrushFrom("#38BDF8");
        private static readonly Brush AccentIndigo = BrushFrom("#6366F1");
        private static readonly Brush StatusGreen = BrushFrom("#10B981");
        private static readonly Brush StatusAmber = BrushFrom("#F59E0B");
        private static readonly Brush StatusRed = BrushFrom("#EF4444");

        private static Brush BrushFrom(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        public MainWindow()
        {
            _settings = AccountStore.LoadSettings();

            Title = "Antigravity Studio • Account Switcher & Context Monitor";
            Width = 980;
            Height = 720;
            MinWidth = 820;
            MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = BgMain;
            Foreground = TextPrimary;
            FontFamily = new FontFamily("Segoe UI");

            BuildUi();

            Loaded += async (s, e) =>
            {
                await RefreshAccountsAndQuotasAsync();
                if (_settings.ContextMonitorEnabled)
                    await PollContextTelemetryAsync();
                if (_settings.FloatingHudVisible)
                    ShowHudWindow();
                StartPollingTimer();
            };

            Closing += (s, e) =>
            {
                SaveCurrentSettings();
                if (_hudWindow != null)
                {
                    try { _hudWindow.Close(); } catch { }
                }
            };
        }

        private void SaveCurrentSettings()
        {
            if (_hudWindow != null && _hudWindow.IsVisible)
            {
                _settings.HudLeft = _hudWindow.Left;
                _settings.HudTop = _hudWindow.Top;
            }
            AccountStore.SaveSettings(_settings);
        }

        private void StartPollingTimer()
        {
            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            _pollTimer.Tick += async (s, e) =>
            {
                if (_settings.ContextMonitorEnabled)
                    await PollContextTelemetryAsync();
            };
            _pollTimer.Start();
        }

        private void BuildUi()
        {
            var rootGrid = new Grid { Margin = new Thickness(18) };
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Header
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Nav tabs + global actions
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Body

            // 1. Header Card
            var headerCard = new Border
            {
                Background = BgCard,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 12, 16, 12)
            };
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleStack = new StackPanel();
            titleStack.Children.Add(new TextBlock
            {
                Text = "Antigravity Account Switcher & Context Studio",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimary
            });
            var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            _activeAccountBadge = new TextBlock
            {
                Text = "Active: Checking...",
                FontSize = 12,
                Foreground = AccentBlue,
                Margin = new Thickness(0, 0, 16, 0)
            };
            _lsStatusDot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = StatusAmber,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            _lsStatusBadge = new TextBlock
            {
                Text = "Language Server: Checking...",
                FontSize = 12,
                Foreground = TextMuted
            };
            statusRow.Children.Add(_activeAccountBadge);
            statusRow.Children.Add(_lsStatusDot);
            statusRow.Children.Add(_lsStatusBadge);
            titleStack.Children.Add(statusRow);
            Grid.SetColumn(titleStack, 0);
            headerGrid.Children.Add(titleStack);

            // Header Right Toggles: Context Monitor & Floating HUD
            var headerRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _monitorToggleBtn = MakeTogglePill("Context Monitor", _settings.ContextMonitorEnabled);
            _monitorToggleBtn.Click += async (s, e) =>
            {
                _settings.ContextMonitorEnabled = _monitorToggleBtn.IsChecked == true;
                UpdateToggleVisual(_monitorToggleBtn, "Context Monitor");
                SaveCurrentSettings();
                if (_settings.ContextMonitorEnabled)
                    await PollContextTelemetryAsync();
                else if (_hudWindow != null)
                    _hudWindow.UpdateTelemetry(_latestTelemetry, false);
            };
            _monitorToggleBtn.Margin = new Thickness(0, 0, 10, 0);

            _hudToggleBtn = MakeTogglePill("Floating HUD", _settings.FloatingHudVisible);
            _hudToggleBtn.Click += (s, e) =>
            {
                _settings.FloatingHudVisible = _hudToggleBtn.IsChecked == true;
                UpdateToggleVisual(_hudToggleBtn, "Floating HUD");
                if (_settings.FloatingHudVisible) ShowHudWindow();
                else if (_hudWindow != null) _hudWindow.Hide();
                SaveCurrentSettings();
            };
            _hudToggleBtn.Margin = new Thickness(0, 0, 10, 0);

            _overlayModeToggleBtn = MakeTogglePill("In-App Overlay", _settings.InAppOverlayMode);
            _overlayModeToggleBtn.ToolTip = "Pass --remote-debugging-port=0 when switching/launching Antigravity so the Composer Ring & Top-Bar Context Monitor render inside Antigravity itself.";
            _overlayModeToggleBtn.Click += (s, e) =>
            {
                _settings.InAppOverlayMode = _overlayModeToggleBtn.IsChecked == true;
                UpdateToggleVisual(_overlayModeToggleBtn, "In-App Overlay");
                SaveCurrentSettings();
            };

            headerRight.Children.Add(_monitorToggleBtn);
            headerRight.Children.Add(_hudToggleBtn);
            headerRight.Children.Add(_overlayModeToggleBtn);
            Grid.SetColumn(headerRight, 1);
            headerGrid.Children.Add(headerRight);

            headerCard.Child = headerGrid;
            Grid.SetRow(headerCard, 0);
            rootGrid.Children.Add(headerCard);

            // 2. Navigation Bar
            var navGrid = new Grid();
            navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            navGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _tabAccountsBtn = MakeTabButton("Accounts & Live Quotas", true);
            _tabAccountsBtn.Click += (s, e) => SwitchTab(true);
            Grid.SetColumn(_tabAccountsBtn, 0);
            navGrid.Children.Add(_tabAccountsBtn);

            _tabContextBtn = MakeTabButton("Context Window Monitor & Compact", false);
            _tabContextBtn.Click += (s, e) => SwitchTab(false);
            Grid.SetColumn(_tabContextBtn, 2);
            navGrid.Children.Add(_tabContextBtn);

            var actionToolbar = new StackPanel { Orientation = Orientation.Horizontal };
            var btnSaveCurrent = MakeActionButton("Save Active Session", "#1E293B", "#F8FAFC");
            btnSaveCurrent.Margin = new Thickness(0, 0, 8, 0);
            btnSaveCurrent.Click += async (s, e) => await HandleSaveCurrentAsync();

            var btnAddNew = MakeActionButton("+ Add Account (Logout)", "#1E293B", "#38BDF8");
            btnAddNew.Margin = new Thickness(0, 0, 8, 0);
            btnAddNew.Click += (s, e) => HandleLogoutAndAdd();

            var btnRefreshAll = MakeActionButton("Refresh Live Quotas", "#4F46E5", "#FFFFFF");
            btnRefreshAll.Click += async (s, e) => await RefreshAccountsAndQuotasAsync();

            actionToolbar.Children.Add(btnSaveCurrent);
            actionToolbar.Children.Add(btnAddNew);
            actionToolbar.Children.Add(btnRefreshAll);
            Grid.SetColumn(actionToolbar, 4);
            navGrid.Children.Add(actionToolbar);

            Grid.SetRow(navGrid, 2);
            rootGrid.Children.Add(navGrid);

            // 3. Body Content Host
            var bodyHost = new Grid();
            _accountsView = BuildAccountsView();
            _contextView = BuildContextView();
            _contextView.Visibility = Visibility.Collapsed;
            bodyHost.Children.Add(_accountsView);
            bodyHost.Children.Add(_contextView);

            Grid.SetRow(bodyHost, 4);
            rootGrid.Children.Add(bodyHost);

            Content = rootGrid;
        }

        private Grid BuildAccountsView()
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _unsavedBanner = new Border
            {
                Background = BrushFrom("#1E293B"),
                BorderBrush = AccentBlue,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 12),
                Visibility = Visibility.Collapsed
            };
            var bGrid = new Grid();
            bGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _unsavedBannerText = new TextBlock
            {
                Text = "Currently signed-in account is not saved yet.",
                Foreground = TextPrimary,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            var bSave = MakeActionButton("Save Now", "#0284C7", "#FFFFFF");
            bSave.Click += async (s, e) => await HandleSaveCurrentAsync();
            Grid.SetColumn(_unsavedBannerText, 0);
            Grid.SetColumn(bSave, 1);
            bGrid.Children.Add(_unsavedBannerText);
            bGrid.Children.Add(bSave);
            _unsavedBanner.Child = bGrid;
            Grid.SetRow(_unsavedBanner, 0);
            g.Children.Add(_unsavedBanner);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _accountsStack = new StackPanel();
            scroll.Content = _accountsStack;
            Grid.SetRow(scroll, 1);
            g.Children.Add(scroll);

            _accountsFooterStatus = new TextBlock
            {
                Text = "",
                Foreground = TextMuted,
                FontSize = 11.5,
                Margin = new Thickness(2, 8, 2, 0)
            };
            Grid.SetRow(_accountsFooterStatus, 2);
            g.Children.Add(_accountsFooterStatus);

            return g;
        }

        private Grid BuildContextView()
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Top selector card
            var selCard = MakeCard(14);
            var selGrid = new Grid();
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            selGrid.Children.Add(new TextBlock
            {
                Text = "Target Conversation:",
                Foreground = TextMuted,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            });

            _conversationCombo = new ComboBox
            {
                Height = 32,
                FontSize = 12.5,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _conversationCombo.SelectionChanged += async (s, e) =>
            {
                if (_updatingCombo) return;
                var item = _conversationCombo.SelectedItem as ConversationSummaryItem;
                if (item != null)
                {
                    _settings.SelectedCascadeId = item.CascadeId;
                    _settings.AutoFollowConversation = false;
                    _autoFollowCheck.IsChecked = false;
                    SaveCurrentSettings();
                    await PollContextTelemetryAsync();
                }
            };
            Grid.SetColumn(_conversationCombo, 2);
            selGrid.Children.Add(_conversationCombo);

            _autoFollowCheck = new CheckBox
            {
                Content = "Auto-follow latest",
                IsChecked = _settings.AutoFollowConversation,
                Foreground = TextPrimary,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            _autoFollowCheck.Click += async (s, e) =>
            {
                _settings.AutoFollowConversation = _autoFollowCheck.IsChecked == true;
                SaveCurrentSettings();
                await PollContextTelemetryAsync();
            };
            Grid.SetColumn(_autoFollowCheck, 4);
            selGrid.Children.Add(_autoFollowCheck);

            selCard.Child = selGrid;
            Grid.SetRow(selCard, 0);
            g.Children.Add(selCard);

            // Context Gauge + Compact Trigger Card
            var gaugeCard = MakeCard(18);
            var gaugeStack = new StackPanel();

            var topInfo = new Grid();
            topInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topInfo.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftLabels = new StackPanel();
            _ctxModelLabel = new TextBlock
            {
                Text = "Model: --",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary
            };
            _ctxTokensLabel = new TextBlock
            {
                Text = "Tokens: -- / --",
                FontSize = 13,
                Foreground = TextMuted,
                Margin = new Thickness(0, 4, 0, 0)
            };
            leftLabels.Children.Add(_ctxModelLabel);
            leftLabels.Children.Add(_ctxTokensLabel);
            Grid.SetColumn(leftLabels, 0);
            topInfo.Children.Add(leftLabels);

            _ctxPercentLabel = new TextBlock
            {
                Text = "--%",
                FontSize = 26,
                FontWeight = FontWeights.Bold,
                Foreground = AccentBlue,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_ctxPercentLabel, 1);
            topInfo.Children.Add(_ctxPercentLabel);

            gaugeStack.Children.Add(topInfo);

            // Big progress bar
            _ctxBarTrack = new Grid { Height = 16, Margin = new Thickness(0, 14, 0, 16) };
            _ctxBarTrack.Children.Add(new Border { Background = BgSubCard, CornerRadius = new CornerRadius(8), BorderBrush = BorderSubtle, BorderThickness = new Thickness(1) });
            _ctxBarFill = new Border { Background = AccentBlue, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            _ctxBarTrack.Children.Add(_ctxBarFill);
            gaugeStack.Children.Add(_ctxBarTrack);

            // Compact Action Row (Claude-style Compact Button)
            var compactRow = new Grid();
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _compactNowBtn = MakeActionButton("⚡ Compact Conversation (/compact)", "#4F46E5", "#FFFFFF");
            _compactNowBtn.Padding = new Thickness(18, 10, 18, 10);
            _compactNowBtn.FontSize = 13.5;
            _compactNowBtn.Click += async (s, e) => await HandleCompactTriggeredAsync();
            Grid.SetColumn(_compactNowBtn, 0);
            compactRow.Children.Add(_compactNowBtn);

            _compactFeedbackText = new TextBlock
            {
                Text = "Summarizes older turns in the selected conversation to free context window space.",
                Foreground = TextMuted,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_compactFeedbackText, 2);
            compactRow.Children.Add(_compactFeedbackText);

            gaugeStack.Children.Add(compactRow);
            gaugeCard.Child = gaugeStack;
            Grid.SetRow(gaugeCard, 2);
            g.Children.Add(gaugeCard);

            // Breakdown 4-card grid + Auto-Compact + Per-Task Token Usage
            var contextScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var contextContentStack = new StackPanel();

            var metricsGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            for (int i = 0; i < 4; i++)
            {
                metricsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (i < 3) metricsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            }

            _ctxFreshVal = AddMetricBox(metricsGrid, 0, "Fresh Input Tokens", "--");
            _ctxCacheVal = AddMetricBox(metricsGrid, 2, "Cached Read Tokens", "--");
            _ctxOutputVal = AddMetricBox(metricsGrid, 4, "Output / Thinking", "--");
            _ctxSpeedVal = AddMetricBox(metricsGrid, 6, "TTFT / Stream Time", "--");
            contextContentStack.Children.Add(metricsGrid);

            // Auto-Compact Card
            var acCard = MakeCard(14);
            acCard.Margin = new Thickness(0, 0, 0, 12);
            var acStack = new StackPanel();
            var acTop = new Grid();
            acTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            acTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var acTitleStack = new StackPanel();
            acTitleStack.Children.Add(new TextBlock { Text = "Auto-Compact Threshold", Foreground = TextPrimary, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            _acSummaryText = new TextBlock { Text = "Off (manual compact only)", Foreground = TextMuted, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
            acTitleStack.Children.Add(_acSummaryText);
            Grid.SetColumn(acTitleStack, 0);
            acTop.Children.Add(acTitleStack);

            _autoCompactToggleBtn = MakeTogglePill("Auto-Compact", _settings.AutoCompactEnabled);
            _autoCompactToggleBtn.Click += (s, e) =>
            {
                _settings.AutoCompactEnabled = _autoCompactToggleBtn.IsChecked == true;
                UpdateToggleVisual(_autoCompactToggleBtn, "Auto-Compact");
                SaveCurrentSettings();
                RefreshAutoCompactControls();
            };
            Grid.SetColumn(_autoCompactToggleBtn, 1);
            acTop.Children.Add(_autoCompactToggleBtn);
            acStack.Children.Add(acTop);

            var acControlsRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            _acModePctBtn = MakeActionButton("% Percent", "#1E293B", "#38BDF8");
            _acModePctBtn.Margin = new Thickness(0, 0, 6, 0);
            _acModePctBtn.Click += (s, e) =>
            {
                _settings.AutoCompactMode = "pct";
                SaveCurrentSettings();
                RefreshAutoCompactControls();
            };
            _acModeTokBtn = MakeActionButton("k Tokens", "#1E293B", "#94A3B8");
            _acModeTokBtn.Margin = new Thickness(0, 0, 12, 0);
            _acModeTokBtn.Click += (s, e) =>
            {
                _settings.AutoCompactMode = "tokens";
                SaveCurrentSettings();
                RefreshAutoCompactControls();
            };
            acControlsRow.Children.Add(_acModePctBtn);
            acControlsRow.Children.Add(_acModeTokBtn);

            _acPresetsPanel = new StackPanel { Orientation = Orientation.Horizontal };
            acControlsRow.Children.Add(_acPresetsPanel);

            _acCustomValBox = new TextBox
            {
                Width = 64,
                Height = 28,
                FontSize = 12,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(10, 0, 6, 0),
                Background = BgSubCard,
                Foreground = TextPrimary,
                BorderBrush = BorderSubtle
            };
            var applyBtn = MakeActionButton("Set", "#4F46E5", "#FFFFFF");
            applyBtn.Click += (s, e) =>
            {
                int val;
                if (!int.TryParse(_acCustomValBox.Text.Trim(), out val)) return;
                _settings.AutoCompactEnabled = true;
                _autoCompactToggleBtn.IsChecked = true;
                UpdateToggleVisual(_autoCompactToggleBtn, "Auto-Compact");
                if (string.Equals(_settings.AutoCompactMode, "tokens", StringComparison.OrdinalIgnoreCase))
                    _settings.AutoCompactThresholdTokens = Math.Max(25000, Math.Min(950000, val * 1000));
                else
                    _settings.AutoCompactThresholdPct = Math.Max(15, Math.Min(95, val));
                SaveCurrentSettings();
                RefreshAutoCompactControls();
            };
            acControlsRow.Children.Add(_acCustomValBox);
            acControlsRow.Children.Add(applyBtn);
            acStack.Children.Add(acControlsRow);
            acCard.Child = acStack;
            contextContentStack.Children.Add(acCard);
            RefreshAutoCompactControls();

            // Per-Task Token Usage Card
            var tasksCard = MakeCard(14);
            var tasksHeader = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            tasksHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tasksHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tasksHeader.Children.Add(new TextBlock { Text = "Per-Task Token Usage", Foreground = TextPrimary, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            _perTaskCountBadge = new TextBlock { Text = "0 tasks", Foreground = TextMuted, FontSize = 11.5 };
            Grid.SetColumn(_perTaskCountBadge, 1);
            tasksHeader.Children.Add(_perTaskCountBadge);

            var tasksOuter = new StackPanel();
            tasksOuter.Children.Add(tasksHeader);
            _perTaskStack = new StackPanel();
            tasksOuter.Children.Add(_perTaskStack);
            tasksCard.Child = tasksOuter;
            contextContentStack.Children.Add(tasksCard);

            contextScroll.Content = contextContentStack;
            Grid.SetRow(contextScroll, 4);
            g.Children.Add(contextScroll);

            return g;
        }

        private TextBlock AddMetricBox(Grid parent, int col, string title, string initialVal)
        {
            var card = MakeCard(14);
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, Foreground = TextMuted, FontSize = 11.5 });
            var valBlock = new TextBlock
            {
                Text = initialVal,
                Foreground = TextPrimary,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 6, 0, 0)
            };
            sp.Children.Add(valBlock);
            card.Child = sp;
            Grid.SetColumn(card, col);
            parent.Children.Add(card);
            return valBlock;
        }

        private void SwitchTab(bool showAccounts)
        {
            _accountsView.Visibility = showAccounts ? Visibility.Visible : Visibility.Collapsed;
            _contextView.Visibility = showAccounts ? Visibility.Collapsed : Visibility.Visible;
            UpdateTabVisual(_tabAccountsBtn, showAccounts);
            UpdateTabVisual(_tabContextBtn, !showAccounts);
        }

        private static Border MakeCard(double padding)
        {
            return new Border
            {
                Background = BgCard,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(padding)
            };
        }

        private static ToggleButton MakeTogglePill(string label, bool isChecked)
        {
            var tb = new ToggleButton
            {
                IsChecked = isChecked,
                Padding = new Thickness(12, 6, 12, 6),
                BorderThickness = new Thickness(1),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            tb.Resources.Add(typeof(Border), CreateRoundedStyle(8));
            UpdateToggleVisual(tb, label);
            return tb;
        }

        private static void UpdateToggleVisual(ToggleButton tb, string label)
        {
            bool on = tb.IsChecked == true;
            tb.Content = (on ? "● " : "○ ") + label + (on ? ": ON" : ": OFF");
            tb.Background = on ? BrushFrom("#0F2942") : BgSubCard;
            tb.BorderBrush = on ? AccentBlue : BorderSubtle;
            tb.Foreground = on ? AccentBlue : TextMuted;
        }

        private static Button MakeTabButton(string text, bool active)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(14, 8, 14, 8),
                BorderThickness = new Thickness(1),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            b.Resources.Add(typeof(Border), CreateRoundedStyle(8));
            UpdateTabVisual(b, active);
            return b;
        }

        private static void UpdateTabVisual(Button b, bool active)
        {
            b.Background = active ? AccentIndigo : BgCard;
            b.BorderBrush = active ? AccentIndigo : BorderSubtle;
            b.Foreground = active ? Brushes.White : TextMuted;
        }

        private static Button MakeActionButton(string text, string bgHex, string fgHex)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(12, 7, 12, 7),
                Background = BrushFrom(bgHex),
                Foreground = BrushFrom(fgHex),
                BorderThickness = new Thickness(0),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            b.Resources.Add(typeof(Border), CreateRoundedStyle(8));
            return b;
        }

        private static Style CreateRoundedStyle(double radius)
        {
            var st = new Style(typeof(Border));
            st.Setters.Add(new Setter(Border.CornerRadiusProperty, new CornerRadius(radius)));
            return st;
        }

        private async Task RefreshAccountsAndQuotasAsync()
        {
            _accountsFooterStatus.Text = "Repairing tokens & querying live quotas across all accounts...";
            _accounts = AccountStore.LoadSavedAccounts();
            var activePreview = AccountStore.GetCurrentActiveAccountPreview();

            if (activePreview != null)
            {
                _activeAccountBadge.Text = "Active: " + (!string.IsNullOrEmpty(activePreview.Email) ? activePreview.Email : "Signed In");
                bool alreadySaved = _accounts.Any(a => a.IsActive);
                if (!alreadySaved)
                {
                    _unsavedBannerText.Text = string.Format("Active account ({0}) is not saved in your switcher list yet.", activePreview.Email);
                    _unsavedBanner.Visibility = Visibility.Visible;
                }
                else
                {
                    _unsavedBanner.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                _activeAccountBadge.Text = "Active: Not Signed In";
                _unsavedBanner.Visibility = Visibility.Collapsed;
            }

            RenderAccountCards();

            var daemon = QuotaAndLsClient.DiscoverActiveLanguageServer();

            var tasks = _accounts.Select(async acc =>
            {
                var snap = await QuotaAndLsClient.FetchAccountQuotaAsync(
                    acc, acc.IsActive ? daemon : null);
                lock (_quotas)
                {
                    _quotas[acc.Key] = snap;
                }
            }).ToArray();

            await Task.WhenAll(tasks);
            RenderAccountCards();
            _accountsFooterStatus.Text = string.Format(
                "Loaded {0} saved account(s). Live quotas updated at {1:HH:mm:ss}.",
                _accounts.Count, DateTime.Now);
        }

        private void RenderAccountCards()
        {
            _accountsStack.Children.Clear();
            if (_accounts.Count == 0)
            {
                var empty = MakeCard(24);
                empty.Child = new TextBlock
                {
                    Text = "No saved accounts yet. Click 'Save Active Session' above to add your current Antigravity account.",
                    Foreground = TextMuted,
                    FontSize = 13
                };
                _accountsStack.Children.Add(empty);
                return;
            }

            foreach (var acc in _accounts)
            {
                AccountQuotaSnapshot snap = null;
                lock (_quotas)
                {
                    if (_quotas.ContainsKey(acc.Key)) snap = _quotas[acc.Key];
                }
                _accountsStack.Children.Add(BuildAccountCard(acc, snap));
            }
        }

        private UIElement BuildAccountCard(AccountEntry acc, AccountQuotaSnapshot snap)
        {
            var card = new Border
            {
                Background = BgCard,
                BorderBrush = acc.IsActive ? StatusGreen : BorderSubtle,
                BorderThickness = new Thickness(acc.IsActive ? 1.5 : 1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16),
                Margin = new Thickness(0, 0, 0, 12)
            };

            var stack = new StackPanel();

            // Card Top Row
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var idStack = new StackPanel();
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
            nameRow.Children.Add(new TextBlock
            {
                Text = acc.Email,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (acc.IsActive)
            {
                var badge = new Border
                {
                    Background = BrushFrom("#064E3B"),
                    BorderBrush = StatusGreen,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                badge.Child = new TextBlock { Text = "ACTIVE", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = StatusGreen };
                nameRow.Children.Add(badge);
            }

            if (!string.Equals(acc.Label, acc.Email, StringComparison.OrdinalIgnoreCase))
            {
                nameRow.Children.Add(new TextBlock
                {
                    Text = "  •  " + acc.Label,
                    FontSize = 12.5,
                    Foreground = AccentBlue,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            if (snap != null && snap.Success && !string.IsNullOrEmpty(snap.PlanName))
            {
                var planBadge = new Border
                {
                    Background = BrushFrom("#1E293B"),
                    BorderBrush = BrushFrom("#334155"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                planBadge.Child = new TextBlock { Text = snap.PlanName, FontSize = 10.5, Foreground = AccentBlue };
                nameRow.Children.Add(planBadge);
            }

            idStack.Children.Add(nameRow);
            idStack.Children.Add(new TextBlock
            {
                Text = "Saved: " + (string.IsNullOrEmpty(acc.SavedAt) ? "Unknown" : acc.SavedAt),
                FontSize = 11.5,
                Foreground = TextMuted,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(idStack, 0);
            top.Children.Add(idStack);

            // Buttons
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!acc.IsActive)
            {
                var swBtn = MakeActionButton("Switch to Account", "#0284C7", "#FFFFFF");
                swBtn.Margin = new Thickness(0, 0, 8, 0);
                swBtn.Click += (s, e) => HandleSwitchToAccount(acc);
                btnRow.Children.Add(swBtn);
            }

            var refBtn = MakeActionButton("Refresh", "#1E293B", "#F8FAFC");
            refBtn.Margin = new Thickness(0, 0, 8, 0);
            refBtn.Click += async (s, e) =>
            {
                var daemon = QuotaAndLsClient.DiscoverActiveLanguageServer();
                var one = await QuotaAndLsClient.FetchAccountQuotaAsync(acc, acc.IsActive ? daemon : null);
                lock (_quotas) { _quotas[acc.Key] = one; }
                RenderAccountCards();
            };
            btnRow.Children.Add(refBtn);

            var renBtn = MakeActionButton("Label", "#1E293B", "#94A3B8");
            renBtn.Margin = new Thickness(0, 0, 8, 0);
            renBtn.Click += async (s, e) =>
            {
                string next = PromptInput("Rename Account Label", "Custom label for " + acc.Email + ":", acc.Label);
                if (!string.IsNullOrWhiteSpace(next))
                {
                    AccountStore.RenameAccountLabel(acc.Key, next);
                    await RefreshAccountsAndQuotasAsync();
                }
            };
            btnRow.Children.Add(renBtn);

            var delBtn = MakeActionButton("Delete", "#3F1D2B", "#FCA5A5");
            delBtn.Click += async (s, e) =>
            {
                if (MessageBox.Show("Remove saved account '" + acc.Email + "' from switcher?", "Confirm Delete",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                {
                    AccountStore.DeleteSavedAccount(acc.Key);
                    await RefreshAccountsAndQuotasAsync();
                }
            };
            btnRow.Children.Add(delBtn);

            Grid.SetColumn(btnRow, 1);
            top.Children.Add(btnRow);
            stack.Children.Add(top);

            // Quota section
            if (snap == null)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "Fetching live models & quota...",
                    Foreground = TextMuted,
                    FontSize = 12,
                    Margin = new Thickness(0, 12, 0, 0)
                });
            }
            else if (!snap.Success)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "Quota unavailable: " + snap.ErrorMessage,
                    Foreground = StatusRed,
                    FontSize = 12,
                    Margin = new Thickness(0, 12, 0, 0)
                });
            }
            else
            {
                var summaryGrid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
                summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                string geminiSub = snap.HasGemini5h
                    ? string.Format("5-Hour: {0:0.0}% ({1})  •  Weekly Reset: {2}", snap.Gemini5hRemainingPct, snap.Gemini5hResetSummary, snap.GeminiResetSummary)
                    : "Reset: " + snap.GeminiResetSummary;
                var gBar = BuildQuotaPoolBox("Gemini Models (Pro & Flash)", snap.GeminiRemainingPct, geminiSub);
                Grid.SetColumn(gBar, 0);
                summaryGrid.Children.Add(gBar);

                var cBar = BuildClaudeDualQuotaBox(snap);
                Grid.SetColumn(cBar, 2);
                summaryGrid.Children.Add(cBar);

                stack.Children.Add(summaryGrid);

                // Expandable per-model details
                var expander = new Expander
                {
                    Header = string.Format("Available Models ({0} live models)", snap.Models.Count),
                    Foreground = TextMuted,
                    FontSize = 12,
                    Margin = new Thickness(0, 10, 0, 0),
                    IsExpanded = acc.IsActive
                };
                var modelsGrid = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
                foreach (var m in snap.Models)
                {
                    var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    row.Children.Add(new TextBlock
                    {
                        Text = m.DisplayName,
                        Foreground = TextPrimary,
                        FontSize = 11.5,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });

                    var miniTrack = new Grid { Height = 7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
                    miniTrack.Children.Add(new Border { Background = BgSubCard, CornerRadius = new CornerRadius(3.5) });
                    miniTrack.Children.Add(new Border
                    {
                        Background = BrushFrom(QuotaColorHex(m.RemainingPercent)),
                        CornerRadius = new CornerRadius(3.5),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Width = Math.Max(2, 124.0 * (m.RemainingPercent / 100.0))
                    });
                    Grid.SetColumn(miniTrack, 1);
                    row.Children.Add(miniTrack);

                    var pctTb = new TextBlock
                    {
                        Text = string.Format("{0:0.0}%", m.RemainingPercent),
                        Foreground = BrushFrom(QuotaColorHex(m.RemainingPercent)),
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold
                    };
                    Grid.SetColumn(pctTb, 2);
                    row.Children.Add(pctTb);

                    var rstTb = new TextBlock
                    {
                        Text = m.ResetSummary,
                        Foreground = TextMuted,
                        FontSize = 11
                    };
                    Grid.SetColumn(rstTb, 3);
                    row.Children.Add(rstTb);

                    modelsGrid.Children.Add(row);
                }
                expander.Content = modelsGrid;
                stack.Children.Add(expander);
            }

            card.Child = stack;
            return card;
        }

        private Border BuildQuotaPoolBox(string title, double remainingPct, string subText)
        {
            var box = new Border
            {
                Background = BgSubCard,
                BorderBrush = remainingPct <= 0 ? StatusRed : BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9)
            };
            var sp = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(new TextBlock { Text = title, Foreground = TextPrimary, FontSize = 12, FontWeight = FontWeights.SemiBold });
            string badgeTxt = remainingPct <= 0 ? "EXHAUSTED 0%" : string.Format("{0:0.0}% left", remainingPct);
            var valTb = new TextBlock
            {
                Text = badgeTxt,
                Foreground = BrushFrom(QuotaColorHex(remainingPct)),
                FontSize = 12,
                FontWeight = FontWeights.Bold
            };
            Grid.SetColumn(valTb, 1);
            top.Children.Add(valTb);
            sp.Children.Add(top);

            var track = new Grid { Height = 8, Margin = new Thickness(0, 7, 0, 5) };
            track.Children.Add(new Border { Background = BrushFrom("#1E293B"), CornerRadius = new CornerRadius(4) });
            track.Children.Add(new Border
            {
                Background = BrushFrom(QuotaColorHex(remainingPct)),
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = remainingPct <= 0 ? 0 : Math.Max(4, 350.0 * (remainingPct / 100.0))
            });
            sp.Children.Add(track);

            sp.Children.Add(new TextBlock { Text = subText, Foreground = TextMuted, FontSize = 11, TextWrapping = TextWrapping.Wrap });
            box.Child = sp;
            return box;
        }

        private Border BuildClaudeDualQuotaBox(AccountQuotaSnapshot snap)
        {
            double eff = snap.ClaudeEffectiveRemainingPct;
            var box = new Border
            {
                Background = BgSubCard,
                BorderBrush = eff <= 0 ? StatusRed : BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9)
            };
            var sp = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(new TextBlock { Text = "Claude & GPT Models (5h / Weekly)", Foreground = TextPrimary, FontSize = 12, FontWeight = FontWeights.SemiBold });
            string effLabel = eff <= 0 ? "5H EXHAUSTED" : string.Format("5h: {0:0.0}% • Wk: {1:0.0}%", snap.Claude5hRemainingPct, snap.ClaudeWeeklyRemainingPct);
            var valTb = new TextBlock
            {
                Text = effLabel,
                Foreground = BrushFrom(QuotaColorHex(eff)),
                FontSize = 11.5,
                FontWeight = FontWeights.Bold
            };
            Grid.SetColumn(valTb, 1);
            top.Children.Add(valTb);
            sp.Children.Add(top);

            // 5-hour bar
            var track5h = new Grid { Height = 6, Margin = new Thickness(0, 6, 0, 3) };
            track5h.Children.Add(new Border { Background = BrushFrom("#1E293B"), CornerRadius = new CornerRadius(3) });
            track5h.Children.Add(new Border
            {
                Background = BrushFrom(QuotaColorHex(snap.Claude5hRemainingPct)),
                CornerRadius = new CornerRadius(3),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = snap.Claude5hRemainingPct <= 0 ? 0 : Math.Max(4, 350.0 * (snap.Claude5hRemainingPct / 100.0))
            });
            sp.Children.Add(track5h);

            // Weekly bar
            var trackWk = new Grid { Height = 6, Margin = new Thickness(0, 2, 0, 5) };
            trackWk.Children.Add(new Border { Background = BrushFrom("#1E293B"), CornerRadius = new CornerRadius(3) });
            trackWk.Children.Add(new Border
            {
                Background = BrushFrom(QuotaColorHex(snap.ClaudeWeeklyRemainingPct)),
                CornerRadius = new CornerRadius(3),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = snap.ClaudeWeeklyRemainingPct <= 0 ? 0 : Math.Max(4, 350.0 * (snap.ClaudeWeeklyRemainingPct / 100.0))
            });
            sp.Children.Add(trackWk);

            sp.Children.Add(new TextBlock
            {
                Text = string.Format("5h Reset: {0}  •  Weekly: {1}", snap.Claude5hResetSummary, snap.ClaudeWeeklyResetSummary),
                Foreground = TextMuted,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            });
            box.Child = sp;
            return box;
        }

        private static string QuotaColorHex(double remainingPct)
        {
            if (remainingPct <= 15) return "#EF4444";
            if (remainingPct <= 45) return "#F59E0B";
            return "#10B981";
        }

        private void HandleSwitchToAccount(AccountEntry acc)
        {
            var res = MessageBox.Show(
                "Switch Antigravity to:\n" + acc.Email + "\n\nOpen Antigravity windows will close and relaunch automatically.",
                "Confirm Account Switch",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (res != MessageBoxResult.Yes) return;

            try
            {
                AccountStore.SwitchToAccount(acc, _settings.InAppOverlayMode);
                var bgRefresh = RefreshAccountsAndQuotasAsync();
                MessageBox.Show("Switched to " + acc.Email + "!\nAntigravity is relaunching.", "Switched",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Switch failed:\n" + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task HandleSaveCurrentAsync()
        {
            try
            {
                string email = AccountStore.SaveCurrentSessionToDisk();
                await RefreshAccountsAndQuotasAsync();
                MessageBox.Show("Saved account: " + email, "Saved", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not save current session:\n" + ex.Message, "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void HandleLogoutAndAdd()
        {
            var active = AccountStore.GetCurrentActiveAccountPreview();
            if (active != null)
            {
                var saveFirst = MessageBox.Show(
                    "Save current account (" + active.Email + ") before signing out?",
                    "Save Before Sign Out",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);
                if (saveFirst == MessageBoxResult.Cancel) return;
                if (saveFirst == MessageBoxResult.Yes)
                {
                    try { AccountStore.SaveCurrentSessionToDisk(); } catch { }
                }
            }

            try
            {
                AccountStore.LogoutAndLaunchForNewSignIn(_settings.InAppOverlayMode);
                var bgRefresh = RefreshAccountsAndQuotasAsync();
                MessageBox.Show("Signed out! Antigravity is reopening for your new login.\nOnce signed in, click 'Save Active Session'.",
                    "Add New Account", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Logout failed:\n" + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task PollContextTelemetryAsync()
        {
            var t = await QuotaAndLsClient.FetchContextTelemetryAsync(_settings.SelectedCascadeId, _settings.AutoFollowConversation);
            _latestTelemetry = t;

            if (!t.Connected)
            {
                _lsStatusDot.Fill = StatusRed;
                _lsStatusBadge.Text = "Language Server: Offline";
                _ctxModelLabel.Text = "Antigravity Offline";
                _ctxTokensLabel.Text = t.StatusMessage;
                _ctxPercentLabel.Text = "--%";
                _ctxBarFill.Width = 0;
                _compactNowBtn.IsEnabled = false;
            }
            else
            {
                _lsStatusDot.Fill = t.IsRunning ? StatusAmber : StatusGreen;
                _lsStatusBadge.Text = string.Format("Language Server: Connected (Port {0})", t.DaemonPort);

                _updatingCombo = true;
                try
                {
                    _conversationCombo.ItemsSource = t.Conversations;
                    _conversationCombo.DisplayMemberPath = "DisplayLine";
                    if (!string.IsNullOrEmpty(t.CascadeId))
                    {
                        var sel = t.Conversations.FirstOrDefault(c => string.Equals(c.CascadeId, t.CascadeId, StringComparison.OrdinalIgnoreCase));
                        if (sel != null) _conversationCombo.SelectedItem = sel;
                    }
                }
                finally { _updatingCombo = false; }

                _ctxModelLabel.Text = string.Format("{0}  •  {1}", t.ConversationTitle ?? "", t.ModelDisplayName ?? "");
                _ctxTokensLabel.Text = string.Format("Context Occupancy: {0:N0} / {1:N0} tokens", t.TotalContextTokens, t.ContextLimitTokens);

                double pct = t.ContextUsedPercent;
                _ctxPercentLabel.Text = string.Format("{0:0.0}%", pct);
                string hex = pct >= 80 ? "#EF4444" : (pct >= 55 ? "#F59E0B" : "#38BDF8");
                _ctxPercentLabel.Foreground = BrushFrom(hex);
                _ctxBarFill.Background = BrushFrom(hex);
                double w = _ctxBarTrack.ActualWidth > 0 ? _ctxBarTrack.ActualWidth : 800;
                _ctxBarFill.Width = Math.Max(4, w * Math.Min(1.0, pct / 100.0));

                _ctxFreshVal.Text = string.Format("{0:N0}", t.InputTokens);
                _ctxCacheVal.Text = string.Format("{0:N0} ({1:0.0}% hit)", t.CacheReadTokens, t.CacheHitPercent);
                _ctxOutputVal.Text = string.Format("{0:N0} (think: {1:N0})", t.OutputTokens, t.ThinkingTokens);
                _ctxSpeedVal.Text = string.Format("{0:0.00}s / {1:0.00}s", t.TimeToFirstTokenSeconds, t.StreamingDurationSeconds);

                _compactNowBtn.IsEnabled = !string.IsNullOrEmpty(t.CascadeId) && !t.IsRunning;
                if (t.IsRunning)
                    _compactFeedbackText.Text = "Turn is currently running — Compact unlocks as soon as generation finishes.";

                RenderPerTaskList(t.Tasks);

                string autoMsg = await QuotaAndLsClient.EvaluateAndRunAutoCompactAsync(t);
                if (!string.IsNullOrEmpty(autoMsg))
                    _compactFeedbackText.Text = autoMsg;
            }

            if (_hudWindow != null && _hudWindow.IsVisible)
                _hudWindow.UpdateTelemetry(t, _settings.ContextMonitorEnabled);
        }

        private void RefreshAutoCompactControls()
        {
            if (_acSummaryText == null) return;
            bool isTok = string.Equals(_settings.AutoCompactMode, "tokens", StringComparison.OrdinalIgnoreCase);

            _acModePctBtn.Background = BrushFrom(!isTok ? "#0F2942" : "#1E293B");
            _acModePctBtn.Foreground = BrushFrom(!isTok ? "#38BDF8" : "#94A3B8");
            _acModeTokBtn.Background = BrushFrom(isTok ? "#0F2942" : "#1E293B");
            _acModeTokBtn.Foreground = BrushFrom(isTok ? "#38BDF8" : "#94A3B8");

            _acSummaryText.Text = _settings.AutoCompactEnabled
                ? (isTok
                    ? string.Format("Active — auto-compacts at {0:N0}k tokens", _settings.AutoCompactThresholdTokens / 1000)
                    : string.Format("Active — auto-compacts at {0}% context", _settings.AutoCompactThresholdPct))
                : "Off (manual compact only)";

            _acCustomValBox.Text = isTok
                ? (_settings.AutoCompactThresholdTokens / 1000).ToString()
                : _settings.AutoCompactThresholdPct.ToString();

            _acPresetsPanel.Children.Clear();
            int[] presets = isTok ? new[] { 100, 150, 200, 300, 500 } : new[] { 30, 45, 60, 75, 85 };
            foreach (int p in presets)
            {
                bool active = isTok ? ((_settings.AutoCompactThresholdTokens / 1000) == p) : (_settings.AutoCompactThresholdPct == p);
                var b = MakeActionButton(isTok ? (p + "k") : (p + "%"), active ? "#0284C7" : "#1E293B", active ? "#FFFFFF" : "#94A3B8");
                b.Margin = new Thickness(0, 0, 5, 0);
                int val = p;
                b.Click += (s, e) =>
                {
                    _settings.AutoCompactEnabled = true;
                    _autoCompactToggleBtn.IsChecked = true;
                    UpdateToggleVisual(_autoCompactToggleBtn, "Auto-Compact");
                    if (isTok) _settings.AutoCompactThresholdTokens = val * 1000;
                    else _settings.AutoCompactThresholdPct = val;
                    SaveCurrentSettings();
                    RefreshAutoCompactControls();
                };
                _acPresetsPanel.Children.Add(b);
            }
        }

        private static string FormatCompactK(long tokens)
        {
            if (Math.Abs(tokens) >= 1000000) return string.Format("{0:0.00}M", tokens / 1000000.0);
            if (Math.Abs(tokens) >= 1000) return string.Format("{0:0.0}k", tokens / 1000.0);
            return tokens.ToString();
        }

        private void RenderPerTaskList(List<TaskTokenUsageItem> tasks)
        {
            if (_perTaskStack == null) return;
            _perTaskStack.Children.Clear();
            int count = tasks != null ? tasks.Count : 0;
            _perTaskCountBadge.Text = count + " task(s)";
            if (count == 0)
            {
                _perTaskStack.Children.Add(new TextBlock { Text = "No user tasks recorded yet.", Foreground = TextMuted, FontSize = 12 });
                return;
            }

            long maxNew = Math.Max(1, tasks.Max(t => t.NewTokensUsed));
            foreach (var t in tasks)
            {
                var rowBox = new Border
                {
                    Background = BgSubCard,
                    BorderBrush = BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var sp = new StackPanel();
                var top = new Grid();
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                top.Children.Add(new TextBlock
                {
                    Text = string.Format("#{0}  {1}", t.TaskNumber, t.Title),
                    Foreground = TextPrimary,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                bool isNeg = t.ContextDeltaTokens < 0;
                var deltaBadge = new TextBlock
                {
                    Text = isNeg ? ("Compacted " + FormatCompactK(t.ContextDeltaTokens)) : ("+" + FormatCompactK(t.ContextDeltaTokens) + " ctx"),
                    Foreground = isNeg ? StatusGreen : AccentBlue,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(10, 0, 0, 0)
                };
                Grid.SetColumn(deltaBadge, 1);
                top.Children.Add(deltaBadge);
                sp.Children.Add(top);

                sp.Children.Add(new TextBlock
                {
                    Text = string.Format("New: {0} (In {1} + Out {2})  •  Cache: {3}  •  {4} call(s)",
                        FormatCompactK(t.NewTokensUsed), FormatCompactK(t.FreshInputTokens),
                        FormatCompactK(t.OutputTokens), FormatCompactK(t.CacheReadTokens), t.CallCount),
                    Foreground = TextMuted,
                    FontSize = 11,
                    Margin = new Thickness(0, 3, 0, 5)
                });

                var track = new Grid { Height = 4 };
                track.Children.Add(new Border { Background = BrushFrom("#1E293B"), CornerRadius = new CornerRadius(2) });
                track.Children.Add(new Border
                {
                    Background = AccentIndigo,
                    CornerRadius = new CornerRadius(2),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Width = Math.Max(8, 760.0 * ((double)t.NewTokensUsed / maxNew))
                });
                sp.Children.Add(track);

                rowBox.Child = sp;
                _perTaskStack.Children.Add(rowBox);
            }
        }

        private async Task HandleCompactTriggeredAsync()
        {
            if (_latestTelemetry == null || string.IsNullOrEmpty(_latestTelemetry.CascadeId))
            {
                _compactFeedbackText.Text = "No active conversation selected to compact.";
                return;
            }
            if (_latestTelemetry.IsRunning)
            {
                _compactFeedbackText.Text = "Please wait for the active response to finish before compacting.";
                return;
            }

            _compactNowBtn.IsEnabled = false;
            _compactFeedbackText.Text = "Sending /compact command to language server...";
            string res = await QuotaAndLsClient.TriggerCompactAsync(_latestTelemetry.CascadeId);
            if (res == "OK")
            {
                _compactFeedbackText.Text = "Compaction triggered! Refreshing context window telemetry...";
                await Task.Delay(1200);
                await PollContextTelemetryAsync();
            }
            else
            {
                _compactFeedbackText.Text = res;
                _compactNowBtn.IsEnabled = true;
            }
        }

        private void ShowHudWindow()
        {
            if (_hudWindow == null)
            {
                _hudWindow = new FloatingHudWindow(
                    _settings,
                    async () => await HandleCompactTriggeredAsync(),
                    () =>
                    {
                        Show();
                        WindowState = WindowState.Normal;
                        Activate();
                        SwitchTab(false);
                    },
                    () =>
                    {
                        _settings.FloatingHudVisible = false;
                        _hudToggleBtn.IsChecked = false;
                        UpdateToggleVisual(_hudToggleBtn, "Floating HUD");
                        SaveCurrentSettings();
                    });
            }
            _hudWindow.Show();
            _hudWindow.UpdateTelemetry(_latestTelemetry, _settings.ContextMonitorEnabled);
        }

        private static string PromptInput(string title, string prompt, string defaultValue)
        {
            var dlg = new Window
            {
                Title = title,
                Width = 400,
                Height = 165,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Background = BgMain,
                Foreground = TextPrimary,
                ResizeMode = ResizeMode.NoResize
            };
            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock { Text = prompt, Foreground = TextPrimary, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 8) });
            var tb = new TextBox { Text = defaultValue ?? "", Height = 28, FontSize = 13, Padding = new Thickness(4) };
            sp.Children.Add(tb);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            string result = null;
            var okBtn = MakeActionButton("Save", "#4F46E5", "#FFFFFF");
            okBtn.Click += (s, e) => { result = tb.Text; dlg.DialogResult = true; dlg.Close(); };
            var cancelBtn = MakeActionButton("Cancel", "#1E293B", "#94A3B8");
            cancelBtn.Margin = new Thickness(8, 0, 0, 0);
            cancelBtn.Click += (s, e) => { dlg.DialogResult = false; dlg.Close(); };
            btns.Children.Add(cancelBtn);
            btns.Children.Add(okBtn);
            sp.Children.Add(btns);
            dlg.Content = sp;
            dlg.ShowDialog();
            return result;
        }
    }
}
