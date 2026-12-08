using System;
using System.Collections;
using System.IO;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.Media;
using UnityEngine;

// Run through Unity CLI script run while the main scene is playing.
// Observes normal gameplay only: no UI input, fault injection, or process commands.
public static class RecordFactoryDemo
{
    public static object Start()
    {
        if (!EditorApplication.isPlaying || UnityEngine.SceneManagement.SceneManager.GetActiveScene().path != "Assets/01.Scenes/LineWatch.unity")
            throw new InvalidOperationException("Playing LineWatch scene required.");
        var controller = UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();
        Directory.CreateDirectory("Media");
        Directory.CreateDirectory("Logs/PortfolioVideo");
        if (File.Exists("Media/LineWatch_Demo.mp4")) throw new InvalidOperationException("Existing recording must be preserved.");
        controller.StartCoroutine(Capture(controller));
        return new { recording = true, fps = 24, width = 1280, height = 720, maximumSeconds = 130 };
    }

    private static IEnumerator Capture(FactoryProcessController controller)
    {
        const int fps = 24;
        var tracker = controller.GetComponent<CellProductTracker>();
        var attributes = new VideoTrackEncoderAttributes(new H264EncoderAttributes
        { gopSize = fps, numConsecutiveBFrames = 0, profile = VideoEncodingProfile.H264High })
        { frameRate = new MediaRational(fps), width = 1280, height = 720, targetBitRate = 2400000 };
        // ScreenCapture already contains display-space colors; don't gamma-encode them again.
        var target = new RenderTexture(1280, 720, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var texture = new Texture2D(1280, 720, TextureFormat.RGBA32, false);
        var started = Time.realtimeSinceStartupAsDouble;
        double faultAt = -1, elapsed = 0;
        int frames = 0, captured = 0;
        string fault = null;
        bool finished = false;
        MediaEncoder encoder = null;
        try
        {
            encoder = new MediaEncoder(Path.GetFullPath("Media/LineWatch_Demo.mp4"), attributes);
            while (elapsed < 130)
            {
                yield return new WaitForEndOfFrame();
                elapsed = Time.realtimeSinceStartupAsDouble - started;
                if (controller.IsFaulted && faultAt < 0) { faultAt = elapsed; fault = controller.LastError; }
                int due = Math.Min(130 * fps, (int)Math.Floor(elapsed * fps) + 1);
                if (due <= frames) continue;
                var screen = ScreenCapture.CaptureScreenshotAsTexture();
                var previous = RenderTexture.active;
                bool previousSrgbWrite = GL.sRGBWrite;
                try
                {
                    GL.sRGBWrite = false;
                    Graphics.Blit(screen, target);
                    RenderTexture.active = target;
                    texture.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0, false);
                    texture.Apply(false, false);
                }
                finally { GL.sRGBWrite = previousSrgbWrite; RenderTexture.active = previous; UnityEngine.Object.Destroy(screen); }
                captured++;
                while (frames < due)
                {
                    if (!encoder.AddFrame(texture)) throw new InvalidOperationException("Encoder refused a frame.");
                    frames++;
                }
                if (captured == 1) File.WriteAllBytes("Logs/PortfolioVideo/first.png", texture.EncodeToPNG());
                if (elapsed >= 12 && !File.Exists("Media/LineWatch_Demo_Poster.png"))
                    File.WriteAllBytes("Media/LineWatch_Demo_Poster.png", texture.EncodeToPNG());
                if (faultAt >= 0 && elapsed - faultAt >= 6) break;
            }
            File.WriteAllBytes("Logs/PortfolioVideo/last.png", texture.EncodeToPNG());
            finished = true;
        }
        finally
        {
            encoder?.Dispose();
            UnityEngine.Object.Destroy(texture);
            target.Release();
            UnityEngine.Object.Destroy(target);
            File.WriteAllText("Logs/PortfolioVideo/recording.json", JsonConvert.SerializeObject(new
            {
                finished, frames, captured, seconds = frames / (double)fps, wallSeconds = elapsed,
                width = 1280, height = 720, fps, audio = false,
                source = "Unity Editor Game View; normal runtime; no UI input or fault injection",
                faultAt, fault, completed = tracker.FactoryCompletedCount,
                registered = tracker.Count, state = controller.State.ToString(),
                recordedUtc = DateTime.UtcNow, speed = "1x; frame duplication preserves elapsed time"
            }, Formatting.Indented));
        }
    }
}
