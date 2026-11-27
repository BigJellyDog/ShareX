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

using ShareX.ScreenRecordingLib.Native;
using ShareX.ScreenRecordingLib.Video;
using Vortice.MediaFoundation;

namespace ShareX.ScreenRecordingLib;

/// <summary>
/// Shows the camera tile before recording starts, with the same size, shape and position the recording will use.
/// Dispose it before starting the recorder: the recorder needs the camera for itself.
/// </summary>
public sealed class CameraPreviewSession : IDisposable
{
    private readonly RecordingOptions options;
    private readonly ManualResetEvent stop = new(false);
    private readonly Thread worker;
    private int disposed;

    /// <summary>Raised on a background thread about 15 times a second.</summary>
    public event Action<CameraPreviewFrame>? Frame;
    /// <summary>Raised once, on a background thread, if the camera cannot be used.</summary>
    public event Action<string>? Failed;

    public CameraPreviewSession(RecordingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        this.options = options;
        worker = new Thread(Run) { IsBackground = true, Name = "ShareX camera preview" };
    }

    public void Start() => worker.Start();

    private unsafe void Run()
    {
        bool com = false, mediaFoundation = false;
        try
        {
            NativeMethods.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED).ThrowOnFailure();
            com = true;
            MediaFactory.MFStartup(true).CheckError();
            mediaFoundation = true;
            List<GraphicsCapture.Target> targets = GraphicsCapture.GetTargets(options, out int width, out int height);
            using GraphicsDevice graphics = new(targets[0].Monitor);
            using CameraCapture camera = new(graphics, options);
            using CameraOverlay overlay = new(graphics, camera.Info, camera.Subtype, camera.Stride, camera.YuvMatrix, camera.NominalRange, options, width, height);
            camera.Start();
            while (!stop.WaitOne(15))
            {
                if (camera.Failure is Exception failure) throw failure;
                IMFSample? sample = camera.TakeLatestFrame();
                if (sample == null) continue;
                overlay.Update(sample);
                if (overlay.ReadPreview() is { } frame) Frame?.Invoke(frame);
            }
        }
        catch (Exception ex)
        {
            if (!stop.WaitOne(0)) Failed?.Invoke(ex.Message);
        }
        finally
        {
            if (mediaFoundation) MediaFactory.MFShutdown();
            if (com) NativeMethods.CoUninitialize();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Set();
        if (worker.IsAlive && Thread.CurrentThread != worker) worker.Join(TimeSpan.FromSeconds(10));
    }
}
