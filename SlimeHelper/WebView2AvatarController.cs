using System;
using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SlimeHelper
{
    /// <summary>
    /// Lazy-loaded transparent WebView2 host for Live2D and 3D VRM avatars.
    /// Never initializes WebView2 or allocates browser memory unless ActivateAsync is called.
    /// Uses WebView2CompositionControl so it renders transparently inside WPF AllowsTransparency="True" windows.
    /// </summary>
    public sealed class WebView2AvatarController : IDisposable
    {
        private readonly Grid _hostContainer;
        private WebView2CompositionControl? _webView;
        private bool _isInitializing;
        private bool _isPageReady;
        private bool _disposed;

        private ExternalAvatarDescriptor? _pendingModel;
        private double _pendingScale = 1.0;
        private string _lastEmotion = "IDLE";

        private DateTime _lastLipSyncSentAt = DateTime.MinValue;
        private double _lastLipSyncValue = -1;
        private DateTime _lastLookAtSentAt = DateTime.MinValue;
        private double _lastLookX = double.NaN;
        private double _lastLookY = double.NaN;

        public bool IsActive => _webView != null && _hostContainer.Visibility == Visibility.Visible;
        public string? ActiveModelId => _pendingModel?.Id;
        public string LastStatusMessage { get; private set; } = "Inactive (Paper-Doll mode)";

        public event Action<bool, string>? ModelStatusChanged;
        public event Action? PointerDragRequested;
        public event Action? PokeRequested;
        public event Action? OpenChatRequested;
        public event Action? ContextMenuRequested;

        public WebView2AvatarController(Grid hostContainer)
        {
            _hostContainer = hostContainer;
        }

        public async Task<bool> ActivateAsync(ExternalAvatarDescriptor model, double scale)
        {
            if (_disposed) return false;

            _pendingModel = model;
            _pendingScale = Math.Clamp(scale, 0.5, 2.0);
            _hostContainer.Visibility = Visibility.Visible;

            if (_webView == null)
            {
                return await InitializeWebViewAsync();
            }

            if (_isPageReady)
            {
                PostLoadModelMessage();
            }
            return IsActive;
        }

        public void Deactivate()
        {
            _pendingModel = null;
            _isPageReady = false;
            _hostContainer.Visibility = Visibility.Collapsed;
            LastStatusMessage = "Inactive (Paper-Doll mode)";

            if (_webView != null)
            {
                try
                {
                    if (_webView.CoreWebView2 != null)
                    {
                        _webView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                    }
                    _hostContainer.Children.Remove(_webView);
                    _webView.Dispose();
                }
                catch { }
                _webView = null;
            }
        }

        public void SendEmotion(string status)
        {
            _lastEmotion = string.IsNullOrWhiteSpace(status) ? "IDLE" : status.Trim().ToUpperInvariant();
            if (!IsActive || !_isPageReady) return;
            PostJson(ExternalAvatarService.BuildEmotionMessage(_lastEmotion));
        }

        public void SendScale(double scale)
        {
            _pendingScale = Math.Clamp(scale, 0.5, 2.0);
            if (!IsActive || !_isPageReady) return;
            PostJson(ExternalAvatarService.BuildScaleMessage(_pendingScale));
        }

        public void SendLipSync(double amplitude)
        {
            if (!IsActive || !_isPageReady) return;

            double clamped = Math.Clamp(amplitude, 0.0, 1.0);
            var now = DateTime.UtcNow;
            if ((now - _lastLipSyncSentAt).TotalMilliseconds < 33 && Math.Abs(clamped - _lastLipSyncValue) < 0.04)
            {
                return;
            }

            if (Math.Abs(clamped - _lastLipSyncValue) < 0.015 && clamped == 0.0)
            {
                return;
            }

            _lastLipSyncSentAt = now;
            _lastLipSyncValue = clamped;
            PostJson(ExternalAvatarService.BuildLipSyncMessage(clamped));
        }

        public void SendLookAt(double normalizedX, double normalizedY)
        {
            if (!IsActive || !_isPageReady) return;

            double cx = Math.Clamp(normalizedX, -1.0, 1.0);
            double cy = Math.Clamp(normalizedY, -1.0, 1.0);
            var now = DateTime.UtcNow;
            if ((now - _lastLookAtSentAt).TotalMilliseconds < 40)
            {
                return;
            }

            if (!double.IsNaN(_lastLookX) &&
                Math.Abs(cx - _lastLookX) < 0.015 &&
                Math.Abs(cy - _lastLookY) < 0.015)
            {
                return;
            }

            _lastLookAtSentAt = now;
            _lastLookX = cx;
            _lastLookY = cy;
            PostJson(ExternalAvatarService.BuildLookAtMessage(cx, cy));
        }

        private async Task<bool> InitializeWebViewAsync()
        {
            if (_isInitializing) return IsActive || _pendingModel != null;
            if (_disposed) return false;
            _isInitializing = true;

            try
            {
                string hostDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AvatarHost");
                if (!Directory.Exists(hostDir) || !File.Exists(Path.Combine(hostDir, "index.html")))
                {
                    LastStatusMessage = "AvatarHost files are missing from the application folder.";
                    ModelStatusChanged?.Invoke(false, LastStatusMessage);
                    Deactivate();
                    return false;
                }

                string avatarsDir = ExternalAvatarService.GetAvatarsRoot();
                Directory.CreateDirectory(avatarsDir);

                string userDataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SlimeHelper",
                    "WebView2Data");
                Directory.CreateDirectory(userDataDir);

                var env = await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: null,
                    userDataFolder: userDataDir);

                if (_disposed || _pendingModel == null)
                {
                    return false;
                }

                var control = new WebView2CompositionControl
                {
                    DefaultBackgroundColor = Color.Transparent,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                };

                _hostContainer.Children.Clear();
                _hostContainer.Children.Add(control);
                _webView = control;

                await control.EnsureCoreWebView2Async(env);
                if (_disposed || _webView != control || _pendingModel == null)
                {
                    try { _hostContainer.Children.Remove(control); } catch { }
                    control.Dispose();
                    if (_webView == control) _webView = null;
                    return false;
                }

                var core = control.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;

                core.SetVirtualHostNameToFolderMapping(
                    ExternalAvatarService.HostVirtualDomain,
                    hostDir,
                    CoreWebView2HostResourceAccessKind.Allow);

                core.SetVirtualHostNameToFolderMapping(
                    ExternalAvatarService.AvatarsVirtualDomain,
                    avatarsDir,
                    CoreWebView2HostResourceAccessKind.Allow);

                core.WebMessageReceived += OnWebMessageReceived;
                core.Navigate($"https://{ExternalAvatarService.HostVirtualDomain}/index.html");
                return true;
            }
            catch (WebView2RuntimeNotFoundException)
            {
                LastStatusMessage = "Microsoft Edge WebView2 Runtime is not installed on this PC.";
                ModelStatusChanged?.Invoke(false, LastStatusMessage);
                Deactivate();
                return false;
            }
            catch (Exception ex)
            {
                LastStatusMessage = $"WebView2 initialization failed: {ex.Message}";
                ModelStatusChanged?.Invoke(false, LastStatusMessage);
                Deactivate();
                return false;
            }
            finally
            {
                _isInitializing = false;
            }
        }

        private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                if (!doc.RootElement.TryGetProperty("type", out var typeProp)) return;
                string? type = typeProp.GetString();

                switch (type)
                {
                    case "ready":
                        _isPageReady = true;
                        PostLoadModelMessage();
                        break;

                    case "modelLoaded":
                        string kind = doc.RootElement.TryGetProperty("kind", out var k) ? (k.GetString() ?? "") : "";
                        LastStatusMessage = $"Active ({kind.ToUpperInvariant()}): {_pendingModel?.DisplayName ?? "Avatar"}";
                        ModelStatusChanged?.Invoke(true, LastStatusMessage);
                        SendEmotion(_lastEmotion);
                        break;

                    case "modelError":
                        string err = doc.RootElement.TryGetProperty("message", out var m)
                            ? (m.GetString() ?? "Unknown avatar load error")
                            : "Unknown avatar load error";
                        LastStatusMessage = err;
                        ModelStatusChanged?.Invoke(false, err);
                        break;

                    case "pointerDown":
                        PointerDragRequested?.Invoke();
                        break;

                    case "poke":
                        PokeRequested?.Invoke();
                        break;

                    case "openChat":
                        OpenChatRequested?.Invoke();
                        break;

                    case "contextMenu":
                        ContextMenuRequested?.Invoke();
                        break;
                }
            }
            catch { }
        }

        private void PostLoadModelMessage()
        {
            if (_pendingModel == null || !_isPageReady) return;
            bool cubismCoreInstalled = ExternalAvatarService.IsCubismCoreInstalled();
            string msg = ExternalAvatarService.BuildLoadModelMessage(_pendingModel, _pendingScale, cubismCoreInstalled);
            PostJson(msg);
        }

        private void PostJson(string json)
        {
            try
            {
                _webView?.CoreWebView2?.PostWebMessageAsJson(json);
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Deactivate();
        }
    }
}
