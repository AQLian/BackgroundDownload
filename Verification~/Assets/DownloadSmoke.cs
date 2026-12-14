using System;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;
using Unity.Networking;
#if UNITY_EDITOR
using UnityEngine.Networking;
#endif

public sealed class DownloadSmoke : MonoBehaviour
{
    const string Url = "https://www.w3.org/WAI/ER/tests/xhtml/testfiles/resources/pdf/dummy.pdf";
    const string Expected = "3df79d34abbca99308e79cb94461c1893582604d68329a41fd4bec1885e6adb4";
#if UNITY_EDITOR
    const string Mode = "EDITOR / network only";
    const string Target = "editor-smoke.pdf";
    UnityWebRequest request;
#else
    const string Mode = "DEVICE / BackgroundDownload";
    const string Target = "native-smoke.pdf";
    BackgroundDownload job;
#endif
    string Destination => Path.Combine(Application.persistentDataPath, Target);
    string message, source;
    bool running;
    float deadline, next;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        var go = new GameObject("Download check");
        var cam = go.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(.05f, .09f, .15f);
        cam.depth = 100;
        go.AddComponent<DownloadSmoke>().Begin();
    }

    void Begin()
    {
        running = true;
        source = "NEW";
        message = "Initializing...";
        next = 0;
        deadline = Time.realtimeSinceStartup + 90;
    }

    void Update()
    {
        if (!running || Time.realtimeSinceStartup < next) return;
        next = Time.realtimeSinceStartup + .25f;
        try
        {
#if UNITY_EDITOR
            if (request == null)
            {
                request = UnityWebRequest.Get(Url);
                request.timeout = 30;
                request.SendWebRequest();
            }
            if (!request.isDone) { message = "Downloading..."; return; }
            if (request.result != UnityWebRequest.Result.Success)
                throw new IOException(request.error);
            File.WriteAllBytes(Destination, request.downloadHandler.data);
#else
            if (job == null)
            {
                if (!BackgroundDownload.downloadsInitialized)
                {
                    if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("Restore timeout");
                    message = "Restoring...";
                    return;
                }
                foreach (var item in BackgroundDownload.backgroundDownloads)
                    if (item.config.filePath == Target) { job = item; source = "RESTORED"; break; }
                if (job == null) job = BackgroundDownload.Start(new Uri(Url), Target);
            }
            var status = job.status;
            if (status == BackgroundDownloadStatus.Downloading)
            {
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("Download timeout");
                message = "Downloading...";
                return;
            }
            if (status != BackgroundDownloadStatus.Done) throw new IOException(job.error ?? "Native failure");
            if (File.Exists(Destination + ".part")) throw new IOException("Partial file remains");
#endif
            var data = File.ReadAllBytes(Destination);
            using (var hash = SHA256.Create())
            {
                var actual = BitConverter.ToString(hash.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                if (data.Length != 13264 || actual != Expected)
                    throw new IOException("Unexpected content: " + data.Length + " bytes / " + actual);
            }
            Finish("PASS / 13264 bytes / SHA-256 OK");
        }
        catch (Exception e) { Finish("FAIL / " + e.Message); }
    }

    void Finish(string result)
    {
        running = false;
        try
        {
#if UNITY_EDITOR
            var done = request;
            request = null;
#else
            var done = job;
            job = null;
#endif
            done?.Dispose();
        }
        catch (Exception e) { result = "FAIL / cleanup: " + e.Message; }
        message = result;
        Debug.Log(Mode + " / " + source + " / " + result + " / " + Destination);
    }

#if UNITY_EDITOR
    void OnDestroy() { request?.Dispose(); }
#endif

    void OnGUI()
    {
        float scale = Mathf.Min(Screen.width / 480f, Screen.height / 390f);
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
        var style = new GUIStyle(GUI.skin.label) { fontSize = 19, wordWrap = true };
        GUI.Label(new Rect(24, 55, 430, 65), Mode + " / " + source, style);
        GUI.Label(new Rect(24, 120, 430, 125), message, style);
        if (!running && GUI.Button(new Rect(24, 260, 420, 60), "Run again (same path)")) Begin();
    }
}
