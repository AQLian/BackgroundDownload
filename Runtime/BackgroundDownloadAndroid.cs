#if UNITY_ANDROID

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;

namespace Unity.Networking
{

    class BackgroundDownloadAndroid : BackgroundDownload
    {
        private const string TEMP_FILE_SUFFIX = ".part";
        static AndroidJavaClass _playerClass;
        static AndroidJavaClass _backgroundDownloadClass;

        class Callback : AndroidJavaProxy
        {
            public Callback()
                : base("com.unity3d.backgrounddownload.CompletionReceiver$Callback")
            {}

            void downloadCompleted()
            {
                // AndroidJavaProxy callbacks may run off the Unity main thread.
                Interlocked.Exchange(ref _completionSignal, 1);
            }
        }

        static Callback _finishedCallback;
        static int _completionSignal;
        private const float STATUS_POLL_SECONDS = 3.0f;

        AndroidJavaObject _download;
        long _id = 0;
        string _tempFilePath;
        float _nextPollTime;
        static readonly HashSet<long> _unresolvedIds = new HashSet<long>();

        static void SetupBackendStatics()
        {
            if (_backgroundDownloadClass == null)
                _backgroundDownloadClass = new AndroidJavaClass("com.unity3d.backgrounddownload.BackgroundDownload");
            if (_finishedCallback == null)
            {
                _finishedCallback = new Callback();
                var receiver = new AndroidJavaClass("com.unity3d.backgrounddownload.CompletionReceiver");
                receiver.CallStatic("setCallback", _finishedCallback);
            }
            if (_playerClass == null)
                _playerClass = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
        }

        internal BackgroundDownloadAndroid(BackgroundDownloadConfig config)
            : base(config)
        {
            SetupBackendStatics();
            string filePath = Path.Combine(Application.persistentDataPath, config.filePath);
            _tempFilePath = filePath + TEMP_FILE_SUFFIX;
            // Keep the previously installed file until a complete new file can be committed.
            // Use version/hash-specific destination paths for updates.
            var dir = Path.GetDirectoryName(filePath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            if (File.Exists(_tempFilePath))
                File.Delete(_tempFilePath);
            string fileUri = "file://" + _tempFilePath;
            bool allowMetered = false;
            bool allowRoaming = false;
            switch (_config.policy)
            {
                case BackgroundDownloadPolicy.AllowMetered:
                    allowMetered = true;
                    break;
                case BackgroundDownloadPolicy.AlwaysAllow:
                    allowMetered = true;
                    allowRoaming = true;
                    break;
                default:
                    break;
            }
            _download = _backgroundDownloadClass.CallStatic<AndroidJavaObject>("create", config.url.AbsoluteUri, fileUri);

            _download.Call("setAllowMetered", allowMetered);
            _download.Call("setAllowRoaming", allowRoaming);
            if (config.requestHeaders != null)
                foreach (var header in config.requestHeaders)
                    if (header.Value != null)
                        foreach (var val in header.Value)
                            _download.Call("addRequestHeader", header.Key, val);
            var activity = _playerClass.GetStatic<AndroidJavaObject>("currentActivity");
            _id = _download.Call<long>("start", activity);
        }

        BackgroundDownloadAndroid(long id, AndroidJavaObject download)
        {
            _id = id;
            _download = download;
            _config.url = QueryDownloadUri();
            _config.filePath = QueryDestinationPath(out _tempFilePath);
            CheckFinished();
        }

        static BackgroundDownloadAndroid Recreate(long id)
        {
            // null: system row truly missing; exception: inconclusive and ID must be retained.
            SetupBackendStatics();
            var activity = _playerClass.GetStatic<AndroidJavaObject>("currentActivity");
            var download = _backgroundDownloadClass.CallStatic<AndroidJavaObject>("recreate", activity, id);
            if (download == null)
                return null;
            return new BackgroundDownloadAndroid(id, download);
        }

        Uri QueryDownloadUri()
        {
            return new Uri(_download.Call<string>("getDownloadUrl"));
        }

        string QueryDestinationPath(out string tempFilePath)
        {
            string rawUri = _download.Call<string>("getDestinationUri");
            if (string.IsNullOrEmpty(rawUri))
                throw new InvalidDataException("DownloadManager returned an empty destination URI");
            var uri = new Uri(rawUri, UriKind.Absolute);
            if (!uri.IsFile)
                throw new InvalidDataException("Expected file destination URI: " + rawUri);
            tempFilePath = Path.GetFullPath(uri.LocalPath);
            string root = Path.GetFullPath(Application.persistentDataPath)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!tempFilePath.StartsWith(root, StringComparison.Ordinal))
                throw new InvalidDataException("Destination is outside persistentDataPath: " + tempFilePath);
            if (!tempFilePath.EndsWith(TEMP_FILE_SUFFIX, StringComparison.Ordinal))
                throw new InvalidDataException("Expected .part temporary file: " + tempFilePath);
            string relativePart = tempFilePath.Substring(root.Length);
            return relativePart.Substring(0, relativePart.Length - TEMP_FILE_SUFFIX.Length);
        }

        string GetError()
        {
            return _download.Call<string>("getError");
        }

        void CheckFinished()
        {
            if (_status != BackgroundDownloadStatus.Downloading)
                return;
            int status = _download.Call<int>("checkFinished");
            if (status == 1)
            {
                try
                {
                    if (string.IsNullOrEmpty(_tempFilePath) ||
                        !_tempFilePath.EndsWith(TEMP_FILE_SUFFIX, StringComparison.Ordinal) ||
                        !File.Exists(_tempFilePath))
                        throw new IOException("Completed download has no .part file: " + _tempFilePath);
                    string dest = _tempFilePath.Substring(0, _tempFilePath.Length - TEMP_FILE_SUFFIX.Length);
                    if (File.Exists(dest))
                    {
                        // Never delete a usable older file before the new one is committed.
                        // On platforms without File.Replace, fail safely: use versioned paths.
                        File.Replace(_tempFilePath, dest, null);
                    }
                    else
                    {
                        File.Move(_tempFilePath, dest);
                    }
                    if (!File.Exists(dest))
                        throw new IOException("Download commit produced no final file: " + dest);
                    _status = BackgroundDownloadStatus.Done;
                }
                catch (Exception ex)
                {
                    _error = "File commit failed: " + ex.Message;
                    _status = BackgroundDownloadStatus.Failed;
                }
            }
            else if (status < 0)
            {
                _error = GetError();
                _status = BackgroundDownloadStatus.Failed;
            }
        }

        void RemoveDownload()
        {
            _download.Call("remove");
        }

        void RefreshStatus()
        {
            if (_status != BackgroundDownloadStatus.Downloading)
                return;
            // Called from Unity's main thread (status/keepWaiting), never from Java proxy.
            bool signaled = Interlocked.Exchange(ref _completionSignal, 0) != 0;
            float now = Time.realtimeSinceStartup;
            if (signaled)
            {
                // One broadcast can finish any of the pending jobs.
                lock (typeof(BackgroundDownload))
                {
                    if (_downloads != null)
                        foreach (var download in _downloads.Values)
                            ((BackgroundDownloadAndroid)download).CheckFinished();
                }
            }
            else if (now >= _nextPollTime)
            {
                _nextPollTime = now + STATUS_POLL_SECONDS;
                CheckFinished();
            }
        }
        public override BackgroundDownloadStatus status
        {
            get { RefreshStatus(); return _status; }
        }
        public override bool keepWaiting
        {
            get { RefreshStatus(); return _status == BackgroundDownloadStatus.Downloading; }
        }

        protected override float GetProgress()
        {
            return _download.Call<float>("getProgress");
        }

        public override void Dispose()
        {
            RemoveDownload();
            base.Dispose();
            if (_download != null)
            {
                _download.Dispose();
                _download = null;
            }
        }

        internal static Dictionary<string, BackgroundDownload> LoadDownloads()
        {
            var downloads = new Dictionary<string, BackgroundDownload>();
            var file = Path.Combine(Application.persistentDataPath, "unity_background_downloads.dl");
            var backup = file + ".bak";
            _unresolvedIds.Clear();
            // The backup protects against process death during a non-atomic fallback write.
            var source = File.Exists(file) ? file : backup;
            if (File.Exists(source))
            {
                foreach (var line in File.ReadAllLines(source))
                {
                    long id;
                    if (!long.TryParse(line, out id) || id <= 0)
                    {
                        if (!string.IsNullOrWhiteSpace(line))
                            Debug.LogError("Invalid saved background-download ID: " + line);
                        continue;
                    }
                    try
                    {
                        var dl = Recreate(id);
                        if (dl != null)
                            downloads[dl.config.filePath] = dl;
                        // null means DownloadManager definitively has no such task.
                    }
                    catch (Exception ex)
                    {
                        // Preserve id. Never discard a still-running OS job on transient failure.
                        _unresolvedIds.Add(id);
                        Debug.LogError("Could not restore download ID " + id + ": " + ex);
                    }
                }
            }
            SaveDownloads(downloads);
            return downloads;
        }
        internal static void SaveDownloads(Dictionary<string, BackgroundDownload> downloads)
        {
            var file = Path.Combine(Application.persistentDataPath, "unity_background_downloads.dl");
            var temp = file + ".tmp";
            var backup = file + ".bak";
            var ids = new HashSet<long>(_unresolvedIds);
            foreach (var dl in downloads.Values)
                ids.Add(((BackgroundDownloadAndroid)dl)._id);
            if (ids.Count == 0)
            {
                if (File.Exists(file)) File.Delete(file);
                if (File.Exists(backup)) File.Delete(backup);
                return;
            }
            var lines = new string[ids.Count];
            int i = 0;
            foreach (long id in ids)
                lines[i++] = id.ToString();
            File.WriteAllLines(temp, lines);
            if (!File.Exists(file))
            {
                File.Move(temp, file);
                return;
            }
            try
            {
                File.Replace(temp, file, backup);
            }
            catch (PlatformNotSupportedException)
            {
                ReplaceWithBackupFallback(file, temp, backup);
            }
            catch (IOException)
            {
                // Some Mono/Android file systems do not implement File.Replace.
                ReplaceWithBackupFallback(file, temp, backup);
            }
        }
        static void ReplaceWithBackupFallback(string file, string temp, string backup)
        {
            if (File.Exists(backup)) File.Delete(backup);
            File.Move(file, backup);
            try
            {
                File.Move(temp, file);
            }
            catch
            {
                if (!File.Exists(file) && File.Exists(backup))
                    File.Move(backup, file);
                throw;
            }
        }
    }

}

#endif
