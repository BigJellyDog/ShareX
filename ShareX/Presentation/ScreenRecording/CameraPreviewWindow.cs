#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ShareX.HelpersLib;
using ShareX.ScreenRecordingLib;
using System;
using System.Runtime.InteropServices;
using DrawingRectangle = System.Drawing.Rectangle;

namespace ShareX;

/// <summary>
/// Always-on-top window that shows the camera tile exactly where, and how big and in which shape,
/// it will appear in the recording. While setting up it can be dragged to choose the position.
/// It is excluded from screen capture, so it never appears in the recording itself.
/// </summary>
internal sealed class CameraPreviewWindow : Window
{
    private const uint WdaExcludeFromCapture = 0x11;

    private readonly Image image = new() { Stretch = Stretch.Fill };
    private readonly DrawingRectangle region;
    private WriteableBitmap? bitmap;
    private int pending; // 1 while a frame is queued for the UI thread; extra frames are dropped.
    private CameraPreviewFrame? latest;
    private (int X, int Y, int Width, int Height, bool Circle)? placedFor;
    private bool placing;
    private int tileWidth, tileHeight;

    /// <summary>Raised when the user drags the tile. Coordinates are the tile's top-left corner in recording pixels.</summary>
    public event Action<int, int>? Moved;

    public CameraPreviewWindow(DrawingRectangle recordingRegion, bool draggable)
    {
        region = recordingRegion;
        Title = "ShareX camera preview";
        Width = 240;
        Height = 135;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowDecorations = WindowDecorations.None;
        Background = Brushes.Transparent;
        Opacity = 0; // Shown once the first frame places it on the tile.
        Content = image;
        if (draggable)
        {
            Cursor = new Cursor(StandardCursorType.SizeAll);
            PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
            };
            PositionChanged += (_, _) => OnPositionChanged();
        }
        Opened += (_, _) => Configure();
    }

    /// <summary>Safe to call from any thread. Only the newest frame is kept.</summary>
    public void Push(CameraPreviewFrame frame)
    {
        latest = frame;
        if (System.Threading.Interlocked.Exchange(ref pending, 1) == 0)
            Dispatcher.UIThread.Post(Render, DispatcherPriority.Background);
    }

    private void Render()
    {
        System.Threading.Volatile.Write(ref pending, 0);
        CameraPreviewFrame? frame = latest;
        if (frame == null || !IsVisible) return;
        if (bitmap == null || bitmap.PixelSize.Width != frame.Width || bitmap.PixelSize.Height != frame.Height)
        {
            bitmap = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
            image.Source = bitmap;
        }
        // Follow the recording's tile when its settings change, but never fight the user's drag.
        (int, int, int, int, bool) key = (frame.X, frame.Y, frame.Width, frame.Height, frame.Circle);
        if (placedFor != key) PlaceOnTile(frame, key);
        using ILockedFramebuffer buffer = bitmap.Lock();
        int row = frame.Width * 4;
        for (int y = 0; y < frame.Height; y++)
            Marshal.Copy(frame.Bgra, y * row, buffer.Address + y * buffer.RowBytes, row);
        image.InvalidateVisual();
    }

    private void Configure()
    {
        IntPtr handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero) return;
        // Keep the preview out of the recording and out of the Alt+Tab list, and never steal focus.
        WindowInfo info = new(handle);
        info.ExStyle |= WindowStyles.WS_EX_TOOLWINDOW | WindowStyles.WS_EX_NOACTIVATE;
        if (!NativeMethods.SetWindowDisplayAffinity(handle, WdaExcludeFromCapture))
            DebugHelper.WriteLine("Could not exclude the camera preview from capture. Win32 error: {0}", Marshal.GetLastWin32Error());
    }

    private void PlaceOnTile(CameraPreviewFrame frame, (int X, int Y, int Width, int Height, bool Circle) key)
    {
        placedFor = key;
        Opacity = 1;
        tileWidth = frame.Width;
        tileHeight = frame.Height;
        double scale = RenderScaling;
        placing = true;
        try
        {
            Width = frame.Width / scale;
            Height = frame.Height / scale;
            Position = new PixelPoint(region.Left + frame.X, region.Top + frame.Y);
            image.Clip = frame.Circle ? new EllipseGeometry(new Rect(0, 0, Width, Height)) : null;
        }
        finally { placing = false; }
    }

    private void OnPositionChanged()
    {
        if (placing || tileWidth == 0) return;
        int x = Math.Clamp(Position.X - region.Left, 0, Math.Max(0, region.Width - tileWidth));
        int y = Math.Clamp(Position.Y - region.Top, 0, Math.Max(0, region.Height - tileHeight));
        // Keep the tile inside the recorded area, as the recorder would.
        if (x != Position.X - region.Left || y != Position.Y - region.Top)
        {
            placing = true;
            try { Position = new PixelPoint(region.Left + x, region.Top + y); }
            finally { placing = false; }
        }
        Moved?.Invoke(x, y);
    }
}
