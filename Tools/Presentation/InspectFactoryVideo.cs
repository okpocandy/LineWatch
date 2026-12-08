using System;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Video;

// Decode the delivered file into an offscreen texture; never renders over the factory UI.
public static class InspectFactoryVideo
{
    public static async Task<object> Run()
    {
        var host = new GameObject("PortfolioVideoInspection");
        var target = new RenderTexture(1280, 720, 0);
        var player = host.AddComponent<VideoPlayer>();
        string error = null;
        long decoded = -1;
        player.playOnAwake = false;
        player.audioOutputMode = VideoAudioOutputMode.None;
        player.renderMode = VideoRenderMode.RenderTexture;
        player.targetTexture = target;
        player.url = Path.GetFullPath("Media/LineWatch_Demo.mp4");
        player.sendFrameReadyEvents = true;
        player.errorReceived += (_, message) => error = message;
        player.frameReady += (_, frame) => decoded = frame;
        async Task Until(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!condition())
            {
                if (error != null) throw new InvalidOperationException(error);
                if (DateTime.UtcNow > deadline) throw new TimeoutException("Video decode timed out.");
                await Task.Delay(30);
            }
        }
        try
        {
            player.Prepare();
            await Until(() => player.isPrepared);
            int index = 0;
            foreach (double time in new[] { 1d, player.length / 2, player.length - 1 })
            {
                decoded = -1;
                player.time = time;
                player.Play();
                await Until(() => decoded >= 0 && Math.Abs(player.time - time) < 2);
                player.Pause();
                await Task.Delay(80);
                var texture = new Texture2D(1280, 720, TextureFormat.RGB24, false);
                var previous = RenderTexture.active;
                try
                {
                    RenderTexture.active = target;
                    texture.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
                    texture.Apply();
                    File.WriteAllBytes($"Logs/PortfolioVideo/decoded-{index++}.png", texture.EncodeToPNG());
                }
                finally { RenderTexture.active = previous; UnityEngine.Object.Destroy(texture); }
            }
            var result = new { decoded = true, player.width, player.height, player.frameRate,
                player.frameCount, player.length, samples = index, bytes = new FileInfo(player.url).Length };
            File.WriteAllText("Logs/PortfolioVideo/playback.json", JsonConvert.SerializeObject(result, Formatting.Indented));
            return result;
        }
        finally
        {
            player.Stop();
            UnityEngine.Object.Destroy(host);
            target.Release();
            UnityEngine.Object.Destroy(target);
        }
    }
}
