namespace KeyboardWtf.Services;

// Luma: keyboard.wtf captures webcam photos with OpenCvSharp (~100 MB of native runtimes).
// Luma does not bundle OpenCV, so the take_photo tool is not offered to the model and this
// adapter reports the limitation truthfully if the code path is ever reached.
// open_camera (launches the Windows Camera app) is unaffected.
public sealed class WebcamCaptureResult
{
    public bool Success { get; init; }
    public string Path { get; init; } = "";
    public string Message { get; init; } = "";
    public int CameraIndex { get; init; } = -1;
    public string Backend { get; init; } = "";
}

public sealed class WebcamCaptureService
{
    public Task<WebcamCaptureResult> CapturePhotoAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new WebcamCaptureResult
        {
            Success = false,
            Message = "Automatic webcam photos are not included in Luma. I can open the Windows Camera app instead.",
        });
    }
}
