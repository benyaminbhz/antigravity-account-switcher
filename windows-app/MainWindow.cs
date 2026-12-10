using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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

        private bool _isLight;
        private int _activeTab; // 0 = Accounts, 1 = Context, 2 = Settings

        // Palette brushes (strict 3-color system: Neutral Base + AAA Contrast Ink + Precision Signal Crimson #E51937)
        private Brush _bgCanvas;
        private Brush _bgCard;
        private Brush _bgSub;
        private Brush _bgElevated;
        private Brush _borderSubtle;
        private Brush _borderStrong;
        private Brush _inkPrimary;
        private Brush _inkMuted;
        private Brush _barNormal;
        private Brush _ctaGradient;
        private static readonly Brush RedPrimary = BrushFrom("#E51937");

        // Root layered shell
        private Grid _rootShell;
        private Border _textureLayer;
        private Ellipse _auraRed;
        private Ellipse _auraNeutral;

        // Header controls
        private TextBlock _titleBlock;
        private TextBlock _headerStatusText;
        private Ellipse _lsStatusDot;
        private string _activeAccountShort = "Checking...";
        private string _lsShortStatus = "Checking...";
        private bool _lsIsOffline;
        private Button _tabAccountsBtn;
        private Button _tabContextBtn;
        private Button _tabSettingsBtn;

        // Views
        private Grid _bodyHost;
        private Grid _accountsView;
        private Grid _contextView;
        private ScrollViewer _settingsView;

        // Accounts view controls
        private StackPanel _accountsStack;
        private Border _unsavedBanner;
        private TextBlock _unsavedBannerText;
        private TextBlock _accountsHeaderCount;
        private TextBlock _accountsFooterStatus;

        // Context view controls
        private Button _convPickerBtn;
        private ContextMenu _convMenu;
        private ToggleButton _autoFollowBtn;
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

        // Settings view controls
        private Button _themeDarkBtn;
        private Button _themeLightBtn;
        private ToggleButton _monitorToggleBtn;
        private ToggleButton _hudToggleBtn;
        private ToggleButton _overlayModeToggleBtn;

        private static Brush BrushFrom(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        public MainWindow()
        {
            _settings = AccountStore.LoadSettings();
            _isLight = string.Equals(_settings.ThemeBase, "light", StringComparison.OrdinalIgnoreCase);

            Title = "Gravity Hub";
            try
            {
                using (var ic = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location))
                    Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            }
            catch { }
            Width = 980;
            Height = 720;
            MinWidth = 820;
            MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI");

            ApplyPaletteBrushes();
            BuildShell();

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

        private void ApplyPaletteBrushes()
        {
            if (_isLight)
            {
                _bgCanvas = BrushFrom("#F3F1EC");
                _bgCard = BrushFrom("#F2FCFBF8");
                _bgSub = BrushFrom("#EAE6DF");
                _bgElevated = BrushFrom("#FFFFFF");
                _borderSubtle = BrushFrom("#CFCAC0");
                _borderStrong = BrushFrom("#9E988E");
                _inkPrimary = BrushFrom("#161616");
                _inkMuted = BrushFrom("#4F4C46");
                _barNormal = BrushFrom("#222224");
                _ctaGradient = new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#E51937"),
                    (Color)ColorConverter.ConvertFromString("#B80E26"),
                    90.0);
            }
            else
            {
                _bgCanvas = BrushFrom("#0D0D0F");
                _bgCard = BrushFrom("#EA151518");
                _bgSub = BrushFrom("#1C1C20");
                _bgElevated = BrushFrom("#28282E");
                _borderSubtle = BrushFrom("#303036");
                _borderStrong = BrushFrom("#4A4A52");
                _inkPrimary = BrushFrom("#F5F5F4");
                _inkMuted = BrushFrom("#B8B5AD");
                _barNormal = BrushFrom("#ECECE9");
                _ctaGradient = new LinearGradientBrush(
                    (Color)ColorConverter.ConvertFromString("#F22442"),
                    (Color)ColorConverter.ConvertFromString("#C8102B"),
                    90.0);
            }
            Background = _bgCanvas;
            Foreground = _inkPrimary;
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

        private void BuildShell()
        {
            _rootShell = new Grid { Background = _bgCanvas };

            // Layer 1: Soft ambient motion canvas (Shapeless Aura Drift)
            var ambientCanvas = new Canvas { IsHitTestVisible = false, ClipToBounds = true };

            _auraRed = new Ellipse { Width = 520, Height = 520 };
            var redGrad = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5
            };
            redGrad.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(_isLight ? "#18E51937" : "#24E51937"), 0.0));
            redGrad.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#00E51937"), 1.0));
            _auraRed.Fill = redGrad;
            Canvas.SetRight(_auraRed, -140);
            Canvas.SetTop(_auraRed, -160);
            var redTrans = new TranslateTransform(0, 0);
            _auraRed.RenderTransform = redTrans;
            ambientCanvas.Children.Add(_auraRed);

            _auraNeutral = new Ellipse { Width = 460, Height = 460 };
            var neuGrad = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5
            };
            neuGrad.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(_isLight ? "#0C161616" : "#0CF5F5F4"), 0.0));
            neuGrad.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#00000000"), 1.0));
            _auraNeutral.Fill = neuGrad;
            Canvas.SetLeft(_auraNeutral, -120);
            Canvas.SetBottom(_auraNeutral, -150);
            var neuTrans = new TranslateTransform(0, 0);
            _auraNeutral.RenderTransform = neuTrans;
            ambientCanvas.Children.Add(_auraNeutral);

            StartAmbientDrift(redTrans, -48, 36, 18);
            StartAmbientDrift(neuTrans, 42, -32, 24);
            _rootShell.Children.Add(ambientCanvas);

            // Layer 2: Subtle tactile micro-dot + grain texture
            _textureLayer = new Border
            {
                IsHitTestVisible = false,
                Background = BuildSurfaceTextureBrush(_isLight)
            };
            _rootShell.Children.Add(_textureLayer);

            // Layer 3: Foreground UI
            var fgGrid = new Grid { Margin = new Thickness(20) };
            fgGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            fgGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
            fgGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Clean Top Navigation Bar
            var headerCard = MakeCard(14);
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var brandStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            brandStack.Children.Add(new Border
            {
                Width = 7,
                Height = 24,
                CornerRadius = new CornerRadius(3),
                Background = RedPrimary,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            });

            var titleInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _titleBlock = new TextBlock
            {
                Text = "Gravity Hub",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = _inkPrimary
            };
            var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            _lsStatusDot = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = _inkMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            };
            _headerStatusText = new TextBlock
            {
                Text = "Active: Checking...  •  LS Checking...",
                FontSize = 11.5,
                Foreground = _inkMuted
            };
            statusRow.Children.Add(_lsStatusDot);
            statusRow.Children.Add(_headerStatusText);
            titleInfo.Children.Add(_titleBlock);
            titleInfo.Children.Add(statusRow);
            brandStack.Children.Add(titleInfo);
            Grid.SetColumn(brandStack, 0);
            headerGrid.Children.Add(brandStack);

            // 3 Straightforward Navigation Tabs + 1-click Open in Antigravity
            var navTabs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var openInAgyBtn = MakePillButton("Open in Antigravity ↗", true);
            openInAgyBtn.Margin = new Thickness(0, 0, 12, 0);
            openInAgyBtn.Click += async (s, e) => await HandleOpenInAntigravityAsync();
            navTabs.Children.Add(openInAgyBtn);

            _tabAccountsBtn = MakeTabButton("Accounts", _activeTab == 0);
            _tabAccountsBtn.Margin = new Thickness(0, 0, 6, 0);
            _tabAccountsBtn.Click += (s, e) => SwitchTab(0);

            _tabContextBtn = MakeTabButton("Context", _activeTab == 1);
            _tabContextBtn.Margin = new Thickness(0, 0, 6, 0);
            _tabContextBtn.Click += (s, e) => SwitchTab(1);

            _tabSettingsBtn = MakeTabButton("Settings", _activeTab == 2);
            _tabSettingsBtn.Click += (s, e) => SwitchTab(2);

            navTabs.Children.Add(_tabAccountsBtn);
            navTabs.Children.Add(_tabContextBtn);
            navTabs.Children.Add(_tabSettingsBtn);
            Grid.SetColumn(navTabs, 1);
            headerGrid.Children.Add(navTabs);

            headerCard.Child = headerGrid;
            Grid.SetRow(headerCard, 0);
            fgGrid.Children.Add(headerCard);

            // Body Host
            _bodyHost = new Grid();
            _accountsView = BuildAccountsView();
            _contextView = BuildContextView();
            _settingsView = BuildSettingsView();

            _bodyHost.Children.Add(_accountsView);
            _bodyHost.Children.Add(_contextView);
            _bodyHost.Children.Add(_settingsView);

            Grid.SetRow(_bodyHost, 2);
            fgGrid.Children.Add(_bodyHost);

            _rootShell.Children.Add(fgGrid);
            Content = _rootShell;

            SwitchTab(_activeTab);
            UpdateHeaderStatusLine();
        }

        private static void StartAmbientDrift(TranslateTransform target, double dx, double dy, int seconds)
        {
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            var ax = new DoubleAnimation(0, dx, TimeSpan.FromSeconds(seconds))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = ease
            };
            var ay = new DoubleAnimation(0, dy, TimeSpan.FromSeconds(seconds + 4))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = ease
            };
            target.BeginAnimation(TranslateTransform.XProperty, ax);
            target.BeginAnimation(TranslateTransform.YProperty, ay);
        }

        private static Brush BuildSurfaceTextureBrush(bool isLight)
        {
            Brush dotBrush = BrushFrom(isLight ? "#0F000000" : "#10FFFFFF");
            Brush grainBrush = BrushFrom(isLight ? "#07000000" : "#08FFFFFF");
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(dotBrush, null, new EllipseGeometry(new Point(2.5, 2.5), 0.75, 0.75)));
            group.Children.Add(new GeometryDrawing(grainBrush, null, new EllipseGeometry(new Point(11.5, 10.5), 0.55, 0.55)));
            return new DrawingBrush(group)
            {
                Viewport = new Rect(0, 0, 18, 18),
                ViewportUnits = BrushMappingMode.Absolute,
                TileMode = TileMode.Tile
            };
        }

        private void RebuildThemeLive(string nextTheme)
        {
            _settings.ThemeBase = string.Equals(nextTheme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
            _isLight = _settings.ThemeBase == "light";
            SaveCurrentSettings();
            ApplyPaletteBrushes();
            BuildShell();
            RenderAccountCards();
            if (_latestTelemetry != null)
                ApplyTelemetryToContextView(_latestTelemetry);
            if (_hudWindow != null)
                _hudWindow.ApplyTheme(_settings.ThemeBase);
        }

        private ControlTemplate BuildCustomButtonTemplate(double radius)
        {
            var template = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border), "bd");
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            template.VisualTree = bd;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, _borderStrong, "bd"));
            template.Triggers.Add(hoverTrigger);

            var disabledTrigger = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabledTrigger.Setters.Add(new Setter(Border.BackgroundProperty, _bgSub, "bd"));
            disabledTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, _borderSubtle, "bd"));
            disabledTrigger.Setters.Add(new Setter(Control.ForegroundProperty, _inkMuted));
            template.Triggers.Add(disabledTrigger);

            return template;
        }

        private ControlTemplate BuildCustomToggleTemplate(double radius)
        {
            var template = new ControlTemplate(typeof(ToggleButton));
            var bd = new FrameworkElementFactory(typeof(Border), "bd");
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(ToggleButton.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(ToggleButton.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(ToggleButton.BorderThicknessProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(ToggleButton.PaddingProperty));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            template.VisualTree = bd;
            return template;
        }

        private Grid BuildAccountsView()
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var actionBar = new Grid();
            actionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _accountsHeaderCount = new TextBlock
            {
                Text = "Saved Accounts",
                Foreground = _inkMuted,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_accountsHeaderCount, 0);
            actionBar.Children.Add(_accountsHeaderCount);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
            var btnSave = MakeSecondaryButton("Save Active");
            btnSave.Margin = new Thickness(0, 0, 8, 0);
            btnSave.Click += async (s, e) => await HandleSaveCurrentAsync();

            var btnAdd = MakeSecondaryButton("+ Add Account");
            btnAdd.Margin = new Thickness(0, 0, 8, 0);
            btnAdd.Click += (s, e) => HandleLogoutAndAdd();

            var btnRefresh = MakePrimaryButton("Refresh Quotas");
            btnRefresh.Click += async (s, e) => await RefreshAccountsAndQuotasAsync();

            btnRow.Children.Add(btnSave);
            btnRow.Children.Add(btnAdd);
            btnRow.Children.Add(btnRefresh);
            Grid.SetColumn(btnRow, 1);
            actionBar.Children.Add(btnRow);

            Grid.SetRow(actionBar, 0);
            g.Children.Add(actionBar);

            _unsavedBanner = new Border
            {
                Background = _bgCard,
                BorderBrush = RedPrimary,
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
                Text = "Active account is not saved yet.",
                Foreground = _inkPrimary,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            var bSave = MakeSecondaryButton("Save Now");
            bSave.Click += async (s, e) => await HandleSaveCurrentAsync();
            Grid.SetColumn(_unsavedBannerText, 0);
            Grid.SetColumn(bSave, 1);
            bGrid.Children.Add(_unsavedBannerText);
            bGrid.Children.Add(bSave);
            _unsavedBanner.Child = bGrid;
            Grid.SetRow(_unsavedBanner, 2);
            g.Children.Add(_unsavedBanner);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _accountsStack = new StackPanel();
            scroll.Content = _accountsStack;
            Grid.SetRow(scroll, 3);
            g.Children.Add(scroll);

            _accountsFooterStatus = new TextBlock
            {
                Text = "",
                Foreground = _inkMuted,
                FontSize = 11.5,
                Margin = new Thickness(2, 8, 2, 0)
            };
            Grid.SetRow(_accountsFooterStatus, 4);
            g.Children.Add(_accountsFooterStatus);

            return g;
        }

        private Grid BuildContextView()
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Selector Card with custom themed ContextMenu picker (no white Aero ComboBox!)
            var selCard = MakeCard(12);
            var selGrid = new Grid();
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            selGrid.Children.Add(new TextBlock
            {
                Text = "Conversation:",
                Foreground = _inkMuted,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            });

            _convMenu = new ContextMenu
            {
                Background = _bgElevated,
                BorderBrush = _borderStrong,
                BorderThickness = new Thickness(1),
                Foreground = _inkPrimary
            };
            _convPickerBtn = MakeSecondaryButton("Select conversation...");
            _convPickerBtn.HorizontalContentAlignment = HorizontalAlignment.Left;
            _convPickerBtn.Click += (s, e) =>
            {
                if (_convMenu.Items.Count > 0)
                {
                    _convMenu.PlacementTarget = _convPickerBtn;
                    _convMenu.Placement = PlacementMode.Bottom;
                    _convMenu.IsOpen = true;
                }
            };
            Grid.SetColumn(_convPickerBtn, 2);
            selGrid.Children.Add(_convPickerBtn);

            _autoFollowBtn = MakeTogglePill("Auto-follow", _settings.AutoFollowConversation);
            _autoFollowBtn.Click += async (s, e) =>
            {
                _settings.AutoFollowConversation = _autoFollowBtn.IsChecked == true;
                UpdateToggleVisual(_autoFollowBtn, "Auto-follow");
                SaveCurrentSettings();
                await PollContextTelemetryAsync();
            };
            Grid.SetColumn(_autoFollowBtn, 4);
            selGrid.Children.Add(_autoFollowBtn);

            var ctxOpenAgyBtn = MakeSecondaryButton("Open in Antigravity ↗");
            ctxOpenAgyBtn.Click += async (s, e) => await HandleOpenInAntigravityAsync();
            Grid.SetColumn(ctxOpenAgyBtn, 6);
            selGrid.Children.Add(ctxOpenAgyBtn);

            selCard.Child = selGrid;
            Grid.SetRow(selCard, 0);
            g.Children.Add(selCard);

            // Hero Gauge + ONE Primary Crimson Compact Button
            var gaugeCard = MakeCard(16);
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
                Foreground = _inkPrimary
            };
            _ctxTokensLabel = new TextBlock
            {
                Text = "Tokens: -- / --",
                FontSize = 12.5,
                Foreground = _inkMuted,
                Margin = new Thickness(0, 3, 0, 0)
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
                Foreground = _inkPrimary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_ctxPercentLabel, 1);
            topInfo.Children.Add(_ctxPercentLabel);
            gaugeStack.Children.Add(topInfo);

            _ctxBarTrack = new Grid { Height = 11, Margin = new Thickness(0, 12, 0, 14) };
            _ctxBarTrack.Children.Add(new Border
            {
                Background = _bgSub,
                CornerRadius = new CornerRadius(5.5),
                BorderBrush = _borderSubtle,
                BorderThickness = new Thickness(1)
            });
            _ctxBarFill = new Border
            {
                Background = _barNormal,
                CornerRadius = new CornerRadius(5.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0
            };
            _ctxBarTrack.Children.Add(_ctxBarFill);
            gaugeStack.Children.Add(_ctxBarTrack);

            var compactRow = new Grid();
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _compactNowBtn = MakePrimaryButton("Compact Now (/compact)");
            _compactNowBtn.Padding = new Thickness(18, 9, 18, 9);
            _compactNowBtn.FontSize = 13;
            _compactNowBtn.Click += async (s, e) => await HandleCompactTriggeredAsync();
            Grid.SetColumn(_compactNowBtn, 0);
            compactRow.Children.Add(_compactNowBtn);

            _compactFeedbackText = new TextBlock
            {
                Text = "Summarizes older turns to free context space.",
                Foreground = _inkMuted,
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

            // Scrollable Metrics + Auto-Compact + Per-Task
            var contextScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var contentStack = new StackPanel();

            var metricsGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            for (int i = 0; i < 4; i++)
            {
                metricsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (i < 3) metricsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            }
            _ctxFreshVal = AddMetricBox(metricsGrid, 0, "Fresh Input", "--");
            _ctxCacheVal = AddMetricBox(metricsGrid, 2, "Cached Read", "--");
            _ctxOutputVal = AddMetricBox(metricsGrid, 4, "Output / Thinking", "--");
            _ctxSpeedVal = AddMetricBox(metricsGrid, 6, "TTFT / Stream", "--");
            contentStack.Children.Add(metricsGrid);

            // Auto-Compact Card
            var acCard = MakeCard(14);
            acCard.Margin = new Thickness(0, 0, 0, 12);
            var acStack = new StackPanel();
            var acTop = new Grid();
            acTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            acTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var acTitleStack = new StackPanel();
            acTitleStack.Children.Add(new TextBlock { Text = "Auto-Compact Threshold", Foreground = _inkPrimary, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            _acSummaryText = new TextBlock { Text = "Off (manual compact only)", Foreground = _inkMuted, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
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
            _acModePctBtn = MakeSecondaryButton("% Percent");
            _acModePctBtn.Margin = new Thickness(0, 0, 6, 0);
            _acModePctBtn.Click += (s, e) =>
            {
                _settings.AutoCompactMode = "pct";
                SaveCurrentSettings();
                RefreshAutoCompactControls();
            };
            _acModeTokBtn = MakeSecondaryButton("k Tokens");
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
                Background = _bgSub,
                Foreground = _inkPrimary,
                BorderBrush = _borderSubtle,
                CaretBrush = _inkPrimary
            };
            var applyBtn = MakeSecondaryButton("Set");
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
            contentStack.Children.Add(acCard);
            RefreshAutoCompactControls();

            // Per-Task Token Usage
            var tasksCard = MakeCard(14);
            var tasksHeader = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            tasksHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tasksHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tasksHeader.Children.Add(new TextBlock { Text = "Per-Task Token Usage", Foreground = _inkPrimary, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            _perTaskCountBadge = new TextBlock { Text = "0 tasks", Foreground = _inkMuted, FontSize = 11.5 };
            Grid.SetColumn(_perTaskCountBadge, 1);
            tasksHeader.Children.Add(_perTaskCountBadge);

            var tasksOuter = new StackPanel();
            tasksOuter.Children.Add(tasksHeader);
            _perTaskStack = new StackPanel();
            tasksOuter.Children.Add(_perTaskStack);
            tasksCard.Child = tasksOuter;
            contentStack.Children.Add(tasksCard);

            contextScroll.Content = contentStack;
            Grid.SetRow(contextScroll, 4);
            g.Children.Add(contextScroll);

            return g;
        }

        private ScrollViewer BuildSettingsView()
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var stack = new StackPanel();

            var themeCard = MakeCard(16);
            themeCard.Margin = new Thickness(0, 0, 0, 12);
            var themeGrid = new Grid();
            themeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            themeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var themeLabels = new StackPanel();
            themeLabels.Children.Add(new TextBlock { Text = "Surface Base Theme", Foreground = _inkPrimary, FontSize = 14, FontWeight = FontWeights.SemiBold });
            themeLabels.Children.Add(new TextBlock { Text = "Switches both Desktop Switcher and Antigravity Sidecar between Warm Carbon Dark and Warm Stone Light.", Foreground = _inkMuted, FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(themeLabels, 0);
            themeGrid.Children.Add(themeLabels);

            var themeBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _themeDarkBtn = MakePillButton("Warm Carbon (Dark)", !_isLight);
            _themeDarkBtn.Margin = new Thickness(0, 0, 8, 0);
            _themeDarkBtn.Click += (s, e) => RebuildThemeLive("dark");

            _themeLightBtn = MakePillButton("Warm Stone (Light)", _isLight);
            _themeLightBtn.Click += (s, e) => RebuildThemeLive("light");

            themeBtns.Children.Add(_themeDarkBtn);
            themeBtns.Children.Add(_themeLightBtn);
            Grid.SetColumn(themeBtns, 1);
            themeGrid.Children.Add(themeBtns);
            themeCard.Child = themeGrid;
            stack.Children.Add(themeCard);

            _monitorToggleBtn = MakeTogglePill("Monitor", _settings.ContextMonitorEnabled);
            _monitorToggleBtn.Click += async (s, e) =>
            {
                _settings.ContextMonitorEnabled = _monitorToggleBtn.IsChecked == true;
                UpdateToggleVisual(_monitorToggleBtn, "Monitor");
                SaveCurrentSettings();
                if (_settings.ContextMonitorEnabled)
                    await PollContextTelemetryAsync();
                else if (_hudWindow != null)
                    _hudWindow.UpdateTelemetry(_latestTelemetry, false);
            };
            stack.Children.Add(BuildSettingRowCard(
                "Live Context Monitor",
                "Polls the local Antigravity Language Server every 3.5 seconds for token occupancy and Auto-Compact checks.",
                _monitorToggleBtn));

            _hudToggleBtn = MakeTogglePill("HUD", _settings.FloatingHudVisible);
            _hudToggleBtn.Click += (s, e) =>
            {
                _settings.FloatingHudVisible = _hudToggleBtn.IsChecked == true;
                UpdateToggleVisual(_hudToggleBtn, "HUD");
                if (_settings.FloatingHudVisible) ShowHudWindow();
                else if (_hudWindow != null) _hudWindow.Hide();
                SaveCurrentSettings();
            };
            stack.Children.Add(BuildSettingRowCard(
                "Floating Desktop HUD",
                "Compact always-on-top mini bar with live context percentage and 1-click Compact.",
                _hudToggleBtn));

            _overlayModeToggleBtn = MakeTogglePill("Overlay", _settings.InAppOverlayMode);
            _overlayModeToggleBtn.Click += (s, e) =>
            {
                _settings.InAppOverlayMode = _overlayModeToggleBtn.IsChecked == true;
                UpdateToggleVisual(_overlayModeToggleBtn, "Overlay");
                SaveCurrentSettings();
            };
            stack.Children.Add(BuildSettingRowCard(
                "Antigravity In-App Overlay (--remote-debugging-port=0)",
                "Passes debugging port flag when launching or switching Antigravity.",
                _overlayModeToggleBtn));

            var docBtn = MakeSecondaryButton("Open Design Guide");
            docBtn.Click += (s, e) => OpenDesignReferenceDoc();
            stack.Children.Add(BuildSettingRowCard(
                "Personal Visual Design System",
                "Strict 3-color rule (Warm Carbon / Warm Stone + AAA Contrast Ink + Signal Crimson #E51937), textured surface, and subtle ambient drift.",
                docBtn));

            scroll.Content = stack;
            return scroll;
        }

        private Border BuildSettingRowCard(string title, string desc, UIElement rightControl)
        {
            var card = MakeCard(16);
            card.Margin = new Thickness(0, 0, 0, 12);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, Foreground = _inkPrimary, FontSize = 14, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(new TextBlock { Text = desc, Foreground = _inkMuted, FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(sp, 0);
            g.Children.Add(sp);

            var wrap = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            wrap.Children.Add(rightControl);
            Grid.SetColumn(wrap, 2);
            g.Children.Add(wrap);

            card.Child = g;
            return card;
        }

        private static void OpenDesignReferenceDoc()
        {
            try
            {
                string envPath = Environment.GetEnvironmentVariable("PERSONAL_DESIGN_DOC");
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string[] candidates = new[]
                {
                    envPath ?? "",
                    System.IO.Path.Combine(baseDir, "personal-visual-design-v1.0.html"),
                    System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir, "..\\..\\2026-12-10-personal-visual-design\\output\\personal-visual-design-v1.0.html"))
                };
                foreach (string c in candidates)
                {
                    if (!string.IsNullOrEmpty(c) && File.Exists(c))
                    {
                        Process.Start(new ProcessStartInfo { FileName = c, UseShellExecute = true });
                        return;
                    }
                }
                MessageBox.Show("Design reference HTML not found next to executable. Set PERSONAL_DESIGN_DOC environment variable to its path.",
                    "Design Reference", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not open design guide:\n" + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private TextBlock AddMetricBox(Grid parent, int col, string title, string initialVal)
        {
            var card = MakeCard(12);
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, Foreground = _inkMuted, FontSize = 11.5 });
            var valBlock = new TextBlock
            {
                Text = initialVal,
                Foreground = _inkPrimary,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 5, 0, 0)
            };
            sp.Children.Add(valBlock);
            card.Child = sp;
            Grid.SetColumn(card, col);
            parent.Children.Add(card);
            return valBlock;
        }

        private void SwitchTab(int tabIndex)
        {
            _activeTab = tabIndex;
            _accountsView.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            _contextView.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            _settingsView.Visibility = tabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            UpdateTabVisual(_tabAccountsBtn, tabIndex == 0);
            UpdateTabVisual(_tabContextBtn, tabIndex == 1);
            UpdateTabVisual(_tabSettingsBtn, tabIndex == 2);
        }

        private void UpdateHeaderStatusLine()
        {
            if (_headerStatusText == null || _lsStatusDot == null) return;
            _headerStatusText.Text = string.Format("Active: {0}  •  {1}", _activeAccountShort, _lsShortStatus);
            _lsStatusDot.Fill = _lsIsOffline ? RedPrimary : _inkPrimary;
        }

        private Border MakeCard(double padding)
        {
            return new Border
            {
                Background = _bgCard,
                BorderBrush = _borderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(padding)
            };
        }

        private ToggleButton MakeTogglePill(string label, bool isChecked)
        {
            var tb = new ToggleButton
            {
                IsChecked = isChecked,
                Padding = new Thickness(11, 5, 11, 5),
                BorderThickness = new Thickness(1),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                Template = BuildCustomToggleTemplate(8)
            };
            UpdateToggleVisual(tb, label);
            return tb;
        }

        private void UpdateToggleVisual(ToggleButton tb, string label)
        {
            bool on = tb.IsChecked == true;
            tb.Background = on ? _bgElevated : _bgSub;
            tb.BorderBrush = on ? _borderStrong : _borderSubtle;
            tb.Foreground = on ? _inkPrimary : _inkMuted;

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = on ? RedPrimary : _inkMuted,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
            row.Children.Add(new TextBlock
            {
                Text = label + (on ? ": ON" : ": OFF"),
                Foreground = on ? _inkPrimary : _inkMuted,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            tb.Content = row;
        }

        private Button MakeTabButton(string text, bool active)
        {
            var b = new Button
            {
                Tag = text,
                Padding = new Thickness(15, 7, 15, 7),
                BorderThickness = new Thickness(1),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                Template = BuildCustomButtonTemplate(8)
            };
            UpdateTabVisual(b, active);
            return b;
        }

        private void UpdateTabVisual(Button b, bool active)
        {
            string label = (b.Tag as string) ?? "";
            b.Background = active ? _bgElevated : _bgSub;
            b.BorderBrush = active ? _borderStrong : _borderSubtle;
            b.Foreground = active ? _inkPrimary : _inkMuted;

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (active)
            {
                row.Children.Add(new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = RedPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 7, 0)
                });
            }
            row.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = active ? _inkPrimary : _inkMuted,
                FontSize = 12.5,
                FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            b.Content = row;
        }

        private Button MakePillButton(string text, bool active)
        {
            var b = MakeSecondaryButton(text);
            if (active)
            {
                b.Background = _bgElevated;
                b.BorderBrush = _borderStrong;
                b.Foreground = _inkPrimary;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = RedPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                });
                row.Children.Add(new TextBlock
                {
                    Text = text,
                    Foreground = _inkPrimary,
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center
                });
                b.Content = row;
            }
            return b;
        }

        private Button MakePrimaryButton(string text)
        {
            return new Button
            {
                Content = text,
                Padding = new Thickness(15, 8, 15, 8),
                Background = _ctaGradient,
                Foreground = Brushes.White,
                BorderBrush = RedPrimary,
                BorderThickness = new Thickness(1),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                Template = BuildCustomButtonTemplate(8)
            };
        }

        private Button MakeSecondaryButton(string text)
        {
            return new Button
            {
                Content = text,
                Padding = new Thickness(12, 7, 12, 7),
                Background = _bgSub,
                Foreground = _inkPrimary,
                BorderBrush = _borderSubtle,
                BorderThickness = new Thickness(1),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                Template = BuildCustomButtonTemplate(8)
            };
        }

        private async Task RefreshAccountsAndQuotasAsync()
        {
            _accountsFooterStatus.Text = "Querying live quotas across all saved accounts...";
            _accounts = AccountStore.LoadSavedAccounts();
            var activePreview = AccountStore.GetCurrentActiveAccountPreview();

            if (activePreview != null)
            {
                _activeAccountShort = !string.IsNullOrEmpty(activePreview.Email) ? activePreview.Email : "Signed In";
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
                _activeAccountShort = "Not Signed In";
                _unsavedBanner.Visibility = Visibility.Collapsed;
            }
            UpdateHeaderStatusLine();
            _accountsHeaderCount.Text = string.Format("{0} saved account(s)", _accounts.Count);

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
                "Loaded {0} saved account(s) • Live quotas updated at {1:HH:mm:ss}",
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
                    Text = "No saved accounts yet. Click 'Save Active' above to add your current Antigravity account.",
                    Foreground = _inkMuted,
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
                Background = _bgCard,
                BorderBrush = acc.IsActive ? _borderStrong : _borderSubtle,
                BorderThickness = new Thickness(acc.IsActive ? 1.5 : 1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16),
                Margin = new Thickness(0, 0, 0, 12)
            };

            var stack = new StackPanel();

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
                Foreground = _inkPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (acc.IsActive)
            {
                var badge = new Border
                {
                    Background = _bgElevated,
                    BorderBrush = _borderStrong,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var badgeRow = new StackPanel { Orientation = Orientation.Horizontal };
                badgeRow.Children.Add(new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = RedPrimary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 5, 0)
                });
                badgeRow.Children.Add(new TextBlock { Text = "ACTIVE", FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = _inkPrimary });
                badge.Child = badgeRow;
                nameRow.Children.Add(badge);
            }

            if (!string.Equals(acc.Label, acc.Email, StringComparison.OrdinalIgnoreCase))
            {
                nameRow.Children.Add(new TextBlock
                {
                    Text = "  •  " + acc.Label,
                    FontSize = 12.5,
                    Foreground = _inkMuted,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            if (snap != null && snap.Success && !string.IsNullOrEmpty(snap.PlanName))
            {
                var planBadge = new Border
                {
                    Background = _bgSub,
                    BorderBrush = _borderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                planBadge.Child = new TextBlock { Text = snap.PlanName, FontSize = 10.5, Foreground = _inkMuted };
                nameRow.Children.Add(planBadge);
            }

            idStack.Children.Add(nameRow);
            idStack.Children.Add(new TextBlock
            {
                Text = "Saved: " + (string.IsNullOrEmpty(acc.SavedAt) ? "Unknown" : acc.SavedAt),
                FontSize = 11.5,
                Foreground = _inkMuted,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(idStack, 0);
            top.Children.Add(idStack);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!acc.IsActive)
            {
                var swBtn = MakePillButton("Switch", true);
                swBtn.Margin = new Thickness(0, 0, 8, 0);
                swBtn.Click += (s, e) => HandleSwitchToAccount(acc);
                btnRow.Children.Add(swBtn);
            }

            var refBtn = MakeSecondaryButton("Refresh");
            refBtn.Margin = new Thickness(0, 0, 8, 0);
            refBtn.Click += async (s, e) =>
            {
                var daemon = QuotaAndLsClient.DiscoverActiveLanguageServer();
                var one = await QuotaAndLsClient.FetchAccountQuotaAsync(acc, acc.IsActive ? daemon : null);
                lock (_quotas) { _quotas[acc.Key] = one; }
                RenderAccountCards();
            };
            btnRow.Children.Add(refBtn);

            var renBtn = MakeSecondaryButton("Label");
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

            var delBtn = MakeSecondaryButton("Delete");
            delBtn.Foreground = _inkMuted;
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

            if (snap == null)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "Fetching live models & quota...",
                    Foreground = _inkMuted,
                    FontSize = 12,
                    Margin = new Thickness(0, 12, 0, 0)
                });
            }
            else if (!snap.Success)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "Quota unavailable: " + snap.ErrorMessage,
                    Foreground = RedPrimary,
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

                var expander = new Expander
                {
                    Header = string.Format("Available Models ({0} live models)", snap.Models.Count),
                    Foreground = _inkMuted,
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
                        Foreground = _inkPrimary,
                        FontSize = 11.5,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });

                    var miniTrack = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
                    miniTrack.Children.Add(new Border { Background = _bgSub, CornerRadius = new CornerRadius(3) });
                    miniTrack.Children.Add(new Border
                    {
                        Background = QuotaFillBrush(m.RemainingPercent),
                        CornerRadius = new CornerRadius(3),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Width = m.RemainingPercent <= 0 ? 0 : Math.Max(3, 124.0 * (m.RemainingPercent / 100.0))
                    });
                    Grid.SetColumn(miniTrack, 1);
                    row.Children.Add(miniTrack);

                    var pctTb = new TextBlock
                    {
                        Text = string.Format("{0:0.0}%", m.RemainingPercent),
                        Foreground = QuotaTextBrush(m.RemainingPercent),
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold
                    };
                    Grid.SetColumn(pctTb, 2);
                    row.Children.Add(pctTb);

                    var rstTb = new TextBlock
                    {
                        Text = m.ResetSummary,
                        Foreground = _inkMuted,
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
            bool crit = remainingPct <= 15.0;
            var box = new Border
            {
                Background = _bgSub,
                BorderBrush = remainingPct <= 0 ? RedPrimary : _borderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9)
            };
            var sp = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(new TextBlock { Text = title, Foreground = _inkPrimary, FontSize = 12, FontWeight = FontWeights.SemiBold });
            string badgeTxt = remainingPct <= 0 ? "EXHAUSTED 0%" : string.Format("{0:0.0}% left", remainingPct);
            var valTb = new TextBlock
            {
                Text = badgeTxt,
                Foreground = crit ? RedPrimary : _inkPrimary,
                FontSize = 12,
                FontWeight = FontWeights.Bold
            };
            Grid.SetColumn(valTb, 1);
            top.Children.Add(valTb);
            sp.Children.Add(top);

            var track = new Grid { Height = 7, Margin = new Thickness(0, 7, 0, 5) };
            track.Children.Add(new Border { Background = _bgCanvas, CornerRadius = new CornerRadius(3.5) });
            track.Children.Add(new Border
            {
                Background = QuotaFillBrush(remainingPct),
                CornerRadius = new CornerRadius(3.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = remainingPct <= 0 ? 0 : Math.Max(4, 350.0 * (remainingPct / 100.0))
            });
            sp.Children.Add(track);

            sp.Children.Add(new TextBlock { Text = subText, Foreground = _inkMuted, FontSize = 11, TextWrapping = TextWrapping.Wrap });
            box.Child = sp;
            return box;
        }

        private Border BuildClaudeDualQuotaBox(AccountQuotaSnapshot snap)
        {
            double eff = snap.ClaudeEffectiveRemainingPct;
            bool crit = eff <= 15.0;
            var box = new Border
            {
                Background = _bgSub,
                BorderBrush = eff <= 0 ? RedPrimary : _borderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9)
            };
            var sp = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(new TextBlock { Text = "Claude & GPT Models (5h / Weekly)", Foreground = _inkPrimary, FontSize = 12, FontWeight = FontWeights.SemiBold });
            string effLabel = eff <= 0 ? "5H EXHAUSTED" : string.Format("5h: {0:0.0}% • Wk: {1:0.0}%", snap.Claude5hRemainingPct, snap.ClaudeWeeklyRemainingPct);
            var valTb = new TextBlock
            {
                Text = effLabel,
                Foreground = crit ? RedPrimary : _inkPrimary,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold
            };
            Grid.SetColumn(valTb, 1);
            top.Children.Add(valTb);
            sp.Children.Add(top);

            var track5h = new Grid { Height = 6, Margin = new Thickness(0, 6, 0, 3) };
            track5h.Children.Add(new Border { Background = _bgCanvas, CornerRadius = new CornerRadius(3) });
            track5h.Children.Add(new Border
            {
                Background = QuotaFillBrush(snap.Claude5hRemainingPct),
                CornerRadius = new CornerRadius(3),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = snap.Claude5hRemainingPct <= 0 ? 0 : Math.Max(4, 350.0 * (snap.Claude5hRemainingPct / 100.0))
            });
            sp.Children.Add(track5h);

            var trackWk = new Grid { Height = 6, Margin = new Thickness(0, 2, 0, 5) };
            trackWk.Children.Add(new Border { Background = _bgCanvas, CornerRadius = new CornerRadius(3) });
            trackWk.Children.Add(new Border
            {
                Background = QuotaFillBrush(snap.ClaudeWeeklyRemainingPct),
                CornerRadius = new CornerRadius(3),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = snap.ClaudeWeeklyRemainingPct <= 0 ? 0 : Math.Max(4, 350.0 * (snap.ClaudeWeeklyRemainingPct / 100.0))
            });
            sp.Children.Add(trackWk);

            sp.Children.Add(new TextBlock
            {
                Text = string.Format("5h Reset: {0}  •  Weekly: {1}", snap.Claude5hResetSummary, snap.ClaudeWeeklyResetSummary),
                Foreground = _inkMuted,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            });
            box.Child = sp;
            return box;
        }

        private Brush QuotaFillBrush(double remainingPct)
        {
            return remainingPct <= 15.0 ? RedPrimary : _barNormal;
        }

        private Brush QuotaTextBrush(double remainingPct)
        {
            return remainingPct <= 15.0 ? RedPrimary : _inkPrimary;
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
                MessageBox.Show("Signed out! Antigravity is reopening for your new login.\nOnce signed in, click 'Save Active'.",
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
            ApplyTelemetryToContextView(t);

            if (t.Connected)
            {
                string autoMsg = await QuotaAndLsClient.EvaluateAndRunAutoCompactAsync(t);
                if (!string.IsNullOrEmpty(autoMsg))
                    _compactFeedbackText.Text = autoMsg;
            }

            if (_hudWindow != null && _hudWindow.IsVisible)
                _hudWindow.UpdateTelemetry(t, _settings.ContextMonitorEnabled);
        }

        private void ApplyTelemetryToContextView(ContextWindowTelemetry t)
        {
            if (t == null) return;
            if (!t.Connected)
            {
                _lsIsOffline = true;
                _lsShortStatus = "LS Offline";
                UpdateHeaderStatusLine();
                _ctxModelLabel.Text = "Antigravity Offline";
                _ctxTokensLabel.Text = t.StatusMessage;
                _ctxPercentLabel.Text = "--%";
                _ctxPercentLabel.Foreground = _inkMuted;
                _ctxBarFill.Width = 0;
                _compactNowBtn.IsEnabled = false;
                return;
            }

            _lsIsOffline = false;
            _lsShortStatus = string.Format("LS Port {0}{1}", t.DaemonPort, t.IsRunning ? " (Running)" : "");
            UpdateHeaderStatusLine();

            _convMenu.Items.Clear();
            string selectedText = "Select conversation...";
            foreach (var c in t.Conversations)
            {
                var convItem = c;
                bool isSel = string.Equals(c.CascadeId, t.CascadeId, StringComparison.OrdinalIgnoreCase);
                if (isSel) selectedText = c.DisplayLine;
                var mi = new MenuItem
                {
                    Header = c.DisplayLine,
                    Background = isSel ? _bgSub : _bgElevated,
                    Foreground = _inkPrimary,
                    FontWeight = isSel ? FontWeights.Bold : FontWeights.Normal
                };
                mi.Click += async (s, e) =>
                {
                    _settings.SelectedCascadeId = convItem.CascadeId;
                    _settings.AutoFollowConversation = false;
                    _autoFollowBtn.IsChecked = false;
                    UpdateToggleVisual(_autoFollowBtn, "Auto-follow");
                    SaveCurrentSettings();
                    await PollContextTelemetryAsync();
                };
                _convMenu.Items.Add(mi);
            }
            _convPickerBtn.Content = selectedText + "  ▾";

            _ctxModelLabel.Text = string.Format("{0}  •  {1}", t.ConversationTitle ?? "", t.ModelDisplayName ?? "");
            _ctxTokensLabel.Text = string.Format("Context Occupancy: {0:N0} / {1:N0} tokens", t.TotalContextTokens, t.ContextLimitTokens);

            double pct = t.ContextUsedPercent;
            bool isCritical = pct >= 80.0;
            _ctxPercentLabel.Text = string.Format("{0:0.0}%", pct);
            _ctxPercentLabel.Foreground = isCritical ? RedPrimary : _inkPrimary;
            _ctxBarFill.Background = isCritical ? RedPrimary : _barNormal;
            double w = _ctxBarTrack.ActualWidth > 0 ? _ctxBarTrack.ActualWidth : 800;
            _ctxBarFill.Width = Math.Max(4, w * Math.Min(1.0, pct / 100.0));

            _ctxFreshVal.Text = string.Format("{0:N0}", t.InputTokens);
            _ctxCacheVal.Text = string.Format("{0:N0} ({1:0.0}% hit)", t.CacheReadTokens, t.CacheHitPercent);
            _ctxOutputVal.Text = string.Format("{0:N0} (think: {1:N0})", t.OutputTokens, t.ThinkingTokens);
            _ctxSpeedVal.Text = string.Format("{0:0.00}s / {1:0.00}s", t.TimeToFirstTokenSeconds, t.StreamingDurationSeconds);

            _compactNowBtn.IsEnabled = !string.IsNullOrEmpty(t.CascadeId) && !t.IsRunning;
            if (t.IsRunning)
                _compactFeedbackText.Text = "Turn is currently running — Compact unlocks when idle.";

            RenderPerTaskList(t.Tasks);
        }

        private void RefreshAutoCompactControls()
        {
            if (_acSummaryText == null) return;
            bool isTok = string.Equals(_settings.AutoCompactMode, "tokens", StringComparison.OrdinalIgnoreCase);

            _acModePctBtn.Background = !isTok ? _bgElevated : _bgSub;
            _acModePctBtn.BorderBrush = !isTok ? _borderStrong : _borderSubtle;
            _acModePctBtn.Foreground = !isTok ? _inkPrimary : _inkMuted;

            _acModeTokBtn.Background = isTok ? _bgElevated : _bgSub;
            _acModeTokBtn.BorderBrush = isTok ? _borderStrong : _borderSubtle;
            _acModeTokBtn.Foreground = isTok ? _inkPrimary : _inkMuted;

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
                var b = MakePillButton(isTok ? (p + "k") : (p + "%"), active);
                if (!active) b.Foreground = _inkMuted;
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
                _perTaskStack.Children.Add(new TextBlock { Text = "No user tasks recorded yet.", Foreground = _inkMuted, FontSize = 12 });
                return;
            }

            long maxNew = Math.Max(1, tasks.Max(t => t.NewTokensUsed));
            foreach (var t in tasks)
            {
                var rowBox = new Border
                {
                    Background = _bgSub,
                    BorderBrush = _borderSubtle,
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
                    Foreground = _inkPrimary,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                bool isNeg = t.ContextDeltaTokens < 0;
                var badgeWrap = new Border
                {
                    Background = _bgElevated,
                    BorderBrush = isNeg ? _borderStrong : _borderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(10, 0, 0, 0)
                };
                var badgeRow = new StackPanel { Orientation = Orientation.Horizontal };
                if (isNeg)
                {
                    badgeRow.Children.Add(new Ellipse
                    {
                        Width = 5,
                        Height = 5,
                        Fill = RedPrimary,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 5, 0)
                    });
                }
                badgeRow.Children.Add(new TextBlock
                {
                    Text = isNeg ? (FormatCompactK(t.ContextDeltaTokens) + " saved") : ("+" + FormatCompactK(t.ContextDeltaTokens) + " ctx"),
                    Foreground = isNeg ? _inkPrimary : _inkMuted,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold
                });
                badgeWrap.Child = badgeRow;
                Grid.SetColumn(badgeWrap, 1);
                top.Children.Add(badgeWrap);
                sp.Children.Add(top);

                sp.Children.Add(new TextBlock
                {
                    Text = string.Format("New: {0} (In {1} + Out {2})  •  Cache: {3}  •  {4} call(s)",
                        FormatCompactK(t.NewTokensUsed), FormatCompactK(t.FreshInputTokens),
                        FormatCompactK(t.OutputTokens), FormatCompactK(t.CacheReadTokens), t.CallCount),
                    Foreground = _inkMuted,
                    FontSize = 11,
                    Margin = new Thickness(0, 3, 0, 5)
                });

                var track = new Grid { Height = 4 };
                track.Children.Add(new Border { Background = _bgCanvas, CornerRadius = new CornerRadius(2) });
                track.Children.Add(new Border
                {
                    Background = _barNormal,
                    Opacity = 0.6,
                    CornerRadius = new CornerRadius(2),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Width = Math.Max(8, 760.0 * ((double)t.NewTokensUsed / maxNew))
                });
                sp.Children.Add(track);

                rowBox.Child = sp;
                _perTaskStack.Children.Add(rowBox);
            }
        }

        private async Task HandleOpenInAntigravityAsync()
        {
            AccountStore.EnsureContextPluginInstalled();
            string targetCid = _latestTelemetry != null ? _latestTelemetry.CascadeId : _settings.SelectedCascadeId;

            var daemon = QuotaAndLsClient.DiscoverActiveLanguageServer();
            if (daemon != null)
            {
                await QuotaAndLsClient.EnableContextPluginViaLsAsync(daemon);
            }

            AccountStore.PreSeedContextPanelInAppStorage(targetCid);

            bool agyRunning = Process.GetProcessesByName("Antigravity").Length > 0;
            if (!agyRunning)
            {
                AccountStore.FocusOrLaunchAntigravity(true, true);
                if (_compactFeedbackText != null)
                    _compactFeedbackText.Text = "Launching Antigravity with Context & Compact open...";
                return;
            }

            if (AccountStore.IsSidecarHeartbeatFresh())
            {
                AccountStore.FocusOrLaunchAntigravity(false, _settings.InAppOverlayMode);
                if (_compactFeedbackText != null)
                    _compactFeedbackText.Text = "Context & Compact is active — focused Antigravity.";
                return;
            }

            bool cdpOpened = await QuotaAndLsClient.TryOpenContextPaneViaCdpAsync();
            if (cdpOpened)
            {
                AccountStore.FocusOrLaunchAntigravity(false, _settings.InAppOverlayMode);
                if (_compactFeedbackText != null)
                    _compactFeedbackText.Text = "Opened Context & Compact inside Antigravity.";
                return;
            }

            AccountStore.FocusOrLaunchAntigravity(false, _settings.InAppOverlayMode);
            var ans = MessageBox.Show(
                "Context & Compact plugin is enabled and ready!\n\nTo auto-open the side panel right now, Antigravity needs a quick relaunch (or click '+' -> 'Context & Compact' in Antigravity's top-right pane).\n\nRelaunch Antigravity now and open Context & Compact automatically?",
                "Open Context & Compact in Antigravity",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (ans == MessageBoxResult.Yes)
            {
                AccountStore.StopAntigravityAndLanguageServerCleanly();
                AccountStore.PreSeedContextPanelInAppStorage(targetCid);
                AccountStore.FocusOrLaunchAntigravity(true, true);
                if (_compactFeedbackText != null)
                    _compactFeedbackText.Text = "Relaunching Antigravity with Context & Compact open...";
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
                        SwitchTab(1);
                    },
                    () =>
                    {
                        _settings.FloatingHudVisible = false;
                        if (_hudToggleBtn != null)
                        {
                            _hudToggleBtn.IsChecked = false;
                            UpdateToggleVisual(_hudToggleBtn, "HUD");
                        }
                        SaveCurrentSettings();
                    });
            }
            _hudWindow.ApplyTheme(_settings.ThemeBase);
            _hudWindow.Show();
            _hudWindow.UpdateTelemetry(_latestTelemetry, _settings.ContextMonitorEnabled);
        }

        private Button MakeDialogButton(string text, bool primary)
        {
            return primary ? MakePrimaryButton(text) : MakeSecondaryButton(text);
        }

        private string PromptInput(string title, string prompt, string defaultValue)
        {
            var dlg = new Window
            {
                Title = title,
                Width = 400,
                Height = 165,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Background = _bgCanvas,
                Foreground = _inkPrimary,
                ResizeMode = ResizeMode.NoResize
            };
            var sp = new StackPanel { Margin = new Thickness(16) };
            sp.Children.Add(new TextBlock { Text = prompt, Foreground = _inkPrimary, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 8) });
            var tb = new TextBox
            {
                Text = defaultValue ?? "",
                Height = 28,
                FontSize = 13,
                Padding = new Thickness(4),
                Background = _bgSub,
                Foreground = _inkPrimary,
                BorderBrush = _borderSubtle,
                CaretBrush = _inkPrimary
            };
            sp.Children.Add(tb);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            string result = null;
            var okBtn = MakeDialogButton("Save", true);
            okBtn.Click += (s, e) => { result = tb.Text; dlg.DialogResult = true; dlg.Close(); };
            var cancelBtn = MakeDialogButton("Cancel", false);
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
