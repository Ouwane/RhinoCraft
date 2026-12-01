using System;
using System.Drawing;
using Rhino;
using Rhino.Display;

namespace RhinoCraft
{
    /// <summary>
    /// Non-destructive borderless fullscreen viewport manager (F11 or bottom-left Fullscreen button).
    /// Creates a temporary borderless floating RhinoView covering the entire monitor so the user's
    /// docked 4-viewport layout is never disturbed, and restores everything cleanly on exit.
    /// </summary>
    internal sealed class FullscreenHelper
    {
        private RhinoView _fullscreenView;
        private RhinoView _sourceView;
        private uint _fullscreenSerial;

        public bool IsFullscreen => _fullscreenView != null && RhinoView.FromRuntimeSerialNumber(_fullscreenSerial) != null;
        public RhinoView FullscreenView => IsFullscreen ? _fullscreenView : null;

        /// <summary>Toggle fullscreen on the given (or active) viewport. Returns the active view afterwards.</summary>
        public RhinoView Toggle(RhinoDoc doc, RhinoView currentView)
        {
            if (IsFullscreen) return Exit(doc);
            return Enter(doc, currentView);
        }

        public RhinoView Enter(RhinoDoc doc, RhinoView sourceView)
        {
            if (doc == null) return sourceView;
            if (IsFullscreen) return _fullscreenView;

            sourceView = sourceView ?? doc.Views.ActiveView;
            if (sourceView == null) return null;
            _sourceView = sourceView;

            // Find monitor bounds of the source viewport (or Rhino main window)
            Rectangle monitorBounds = new Rectangle(0, 0, 1920, 1080);
            try
            {
                IntPtr refHwnd = sourceView.Handle != IntPtr.Zero ? sourceView.Handle : RhinoApp.MainWindowHandle();
                IntPtr hMon = Win32.MonitorFromWindow(refHwnd, Win32.MONITOR_DEFAULTTONEAREST);
                if (hMon != IntPtr.Zero)
                {
                    var mi = new Win32.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Win32.MONITORINFO)) };
                    if (Win32.GetMonitorInfo(hMon, ref mi))
                    {
                        monitorBounds = new Rectangle(
                            mi.rcMonitor.Left,
                            mi.rcMonitor.Top,
                            mi.rcMonitor.Right - mi.rcMonitor.Left,
                            mi.rcMonitor.Bottom - mi.rcMonitor.Top);
                    }
                }
            }
            catch { }

            // Create a floating perspective RhinoView covering the monitor
            var fsView = doc.Views.Add("RhinoCraft Fullscreen", DefinedViewportProjection.Perspective, monitorBounds, true);
            if (fsView == null) return sourceView;

            _fullscreenView = fsView;
            _fullscreenSerial = fsView.RuntimeSerialNumber;

            try
            {
                fsView.TitleVisible = false;

                // Copy projection, camera, and display mode from the source viewport
                var srcVp = sourceView.ActiveViewport;
                var dstVp = fsView.ActiveViewport;
                if (srcVp != null && dstVp != null)
                {
                    if (srcVp.DisplayMode != null)
                        dstVp.DisplayMode = srcVp.DisplayMode;
                    dstVp.ChangeToPerspectiveProjection(true, srcVp.Camera35mmLensLength);
                    dstVp.SetCameraLocations(srcVp.CameraTarget, srcVp.CameraLocation);
                    dstVp.CameraUp = srcVp.CameraUp;
                }

                // Strip window border/caption on the floating container window (never on Rhino's main window!)
                IntPtr mainHwnd = RhinoApp.MainWindowHandle();
                IntPtr rootHwnd = Win32.GetAncestor(fsView.Handle, Win32.GA_ROOT);
                if (rootHwnd != IntPtr.Zero && rootHwnd != mainHwnd)
                {
                    long style = Win32.GetWindowLongPtr(rootHwnd, Win32.GWL_STYLE).ToInt64();
                    style &= ~(Win32.WS_CAPTION | Win32.WS_THICKFRAME | Win32.WS_MINIMIZEBOX | Win32.WS_MAXIMIZEBOX);
                    Win32.SetWindowLongPtr(rootHwnd, Win32.GWL_STYLE, new IntPtr(style));
                    Win32.SetWindowPos(
                        rootHwnd, IntPtr.Zero,
                        monitorBounds.Left, monitorBounds.Top, monitorBounds.Width, monitorBounds.Height,
                        Win32.SWP_NOZORDER | Win32.SWP_FRAMECHANGED | Win32.SWP_SHOWWINDOW);
                    Win32.SetForegroundWindow(rootHwnd);
                    Win32.SetFocus(fsView.Handle);
                }

                doc.Views.ActiveView = fsView;
                fsView.Redraw();
            }
            catch { }

            return fsView;
        }

        public RhinoView Exit(RhinoDoc doc)
        {
            var fs = FullscreenView;
            var src = _sourceView;
            _fullscreenView = null;
            _fullscreenSerial = 0;
            _sourceView = null;

            if (fs != null)
            {
                try
                {
                    // Copy camera back to source view if still alive and not currently restoring game camera
                    if (src != null && RhinoView.FromRuntimeSerialNumber(src.RuntimeSerialNumber) != null)
                    {
                        var fvp = fs.ActiveViewport;
                        var svp = src.ActiveViewport;
                        if (fvp != null && svp != null)
                        {
                            svp.SetCameraLocations(fvp.CameraTarget, fvp.CameraLocation);
                            svp.CameraUp = fvp.CameraUp;
                        }
                    }
                    fs.Close();
                }
                catch { }
            }

            if (src != null && RhinoView.FromRuntimeSerialNumber(src.RuntimeSerialNumber) != null)
            {
                if (doc != null) doc.Views.ActiveView = src;
                src.Redraw();
                return src;
            }
            return doc?.Views.ActiveView;
        }
    }
}
