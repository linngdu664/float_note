using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FloatNote.ViewModels;

namespace FloatNote;

public partial class FloatingBallWindow : Window
{
    private const double CanvasWidth = 84;
    private const double CanvasHeight = 120;
    private const double BallSize = 52;
    private const double BallOffsetX = (CanvasWidth - BallSize) / 2;
    private const double BallOffsetY = (CanvasHeight - BallSize) / 2;
    private const double EdgeRestWidth = 15;
    private const double EdgeHoverWidth = 21;
    private const double EdgeHeight = 84;
    private const double EdgeOffsetY = (CanvasHeight - EdgeHeight) / 2;
    private const double EdgeThreshold = 22;
    private const double ClickMoveTolerance = 4;

    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    private static readonly CornerRadius BallCornerRadius = new(BallSize / 2);
    private static readonly CornerRadius LeftEdgeCornerRadius = new(0, 10, 10, 0);
    private static readonly CornerRadius RightEdgeCornerRadius = new(10, 0, 0, 10);

    private enum DockSide
    {
        None,
        Left,
        Right
    }

    private readonly MainViewModel _viewModel;
    private readonly Action _toggleMainWindow;
    private readonly Action _exitApplication;
    private readonly CurrentTodosPreviewWindow _previewWindow;

    private DockSide _dockSide = DockSide.None;
    private System.Windows.Point _dragMouseStart;
    private double _dragWindowStartLeft;
    private double _dragWindowStartTop;
    private bool _isDragging;
    private bool _movedDuringDrag;
    private int _leaveVersion;

    public FloatingBallWindow(
        MainViewModel viewModel,
        CurrentTodosPreviewWindow previewWindow,
        Action toggleMainWindow,
        Action exitApplication)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _previewWindow = previewWindow;
        _toggleMainWindow = toggleMainWindow;
        _exitApplication = exitApplication;

        Width = CanvasWidth;
        Height = CanvasHeight;
        ApplyInitialPosition(viewModel.FloatingBall.Left, viewModel.FloatingBall.Top);
        SourceInitialized += (_, _) => ApplyInitialPosition(_viewModel.FloatingBall.Left, _viewModel.FloatingBall.Top);
        Deactivated += (_, _) => Dispatcher.BeginInvoke(BringAboveMainWindow);
    }

    public void BringAboveMainWindow()
    {
        if (!Topmost)
        {
            Topmost = true;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            SetWindowPos(handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
        }
    }

    private void Shell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _leaveVersion++;
        _dragMouseStart = GetMouseScreenPoint(e);
        _dragWindowStartLeft = Left;
        _dragWindowStartTop = Top;
        _isDragging = true;
        _movedDuringDrag = false;
        AnimatePressScale(0.93, 0.16);
        Shell.CaptureMouse();
    }

    private void Shell_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        var currentMouse = GetMouseScreenPoint(e);
        var deltaX = currentMouse.X - _dragMouseStart.X;
        var deltaY = currentMouse.Y - _dragMouseStart.Y;

        if (!_movedDuringDrag
            && (Math.Abs(deltaX) > ClickMoveTolerance || Math.Abs(deltaY) > ClickMoveTolerance))
        {
            _movedDuringDrag = true;
            _previewWindow.HideAnimated();

            if (_dockSide != DockSide.None)
            {
                UndockIntoFloatingBallForDrag();
            }
        }

        if (!_movedDuringDrag)
        {
            return;
        }

        MoveWindowFast(_dragWindowStartLeft + deltaX, _dragWindowStartTop + deltaY);
    }

    private void Shell_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        Shell.ReleaseMouseCapture();

        if (_movedDuringDrag)
        {
            var savedVisualPos = SnapToEdgeOrClamp();
            _viewModel.UpdateFloatingBallPosition(savedVisualPos.X, savedVisualPos.Y);
            return;
        }

        AnimatePressScale(Shell.IsMouseOver && _dockSide == DockSide.None ? 1.06 : 1.0, Shell.IsMouseOver ? 0.30 : 0.24);
        _toggleMainWindow();
        BringAboveMainWindow();
    }

    private void Shell_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        _previewWindow.HideAnimated();
        AnimatePressScale(1.0, 0.24);

        var menu = new System.Windows.Controls.ContextMenu();
        var exitItem = new System.Windows.Controls.MenuItem
        {
            Header = "退出"
        };
        exitItem.Click += (_, _) => _exitApplication();
        menu.Items.Add(exitItem);
        menu.PlacementTarget = Shell;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void Shell_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _leaveVersion++;
        if (_isDragging)
        {
            return;
        }

        if (_dockSide == DockSide.None)
        {
            AnimatePressScale(1.06, 0.32);
        }
        else
        {
            AnimateDockedHover(isHovered: true);
        }

        ShowPreviewNearShell();
    }

    private async void Shell_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDragging)
        {
            return;
        }

        if (_dockSide == DockSide.None)
        {
            AnimatePressScale(1.0, 0.24);
        }
        else
        {
            AnimateDockedHover(isHovered: false);
        }

        var version = ++_leaveVersion;
        await Task.Delay(160);
        if (version == _leaveVersion && !Shell.IsMouseOver && !_previewWindow.IsMouseOver)
        {
            _previewWindow.HideAnimated();
        }
    }

    private void ShowPreviewNearShell()
    {
        var area = GetCurrentWorkArea();
        var visual = GetVisualScreenBounds();

        var previewLeft = visual.Right + 8;
        if (previewLeft + _previewWindow.Width > area.Right)
        {
            previewLeft = visual.Left - _previewWindow.Width - 8;
        }

        previewLeft = Math.Clamp(previewLeft, area.Left + 4, Math.Max(area.Left + 4, area.Right - _previewWindow.Width - 4));
        var previewTop = Math.Clamp(visual.Top, area.Top + 4, Math.Max(area.Top + 4, area.Bottom - 160));
        _previewWindow.ShowNear(previewLeft, previewTop);
    }

    private void ApplyInitialPosition(double savedVisualLeft, double savedVisualTop)
    {
        var area = GetWorkAreaForPoint(savedVisualLeft, savedVisualTop);
        var isLeftEdge = savedVisualLeft <= area.Left + EdgeThreshold;
        var isRightEdge = savedVisualLeft + BallSize >= area.Right - EdgeThreshold;

        if (isLeftEdge)
        {
            _dockSide = DockSide.Left;
            var clampedTop = Math.Clamp(savedVisualTop, area.Top, area.Bottom - EdgeHeight);
            Left = area.Left;
            Top = clampedTop - EdgeOffsetY;
            SetShellImmediate(0, EdgeOffsetY, EdgeRestWidth, EdgeHeight, LeftEdgeCornerRadius, isDocked: true);
            Shell.RenderTransformOrigin = new System.Windows.Point(0, 0.5);
            return;
        }

        if (isRightEdge)
        {
            _dockSide = DockSide.Right;
            var clampedTop = Math.Clamp(savedVisualTop, area.Top, area.Bottom - EdgeHeight);
            Left = area.Right - CanvasWidth;
            Top = clampedTop - EdgeOffsetY;
            SetShellImmediate(CanvasWidth - EdgeRestWidth, EdgeOffsetY, EdgeRestWidth, EdgeHeight, RightEdgeCornerRadius, isDocked: true);
            Shell.RenderTransformOrigin = new System.Windows.Point(1, 0.5);
            return;
        }

        _dockSide = DockSide.None;
        var clampedBallLeft = Math.Clamp(savedVisualLeft, area.Left, area.Right - BallSize);
        var clampedBallTop = Math.Clamp(savedVisualTop, area.Top, area.Bottom - BallSize);
        Left = clampedBallLeft - BallOffsetX;
        Top = clampedBallTop - BallOffsetY;
        SetShellImmediate(BallOffsetX, BallOffsetY, BallSize, BallSize, BallCornerRadius, isDocked: false);
        Shell.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
    }

    private void UndockIntoFloatingBallForDrag()
    {
        var currentVisual = GetVisualScreenBounds();
        var centerX = currentVisual.Left + currentVisual.Width / 2;
        var centerY = currentVisual.Top + currentVisual.Height / 2;

        var oldWindowLeft = Left;
        var oldWindowTop = Top;
        var newWindowLeft = centerX - CanvasWidth / 2;
        var newWindowTop = centerY - CanvasHeight / 2;

        // Re-anchor window around the shell center so there is zero jump when morphing into a ball.
        MoveWindowFast(newWindowLeft, newWindowTop);
        _dragWindowStartLeft += newWindowLeft - oldWindowLeft;
        _dragWindowStartTop += newWindowTop - oldWindowTop;

        var startShellX = currentVisual.Left - newWindowLeft;
        var startShellY = currentVisual.Top - newWindowTop;

        _dockSide = DockSide.None;
        Shell.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);

        AnimateShellMorph(
            startShellX,
            startShellY,
            currentVisual.Width,
            currentVisual.Height,
            Shell.CornerRadius,
            BallOffsetX,
            BallOffsetY,
            BallSize,
            BallSize,
            BallCornerRadius,
            targetDocked: false,
            durationMs: 180);
    }

    private System.Windows.Point SnapToEdgeOrClamp()
    {
        var area = GetCurrentWorkArea();
        var currentVisual = GetVisualScreenBounds();

        var shouldDockLeft = currentVisual.Left <= area.Left + EdgeThreshold;
        var shouldDockRight = currentVisual.Right >= area.Right - EdgeThreshold;

        double targetWindowLeft;
        double targetWindowTop;
        double targetShellX;
        double targetShellY;
        double targetWidth;
        double targetHeight;
        double savedVisualLeft;
        double savedVisualTop;
        CornerRadius targetCornerRadius;

        if (shouldDockLeft)
        {
            _dockSide = DockSide.Left;
            savedVisualLeft = area.Left;
            savedVisualTop = Math.Clamp(
                currentVisual.Top + (currentVisual.Height - EdgeHeight) / 2,
                area.Top,
                area.Bottom - EdgeHeight);
            targetWindowLeft = area.Left;
            targetWindowTop = savedVisualTop - EdgeOffsetY;
            targetShellX = 0;
            targetShellY = EdgeOffsetY;
            targetWidth = EdgeRestWidth;
            targetHeight = EdgeHeight;
            targetCornerRadius = LeftEdgeCornerRadius;
            Shell.RenderTransformOrigin = new System.Windows.Point(0, 0.5);
        }
        else if (shouldDockRight)
        {
            _dockSide = DockSide.Right;
            savedVisualLeft = area.Right - EdgeRestWidth;
            savedVisualTop = Math.Clamp(
                currentVisual.Top + (currentVisual.Height - EdgeHeight) / 2,
                area.Top,
                area.Bottom - EdgeHeight);
            targetWindowLeft = area.Right - CanvasWidth;
            targetWindowTop = savedVisualTop - EdgeOffsetY;
            targetShellX = CanvasWidth - EdgeRestWidth;
            targetShellY = EdgeOffsetY;
            targetWidth = EdgeRestWidth;
            targetHeight = EdgeHeight;
            targetCornerRadius = RightEdgeCornerRadius;
            Shell.RenderTransformOrigin = new System.Windows.Point(1, 0.5);
        }
        else
        {
            _dockSide = DockSide.None;
            savedVisualLeft = Math.Clamp(currentVisual.Left, area.Left, area.Right - BallSize);
            savedVisualTop = Math.Clamp(currentVisual.Top, area.Top, area.Bottom - BallSize);
            targetWindowLeft = savedVisualLeft - BallOffsetX;
            targetWindowTop = savedVisualTop - BallOffsetY;
            targetShellX = BallOffsetX;
            targetShellY = BallOffsetY;
            targetWidth = BallSize;
            targetHeight = BallSize;
            targetCornerRadius = BallCornerRadius;
            Shell.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
        }

        // Move the fixed-size window once to its final location, then animate only GPU transforms inside the canvas.
        var startShellX = currentVisual.Left - targetWindowLeft;
        var startShellY = currentVisual.Top - targetWindowTop;
        MoveWindowFast(targetWindowLeft, targetWindowTop);

        AnimateShellMorph(
            startShellX,
            startShellY,
            currentVisual.Width,
            currentVisual.Height,
            Shell.CornerRadius,
            targetShellX,
            targetShellY,
            targetWidth,
            targetHeight,
            targetCornerRadius,
            targetDocked: _dockSide != DockSide.None,
            durationMs: 220);

        AnimatePressScale(1.0, 0.24);
        return new System.Windows.Point(savedVisualLeft, savedVisualTop);
    }

    private void SetShellImmediate(
        double shellX,
        double shellY,
        double width,
        double height,
        CornerRadius cornerRadius,
        bool isDocked)
    {
        ShellTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        ShellTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        Shell.BeginAnimation(WidthProperty, null);
        Shell.BeginAnimation(HeightProperty, null);
        Shell.BeginAnimation(System.Windows.Controls.Border.CornerRadiusProperty, null);
        BallVisual.BeginAnimation(OpacityProperty, null);
        BallVisualScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        BallVisualScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        TabVisual.BeginAnimation(OpacityProperty, null);

        ShellTranslate.X = shellX;
        ShellTranslate.Y = shellY;
        Shell.Width = width;
        Shell.Height = height;
        Shell.CornerRadius = cornerRadius;
        BallVisual.Opacity = isDocked ? 0 : 1;
        BallVisualScale.ScaleX = isDocked ? 0.55 : 1;
        BallVisualScale.ScaleY = isDocked ? 0.55 : 1;
        TabVisual.Opacity = isDocked ? 1 : 0;
    }

    private void AnimateShellMorph(
        double startX,
        double startY,
        double startWidth,
        double startHeight,
        CornerRadius startCornerRadius,
        double targetX,
        double targetY,
        double targetWidth,
        double targetHeight,
        CornerRadius targetCornerRadius,
        bool targetDocked,
        int durationMs)
    {
        var duration = TimeSpan.FromMilliseconds(durationMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        ShellTranslate.X = targetX;
        ShellTranslate.Y = targetY;
        Shell.Width = targetWidth;
        Shell.Height = targetHeight;
        Shell.CornerRadius = targetCornerRadius;

        ShellTranslate.BeginAnimation(
            TranslateTransform.XProperty,
            CreateAnimation(startX, targetX, duration, ease));
        ShellTranslate.BeginAnimation(
            TranslateTransform.YProperty,
            CreateAnimation(startY, targetY, duration, ease));
        Shell.BeginAnimation(
            WidthProperty,
            CreateAnimation(startWidth, targetWidth, duration, ease));
        Shell.BeginAnimation(
            HeightProperty,
            CreateAnimation(startHeight, targetHeight, duration, ease));
        Shell.BeginAnimation(
            System.Windows.Controls.Border.CornerRadiusProperty,
            new CornerRadiusAnimation(startCornerRadius, targetCornerRadius, duration)
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = ease
            });

        var ballStartOpacity = BallVisual.Opacity;
        var ballStartScale = BallVisualScale.ScaleX;
        var tabStartOpacity = TabVisual.Opacity;
        var ballTargetOpacity = targetDocked ? 0.0 : 1.0;
        var ballTargetScale = targetDocked ? 0.55 : 1.0;
        var tabTargetOpacity = targetDocked ? 1.0 : 0.0;

        BallVisual.Opacity = ballTargetOpacity;
        BallVisualScale.ScaleX = ballTargetScale;
        BallVisualScale.ScaleY = ballTargetScale;
        TabVisual.Opacity = tabTargetOpacity;

        var ballFadeDuration = TimeSpan.FromMilliseconds(targetDocked ? 85 : 160);
        var tabFadeDuration = TimeSpan.FromMilliseconds(targetDocked ? 170 : 85);
        BallVisual.BeginAnimation(
            OpacityProperty,
            CreateAnimation(ballStartOpacity, ballTargetOpacity, ballFadeDuration, ease));
        BallVisualScale.BeginAnimation(
            ScaleTransform.ScaleXProperty,
            CreateAnimation(ballStartScale, ballTargetScale, ballFadeDuration, ease));
        BallVisualScale.BeginAnimation(
            ScaleTransform.ScaleYProperty,
            CreateAnimation(ballStartScale, ballTargetScale, ballFadeDuration, ease));
        TabVisual.BeginAnimation(
            OpacityProperty,
            CreateAnimation(tabStartOpacity, tabTargetOpacity, tabFadeDuration, ease));
    }

    private void AnimateDockedHover(bool isHovered)
    {
        var targetWidth = isHovered ? EdgeHoverWidth : EdgeRestWidth;
        var targetX = _dockSide == DockSide.Left ? 0 : CanvasWidth - targetWidth;
        var startWidth = Shell.ActualWidth > 0 ? Shell.ActualWidth : Shell.Width;
        var startX = ShellTranslate.X;
        var duration = TimeSpan.FromMilliseconds(150);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        Shell.Width = targetWidth;
        ShellTranslate.X = targetX;

        Shell.BeginAnimation(WidthProperty, CreateAnimation(startWidth, targetWidth, duration, ease));
        ShellTranslate.BeginAnimation(TranslateTransform.XProperty, CreateAnimation(startX, targetX, duration, ease));
        AnimateShadow(isHovered ? 0.34 : 0.24, 150);
    }

    private void AnimatePressScale(double targetScale, double targetShadowOpacity)
    {
        var duration = TimeSpan.FromMilliseconds(130);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var startScaleX = ShellScale.ScaleX;
        var startScaleY = ShellScale.ScaleY;

        ShellScale.ScaleX = targetScale;
        ShellScale.ScaleY = targetScale;

        ShellScale.BeginAnimation(ScaleTransform.ScaleXProperty, CreateAnimation(startScaleX, targetScale, duration, ease));
        ShellScale.BeginAnimation(ScaleTransform.ScaleYProperty, CreateAnimation(startScaleY, targetScale, duration, ease));
        AnimateShadow(targetShadowOpacity, 140);
    }

    private void AnimateShadow(double targetOpacity, int durationMs)
    {
        var startOpacity = ShellShadow.Opacity;
        ShellShadow.Opacity = targetOpacity;
        ShellShadow.BeginAnimation(
            System.Windows.Media.Effects.DropShadowEffect.OpacityProperty,
            CreateAnimation(
                startOpacity,
                targetOpacity,
                TimeSpan.FromMilliseconds(durationMs),
                new QuadraticEase { EasingMode = EasingMode.EaseOut }));
    }

    private static DoubleAnimation CreateAnimation(
        double from,
        double to,
        TimeSpan duration,
        IEasingFunction ease)
    {
        return new DoubleAnimation(from, to, duration)
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        };
    }

    private Rect GetVisualScreenBounds()
    {
        var width = Shell.ActualWidth > 0 ? Shell.ActualWidth : Shell.Width;
        var height = Shell.ActualHeight > 0 ? Shell.ActualHeight : Shell.Height;
        return new Rect(Left + ShellTranslate.X, Top + ShellTranslate.Y, width, height);
    }

    private void MoveWindowFast(double leftDip, double topDip)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var source = PresentationSource.FromVisual(this);
        if (handle != IntPtr.Zero && source?.CompositionTarget is not null)
        {
            var physical = source.CompositionTarget.TransformToDevice.Transform(new System.Windows.Point(leftDip, topDip));
            SetWindowPos(
                handle,
                IntPtr.Zero,
                (int)Math.Round(physical.X),
                (int)Math.Round(physical.Y),
                0,
                0,
                SwpNoSize | SwpNoZOrder | SwpNoActivate);
            return;
        }

        Left = leftDip;
        Top = topDip;
    }

    private System.Windows.Point GetMouseScreenPoint(System.Windows.Input.MouseEventArgs e)
    {
        var physicalPoint = PointToScreen(e.GetPosition(this));
        var source = PresentationSource.FromVisual(this);
        return source?.CompositionTarget is null
            ? physicalPoint
            : source.CompositionTarget.TransformFromDevice.Transform(physicalPoint);
    }

    private Rect GetCurrentWorkArea()
    {
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is null)
        {
            return SystemParameters.WorkArea;
        }

        var visual = GetVisualScreenBounds();
        var centerDip = new System.Windows.Point(
            visual.Left - Left + visual.Width / 2,
            visual.Top - Top + visual.Height / 2);
        var point = PointToScreen(centerDip);
        return GetWorkAreaFromPhysicalPoint(source, (int)Math.Round(point.X), (int)Math.Round(point.Y));
    }

    private Rect GetWorkAreaForPoint(double leftDip, double topDip)
    {
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is null)
        {
            return SystemParameters.WorkArea;
        }

        var physical = source.CompositionTarget.TransformToDevice.Transform(
            new System.Windows.Point(leftDip + BallSize / 2, topDip + BallSize / 2));
        return GetWorkAreaFromPhysicalPoint(source, (int)Math.Round(physical.X), (int)Math.Round(physical.Y));
    }

    private static Rect GetWorkAreaFromPhysicalPoint(PresentationSource source, int physicalX, int physicalY)
    {
        var screen = Screen.FromPoint(new System.Drawing.Point(physicalX, physicalY));
        var topLeft = source.CompositionTarget!.TransformFromDevice.Transform(
            new System.Windows.Point(screen.WorkingArea.Left, screen.WorkingArea.Top));
        var bottomRight = source.CompositionTarget.TransformFromDevice.Transform(
            new System.Windows.Point(screen.WorkingArea.Right, screen.WorkingArea.Bottom));
        return new Rect(topLeft, bottomRight);
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    private sealed class CornerRadiusAnimation : AnimationTimeline
    {
        public CornerRadiusAnimation(CornerRadius from, CornerRadius to, Duration duration)
        {
            From = from;
            To = to;
            Duration = duration;
        }

        public CornerRadius From { get; set; }

        public CornerRadius To { get; set; }

        public IEasingFunction? EasingFunction { get; set; }

        public override Type TargetPropertyType => typeof(CornerRadius);

        protected override Freezable CreateInstanceCore()
        {
            return new CornerRadiusAnimation(From, To, Duration)
            {
                EasingFunction = EasingFunction
            };
        }

        public override object GetCurrentValue(object defaultOriginValue, object defaultDestinationValue, AnimationClock animationClock)
        {
            var progress = animationClock.CurrentProgress ?? 0.0;
            if (EasingFunction is not null)
            {
                progress = EasingFunction.Ease(progress);
            }

            return new CornerRadius(
                Lerp(From.TopLeft, To.TopLeft, progress),
                Lerp(From.TopRight, To.TopRight, progress),
                Lerp(From.BottomRight, To.BottomRight, progress),
                Lerp(From.BottomLeft, To.BottomLeft, progress));
        }

        private static double Lerp(double a, double b, double t)
        {
            return a + (b - a) * t;
        }
    }
}
