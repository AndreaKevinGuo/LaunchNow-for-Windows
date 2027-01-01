using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace LaunchNow.Helpers;

/// <summary>
/// GPU-accelerated Windows Composition animations (60/120/144Hz DWM compositor thread)
/// with Reduce-Motion accessibility respect and guaranteed-once batch completion.
/// </summary>
public static class CompositionAnimator
{
    private static readonly HashSet<CompositionScopedBatch> ActiveBatches = [];
    private static readonly ConditionalWeakTable<Compositor, Dictionary<(int W, int H, int R), CompositionSurfaceBrush>> RoundedMaskCaches = [];
    private static readonly UISettings UiSettings = new();

    public static bool ReduceMotion => !UiSettings.AnimationsEnabled;

    public static void EnableTranslation(UIElement element)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
    }

    public static void SetCenterPoint(FrameworkElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        float w = (float)element.ActualWidth;
        float h = (float)element.ActualHeight;
        if (w > 0 && h > 0)
        {
            visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);
        }
    }

    private static void FinishBatchSafely(
        CompositionScopedBatch batch,
        int expectedDurationMs,
        Action? onCompleted)
    {
        if (onCompleted is null)
        {
            batch.End();
            batch.Dispose();
            return;
        }

        int fired = 0;
        DispatcherTimer? safetyTimer = null;

        void InvokeOnce()
        {
            if (Interlocked.Exchange(ref fired, 1) != 0) return;
            safetyTimer?.Stop();
            ActiveBatches.Remove(batch);
            try { batch.Dispose(); } catch { }
            onCompleted();
        }

        ActiveBatches.Add(batch);
        // Always subscribe Completed BEFORE batch.End()
        batch.Completed += (_, _) => InvokeOnce();
        batch.End();

        // Safety net ensures state flags (e.g., _isAnimatingTransition / overlay Visibility)
        // can never hang even if DWM drops a batch notification during display/focus changes.
        safetyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(expectedDurationMs + 140) };
        safetyTimer.Tick += (_, _) => InvokeOnce();
        safetyTimer.Start();
    }

    /// <summary>
    /// Pre-positions RootHost at the exact show-animation starting pose BEFORE the window becomes
    /// visible, eliminating the 1-frame full-opacity flash/snap-back stutter on open.
    /// </summary>
    public static void PrepareWindowShowStart(FrameworkElement root, bool isFullscreen)
    {
        EnableTranslation(root);
        var visual = ElementCompositionPreview.GetElementVisual(root);
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Scale");
        visual.StopAnimation("Translation");

        SetCenterPoint(root);

        if (ReduceMotion)
        {
            visual.Opacity = 0f;
            visual.Scale = Vector3.One;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            return;
        }

        float startScale = isFullscreen ? 1.07f : 0.95f;
        visual.Opacity = 0f;
        visual.Scale = new Vector3(startScale, startScale, 1f);
        visual.Properties.InsertVector3("Translation", isFullscreen ? Vector3.Zero : new Vector3(0f, 12f, 0f));
    }

    public static void AnimateWindowShow(
        FrameworkElement root,
        bool isFullscreen,
        Action? onCompleted = null,
        bool fromCurrentPose = false)
    {
        EnableTranslation(root);
        var visual = ElementCompositionPreview.GetElementVisual(root);
        var compositor = visual.Compositor;

        SetCenterPoint(root);

        // Smooth deceleration curve (macOS Launchpad style)
        var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));
        var opacityEase = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1.0f), new Vector2(0.30f, 1.0f));
        int durationMs = ReduceMotion ? 10 : (isFullscreen ? 235 : 215);
        int opacityMs = ReduceMotion ? 10 : (isFullscreen ? 160 : 145);
        var duration = TimeSpan.FromMilliseconds(durationMs);

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        if (!fromCurrentPose) opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(1f, 1f, opacityEase);
        opacityAnim.Duration = TimeSpan.FromMilliseconds(opacityMs);

        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        if (!fromCurrentPose)
        {
            float startScale = isFullscreen ? 1.07f : 0.95f;
            scaleAnim.InsertKeyFrame(0f, new Vector3(startScale, startScale, 1f));
        }
        scaleAnim.InsertKeyFrame(1f, Vector3.One, easeOut);
        scaleAnim.Duration = duration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Scale", scaleAnim);

        if (!isFullscreen)
        {
            var transAnim = compositor.CreateVector3KeyFrameAnimation();
            if (!fromCurrentPose) transAnim.InsertKeyFrame(0f, new Vector3(0f, 12f, 0f));
            transAnim.InsertKeyFrame(1f, Vector3.Zero, easeOut);
            transAnim.Duration = duration;
            visual.StartAnimation("Translation", transAnim);
        }
        else if (!fromCurrentPose)
        {
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
        }

        FinishBatchSafely(batch, durationMs, onCompleted);
    }

    public static void AnimateWindowHide(FrameworkElement root, bool isFullscreen, Action onCompleted)
    {
        EnableTranslation(root);
        var visual = ElementCompositionPreview.GetElementVisual(root);
        var compositor = visual.Compositor;

        SetCenterPoint(root);

        var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.32f, 0.0f), new Vector2(0.67f, 0.0f));
        int durationMs = ReduceMotion ? 10 : (isFullscreen ? 165 : 150);
        var duration = TimeSpan.FromMilliseconds(durationMs);

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(1f, 0f, easeOut);
        opacityAnim.Duration = duration;

        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        float endScale = isFullscreen ? 1.05f : 0.96f;
        scaleAnim.InsertKeyFrame(1f, new Vector3(endScale, endScale, 1f), easeOut);
        scaleAnim.Duration = duration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Scale", scaleAnim);

        if (!isFullscreen)
        {
            var transAnim = compositor.CreateVector3KeyFrameAnimation();
            transAnim.InsertKeyFrame(1f, new Vector3(0f, 8f, 0f), easeOut);
            transAnim.Duration = duration;
            visual.StartAnimation("Translation", transAnim);
        }

        FinishBatchSafely(batch, durationMs, onCompleted);
    }

    public static void ResetVisualImmediate(FrameworkElement element)
    {
        EnableTranslation(element);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Scale");
        visual.StopAnimation("Translation");
        visual.Opacity = 1f;
        visual.Scale = Vector3.One;
        visual.Properties.InsertVector3("Translation", Vector3.Zero);
    }

    public static void AnimateSpringScale(FrameworkElement element, float targetScale, float dampingRatio = 0.78f, int periodMs = 44)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        SetCenterPoint(element);

        if (ReduceMotion)
        {
            visual.StopAnimation("Scale");
            visual.Scale = new Vector3(targetScale, targetScale, 1f);
            return;
        }

        var spring = compositor.CreateSpringVector3Animation();
        spring.FinalValue = new Vector3(targetScale, targetScale, 1f);
        spring.DampingRatio = dampingRatio;
        spring.Period = TimeSpan.FromMilliseconds(periodMs);

        visual.StartAnimation("Scale", spring);
    }

    /// <summary>
    /// Smoothly glides a floating drag preview from its release position directly into its landed slot
    /// (or shrinks & fades cleanly into a folder center), matching macOS LaunchNow v2.0.0.
    /// </summary>
    public static void AnimateDragPreviewLanding(
        FrameworkElement preview,
        float deltaX,
        float deltaY,
        bool fadeIntoFolder,
        Action onCompleted)
    {
        EnableTranslation(preview);
        SetCenterPoint(preview);
        var visual = ElementCompositionPreview.GetElementVisual(preview);
        var compositor = visual.Compositor;

        int durationMs = ReduceMotion ? 12 : (fadeIntoFolder ? 200 : 225);
        var duration = TimeSpan.FromMilliseconds(durationMs);
        var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.18f, 1.0f), new Vector2(0.32f, 1.0f));

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        var transAnim = compositor.CreateVector3KeyFrameAnimation();
        transAnim.InsertKeyFrame(0f, Vector3.Zero);
        transAnim.InsertKeyFrame(1f, new Vector3(deltaX, deltaY, 0f), easeOut);
        transAnim.Duration = duration;
        visual.StartAnimation("Translation", transAnim);

        float endScale = fadeIntoFolder ? 0.45f : 1.0f;
        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(1f, new Vector3(endScale, endScale, 1f), easeOut);
        scaleAnim.Duration = duration;
        visual.StartAnimation("Scale", scaleAnim);

        if (fadeIntoFolder)
        {
            var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
            opacityAnim.InsertKeyFrame(1f, 0f, easeOut);
            opacityAnim.Duration = duration;
            visual.StartAnimation("Opacity", opacityAnim);
        }

        FinishBatchSafely(batch, durationMs, onCompleted);
    }

    /// <summary>
    /// Live handle to an active GPU spring-hover progress ring so cancelling immediately stops
    /// the compositor animation, hides the visual, clears shapes, and disposes resources.
    /// </summary>
    public sealed class SpringHoverRingHandle : IDisposable
    {
        private readonly FrameworkElement _host;
        private readonly ShapeVisual _visual;
        private readonly CompositionRoundedRectangleGeometry _progressGeom;
        private bool _disposed;

        internal SpringHoverRingHandle(
            FrameworkElement host,
            ShapeVisual visual,
            CompositionRoundedRectangleGeometry progressGeom)
        {
            _host = host;
            _visual = visual;
            _progressGeom = progressGeom;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _progressGeom.StopAnimation("TrimEnd");
                _progressGeom.TrimEnd = 0f;
                _visual.IsVisible = false;
                _visual.Opacity = 0f;
                _visual.Shapes.Clear();
                ElementCompositionPreview.SetElementChildVisual(_host, null);
                _host.Visibility = Visibility.Collapsed;
                _progressGeom.Dispose();
                _visual.Dispose();
            }
            catch { }
        }
    }

    /// <summary>
    /// Starts a refined, 100% GPU-composited neutral frosted squircle progress ring (TrimEnd 0 -> 1)
    /// during the 2-second spring-loaded folder countdown. Returns a disposable handle for guaranteed
    /// immediate termination the instant the cursor leaves the tile!
    /// </summary>
    public static SpringHoverRingHandle? StartSpringHoverRing(
        FrameworkElement ringHost,
        float size,
        float cornerRadius,
        double durationSeconds,
        bool isDark)
    {
        if (size <= 4) return null;
        ringHost.Visibility = Visibility.Visible;
        var compositor = ElementCompositionPreview.GetElementVisual(ringHost).Compositor;

        const float stroke = 2.4f;
        float inset = stroke * 0.5f + 0.6f;
        var geomSize = new Vector2(size - inset * 2f, size - inset * 2f);
        var geomOffset = new Vector2(inset, inset);
        var cr = new Vector2(Math.Max(2f, cornerRadius - inset * 0.5f), Math.Max(2f, cornerRadius - inset * 0.5f));

        // Subtle complete rounded-rectangle track ring (matches macOS LaunchNow v2.0.0 SpringHoverRingView)
        var trackGeom = compositor.CreateRoundedRectangleGeometry();
        trackGeom.Size = geomSize;
        trackGeom.Offset = geomOffset;
        trackGeom.CornerRadius = cr;
        var trackShape = compositor.CreateSpriteShape(trackGeom);
        trackShape.StrokeBrush = compositor.CreateColorBrush(
            isDark ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(42, 15, 20, 28));
        trackShape.StrokeThickness = stroke;

        // Complete rounded-rectangle foreground progress ring (TrimEnd 0 -> 1 on GPU compositor thread)
        var progressGeom = compositor.CreateRoundedRectangleGeometry();
        progressGeom.Size = geomSize;
        progressGeom.Offset = geomOffset;
        progressGeom.CornerRadius = cr;
        progressGeom.TrimStart = 0f;
        progressGeom.TrimEnd = 0f;

        Color ringColor;
        try
        {
            ringColor = UiSettings.GetColorValue(isDark ? UIColorType.AccentLight2 : UIColorType.Accent);
            ringColor.A = 232;
        }
        catch
        {
            ringColor = isDark ? Color.FromArgb(232, 96, 205, 255) : Color.FromArgb(232, 0, 120, 212);
        }

        var progressShape = compositor.CreateSpriteShape(progressGeom);
        progressShape.StrokeBrush = compositor.CreateColorBrush(ringColor);
        progressShape.StrokeThickness = stroke;
        progressShape.StrokeStartCap = CompositionStrokeCap.Round;
        progressShape.StrokeEndCap = CompositionStrokeCap.Round;

        var shapeVisual = compositor.CreateShapeVisual();
        shapeVisual.Size = new Vector2(size, size);
        shapeVisual.Shapes.Add(trackShape);
        shapeVisual.Shapes.Add(progressShape);

        var linear = compositor.CreateLinearEasingFunction();
        var trimAnim = compositor.CreateScalarKeyFrameAnimation();
        trimAnim.InsertKeyFrame(0f, 0f);
        trimAnim.InsertKeyFrame(1f, 1f, linear);
        trimAnim.Duration = TimeSpan.FromSeconds(Math.Max(0.1, durationSeconds));
        progressGeom.StartAnimation("TrimEnd", trimAnim);

        ElementCompositionPreview.SetElementChildVisual(ringHost, shapeVisual);
        return new SpringHoverRingHandle(ringHost, shapeVisual, progressGeom);
    }

    public static void StopSpringHoverRing(FrameworkElement ringHost)
    {
        ElementCompositionPreview.SetElementChildVisual(ringHost, null);
        ringHost.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Attaches a layered, macOS-grade dual DropShadow (ambient elevation + crisp contact rim shadow)
    /// around the floating Windowed Mode glass card so it stands out cleanly from background windows.
    /// </summary>
    public static (DropShadow Ambient, DropShadow Contact) AttachWindowElevationShadow(
        FrameworkElement shadowHost,
        float cornerRadius,
        bool isDark)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(shadowHost).Compositor;

        var geom = compositor.CreateRoundedRectangleGeometry();
        geom.CornerRadius = new Vector2(cornerRadius, cornerRadius);
        var spriteShape = compositor.CreateSpriteShape(geom);
        spriteShape.FillBrush = compositor.CreateColorBrush(Microsoft.UI.Colors.White);

        var shapeVisual = compositor.CreateShapeVisual();
        shapeVisual.Shapes.Add(spriteShape);

        var visualSurface = compositor.CreateVisualSurface();
        visualSurface.SourceVisual = shapeVisual;
        var maskBrush = compositor.CreateSurfaceBrush(visualSurface);

        // Layer 1: Wide soft ambient elevation shadow
        var ambientShadow = compositor.CreateDropShadow();
        ambientShadow.Color = Microsoft.UI.Colors.Black;
        ambientShadow.BlurRadius = 34f;
        ambientShadow.Offset = new Vector3(0f, 8f, 0f);
        ambientShadow.Opacity = isDark ? 0.56f : 0.28f;
        ambientShadow.Mask = maskBrush;

        var ambientSprite = compositor.CreateSpriteVisual();
        ambientSprite.Shadow = ambientShadow;

        // Layer 2: Tighter grounding contact shadow for clear edge separation on all 4 sides
        var contactShadow = compositor.CreateDropShadow();
        contactShadow.Color = Microsoft.UI.Colors.Black;
        contactShadow.BlurRadius = 12f;
        contactShadow.Offset = new Vector3(0f, 2f, 0f);
        contactShadow.Opacity = isDark ? 0.34f : 0.16f;
        contactShadow.Mask = maskBrush;

        var contactSprite = compositor.CreateSpriteVisual();
        contactSprite.Shadow = contactShadow;

        var container = compositor.CreateContainerVisual();
        container.Children.InsertAtBottom(ambientSprite);
        container.Children.InsertAtTop(contactSprite);

        void SyncSize()
        {
            float w = (float)shadowHost.ActualWidth;
            float h = (float)shadowHost.ActualHeight;
            if (w > 0 && h > 0)
            {
                var sz = new Vector2(w, h);
                geom.Size = sz;
                shapeVisual.Size = sz;
                visualSurface.SourceSize = sz;
                ambientSprite.Size = sz;
                contactSprite.Size = sz;
                container.Size = sz;
            }
        }

        SyncSize();
        shadowHost.SizeChanged += (_, _) => SyncSize();
        ElementCompositionPreview.SetElementChildVisual(shadowHost, container);
        return (ambientShadow, contactShadow);
    }

    public static void SetTranslationXImmediate(UIElement element, float x)
    {
        EnableTranslation(element);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Translation");
        visual.Properties.InsertVector3("Translation", new Vector3(x, 0f, 0f));
    }

    public static void AnimateTranslationX(UIElement element, float targetX, bool useSpring = true, int durationMs = 280, Action? onCompleted = null)
    {
        EnableTranslation(element);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        if (useSpring)
        {
            var spring = compositor.CreateSpringVector3Animation();
            spring.FinalValue = new Vector3(targetX, 0f, 0f);
            spring.DampingRatio = 0.84f;
            spring.Period = TimeSpan.FromMilliseconds(52);
            visual.StartAnimation("Translation", spring);
        }
        else
        {
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1.0f), new Vector2(0.30f, 1.0f));
            var anim = compositor.CreateVector3KeyFrameAnimation();
            anim.InsertKeyFrame(1f, new Vector3(targetX, 0f, 0f), ease);
            anim.Duration = TimeSpan.FromMilliseconds(durationMs);
            visual.StartAnimation("Translation", anim);
        }

        FinishBatchSafely(batch, durationMs, onCompleted);
    }

    public static void AnimateOverlayEnter(FrameworkElement scrim, FrameworkElement card, float startScale = 0.90f, int durationMs = 230)
    {
        var scrimVisual = ElementCompositionPreview.GetElementVisual(scrim);
        var cardVisual = ElementCompositionPreview.GetElementVisual(card);
        var compositor = cardVisual.Compositor;

        scrimVisual.StopAnimation("Opacity");
        cardVisual.StopAnimation("Opacity");
        cardVisual.StopAnimation("Scale");

        SetCenterPoint(card);
        var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1.0f), new Vector2(0.30f, 1.0f));
        var duration = TimeSpan.FromMilliseconds(durationMs);

        var scrimAnim = compositor.CreateScalarKeyFrameAnimation();
        scrimAnim.InsertKeyFrame(0f, 0f);
        scrimAnim.InsertKeyFrame(1f, 1f, easeOut);
        scrimAnim.Duration = duration;
        scrimVisual.StartAnimation("Opacity", scrimAnim);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(1f, 1f, easeOut);
        opacityAnim.Duration = TimeSpan.FromMilliseconds(Math.Max(140, durationMs - 40));

        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(0f, new Vector3(startScale, startScale, 1f));
        scaleAnim.InsertKeyFrame(1f, Vector3.One, easeOut);
        scaleAnim.Duration = duration;

        cardVisual.StartAnimation("Opacity", opacityAnim);
        cardVisual.StartAnimation("Scale", scaleAnim);
    }

    public static void AnimateOverlayExit(FrameworkElement scrim, FrameworkElement card, Action onCompleted, float endScale = 0.92f, int durationMs = 170)
    {
        var scrimVisual = ElementCompositionPreview.GetElementVisual(scrim);
        var cardVisual = ElementCompositionPreview.GetElementVisual(card);
        var compositor = cardVisual.Compositor;

        SetCenterPoint(card);
        var easeIn = compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0.0f), new Vector2(1.0f, 1.0f));
        var duration = TimeSpan.FromMilliseconds(durationMs);

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        var scrimAnim = compositor.CreateScalarKeyFrameAnimation();
        scrimAnim.InsertKeyFrame(1f, 0f, easeIn);
        scrimAnim.Duration = duration;
        scrimVisual.StartAnimation("Opacity", scrimAnim);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(1f, 0f, easeIn);
        opacityAnim.Duration = duration;

        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(1f, new Vector3(endScale, endScale, 1f), easeIn);
        scaleAnim.Duration = duration;

        cardVisual.StartAnimation("Opacity", opacityAnim);
        cardVisual.StartAnimation("Scale", scaleAnim);

        FinishBatchSafely(batch, durationMs, onCompleted);
    }

    public static void AnimateBackgroundDimForFolder(FrameworkElement gridRoot, bool dimmed)
    {
        var visual = ElementCompositionPreview.GetElementVisual(gridRoot);
        var compositor = visual.Compositor;
        SetCenterPoint(gridRoot);

        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0.2f, 1f));
        var duration = TimeSpan.FromMilliseconds(220);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(1f, dimmed ? 0.0f : 1.0f, ease);
        opacityAnim.Duration = duration;

        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        float s = dimmed ? 0.955f : 1.0f;
        scaleAnim.InsertKeyFrame(1f, new Vector3(s, s, 1f), ease);
        scaleAnim.Duration = duration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Scale", scaleAnim);
    }

    /// <summary>
    /// Attaches a subtle GPU-accelerated DropShadow onto shadowHost using an Image's exact alpha silhouette.
    /// </summary>
    public static DropShadow AttachImageAlphaShadow(
        FrameworkElement shadowHost,
        Microsoft.UI.Xaml.Controls.Image imageSource,
        float blurRadius,
        float offsetY,
        float opacity)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(shadowHost).Compositor;
        var shadow = compositor.CreateDropShadow();
        shadow.Color = Microsoft.UI.Colors.Black;
        shadow.BlurRadius = blurRadius;
        shadow.Offset = new Vector3(0f, offsetY, 0f);
        shadow.Opacity = opacity;
        shadow.Mask = imageSource.GetAlphaMask();

        var sprite = compositor.CreateSpriteVisual();
        sprite.Shadow = shadow;

        void SyncSize()
        {
            float w = (float)shadowHost.ActualWidth;
            float h = (float)shadowHost.ActualHeight;
            if (w > 0 && h > 0) sprite.Size = new Vector2(w, h);
        }

        SyncSize();
        shadowHost.SizeChanged += (_, _) => SyncSize();
        ElementCompositionPreview.SetElementChildVisual(shadowHost, sprite);
        return shadow;
    }

    /// <summary>
    /// Attaches a subtle GPU-accelerated rounded-rectangle DropShadow onto shadowHost (for Folder tiles & Search pill).
    /// Shares cached VisualSurface masks across identically sized tiles to avoid redundant offscreen GPU textures.
    /// </summary>
    public static DropShadow AttachRoundedRectShadow(
        FrameworkElement shadowHost,
        float cornerRadius,
        float blurRadius,
        float offsetY,
        float opacity)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(shadowHost).Compositor;
        var maskCache = RoundedMaskCaches.GetOrCreateValue(compositor);

        var shadow = compositor.CreateDropShadow();
        shadow.Color = Microsoft.UI.Colors.Black;
        shadow.BlurRadius = blurRadius;
        shadow.Offset = new Vector3(0f, offsetY, 0f);
        shadow.Opacity = opacity;

        var sprite = compositor.CreateSpriteVisual();
        sprite.Shadow = shadow;

        CompositionRoundedRectangleGeometry? localGeom = null;
        ShapeVisual? localShapeVisual = null;
        CompositionVisualSurface? localVisualSurface = null;
        CompositionSurfaceBrush? localMaskBrush = null;

        void SyncSize()
        {
            float w = (float)shadowHost.ActualWidth;
            float h = (float)shadowHost.ActualHeight;
            if (w <= 0 || h <= 0) return;

            var sz = new Vector2(w, h);
            sprite.Size = sz;

            var key = ((int)Math.Round(w * 2f), (int)Math.Round(h * 2f), (int)Math.Round(cornerRadius * 2f));
            if (maskCache.TryGetValue(key, out var cachedMask))
            {
                shadow.Mask = cachedMask;
                return;
            }

            if (maskCache.Count < 32)
            {
                var geom = compositor.CreateRoundedRectangleGeometry();
                geom.Size = sz;
                geom.CornerRadius = new Vector2(cornerRadius, cornerRadius);
                var spriteShape = compositor.CreateSpriteShape(geom);
                spriteShape.FillBrush = compositor.CreateColorBrush(Microsoft.UI.Colors.White);

                var shapeVisual = compositor.CreateShapeVisual();
                shapeVisual.Size = sz;
                shapeVisual.Shapes.Add(spriteShape);

                var visualSurface = compositor.CreateVisualSurface();
                visualSurface.SourceVisual = shapeVisual;
                visualSurface.SourceSize = sz;

                var maskBrush = compositor.CreateSurfaceBrush(visualSurface);
                maskCache[key] = maskBrush;
                shadow.Mask = maskBrush;
                return;
            }

            if (localMaskBrush is null)
            {
                localGeom = compositor.CreateRoundedRectangleGeometry();
                localGeom.CornerRadius = new Vector2(cornerRadius, cornerRadius);
                var spriteShape = compositor.CreateSpriteShape(localGeom);
                spriteShape.FillBrush = compositor.CreateColorBrush(Microsoft.UI.Colors.White);

                localShapeVisual = compositor.CreateShapeVisual();
                localShapeVisual.Shapes.Add(spriteShape);

                localVisualSurface = compositor.CreateVisualSurface();
                localVisualSurface.SourceVisual = localShapeVisual;

                localMaskBrush = compositor.CreateSurfaceBrush(localVisualSurface);
            }

            localGeom!.Size = sz;
            localShapeVisual!.Size = sz;
            localVisualSurface!.SourceSize = sz;
            shadow.Mask = localMaskBrush;
        }

        SyncSize();
        shadowHost.SizeChanged += (_, _) => SyncSize();
        ElementCompositionPreview.SetElementChildVisual(shadowHost, sprite);
        return shadow;
    }
}
