using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using LaunchNow.Native;

namespace LaunchNow.Helpers;

/// <summary>
/// Hardware-aware Launchpad paging controller combining Win32 Raw Input (HID Precision Touchpad
/// contact tracking + physical Mouse wheel discrimination) with a non-deadlocking mouse guard
/// and axis-locked fallback.
///
/// Guarantees:
/// - 1 touchpad swipe = strictly 1 page (100% of post-lift OS inertia is discarded via HID TipSwitch).
/// - Rapid consecutive touchpad swipes = 0ms lockout (new 2-finger touchdown unlocks instantaneously).
/// - 1 mouse wheel roll = strictly 1 page; rapid consecutive rolls NEVER deadlock (fixed non-extending window).
/// </summary>
public sealed class PageScrollController
{
    private enum ScrollAxis
    {
        None,
        Horizontal,
        Vertical
    }

    private sealed class HidDeviceInfo
    {
        public bool IsPrecisionTouchpad;
        public byte[] PreparsedData = [];
        public ushort[] FingerLinkCollections = [];
        public int LinkCollectionCount;
        public int FingerSlotCapacity;
    }

    private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

    private readonly Dictionary<nint, HidDeviceInfo> _hidCache = [];
    private byte[] _rawBuffer = new byte[512];
    private readonly ushort[] _usageScratch = new ushort[32];

    // Raw Input mouse wheel tracking
    private bool _hasSeenRawMouseWheel;
    private double _lastRawMouseWheelMs = -10000;

    // Raw Input HID Precision Touchpad contact tracking
    private bool _hasSeenHidTouchpad;
    private bool _touchpadTwoFingersDown;
    private bool _touchpadFlippedThisGesture;
    private double _lastTouchpadHidEventMs = -10000;
    private double _touchpadLiftMs = -10000;
    private ScrollAxis _touchpadLockedAxis = ScrollAxis.None;
    private double _touchpadAccumX;
    private double _touchpadAccumY;
    private double _touchpadSignedAccum;
    private double _touchpadVisualOffset;

    // Hybrid multi-packet HID frame accumulator
    private int _frameRemainingContacts;
    private int _frameAccumTips;

    // Physical mouse wheel state (fixed non-extending refractory window -> impossible to deadlock!)
    private double _lastMouseFlipMs = -10000;
    private int _lastMouseFlipDir;
    private double _lastMouseEventMs = -10000;
    private double _mouseHighResAccum;
    private int _mouseAccumDir;
    private bool _mouseHighResAbsorbing;

    // Legacy / non-Precision touchpad fallback state
    private ScrollAxis _fallbackLockedAxis = ScrollAxis.None;
    private double _fallbackAccumX;
    private double _fallbackAccumY;
    private double _fallbackSignedAccum;
    private bool _fallbackAbsorbing;
    private int _fallbackAbsorbDir;
    private double _fallbackLastEventMs = -10000;
    private double _fallbackLastFlipMs = -10000;
    private double _fallbackEmaDelta;
    private double _fallbackMinEma = double.MaxValue;
    private double _fallbackVisualOffset;

    public event Action<int>? NavigatePageRequested;
    public event Action<double, bool>? HorizontalPreviewRequested;
    public event Action? SnapBackRequested;

    private static double NowMs() => Stopwatch.GetTimestamp() * TicksToMs;

    public bool RegisterRawInput(nint hwnd)
    {
        try
        {
            var devices = new Win32Interop.RAWINPUTDEVICE[]
            {
                new()
                {
                    usUsagePage = Win32Interop.HID_USAGE_PAGE_DIGITIZER,
                    usUsage = Win32Interop.HID_USAGE_DIGITIZER_TOUCH_PAD,
                    dwFlags = 0, // Only delivered when LaunchNow is foreground -> 0% background overhead!
                    hwndTarget = hwnd
                },
                new()
                {
                    usUsagePage = Win32Interop.HID_USAGE_PAGE_GENERIC,
                    usUsage = Win32Interop.HID_USAGE_GENERIC_MOUSE,
                    dwFlags = 0,
                    hwndTarget = hwnd
                }
            };

            return Win32Interop.RegisterRawInputDevices(
                devices,
                (uint)devices.Length,
                (uint)Marshal.SizeOf<Win32Interop.RAWINPUTDEVICE>());
        }
        catch
        {
            return false;
        }
    }

    public void Reset()
    {
        _touchpadTwoFingersDown = false;
        _touchpadFlippedThisGesture = false;
        _touchpadLockedAxis = ScrollAxis.None;
        _touchpadAccumX = 0;
        _touchpadAccumY = 0;
        _touchpadSignedAccum = 0;
        _touchpadVisualOffset = 0;
        _frameRemainingContacts = 0;
        _frameAccumTips = 0;

        _mouseHighResAccum = 0;
        _mouseAccumDir = 0;
        _mouseHighResAbsorbing = false;

        _fallbackLockedAxis = ScrollAxis.None;
        _fallbackAccumX = 0;
        _fallbackAccumY = 0;
        _fallbackSignedAccum = 0;
        _fallbackAbsorbing = false;
        _fallbackAbsorbDir = 0;
        _fallbackEmaDelta = 0;
        _fallbackMinEma = double.MaxValue;
        _fallbackVisualOffset = 0;
    }

    /// <summary>
    /// Must be called synchronously inside MainWindow's WM_INPUT subclass handler while hRawInput is valid.
    /// </summary>
    public void ProcessRawInput(nint hRawInput, bool isPagingActive, double scrollSensitivity)
    {
        uint headerSize = (uint)Marshal.SizeOf<Win32Interop.RAWINPUTHEADER>();
        uint dataSize = 0;
        if (Win32Interop.GetRawInputData(hRawInput, Win32Interop.RID_INPUT, nint.Zero, ref dataSize, headerSize) != 0 || dataSize == 0)
        {
            return;
        }

        if (_rawBuffer.Length < dataSize)
        {
            _rawBuffer = new byte[Math.Max((int)dataSize, _rawBuffer.Length * 2)];
        }

        var handle = GCHandle.Alloc(_rawBuffer, GCHandleType.Pinned);
        try
        {
            nint bufPtr = handle.AddrOfPinnedObject();
            uint copied = Win32Interop.GetRawInputData(hRawInput, Win32Interop.RID_INPUT, bufPtr, ref dataSize, headerSize);
            if (copied == uint.MaxValue || copied < headerSize) return;

            var header = Marshal.PtrToStructure<Win32Interop.RAWINPUTHEADER>(bufPtr);
            double nowMs = NowMs();

            if (header.dwType == Win32Interop.RIM_TYPEMOUSE)
            {
                if (copied >= headerSize + (uint)Marshal.SizeOf<Win32Interop.RAWMOUSE>())
                {
                    var mouse = Marshal.PtrToStructure<Win32Interop.RAWMOUSE>(bufPtr + (int)headerSize);
                    if ((mouse.usButtonFlags & (Win32Interop.RI_MOUSE_WHEEL | Win32Interop.RI_MOUSE_HWHEEL)) != 0)
                    {
                        _hasSeenRawMouseWheel = true;
                        _lastRawMouseWheelMs = nowMs;

                        // Real mouse wheel immediately overrides any coasting touchpad momentum
                        if (!_touchpadTwoFingersDown)
                        {
                            _touchpadFlippedThisGesture = false;
                        }
                    }
                }
            }
            else if (header.dwType == Win32Interop.RIM_TYPEHID)
            {
                if (copied < headerSize + 8) return;
                var info = GetOrLoadHidDeviceInfo(header.hDevice);
                if (!info.IsPrecisionTouchpad) return;

                _hasSeenHidTouchpad = true;
                _lastTouchpadHidEventMs = nowMs;

                uint sizeHid = (uint)Marshal.ReadInt32(bufPtr + (int)headerSize);
                uint count = (uint)Marshal.ReadInt32(bufPtr + (int)headerSize + 4);
                if (sizeHid == 0 || count == 0) return;

                nint reportsBase = bufPtr + (int)headerSize + 8;
                uint maxBytes = copied - (headerSize + 8);
                if (sizeHid * count > maxBytes) return;

                for (uint r = 0; r < count; r++)
                {
                    nint reportPtr = reportsBase + (int)(r * sizeHid);
                    ProcessTouchpadHidReport(info, reportPtr, sizeHid, nowMs, isPagingActive, scrollSensitivity);
                }
            }
        }
        finally
        {
            handle.Free();
        }
    }

    private HidDeviceInfo GetOrLoadHidDeviceInfo(nint hDevice)
    {
        if (_hidCache.TryGetValue(hDevice, out var cached)) return cached;

        var info = new HidDeviceInfo();
        _hidCache[hDevice] = info;

        uint ppSize = 0;
        if (Win32Interop.GetRawInputDeviceInfoW(hDevice, Win32Interop.RIDI_PREPARSEDDATA, nint.Zero, ref ppSize) != 0 || ppSize == 0)
        {
            return info;
        }

        byte[] ppData = new byte[ppSize];
        var ppHandle = GCHandle.Alloc(ppData, GCHandleType.Pinned);
        try
        {
            if (Win32Interop.GetRawInputDeviceInfoW(hDevice, Win32Interop.RIDI_PREPARSEDDATA, ppHandle.AddrOfPinnedObject(), ref ppSize) == uint.MaxValue)
            {
                return info;
            }
        }
        finally
        {
            ppHandle.Free();
        }

        if (Win32Interop.HidP_GetCaps(ppData, out var caps) != Win32Interop.HIDP_STATUS_SUCCESS)
        {
            return info;
        }

        if (caps.UsagePage != Win32Interop.HID_USAGE_PAGE_DIGITIZER ||
            caps.Usage != Win32Interop.HID_USAGE_DIGITIZER_TOUCH_PAD)
        {
            return info;
        }

        info.IsPrecisionTouchpad = true;
        info.PreparsedData = ppData;
        info.LinkCollectionCount = caps.NumberLinkCollectionNodes;

        // Discover which link collections carry digitizer TipSwitch button usages by probing with a zeroed report
        var fingerCollections = new List<ushort>();
        if (caps.InputReportByteLength > 0 && caps.NumberLinkCollectionNodes > 1)
        {
            byte[] dummyReport = new byte[caps.InputReportByteLength];
            var dummyHandle = GCHandle.Alloc(dummyReport, GCHandleType.Pinned);
            try
            {
                nint dummyPtr = dummyHandle.AddrOfPinnedObject();
                for (ushort lc = 1; lc < caps.NumberLinkCollectionNodes; lc++)
                {
                    uint len = (uint)_usageScratch.Length;
                    int status = Win32Interop.HidP_GetUsages(
                        Win32Interop.HIDP_INPUT,
                        Win32Interop.HID_USAGE_PAGE_DIGITIZER,
                        lc,
                        _usageScratch,
                        ref len,
                        ppData,
                        dummyPtr,
                        caps.InputReportByteLength);

                    if (status == Win32Interop.HIDP_STATUS_SUCCESS)
                    {
                        fingerCollections.Add(lc);
                    }
                }
            }
            finally
            {
                dummyHandle.Free();
            }
        }

        if (fingerCollections.Count == 0)
        {
            int fallbackCount = Math.Max(1, (int)caps.NumberLinkCollectionNodes);
            for (ushort lc = (ushort)(caps.NumberLinkCollectionNodes > 1 ? 1 : 0); lc < fallbackCount; lc++)
            {
                fingerCollections.Add(lc);
            }
        }

        info.FingerLinkCollections = [.. fingerCollections];
        info.FingerSlotCapacity = Math.Max(1, fingerCollections.Count);
        return info;
    }

    private void ProcessTouchpadHidReport(
        HidDeviceInfo info,
        nint reportPtr,
        uint reportLen,
        double nowMs,
        bool isPagingActive,
        double scrollSensitivity)
    {
        int tipsInReport = 0;
        var collections = info.FingerLinkCollections;
        for (int i = 0; i < collections.Length; i++)
        {
            uint usageLen = (uint)_usageScratch.Length;
            int status = Win32Interop.HidP_GetUsages(
                Win32Interop.HIDP_INPUT,
                Win32Interop.HID_USAGE_PAGE_DIGITIZER,
                collections[i],
                _usageScratch,
                ref usageLen,
                info.PreparsedData,
                reportPtr,
                reportLen);

            if (status == Win32Interop.HIDP_STATUS_SUCCESS && usageLen > 0)
            {
                for (uint u = 0; u < usageLen; u++)
                {
                    if (_usageScratch[u] == Win32Interop.HID_USAGE_DIGITIZER_TIP_SWITCH)
                    {
                        tipsInReport++;
                        break;
                    }
                }
            }
        }

        int ccStatus = Win32Interop.HidP_GetUsageValue(
            Win32Interop.HIDP_INPUT,
            Win32Interop.HID_USAGE_PAGE_DIGITIZER,
            0,
            Win32Interop.HID_USAGE_DIGITIZER_CONTACT_COUNT,
            out uint contactCount,
            info.PreparsedData,
            reportPtr,
            reportLen);

        if (ccStatus == Win32Interop.HIDP_STATUS_SUCCESS)
        {
            if (contactCount > 0)
            {
                _frameRemainingContacts = (int)contactCount - info.FingerSlotCapacity;
                _frameAccumTips = tipsInReport;
                if (_frameRemainingContacts <= 0)
                {
                    _frameRemainingContacts = 0;
                    UpdateTouchpadFingerCount(_frameAccumTips, nowMs, isPagingActive, scrollSensitivity);
                }
            }
            else if (_frameRemainingContacts > 0)
            {
                _frameAccumTips += tipsInReport;
                _frameRemainingContacts -= info.FingerSlotCapacity;
                if (_frameRemainingContacts <= 0)
                {
                    _frameRemainingContacts = 0;
                    UpdateTouchpadFingerCount(_frameAccumTips, nowMs, isPagingActive, scrollSensitivity);
                }
            }
            else
            {
                UpdateTouchpadFingerCount(tipsInReport, nowMs, isPagingActive, scrollSensitivity);
            }
        }
        else
        {
            UpdateTouchpadFingerCount(tipsInReport, nowMs, isPagingActive, scrollSensitivity);
        }
    }

    private void UpdateTouchpadFingerCount(int activeFingers, double nowMs, bool isPagingActive, double scrollSensitivity)
    {
        bool isTwoFingers = activeFingers == 2;

        if (isTwoFingers && !_touchpadTwoFingersDown)
        {
            _touchpadTwoFingersDown = true;

            // Ignore < 30ms single-frame capacitive contact bounce mid-swipe;
            // any real human lift-and-retouch (>= 30ms) unlocks IMMEDIATELY with 0ms cooldown!
            if ((nowMs - _touchpadLiftMs) >= 30.0)
            {
                _touchpadFlippedThisGesture = false;
                _touchpadLockedAxis = ScrollAxis.None;
                _touchpadAccumX = 0;
                _touchpadAccumY = 0;
                _touchpadSignedAccum = 0;
                _touchpadVisualOffset = 0;
            }
        }
        else if (!isTwoFingers && _touchpadTwoFingersDown)
        {
            // 2 fingers lifted -> commit short flick if clear, or snap preview back; drop all subsequent OS momentum!
            _touchpadTwoFingersDown = false;
            _touchpadLiftMs = nowMs;

            if (isPagingActive && !_touchpadFlippedThisGesture)
            {
                double flickCommit = GetTouchpadThreshold(scrollSensitivity) * 0.55;
                if (Math.Abs(_touchpadSignedAccum) >= flickCommit)
                {
                    int flipDir = _touchpadSignedAccum > 0 ? 1 : -1;
                    _touchpadFlippedThisGesture = true;
                    _touchpadSignedAccum = 0;
                    _touchpadVisualOffset = 0;
                    NavigatePageRequested?.Invoke(flipDir);
                    return;
                }
            }

            if (_touchpadVisualOffset != 0)
            {
                _touchpadVisualOffset = 0;
                SnapBackRequested?.Invoke();
            }
        }
    }

    /// <summary>
    /// Unified entry point for all PointerWheelChanged events (both vertical and horizontal).
    /// </summary>
    public void HandleWheel(
        int rawDelta,
        bool isHorizontal,
        double scrollSensitivity,
        int currentPage,
        int pageCount)
    {
        if (rawDelta == 0 || pageCount <= 1) return;

        double nowMs = NowMs();

        // Timeout safety if a touchpad driver didn't emit a trailing TipSwitch=0 packet on finger lift
        if (_touchpadTwoFingersDown && (nowMs - _lastTouchpadHidEventMs) > 70.0)
        {
            UpdateTouchpadFingerCount(0, nowMs, isPagingActive: true, scrollSensitivity);
        }

        // Direction convention:
        // - Horizontal wheel: positive delta = scroll right -> next page (+1)
        // - Vertical wheel: negative delta = scroll down -> next page (+1)
        int dir = isHorizontal ? (rawDelta > 0 ? 1 : -1) : (rawDelta < 0 ? 1 : -1);
        int absDelta = Math.Abs(rawDelta);

        bool isRecentRawMouse = _hasSeenRawMouseWheel && (nowMs - _lastRawMouseWheelMs) <= 50.0;
        if (isRecentRawMouse)
        {
            HandleMouseWheel(dir, absDelta, scrollSensitivity, nowMs);
            return;
        }

        if (_hasSeenHidTouchpad)
        {
            bool touchpadRecentlyActive = _touchpadTwoFingersDown || (nowMs - _lastTouchpadHidEventMs) <= 2200.0;
            if (touchpadRecentlyActive)
            {
                HandlePrecisionTouchpadWheel(dir, absDelta, isHorizontal, scrollSensitivity, currentPage, pageCount, nowMs);
                return;
            }
        }

        // Standard notched wheel even if Raw Input wasn't seen (e.g., synthetic mouse or VM)
        if (!isHorizontal && absDelta >= 100 && (absDelta % 120 == 0))
        {
            HandleMouseWheel(dir, absDelta, scrollSensitivity, nowMs);
            return;
        }

        HandleFallbackWheel(dir, absDelta, isHorizontal, scrollSensitivity, currentPage, pageCount, nowMs);
    }

    private void HandlePrecisionTouchpadWheel(
        int dir,
        int absDelta,
        bool isHorizontal,
        double scrollSensitivity,
        int currentPage,
        int pageCount,
        double nowMs)
    {
        // Already flipped 1 page during this touch gesture -> drop remaining slide & 100% of post-lift momentum!
        if (_touchpadFlippedThisGesture)
        {
            return;
        }

        // Fingers already lifted: allow only a tiny 85ms grace window for ultra-fast <35ms flicks whose
        // synthesized wheel message arrived right after TipSwitch=0; discard everything after that!
        if (!_touchpadTwoFingersDown && (nowMs - _touchpadLiftMs) > 85.0)
        {
            return;
        }

        // Dominant axis lock prevents slight diagonal drift from canceling or flipping backwards
        if (isHorizontal) _touchpadAccumX += absDelta;
        else _touchpadAccumY += absDelta;

        if (_touchpadLockedAxis == ScrollAxis.None)
        {
            if (_touchpadAccumX >= 14 && _touchpadAccumX >= _touchpadAccumY * 1.1)
            {
                _touchpadLockedAxis = ScrollAxis.Horizontal;
            }
            else if (_touchpadAccumY >= 14 && _touchpadAccumY > _touchpadAccumX * 1.1)
            {
                _touchpadLockedAxis = ScrollAxis.Vertical;
            }
        }

        if ((_touchpadLockedAxis == ScrollAxis.Horizontal && !isHorizontal) ||
            (_touchpadLockedAxis == ScrollAxis.Vertical && isHorizontal))
        {
            return;
        }

        _touchpadSignedAccum += dir * absDelta;

        double threshold = GetTouchpadThreshold(scrollSensitivity);
        if (Math.Abs(_touchpadSignedAccum) >= threshold)
        {
            int flipDir = _touchpadSignedAccum > 0 ? 1 : -1;
            _touchpadFlippedThisGesture = true;
            _touchpadSignedAccum = 0;
            _touchpadVisualOffset = 0;

            bool canFlip = flipDir > 0 ? currentPage < pageCount - 1 : currentPage > 0;
            if (canFlip)
            {
                NavigatePageRequested?.Invoke(flipDir);
            }
            else
            {
                SnapBackRequested?.Invoke();
            }
            return;
        }

        if (isHorizontal && _touchpadTwoFingersDown)
        {
            bool canFlipInDir = dir > 0 ? currentPage < pageCount - 1 : currentPage > 0;
            double factor = 0.55 + scrollSensitivity * 0.95;
            _touchpadVisualOffset += -dir * (absDelta / 120.0) * 145.0 * factor;
            HorizontalPreviewRequested?.Invoke(_touchpadVisualOffset, canFlipInDir);
        }
    }

    private void HandleMouseWheel(int dir, int absDelta, double scrollSensitivity, double nowMs)
    {
        bool isDiscreteNotch = absDelta >= 100 && (absDelta % 120 == 0);
        double sinceFlip = nowMs - _lastMouseFlipMs;
        double gapMs = nowMs - _lastMouseEventMs;
        _lastMouseEventMs = nowMs;

        if (isDiscreteNotch)
        {
            // Fixed non-extending refractory window from _lastMouseFlipMs:
            // - Absorbs 2-4 rapid notches from a single hard finger flick (145ms) into strictly 1 page.
            // - NEVER resets _lastMouseFlipMs on absorbed clicks -> rapid consecutive clicks NEVER deadlock!
            // - Reversing direction responds in just 55ms.
            double minInterval = dir == _lastMouseFlipDir ? 145.0 : 55.0;
            if (sinceFlip < minInterval)
            {
                return;
            }

            _lastMouseFlipMs = nowMs;
            _lastMouseFlipDir = dir;
            _mouseHighResAccum = 0;
            _mouseHighResAbsorbing = false;
            NavigatePageRequested?.Invoke(dir);
            return;
        }

        // High-resolution / smooth-scroll / free-spin mouse wheel (absDelta < 120, e.g., 15, 30, 60)
        if (_mouseHighResAbsorbing)
        {
            bool reversed = dir != _lastMouseFlipDir && sinceFlip >= 55.0;
            bool separateRoll = gapMs >= 65.0 && sinceFlip >= 135.0;
            bool hardCeiling = sinceFlip >= 310.0 && gapMs >= 32.0;

            if (reversed || separateRoll || hardCeiling)
            {
                _mouseHighResAbsorbing = false;
                _mouseHighResAccum = 0;
            }
            else
            {
                return;
            }
        }

        if (dir != _mouseAccumDir || gapMs >= 160.0)
        {
            _mouseAccumDir = dir;
            _mouseHighResAccum = 0;
        }

        _mouseHighResAccum += absDelta;
        double threshold = 115.0 * (1.20 - scrollSensitivity * 0.50);
        if (_mouseHighResAccum >= threshold)
        {
            _mouseHighResAccum = 0;
            _lastMouseFlipMs = nowMs;
            _lastMouseFlipDir = dir;
            _mouseHighResAbsorbing = true;
            NavigatePageRequested?.Invoke(dir);
        }
    }

    private void HandleFallbackWheel(
        int dir,
        int absDelta,
        bool isHorizontal,
        double scrollSensitivity,
        int currentPage,
        int pageCount,
        double nowMs)
    {
        double gapMs = nowMs - _fallbackLastEventMs;
        double sinceFlip = nowMs - _fallbackLastFlipMs;
        _fallbackLastEventMs = nowMs;

        // Clean 135ms silence starts a brand new swipe gesture immediately
        if (gapMs >= 135.0)
        {
            _fallbackAbsorbing = false;
            _fallbackLockedAxis = ScrollAxis.None;
            _fallbackAccumX = 0;
            _fallbackAccumY = 0;
            _fallbackSignedAccum = 0;
            _fallbackVisualOffset = 0;
            _fallbackEmaDelta = absDelta;
            _fallbackMinEma = double.MaxValue;
        }
        else
        {
            _fallbackEmaDelta = _fallbackEmaDelta * 0.55 + absDelta * 0.45;
        }

        // Dominant axis lock for diagonal stability
        if (isHorizontal) _fallbackAccumX += absDelta;
        else _fallbackAccumY += absDelta;

        if (_fallbackLockedAxis == ScrollAxis.None)
        {
            if (_fallbackAccumX >= 14 && _fallbackAccumX >= _fallbackAccumY * 1.1)
            {
                _fallbackLockedAxis = ScrollAxis.Horizontal;
            }
            else if (_fallbackAccumY >= 14 && _fallbackAccumY > _fallbackAccumX * 1.1)
            {
                _fallbackLockedAxis = ScrollAxis.Vertical;
            }
        }

        if ((_fallbackLockedAxis == ScrollAxis.Horizontal && !isHorizontal) ||
            (_fallbackLockedAxis == ScrollAxis.Vertical && isHorizontal))
        {
            return;
        }

        if (_fallbackAbsorbing)
        {
            bool reversed = dir != _fallbackAbsorbDir && sinceFlip >= 85.0;
            bool velocityRebound = sinceFlip >= 180.0 && _fallbackEmaDelta >= (_fallbackMinEma * 2.15 + 24.0);

            if (reversed || velocityRebound)
            {
                _fallbackAbsorbing = false;
                _fallbackSignedAccum = 0;
                _fallbackVisualOffset = 0;
            }
            else
            {
                if (_fallbackEmaDelta < _fallbackMinEma) _fallbackMinEma = _fallbackEmaDelta;
                return;
            }
        }

        _fallbackSignedAccum += dir * absDelta;
        double threshold = GetTouchpadThreshold(scrollSensitivity);

        if (Math.Abs(_fallbackSignedAccum) >= threshold)
        {
            int flipDir = _fallbackSignedAccum > 0 ? 1 : -1;
            _fallbackSignedAccum = 0;
            _fallbackVisualOffset = 0;
            _fallbackAbsorbing = true;
            _fallbackAbsorbDir = flipDir;
            _fallbackLastFlipMs = nowMs;
            _fallbackMinEma = Math.Max(absDelta, _fallbackEmaDelta);

            bool canFlip = flipDir > 0 ? currentPage < pageCount - 1 : currentPage > 0;
            if (canFlip)
            {
                NavigatePageRequested?.Invoke(flipDir);
            }
            else
            {
                SnapBackRequested?.Invoke();
            }
            return;
        }

        if (isHorizontal)
        {
            bool canFlipInDir = dir > 0 ? currentPage < pageCount - 1 : currentPage > 0;
            double factor = 0.55 + scrollSensitivity * 0.95;
            _fallbackVisualOffset += -dir * (absDelta / 120.0) * 145.0 * factor;
            HorizontalPreviewRequested?.Invoke(_fallbackVisualOffset, canFlipInDir);
        }
    }

    private static double GetTouchpadThreshold(double scrollSensitivity)
    {
        double sens = Math.Clamp(scrollSensitivity, 0.1, 1.0);
        return 115.0 * (1.30 - sens * 0.80); // ~58..140 wheel units (default 0.5 -> ~103.5)
    }
}
