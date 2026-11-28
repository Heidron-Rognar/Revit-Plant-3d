using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using PlantDraw.Commands;
using PlantDraw.Core;
using WpfButton = System.Windows.Controls.Button;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfVisibility = System.Windows.Visibility;

namespace PlantDraw.UI
{
    /// <summary>
    /// The modeless direction pad. It never touches the Revit API directly: every call is
    /// queued through <see cref="PlantDrawRuntime.Post"/> and executed on Revit's thread.
    /// </summary>
    public partial class DirectionPadWindow : Window
    {
        private const ObjectSnapTypes SnapTypes =
            ObjectSnapTypes.Endpoints | ObjectSnapTypes.Midpoints | ObjectSnapTypes.Nearest |
            ObjectSnapTypes.Intersections | ObjectSnapTypes.Centers | ObjectSnapTypes.WorkPlaneGrid;

        private static readonly Brush NormalStatusBrush =
            new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x33, 0x40, 0x4D));
        private static readonly Brush ErrorStatusBrush =
            new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB0, 0x2A, 0x2A));

        private FrameBasis _frame = FrameBasis.World;
        private XYZ _anchor = XYZ.Zero;
        private bool _hasAnchor;
        private string _snapSummary;
        private string _viewName = "(none)";
        private bool _viewIs3D;
        private bool _viewIsPerspective;
        private bool _viewIsFine = true;
        private int _segmentCount;
        private int _fittingCount;
        private double _totalLength;
        private ResolvedDirection _resolved = ResolvedDirection.Invalid;
        private MepCatalogSnapshot _catalog = new MepCatalogSnapshot();
        private int _catalogDocumentKey;
        private bool _suspend;
        private bool _refreshQueued;

        public DirectionPadWindow()
        {
            InitializeComponent();

            Compass.DirectionPicked += OnCompassDirectionPicked;
            Compass.AxisLockRequested += OnCompassAxisLockRequested;

            Loaded += HandleLoaded;
            Activated += HandleActivated;
            Closed += HandleClosed;
            KeyDown += OnWindowKeyDown;

            PlantDrawRuntime.StatusChanged += OnStatusChanged;

            _catalog = MepCatalog.Build(null);
            ApplySettingsToUi();
            ApplyCatalogToUi();
            UpdateModeVisibility();
            UpdateDirectionPreview();
        }

        private static AppSettings Settings
        {
            get { return PlantDrawRuntime.Settings; }
        }

        // ---------------------------------------------------------------- lifecycle

        private void HandleLoaded(object sender, RoutedEventArgs e)
        {
            AppSettings settings = Settings;

            if (settings.WindowWidth >= 840.0)
            {
                Width = settings.WindowWidth;
            }

            if (settings.WindowHeight >= 580.0)
            {
                Height = settings.WindowHeight;
            }

            if (settings.WindowLeft.HasValue && settings.WindowTop.HasValue)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = Math.Max(0.0, Math.Min(settings.WindowLeft.Value, SystemParameters.VirtualScreenWidth - 320.0));
                Top = Math.Max(0.0, Math.Min(settings.WindowTop.Value, SystemParameters.VirtualScreenHeight - 200.0));
            }

            RequestRefresh(forceCatalogReload: true);
        }

        private void HandleActivated(object sender, EventArgs e)
        {
            RequestRefresh(forceCatalogReload: false);
        }

        private void HandleClosed(object sender, EventArgs e)
        {
            PlantDrawRuntime.StatusChanged -= OnStatusChanged;

            AppSettings settings = Settings;
            if (WindowState == WindowState.Normal)
            {
                settings.WindowLeft = Left;
                settings.WindowTop = Top;
                settings.WindowWidth = Width;
                settings.WindowHeight = Height;
            }

            CaptureSizeStringsIntoSettings();
            settings.Distance = TxtDistance.Text;
            PlantDrawRuntime.SaveSettings();
        }

        public void ReloadSettingsFromRuntime()
        {
            ApplySettingsToUi();
            ApplyCatalogToUi();
            UpdateModeVisibility();
            UpdateDirectionPreview();
        }

        // ---------------------------------------------------------------- refresh

        public void RequestRefresh(bool forceCatalogReload = false)
        {
            if (_refreshQueued && !forceCatalogReload)
            {
                return;
            }

            _refreshQueued = true;

            PlantDrawRuntime.Post(application =>
            {
                _refreshQueued = false;

                UIDocument uiDocument = application == null ? null : application.ActiveUIDocument;
                if (uiDocument == null || uiDocument.Document == null || !uiDocument.Document.IsValidObject)
                {
                    _viewName = "(no document)";
                    _viewIs3D = false;
                    _viewIsPerspective = false;
                    _hasAnchor = false;
                    _snapSummary = null;
                    _segmentCount = 0;
                    _fittingCount = 0;
                    _totalLength = 0.0;
                    _catalogDocumentKey = 0;
                    ApplyReadouts();
                    UpdateDirectionPreview();
                    return;
                }

                Document document = uiDocument.Document;
                DrawSession session = PlantDrawRuntime.GetSession(document);
                if (session == null)
                {
                    return;
                }

                int docKey = document.GetHashCode();
                if (forceCatalogReload || docKey != _catalogDocumentKey)
                {
                    _catalog = MepCatalog.Build(document);
                    _catalogDocumentKey = docKey;
                    ApplyCatalogToUi();
                }

                session.FlipTrueNorth = Settings.FlipTrueNorth;
                RefreshCaches(uiDocument, session, uiDocument.ActiveView);
            }, "Refresh pad");
        }

        private void RefreshCaches(UIDocument uiDocument, DrawSession session, View view)
        {
            _frame = session.BuildFrame(Settings.Frame, view);
            _anchor = session.Anchor;
            _hasAnchor = session.HasAnchor;
            _snapSummary = session.ActiveSnapSummary;
            _segmentCount = session.SegmentCount;
            _fittingCount = session.FittingCount;
            _totalLength = session.TotalLength;
            _viewName = view == null ? "(none)" : view.Name;
            _viewIs3D = ViewChecks.IsThreeDimensional(view);
            _viewIsPerspective = ViewChecks.IsPerspective(view);
            _viewIsFine = view != null && view.DetailLevel == ViewDetailLevel.Fine;

            ApplyReadouts();
            UpdateDirectionPreview();
        }

        private void ApplyReadouts()
        {
            LengthDisplay units = Settings.Units;
            string suffix = LengthUnits.UnitSuffix(units);

            if (_hasAnchor)
            {
                string coords = SegmentFactory.DescribePoint(_anchor, units) + " " + suffix;
                TxtAnchor.Text = string.IsNullOrEmpty(_snapSummary)
                    ? coords
                    : coords + "  [" + _snapSummary + "]";
            }
            else
            {
                TxtAnchor.Text = "(not set)";
            }

            if (_fittingCount > 0)
            {
                TxtTotal.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} segment(s), {1} fitting(s), {2}",
                    _segmentCount,
                    _fittingCount,
                    LengthUnits.Format(_totalLength, units));
            }
            else
            {
                TxtTotal.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} segment(s), {1}",
                    _segmentCount,
                    LengthUnits.Format(_totalLength, units));
            }

            string viewText = _viewName;
            if (_viewIsPerspective)
            {
                viewText += " - perspective (use an orthographic 3D view)";
            }
            else if (!_viewIs3D)
            {
                viewText += " - not a 3D view";
            }
            else if (!_viewIsFine)
            {
                viewText += " (click 'Fine 3D' to show 3D pipe solids)";
            }

            TxtView.Text = viewText;
            if (BtnSetFine != null)
            {
                BtnSetFine.Visibility = (_viewIs3D && !_viewIsFine) ? WpfVisibility.Visible : WpfVisibility.Collapsed;
            }
        }

        // ---------------------------------------------------------------- MEP catalog <-> UI

        private void ApplyCatalogToUi()
        {
            AppSettings settings = Settings;

            WithSuspended(() =>
            {
                // Piping systems
                CmbPipeSystem.ItemsSource = _catalog.PipingSystems;
                MepSystemItem selectedPipeSys = _catalog.PipingSystems.FirstOrDefault(s => s.Id == settings.PipeSystemTypeId)
                    ?? _catalog.PipingSystems.FirstOrDefault();
                CmbPipeSystem.SelectedItem = selectedPipeSys;
                if (selectedPipeSys != null)
                {
                    settings.PipeSystemTypeId = selectedPipeSys.Id;
                }

                // Pipe types
                CmbPipeType.ItemsSource = _catalog.PipeTypes;
                MepTypeItem selectedPipeType = _catalog.PipeTypes.FirstOrDefault(t => t.Id == settings.PipeTypeId)
                    ?? _catalog.PipeTypes.FirstOrDefault();
                CmbPipeType.SelectedItem = selectedPipeType;
                if (selectedPipeType != null)
                {
                    settings.PipeTypeId = selectedPipeType.Id;
                }

                PopulatePipeSizesForCurrentType();

                // Duct systems
                CmbDuctSystem.ItemsSource = _catalog.DuctSystems;
                MepSystemItem selectedDuctSys = _catalog.DuctSystems.FirstOrDefault(s => s.Id == settings.DuctSystemTypeId)
                    ?? _catalog.DuctSystems.FirstOrDefault();
                CmbDuctSystem.SelectedItem = selectedDuctSys;
                if (selectedDuctSys != null)
                {
                    settings.DuctSystemTypeId = selectedDuctSys.Id;
                }

                // Duct types
                CmbDuctType.ItemsSource = _catalog.DuctTypes;
                MepTypeItem selectedDuctType = _catalog.DuctTypes.FirstOrDefault(t => t.Id == settings.DuctTypeId)
                    ?? _catalog.DuctTypes.FirstOrDefault();
                CmbDuctType.SelectedItem = selectedDuctType;
                if (selectedDuctType != null)
                {
                    settings.DuctTypeId = selectedDuctType.Id;
                }

                PopulateDuctSizeLists();

                // Auto-switch between Pipe and Duct when opening a single-discipline template
                // (e.g. a pure-HVAC company template with duct types loaded and pipe types purged).
                bool hasPipes = _catalog.PipeTypes.Count > 0 && _catalog.PipingSystems.Count > 0;
                bool hasDucts = _catalog.DuctTypes.Count > 0 && _catalog.DuctSystems.Count > 0;
                if (settings.Kind == SegmentKind.Pipe && !hasPipes && hasDucts)
                {
                    settings.Kind = SegmentKind.Duct;
                    CmbKind.SelectedIndex = 1;
                }
                else if (settings.Kind == SegmentKind.Duct && !hasDucts && hasPipes)
                {
                    settings.Kind = SegmentKind.Pipe;
                    CmbKind.SelectedIndex = 0;
                }
            });

            UpdateModeVisibility();
        }

        private void PopulatePipeSizesForCurrentType()
        {
            LengthDisplay units = Settings.Units;
            long typeId = (CmbPipeType.SelectedItem as MepTypeItem)?.Id ?? Settings.PipeTypeId;
            IReadOnlyList<double> sizesFeet = _catalog.GetPipeSizesFeet(typeId);

            string currentText = string.IsNullOrWhiteSpace(CmbPipeSize.Text)
                ? Settings.PipeDiameter
                : CmbPipeSize.Text;

            List<string> formatted = sizesFeet
                .Select(feet => LengthUnits.FormatNumber(feet, units))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            CmbPipeSize.ItemsSource = formatted;
            CmbPipeSize.Text = string.IsNullOrWhiteSpace(currentText)
                ? (formatted.Count > 0 ? formatted[Math.Min(5, formatted.Count - 1)] : "50")
                : currentText;
        }

        private void PopulateDuctSizeLists()
        {
            LengthDisplay units = Settings.Units;

            string diamText = string.IsNullOrWhiteSpace(CmbDuctDiameter.Text)
                ? Settings.DuctDiameter
                : CmbDuctDiameter.Text;
            string widthText = string.IsNullOrWhiteSpace(CmbDuctWidth.Text)
                ? Settings.DuctWidth
                : CmbDuctWidth.Text;
            string heightText = string.IsNullOrWhiteSpace(CmbDuctHeight.Text)
                ? Settings.DuctHeight
                : CmbDuctHeight.Text;

            List<string> roundFormatted = _catalog.RoundDuctSizesFeet
                .Select(feet => LengthUnits.FormatNumber(feet, units))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            List<string> rectFormatted = _catalog.RectDuctSizesFeet
                .Select(feet => LengthUnits.FormatNumber(feet, units))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            CmbDuctDiameter.ItemsSource = roundFormatted;
            CmbDuctWidth.ItemsSource = rectFormatted;
            CmbDuctHeight.ItemsSource = rectFormatted;

            CmbDuctDiameter.Text = string.IsNullOrWhiteSpace(diamText) ? "250" : diamText;
            CmbDuctWidth.Text = string.IsNullOrWhiteSpace(widthText) ? "400" : widthText;
            CmbDuctHeight.Text = string.IsNullOrWhiteSpace(heightText) ? "250" : heightText;
        }

        private DuctProfileKind ActiveDuctProfile()
        {
            if (CmbDuctType.SelectedItem is MepTypeItem item)
            {
                return item.Profile;
            }

            return DuctProfileKind.Rectangular;
        }

        private void UpdateModeVisibility()
        {
            SegmentKind kind = Settings.Kind;

            PnlPipeOptions.Visibility = kind == SegmentKind.Pipe ? WpfVisibility.Visible : WpfVisibility.Collapsed;
            PnlDuctOptions.Visibility = kind == SegmentKind.Duct ? WpfVisibility.Visible : WpfVisibility.Collapsed;
            PnlLineOptions.Visibility = kind == SegmentKind.ModelLine ? WpfVisibility.Visible : WpfVisibility.Collapsed;
            ChkAutoFit.Visibility = (kind == SegmentKind.Pipe || kind == SegmentKind.Duct)
                ? WpfVisibility.Visible
                : WpfVisibility.Collapsed;

            if (kind == SegmentKind.Duct)
            {
                bool isRound = ActiveDuctProfile() == DuctProfileKind.Round;
                PnlDuctRound.Visibility = isRound ? WpfVisibility.Visible : WpfVisibility.Collapsed;
                PnlDuctRect.Visibility = isRound ? WpfVisibility.Collapsed : WpfVisibility.Visible;
            }
        }

        // ---------------------------------------------------------------- direction preview

        private DirectionRequest BuildRequest()
        {
            AppSettings settings = Settings;
            return new DirectionRequest
            {
                Direction = settings.Direction,
                Frame = settings.Frame,
                AxisLock = settings.AxisLock,
                Ortho = settings.Ortho,
                BearingDegrees = settings.BearingOverride,
                ElevationDegrees = settings.ElevationOverride,
                AxisSign = settings.AxisSign
            };
        }

        private void UpdateDirectionPreview()
        {
            if (_suspend)
            {
                return;
            }

            AppSettings settings = Settings;
            ResolvedDirection resolved = DirectionResolver.Resolve(BuildRequest(), _frame);
            _resolved = resolved;

            double east = 0.0;
            double north = 0.0;
            double up = 0.0;
            if (resolved.IsValid)
            {
                FrameBasis frame = _frame;
                frame.FromWorld(resolved.Vector, out east, out north, out up);
            }

            Compass.Direction = settings.Direction;
            Compass.AxisLock = settings.AxisLock;
            Compass.East = east;
            Compass.North = north;
            Compass.Up = up;

            TxtDirection.Text = resolved.IsValid ? resolved.Label : "-";
            TxtBearingValue.Text = resolved.IsValid
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "{0:0.0} deg  /  {1:+0.0;-0.0;0.0} deg",
                    resolved.BearingDegrees,
                    resolved.ElevationDegrees)
                : "-";

            double distance;
            bool hasDistance = TryReadDistance(out distance);

            if (resolved.IsValid && hasDistance)
            {
                XYZ delta = Vec.Mul(resolved.Vector, distance);
                TxtDelta.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "E {0}  N {1}  Z {2} {3}",
                    LengthUnits.FormatNumber(delta.X, settings.Units),
                    LengthUnits.FormatNumber(delta.Y, settings.Units),
                    LengthUnits.FormatNumber(delta.Z, settings.Units),
                    LengthUnits.UnitSuffix(settings.Units));

                TxtNext.Text = _hasAnchor
                    ? SegmentFactory.DescribePoint(Vec.Add(_anchor, delta), settings.Units)
                    : "(pick a start point or snap to MEP first)";
            }
            else
            {
                TxtDelta.Text = "-";
                TxtNext.Text = _hasAnchor ? "(no direction)" : "(pick a start point or snap to MEP first)";
            }
        }

        private bool TryReadDistance(out double feet)
        {
            feet = 0.0;
            if (!LengthUnits.TryParse(TxtDistance == null ? string.Empty : TxtDistance.Text, Settings.Units, out feet))
            {
                return false;
            }

            return feet > 1e-6;
        }

        private bool TryBuildMepOptions(out MepSegmentOptions options, out string validationError)
        {
            validationError = null;
            AppSettings settings = Settings;
            CaptureSizeStringsIntoSettings();

            options = new MepSegmentOptions
            {
                PipeSystemTypeId = (CmbPipeSystem.SelectedItem as MepSystemItem)?.Id ?? settings.PipeSystemTypeId,
                PipeTypeId = (CmbPipeType.SelectedItem as MepTypeItem)?.Id ?? settings.PipeTypeId,
                DuctSystemTypeId = (CmbDuctSystem.SelectedItem as MepSystemItem)?.Id ?? settings.DuctSystemTypeId,
                DuctTypeId = (CmbDuctType.SelectedItem as MepTypeItem)?.Id ?? settings.DuctTypeId,
                AutoConnectFittings = settings.AutoConnectFittings
            };

            if (settings.Kind == SegmentKind.Pipe)
            {
                if (!LengthUnits.TryParse(settings.PipeDiameter, settings.Units, out double pipeDiamFeet) || pipeDiamFeet <= 1e-5)
                {
                    validationError = "Enter a valid pipe diameter in " + LengthUnits.UnitSuffix(settings.Units) + " (for example 50).";
                    return false;
                }

                options.PipeDiameterFeet = pipeDiamFeet;
            }
            else if (settings.Kind == SegmentKind.Duct)
            {
                if (ActiveDuctProfile() == DuctProfileKind.Round)
                {
                    if (!LengthUnits.TryParse(settings.DuctDiameter, settings.Units, out double ductDiamFeet) || ductDiamFeet <= 1e-5)
                    {
                        validationError = "Enter a valid round duct diameter in " + LengthUnits.UnitSuffix(settings.Units) + ".";
                        return false;
                    }

                    options.DuctDiameterFeet = ductDiamFeet;
                }
                else
                {
                    if (!LengthUnits.TryParse(settings.DuctWidth, settings.Units, out double widthFeet) || widthFeet <= 1e-5 ||
                        !LengthUnits.TryParse(settings.DuctHeight, settings.Units, out double heightFeet) || heightFeet <= 1e-5)
                    {
                        validationError = "Enter valid duct width and height in " + LengthUnits.UnitSuffix(settings.Units) + " (for example 400 x 250).";
                        return false;
                    }

                    options.DuctWidthFeet = widthFeet;
                    options.DuctHeightFeet = heightFeet;
                }
            }

            return true;
        }

        private void CaptureSizeStringsIntoSettings()
        {
            AppSettings settings = Settings;
            if (CmbPipeSize != null && !string.IsNullOrWhiteSpace(CmbPipeSize.Text))
            {
                settings.PipeDiameter = CmbPipeSize.Text.Trim();
            }

            if (CmbDuctDiameter != null && !string.IsNullOrWhiteSpace(CmbDuctDiameter.Text))
            {
                settings.DuctDiameter = CmbDuctDiameter.Text.Trim();
            }

            if (CmbDuctWidth != null && !string.IsNullOrWhiteSpace(CmbDuctWidth.Text))
            {
                settings.DuctWidth = CmbDuctWidth.Text.Trim();
            }

            if (CmbDuctHeight != null && !string.IsNullOrWhiteSpace(CmbDuctHeight.Text))
            {
                settings.DuctHeight = CmbDuctHeight.Text.Trim();
            }
        }

        // ---------------------------------------------------------------- settings <-> ui

        private void ApplySettingsToUi()
        {
            AppSettings settings = Settings;
            _suspend = true;
            try
            {
                switch (settings.Frame)
                {
                    case CompassFrame.TrueNorth:
                        RbFrameTrue.IsChecked = true;
                        break;
                    case CompassFrame.View:
                        RbFrameView.IsChecked = true;
                        break;
                    default:
                        RbFrameProject.IsChecked = true;
                        break;
                }

                ApplyAxisLockToUi(settings.AxisLock);

                RbPipe.IsChecked = settings.Kind == SegmentKind.Pipe;
                RbDuct.IsChecked = settings.Kind == SegmentKind.Duct;
                RbModelLine.IsChecked = settings.Kind == SegmentKind.ModelLine;

                ChkOrtho.IsChecked = settings.Ortho;
                ChkChain.IsChecked = settings.Chain;
                ChkAutoFit.IsChecked = settings.AutoConnectFittings;
                ChkMatchConnector.IsChecked = settings.MatchConnectorOnSnap;
                ChkPinPlane.IsChecked = settings.PinViewWorkPlane;
                ChkFlipNorth.IsChecked = settings.FlipTrueNorth;
                ChkTopMost.IsChecked = settings.TopMost;
                Topmost = settings.TopMost;

                CmbPlane.SelectedIndex = (int)settings.Plane;
                CmbUnits.SelectedIndex = (int)settings.Units;

                TxtDistance.Text = settings.Distance ?? "1000";
                CmbPipeSize.Text = settings.PipeDiameter ?? "50";
                CmbDuctDiameter.Text = settings.DuctDiameter ?? "250";
                CmbDuctWidth.Text = settings.DuctWidth ?? "400";
                CmbDuctHeight.Text = settings.DuctHeight ?? "250";

                TxtBearing.Text = settings.BearingOverride.HasValue
                    ? settings.BearingOverride.Value.ToString("0.#", CultureInfo.InvariantCulture)
                    : string.Empty;
                TxtElevation.Text = settings.ElevationOverride.HasValue
                    ? settings.ElevationOverride.Value.ToString("0.#", CultureInfo.InvariantCulture)
                    : string.Empty;

                ApplyUnitLabels();
            }
            finally
            {
                _suspend = false;
            }
        }

        private void WithSuspended(Action action)
        {
            bool previous = _suspend;
            _suspend = true;
            try
            {
                action();
            }
            finally
            {
                _suspend = previous;
            }
        }

        private void ApplyAxisLockToUi(AxisLock axisLock)
        {
            WithSuspended(() =>
            {
                switch (axisLock)
                {
                    case AxisLock.X:
                        RbLockX.IsChecked = true;
                        break;
                    case AxisLock.Y:
                        RbLockY.IsChecked = true;
                        break;
                    case AxisLock.Z:
                        RbLockZ.IsChecked = true;
                        break;
                    default:
                        RbLockNone.IsChecked = true;
                        break;
                }
            });
        }

        private void ApplyUnitLabels()
        {
            LengthDisplay units = Settings.Units;

            WithSuspended(() =>
            {
                string suffix = LengthUnits.UnitSuffix(units);
                TxtUnit.Text = suffix;
                TxtPipeSizeUnit.Text = suffix;
                TxtDuctDiamUnit.Text = suffix;
                TxtDuctRectUnit.Text = suffix;

                double[] quick = LengthUnits.QuickValues(units);
                BtnQuick1.Content = string.Format(CultureInfo.InvariantCulture, "{0:0.###}", quick[0]);
                BtnQuick2.Content = string.Format(CultureInfo.InvariantCulture, "{0:0.###}", quick[1]);
                BtnQuick3.Content = string.Format(CultureInfo.InvariantCulture, "{0:0.###}", quick[2]);
            });
        }

        private void SetStatus(string message, bool isError = false)
        {
            TxtStatus.Text = message ?? string.Empty;
            TxtStatus.Foreground = isError ? ErrorStatusBrush : NormalStatusBrush;
        }

        private void OnStatusChanged(string message, bool isError)
        {
            if (!IsLoaded)
            {
                return;
            }

            Dispatcher.InvokeAsync(new Action(() => SetStatus(message, isError)));
        }

        // ---------------------------------------------------------------- compass handlers

        private void OnCompassDirectionPicked(object sender, CompassDirection direction)
        {
            Settings.Direction = direction;
            Settings.BearingOverride = null;
            TxtBearing.Text = string.Empty;
            UpdateDirectionPreview();
        }

        private void OnCompassAxisLockRequested(object sender, AxisLock axis)
        {
            AxisLock next = Settings.AxisLock == axis ? AxisLock.None : axis;
            Settings.AxisLock = next;
            ApplyAxisLockToUi(next);
            UpdateDirectionPreview();
        }

        private void OnUpClick(object sender, RoutedEventArgs e)
        {
            Settings.Direction = CompassDirection.Up;
            Settings.BearingOverride = null;
            TxtBearing.Text = string.Empty;
            UpdateDirectionPreview();
        }

        private void OnDownClick(object sender, RoutedEventArgs e)
        {
            Settings.Direction = CompassDirection.Down;
            Settings.BearingOverride = null;
            TxtBearing.Text = string.Empty;
            UpdateDirectionPreview();
        }

        private void OnFlipClick(object sender, RoutedEventArgs e)
        {
            double current = _resolved.IsValid ? _resolved.BearingDegrees : 0.0;
            Settings.BearingOverride = DirectionResolver.Norm360(current + 180.0);
            Settings.Direction = CompassDirection.None;
            Settings.AxisSign = -Settings.AxisSign;
            TxtBearing.Text = Settings.BearingOverride.Value.ToString("0.#", CultureInfo.InvariantCulture);
            UpdateDirectionPreview();
        }

        private void OnLevelClick(object sender, RoutedEventArgs e)
        {
            Settings.ElevationOverride = 0.0;
            TxtElevation.Text = "0";
            if (Settings.Direction == CompassDirection.Up || Settings.Direction == CompassDirection.Down)
            {
                Settings.Direction = CompassDirection.North;
            }

            UpdateDirectionPreview();
        }

        private void OnAxisLockChecked(object sender, RoutedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            AxisLock axis = AxisLock.None;
            if (RbLockX.IsChecked == true)
            {
                axis = AxisLock.X;
            }
            else if (RbLockY.IsChecked == true)
            {
                axis = AxisLock.Y;
            }
            else if (RbLockZ.IsChecked == true)
            {
                axis = AxisLock.Z;
            }

            Settings.AxisLock = axis;
            if (axis == AxisLock.None)
            {
                Settings.AxisSign = 1;
            }

            UpdateDirectionPreview();
        }

        private void OnFrameChecked(object sender, RoutedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            Settings.Frame = RbFrameTrue.IsChecked == true
                ? CompassFrame.TrueNorth
                : RbFrameView.IsChecked == true
                    ? CompassFrame.View
                    : CompassFrame.ProjectNorth;

            RequestRefresh();
            UpdateDirectionPreview();
        }

        private void OnOrthoChanged(object sender, RoutedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            Settings.Ortho = ChkOrtho.IsChecked == true;
            UpdateDirectionPreview();
        }

        // ---------------------------------------------------------------- bearing / elevation

        private void OnBearingKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ApplyBearing();
                e.Handled = true;
            }
        }

        private void OnApplyBearingClick(object sender, RoutedEventArgs e)
        {
            ApplyBearing();
        }

        private void ApplyBearing()
        {
            if (!double.TryParse(TxtBearing.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double bearing))
            {
                SetStatus("Type a bearing in degrees, for example 45.", true);
                return;
            }

            Settings.BearingOverride = DirectionResolver.Norm360(bearing);
            Settings.Direction = CompassDirection.None;
            Settings.Ortho = false;
            WithSuspended(() => ChkOrtho.IsChecked = false);

            TxtBearing.Text = Settings.BearingOverride.Value.ToString("0.#", CultureInfo.InvariantCulture);
            UpdateDirectionPreview();
            SetStatus(string.Format(CultureInfo.InvariantCulture, "Bearing set to {0:0.#} deg (ortho switched off so the angle is exact).", Settings.BearingOverride.Value), false);
        }

        private void OnClearBearingClick(object sender, RoutedEventArgs e)
        {
            Settings.BearingOverride = null;
            TxtBearing.Text = string.Empty;
            if (Settings.Direction == CompassDirection.None)
            {
                Settings.Direction = CompassDirection.North;
            }

            UpdateDirectionPreview();
        }

        private void OnElevationKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ApplyElevation();
                e.Handled = true;
            }
        }

        private void OnApplyElevationClick(object sender, RoutedEventArgs e)
        {
            ApplyElevation();
        }

        private void ApplyElevation()
        {
            if (!double.TryParse(TxtElevation.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double elevation))
            {
                SetStatus("Type an elevation angle in degrees, for example 30 (or -90 for straight down).", true);
                return;
            }

            Settings.ElevationOverride = Math.Max(-90.0, Math.Min(90.0, elevation));
            Settings.Ortho = false;
            WithSuspended(() => ChkOrtho.IsChecked = false);

            if (Settings.Direction == CompassDirection.Up || Settings.Direction == CompassDirection.Down)
            {
                Settings.Direction = CompassDirection.North;
            }

            TxtElevation.Text = Settings.ElevationOverride.Value.ToString("0.#", CultureInfo.InvariantCulture);
            UpdateDirectionPreview();
        }

        private void OnClearElevationClick(object sender, RoutedEventArgs e)
        {
            Settings.ElevationOverride = null;
            TxtElevation.Text = string.Empty;
            UpdateDirectionPreview();
        }

        // ---------------------------------------------------------------- segment & MEP handlers

        private void OnDistanceKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                DrawUsingToggles();
                e.Handled = true;
            }
        }

        private void OnSizeBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                CaptureSizeStringsIntoSettings();
                DrawUsingToggles();
                e.Handled = true;
            }
        }

        private void OnQuickClick(object sender, RoutedEventArgs e)
        {
            WpfButton button = sender as WpfButton;
            if (button != null && button.Content != null)
            {
                TxtDistance.Text = button.Content.ToString();
                UpdateDirectionPreview();
            }
        }

        private void OnChainChanged(object sender, RoutedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            Settings.Chain = ChkChain.IsChecked == true;
        }

        private void OnModeChecked(object sender, RoutedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            if (RbPipe.IsChecked == true)
            {
                Settings.Kind = SegmentKind.Pipe;
            }
            else if (RbDuct.IsChecked == true)
            {
                Settings.Kind = SegmentKind.Duct;
            }
            else
            {
                Settings.Kind = SegmentKind.ModelLine;
            }

            UpdateModeVisibility();
        }

        private void OnReloadCatalogClick(object sender, RoutedEventArgs e)
        {
            RequestRefresh(forceCatalogReload: true);
            SetStatus("Reloaded MEP systems, pipe/duct types, and nominal sizes from the active model.", false);
        }

        private void OnPipeSystemChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            if (CmbPipeSystem.SelectedItem is MepSystemItem item)
            {
                Settings.PipeSystemTypeId = item.Id;
            }
        }

        private void OnPipeTypeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            if (CmbPipeType.SelectedItem is MepTypeItem item)
            {
                Settings.PipeTypeId = item.Id;
                WithSuspended(PopulatePipeSizesForCurrentType);
            }
        }

        private void OnPipeSizeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            if (CmbPipeSize.SelectedItem is string selected && !string.IsNullOrWhiteSpace(selected))
            {
                Settings.PipeDiameter = selected;
            }
        }

        private void OnDuctSystemChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            if (CmbDuctSystem.SelectedItem is MepSystemItem item)
            {
                Settings.DuctSystemTypeId = item.Id;
            }
        }

        private void OnDuctTypeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            if (CmbDuctType.SelectedItem is MepTypeItem item)
            {
                Settings.DuctTypeId = item.Id;
            }

            UpdateModeVisibility();
        }

        private void OnDuctDiameterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            if (CmbDuctDiameter.SelectedItem is string selected && !string.IsNullOrWhiteSpace(selected))
            {
                Settings.DuctDiameter = selected;
            }
        }

        private void OnDuctRectSizeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            WpfComboBox combo = sender as WpfComboBox;
            if (combo == CmbDuctWidth && CmbDuctWidth.SelectedItem is string w && !string.IsNullOrWhiteSpace(w))
            {
                Settings.DuctWidth = w;
            }
            else if (combo == CmbDuctHeight && CmbDuctHeight.SelectedItem is string h && !string.IsNullOrWhiteSpace(h))
            {
                Settings.DuctHeight = h;
            }
        }

        private void OnSwapDuctDimsClick(object sender, RoutedEventArgs e)
        {
            string width = CmbDuctWidth.Text;
            string height = CmbDuctHeight.Text;
            WithSuspended(() =>
            {
                CmbDuctWidth.Text = height;
                CmbDuctHeight.Text = width;
            });
            Settings.DuctWidth = height;
            Settings.DuctHeight = width;
            SetStatus("Swapped duct dimensions to " + height + " x " + width + " " + LengthUnits.UnitSuffix(Settings.Units) + ".", false);
        }

        private void OnAutoFitChanged(object sender, RoutedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            Settings.AutoConnectFittings = ChkAutoFit.IsChecked == true;
        }

        private void OnMatchConnectorChanged(object sender, RoutedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            Settings.MatchConnectorOnSnap = ChkMatchConnector.IsChecked == true;
        }

        private void OnPlaneChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            int index = CmbPlane.SelectedIndex < 0 ? 0 : CmbPlane.SelectedIndex;
            Settings.Plane = (PlaneMode)index;
        }

        private void OnPinPlaneChanged(object sender, RoutedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            Settings.PinViewWorkPlane = ChkPinPlane.IsChecked == true;
        }

        private void OnUnitsChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            LengthDisplay previous = Settings.Units;
            LengthDisplay next = (LengthDisplay)Math.Max(0, CmbUnits.SelectedIndex);
            if (next == previous)
            {
                return;
            }

            CaptureSizeStringsIntoSettings();

            TxtDistance.Text = ConvertLengthText(TxtDistance.Text, previous, next);
            Settings.PipeDiameter = ConvertLengthText(Settings.PipeDiameter, previous, next);
            Settings.DuctDiameter = ConvertLengthText(Settings.DuctDiameter, previous, next);
            Settings.DuctWidth = ConvertLengthText(Settings.DuctWidth, previous, next);
            Settings.DuctHeight = ConvertLengthText(Settings.DuctHeight, previous, next);

            Settings.Units = next;
            ApplyUnitLabels();

            WithSuspended(() =>
            {
                CmbPipeSize.Text = string.Empty;
                CmbDuctDiameter.Text = string.Empty;
                CmbDuctWidth.Text = string.Empty;
                CmbDuctHeight.Text = string.Empty;
                PopulatePipeSizesForCurrentType();
                PopulateDuctSizeLists();
            });

            ApplyReadouts();
            UpdateDirectionPreview();
        }

        private static string ConvertLengthText(string text, LengthDisplay from, LengthDisplay to)
        {
            if (LengthUnits.TryParse(text, from, out double feet))
            {
                return LengthUnits.FormatNumber(feet, to);
            }

            return text;
        }

        private void OnFlipNorthChanged(object sender, RoutedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            Settings.FlipTrueNorth = ChkFlipNorth.IsChecked == true;
            RequestRefresh();
        }

        private void OnTopMostChanged(object sender, RoutedEventArgs e)
        {
            if (_suspend)
            {
                return;
            }

            Settings.TopMost = ChkTopMost.IsChecked == true;
            Topmost = Settings.TopMost;
        }

        // ---------------------------------------------------------------- drawing

        private void OnDrawClick(object sender, RoutedEventArgs e)
        {
            DrawUsingToggles();
        }

        private void DrawUsingToggles()
        {
            if (!TryReadDistance(out double distance))
            {
                SetStatus("Enter a distance in " + LengthUnits.UnitSuffix(Settings.Units) + ", for example " +
                          string.Format(CultureInfo.InvariantCulture, "{0:0.###}", LengthUnits.QuickValues(Settings.Units)[1]) + ".", true);
                return;
            }

            if (!TryBuildMepOptions(out MepSegmentOptions mepOptions, out string mepProblem))
            {
                SetStatus(mepProblem, true);
                return;
            }

            Settings.Distance = TxtDistance.Text;
            SegmentKind kind = Settings.Kind;

            PlantDrawRuntime.Post(application =>
            {
                UIDocument uiDocument = application == null ? null : application.ActiveUIDocument;
                if (uiDocument == null)
                {
                    SetStatus("Open a document first.", true);
                    return;
                }

                Document document = uiDocument.Document;
                View view = uiDocument.ActiveView;
                if (!ViewChecks.TryValidate(view, out string viewProblem))
                {
                    SetStatus(viewProblem, true);
                    return;
                }

                DrawSession session = PlantDrawRuntime.GetSession(document);
                session.FlipTrueNorth = Settings.FlipTrueNorth;

                FrameBasis frame = session.BuildFrame(Settings.Frame, view);
                ResolvedDirection resolved = DirectionResolver.Resolve(BuildRequest(), frame);
                if (!resolved.IsValid)
                {
                    SetStatus(resolved.Note ?? "Pick a direction first.", true);
                    return;
                }

                XYZ start = EnsureAnchor(uiDocument, session, view);
                XYZ end = Vec.Add(start, Vec.Mul(resolved.Vector, distance));

                if (!Commit(document, session, start, end, kind, mepOptions, view, out SegmentResult result, out string message))
                {
                    SetStatus(message, true);
                    return;
                }

                if (Settings.Chain)
                {
                    ElementId chainTail = (kind == SegmentKind.Pipe || kind == SegmentKind.Duct)
                        ? result.ElementId
                        : ElementId.InvalidElementId;
                    session.AdvanceChain(end, chainTail);
                }
                else
                {
                    session.ClearAnchor();
                }

                RefreshCaches(uiDocument, session, view);

                string kindLabel = kind == SegmentKind.Pipe ? "Pipe" : kind == SegmentKind.Duct ? "Duct" : "Model line";
                string extra = BuildExtraNote(resolved, result);
                SetStatus(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "{0} drawn: {1} -> {2}  ({3}, heading {4}){5}",
                        kindLabel,
                        SegmentFactory.DescribePoint(start, Settings.Units),
                        SegmentFactory.DescribePoint(end, Settings.Units),
                        LengthUnits.Format(distance, Settings.Units),
                        resolved.Label,
                        extra),
                    false);
            }, "Draw segment");
        }

        private static string BuildExtraNote(ResolvedDirection resolved, SegmentResult result)
        {
            List<string> notes = new List<string>();
            if (resolved != null && !string.IsNullOrEmpty(resolved.Note))
            {
                notes.Add(resolved.Note);
            }

            if (result != null)
            {
                if (!string.IsNullOrEmpty(result.FittingNote))
                {
                    notes.Add(result.FittingNote);
                }
                else if (!string.IsNullOrEmpty(result.FittingWarning))
                {
                    notes.Add("fitting skipped: " + result.FittingWarning);
                }
            }

            return notes.Count == 0 ? string.Empty : "  [" + string.Join("; ", notes) + "]";
        }

        private XYZ EnsureAnchor(UIDocument uiDocument, DrawSession session, View view)
        {
            if (session.HasAnchor)
            {
                return session.Anchor;
            }

            ICollection<ElementId> selection = uiDocument.Selection.GetElementIds();
            if (selection != null && selection.Count > 0)
            {
                foreach (ElementId id in selection)
                {
                    Element elem = uiDocument.Document.GetElement(id);
                    if (MepConnectorHelper.TrySnapElement(uiDocument.Document, elem, null, Settings.Units, out ConnectorSnapInfo snap))
                    {
                        session.SetConnectorAnchor(snap);
                        return session.Anchor;
                    }
                }
            }

            XYZ anchor = DrawSession.DefaultAnchor(uiDocument.Document, view, selection);
            session.SetAnchor(anchor);
            return anchor;
        }

        private bool Commit(
            Document document,
            DrawSession session,
            XYZ start,
            XYZ end,
            SegmentKind kind,
            MepSegmentOptions mepOptions,
            View view,
            out SegmentResult result,
            out string message)
        {
            message = null;
            result = null;

            try
            {
                result = SegmentFactory.CommitSegment(
                    document,
                    start,
                    end,
                    kind,
                    Settings.Plane,
                    session.PlaneCache,
                    Settings.PinViewWorkPlane,
                    view,
                    mepOptions,
                    session.ActiveChainElementId,
                    session.ActiveAnchorIsBranch);
            }
            catch (Exception exception)
            {
                message = exception.Message;
                return false;
            }

            if (result == null || result.ElementId == ElementId.InvalidElementId)
            {
                message = "Revit did not create any geometry.";
                return false;
            }

            session.RegisterSegment(result);
            return true;
        }

        // ---------------------------------------------------------------- snapping & picking

        private void OnSnapConnectorClick(object sender, RoutedEventArgs e)
        {
            PlantDrawRuntime.Post(application =>
            {
                UIDocument uiDocument = application == null ? null : application.ActiveUIDocument;
                if (uiDocument == null)
                {
                    SetStatus("Open a document first.", true);
                    return;
                }

                if (!ViewChecks.TryValidate(uiDocument.ActiveView, out string viewProblem))
                {
                    SetStatus(viewProblem, true);
                    return;
                }

                try
                {
                    Reference picked = uiDocument.Selection.PickObject(
                        ObjectType.Element,
                        new MepElementSelectionFilter(),
                        "Plant Draw: click an existing Pipe, Duct, Fitting, or Equipment port");

                    Element element = uiDocument.Document.GetElement(picked);
                    if (!MepConnectorHelper.TrySnapElement(
                            uiDocument.Document,
                            element,
                            picked.GlobalPoint,
                            Settings.Units,
                            out ConnectorSnapInfo snap))
                    {
                        SetStatus("No Piping or HVAC connector was found on that element.", true);
                        return;
                    }

                    DrawSession session = PlantDrawRuntime.GetSession(uiDocument.Document);
                    session.SetConnectorAnchor(snap);
                    CommandSupport.AdoptConnectorSettingsIfEnabled(uiDocument.Document, snap);

                    ReloadSettingsFromRuntime();
                    RefreshCaches(uiDocument, session, uiDocument.ActiveView);

                    SetStatus("Snapped to " + snap.Summary + " at " +
                              SegmentFactory.DescribePoint(snap.Point, Settings.Units) + " " +
                              LengthUnits.UnitSuffix(Settings.Units) + ".", false);
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    SetStatus("Connector snap cancelled.", false);
                }
                catch (System.OperationCanceledException)
                {
                    SetStatus("Connector snap cancelled.", false);
                }
                catch (Exception exception)
                {
                    SetStatus("Could not snap to connector: " + exception.Message, true);
                }
            }, "Snap MEP connector");
        }

        private void OnPickStartClick(object sender, RoutedEventArgs e)
        {
            PlantDrawRuntime.Post(application =>
            {
                UIDocument uiDocument = application == null ? null : application.ActiveUIDocument;
                if (uiDocument == null)
                {
                    SetStatus("Open a document first.", true);
                    return;
                }

                if (!ViewChecks.TryValidate(uiDocument.ActiveView, out string viewProblem))
                {
                    SetStatus(viewProblem, true);
                    return;
                }

                try
                {
                    DrawSession session = PlantDrawRuntime.GetSession(uiDocument.Document);
                    session.EnsureWorkPlaneForPick(uiDocument.ActiveView);

                    XYZ point = uiDocument.Selection.PickPoint(SnapTypes, "Plant Draw: pick the start point");

                    if (MepConnectorHelper.TryFindOpenConnectorAtPoint(
                            uiDocument.Document,
                            point,
                            0.25,
                            Settings.Units,
                            out ConnectorSnapInfo snap))
                    {
                        session.SetConnectorAnchor(snap);
                        CommandSupport.AdoptConnectorSettingsIfEnabled(uiDocument.Document, snap);
                        ReloadSettingsFromRuntime();
                        RefreshCaches(uiDocument, session, uiDocument.ActiveView);
                        SetStatus("Start point snapped to " + snap.Summary + ".", false);
                    }
                    else
                    {
                        session.SetAnchor(point);
                        RefreshCaches(uiDocument, session, uiDocument.ActiveView);
                        SetStatus("Start point set to " + SegmentFactory.DescribePoint(point, Settings.Units) +
                                  " " + LengthUnits.UnitSuffix(Settings.Units), false);
                    }
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    SetStatus("Pick cancelled.", false);
                }
                catch (System.OperationCanceledException)
                {
                    SetStatus("Pick cancelled.", false);
                }
                catch (Exception exception)
                {
                    SetStatus("Could not pick a point: " + exception.Message, true);
                }
            }, "Pick start point");
        }

        private void OnUseSelectionClick(object sender, RoutedEventArgs e)
        {
            PlantDrawRuntime.Post(application =>
            {
                UIDocument uiDocument = application == null ? null : application.ActiveUIDocument;
                if (uiDocument == null)
                {
                    SetStatus("Open a document first.", true);
                    return;
                }

                ICollection<ElementId> selection = uiDocument.Selection.GetElementIds();
                if (selection == null || selection.Count == 0)
                {
                    SetStatus("Select an element first (Pipe, Duct, Equipment, or model element).", true);
                    return;
                }

                DrawSession session = PlantDrawRuntime.GetSession(uiDocument.Document);

                foreach (ElementId id in selection)
                {
                    Element element = uiDocument.Document.GetElement(id);
                    if (MepConnectorHelper.TrySnapElement(uiDocument.Document, element, null, Settings.Units, out ConnectorSnapInfo snap))
                    {
                        session.SetConnectorAnchor(snap);
                        CommandSupport.AdoptConnectorSettingsIfEnabled(uiDocument.Document, snap);
                        ReloadSettingsFromRuntime();
                        RefreshCaches(uiDocument, session, uiDocument.ActiveView);
                        SetStatus("Snapped to selected " + snap.Summary + ".", false);
                        return;
                    }
                }

                XYZ point = DrawSession.AnchorFromSelection(uiDocument.Document, uiDocument.ActiveView, selection);
                if (point == null)
                {
                    SetStatus("Could not resolve a start point from the current selection.", true);
                    return;
                }

                session.SetAnchor(point);
                RefreshCaches(uiDocument, session, uiDocument.ActiveView);
                SetStatus("Anchor taken from the selection: " + SegmentFactory.DescribePoint(point, Settings.Units), false);
            }, "Anchor from selection");
        }

        private void OnPickEndClick(object sender, RoutedEventArgs e)
        {
            if (!TryBuildMepOptions(out MepSegmentOptions mepOptions, out string mepProblem))
            {
                SetStatus(mepProblem, true);
                return;
            }

            SegmentKind kind = Settings.Kind;

            PlantDrawRuntime.Post(application =>
            {
                UIDocument uiDocument = application == null ? null : application.ActiveUIDocument;
                if (uiDocument == null)
                {
                    SetStatus("Open a document first.", true);
                    return;
                }

                Document document = uiDocument.Document;
                View view = uiDocument.ActiveView;
                if (!ViewChecks.TryValidate(view, out string viewProblem))
                {
                    SetStatus(viewProblem, true);
                    return;
                }

                DrawSession session = PlantDrawRuntime.GetSession(document);
                session.FlipTrueNorth = Settings.FlipTrueNorth;
                session.EnsureWorkPlaneForPick(view);

                XYZ start = EnsureAnchor(uiDocument, session, view);

                XYZ end;
                try
                {
                    end = uiDocument.Selection.PickPoint(SnapTypes, "Plant Draw: pick the end point");
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    SetStatus("Pick cancelled.", false);
                    return;
                }
                catch (System.OperationCanceledException)
                {
                    SetStatus("Pick cancelled.", false);
                    return;
                }

                if (!Commit(document, session, start, end, kind, mepOptions, view, out SegmentResult result, out string message))
                {
                    SetStatus(message, true);
                    return;
                }

                if (Settings.Chain)
                {
                    ElementId chainTail = (kind == SegmentKind.Pipe || kind == SegmentKind.Duct)
                        ? result.ElementId
                        : ElementId.InvalidElementId;
                    session.AdvanceChain(end, chainTail);
                }
                else
                {
                    session.ClearAnchor();
                }

                double length = Vec.Distance(start, end);
                RefreshCaches(uiDocument, session, view);
                SetStatus(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "Segment by pick: {0} -> {1}  ({2}){3}",
                        SegmentFactory.DescribePoint(start, Settings.Units),
                        SegmentFactory.DescribePoint(end, Settings.Units),
                        LengthUnits.Format(length, Settings.Units),
                        BuildExtraNote(null, result)),
                    false);
            }, "Pick end point");
        }

        private void OnSetFineClick(object sender, RoutedEventArgs e)
        {
            PlantDrawRuntime.Post(application =>
            {
                UIDocument uiDocument = application == null ? null : application.ActiveUIDocument;
                View view = uiDocument == null ? null : uiDocument.ActiveView;
                if (uiDocument == null || view == null || !view.IsValidObject)
                {
                    return;
                }

                try
                {
                    Parameter detailParam = view.get_Parameter(BuiltInParameter.VIEW_DETAIL_LEVEL);
                    if (detailParam == null || detailParam.IsReadOnly)
                    {
                        SetStatus("Active view's Detail Level is locked by a View Template. Set Detail Level = Fine in the View Template.", true);
                        return;
                    }

                    Tx.Run(uiDocument.Document, "Plant Draw - set Fine detail level", () =>
                    {
                        detailParam.Set((int)ViewDetailLevel.Fine);
                    });

                    DrawSession session = PlantDrawRuntime.GetSession(uiDocument.Document);
                    RefreshCaches(uiDocument, session, view);
                    SetStatus("View Detail Level set to Fine (full 3D pipe & duct solids).", false);
                }
                catch (Exception exception)
                {
                    SetStatus("Could not set Fine detail level: " + exception.Message, true);
                }
            }, "Set Fine 3D detail level");
        }

        private void OnUndoClick(object sender, RoutedEventArgs e)
        {
            PlantDrawRuntime.Post(application =>
            {
                UIDocument uiDocument = application == null ? null : application.ActiveUIDocument;
                if (uiDocument == null)
                {
                    return;
                }

                DrawSession session = PlantDrawRuntime.GetSession(uiDocument.Document);
                string message;
                try
                {
                    message = session.UndoLast();
                }
                catch (Exception exception)
                {
                    SetStatus("Undo failed: " + exception.Message, true);
                    return;
                }

                RefreshCaches(uiDocument, session, uiDocument.ActiveView);
                SetStatus(message, false);
            }, "Undo segment");
        }

        private void OnClearClick(object sender, RoutedEventArgs e)
        {
            PlantDrawRuntime.Post(application =>
            {
                UIDocument uiDocument = application == null ? null : application.ActiveUIDocument;
                if (uiDocument == null)
                {
                    return;
                }

                DrawSession session = PlantDrawRuntime.GetSession(uiDocument.Document);
                string message;
                try
                {
                    message = session.ClearAll();
                }
                catch (Exception exception)
                {
                    SetStatus("Clear failed: " + exception.Message, true);
                    return;
                }

                RefreshCaches(uiDocument, session, uiDocument.ActiveView);
                SetStatus(message, false);
            }, "Clear segments");
        }

        // ---------------------------------------------------------------- keyboard

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is WpfTextBox)
            {
                return;
            }

            switch (e.Key)
            {
                case Key.N:
                    PickDirection(CompassDirection.North);
                    e.Handled = true;
                    break;
                case Key.E:
                    PickDirection(CompassDirection.East);
                    e.Handled = true;
                    break;
                case Key.S:
                    PickDirection(CompassDirection.South);
                    e.Handled = true;
                    break;
                case Key.W:
                    PickDirection(CompassDirection.West);
                    e.Handled = true;
                    break;
                case Key.U:
                    PickDirection(CompassDirection.Up);
                    e.Handled = true;
                    break;
                case Key.D:
                    PickDirection(CompassDirection.Down);
                    e.Handled = true;
                    break;
                case Key.X:
                    ToggleAxis(AxisLock.X);
                    e.Handled = true;
                    break;
                case Key.Y:
                    ToggleAxis(AxisLock.Y);
                    e.Handled = true;
                    break;
                case Key.Z:
                    ToggleAxis(AxisLock.Z);
                    e.Handled = true;
                    break;
                case Key.F8:
                    Settings.Ortho = !Settings.Ortho;
                    WithSuspended(() => ChkOrtho.IsChecked = Settings.Ortho);
                    UpdateDirectionPreview();
                    SetStatus(Settings.Ortho ? "Ortho on." : "Ortho off.", false);
                    e.Handled = true;
                    break;
                case Key.Enter:
                    DrawUsingToggles();
                    e.Handled = true;
                    break;
            }
        }

        private void PickDirection(CompassDirection direction)
        {
            Settings.Direction = direction;
            Settings.BearingOverride = null;
            TxtBearing.Text = string.Empty;
            UpdateDirectionPreview();
        }

        private void ToggleAxis(AxisLock axis)
        {
            Settings.AxisLock = Settings.AxisLock == axis ? AxisLock.None : axis;
            ApplyAxisLockToUi(Settings.AxisLock);
            UpdateDirectionPreview();
        }
    }
}
