using System.Drawing;
using System.Globalization;
using GabesWallpaper.Core;
using Microsoft.Web.WebView2.Core;

namespace GabesWallpaper.Engine;

// Imported pages are untrusted: own folder only, nothing to call into the app, no popups,
// downloads, permissions or leaving the page.
internal sealed class WebSandbox : IDisposable
{
    // .example is reserved so it can't be a real site. One origin per wallpaper so they can't read
    // each other's storage.
    private const string HostSuffix = ".wallpaper.example";

    private const string CommonArguments =
        "--autoplay-policy=no-user-gesture-required "
        + "--disable-background-networking --disable-component-update --disable-domain-reliability --disable-sync "
        + "--force-webrtc-ip-handling-policy=disable_non_proxied_udp --webrtc-ip-handling-policy=disable_non_proxied_udp "
        + "--renderer-process-limit=1 "
        + "--disable-features=msSmartScreenProtection,msEdgeSidebarV2,OptimizationHints,Translate,MediaRouter,GlobalMediaControls";

    // Request filtering misses WebSockets, WebRTC and preconnects, so offline pages also get a dead
    // proxy (loopback too) and a resolver that finds nothing.
    private const string OfflineArguments =
        " --proxy-server=http=127.0.0.1:9;https=127.0.0.1:9;socks=127.0.0.1:9 --proxy-bypass-list=<-loopback>"
        + " --host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\"";

    // Online means the internet, not this PC or the LAN. WebSockets skip the per-request check, hence
    // the resolver rules.
    private const string OnlineArguments =
        " --host-resolver-rules=\"MAP localhost ~NOTFOUND , MAP *.localhost ~NOTFOUND , MAP *.local ~NOTFOUND , MAP 0.* ~NOTFOUND , MAP 127.* ~NOTFOUND"
        + " , MAP 10.* ~NOTFOUND , MAP 192.168.* ~NOTFOUND , MAP 169.254.* ~NOTFOUND , MAP [* ~NOTFOUND\"";

    private const int MaxLoggedBlocks = 20;

    private int _loggedBlocks;
    private ulong _ownNavigation;
    private readonly string _origin;
    private readonly bool _allowNetwork;
    private readonly string _entry;

    private WebSandbox(CoreWebView2Environment environment, CoreWebView2Controller controller, string host, string entry, bool allowNetwork)
    {
        Environment = environment;
        Controller = controller;
        _origin = $"https://{host}";
        _entry = entry;
        _allowNetwork = allowNetwork;
    }

    public CoreWebView2Environment Environment { get; }
    public CoreWebView2Controller Controller { get; }
    public CoreWebView2 View => Controller.CoreWebView2;

    // null if the runtime isn't installed
    public static string? RuntimeVersion()
    {
        try
        {
            return CoreWebView2Environment.GetAvailableBrowserVersionString() is { Length: > 0 } version ? version : null;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return null;
        }
    }

    public static async Task<WebSandbox> CreateAsync(
        nint parentWindow, string profileDirectory, string id, string contentDirectory, string entry, bool allowNetwork)
    {
        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = CommonArguments + (allowNetwork ? OnlineArguments : OfflineArguments),
            AreBrowserExtensionsEnabled = false,
            AllowSingleSignOnUsingOSPrimaryAccount = false,

            // don't send crash dumps to Microsoft
            IsCustomCrashReportingEnabled = true,
        };
        var environment = await CoreWebView2Environment.CreateAsync(null, profileDirectory, options);
        var controller = await environment.CreateCoreWebView2ControllerAsync(parentWindow);
        var host = new string([.. id.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]) + HostSuffix;
        var sandbox = new WebSandbox(environment, controller, host, entry, allowNetwork);
        try
        {
            sandbox.LockDown(host, contentDirectory);
            return sandbox;
        }
        catch
        {
            sandbox.Dispose();
            throw;
        }
    }

    // Only for our own page. Blocked navigations raise "completed" too, those are skipped.
    public event Action<CoreWebView2NavigationCompletedEventArgs>? PageLoaded;

    public void Start()
    {
        var path = string.Join('/', _entry.Split('/').Select(Uri.EscapeDataString));
        View.Navigate($"{_origin}/{path}");
    }

    public void Dispose() => Controller.Close();

    private void LockDown(string host, string contentDirectory)
    {
        var view = View;
        Controller.DefaultBackgroundColor = Color.Black;
        Controller.AllowExternalDrop = false;

        var settings = view.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsReputationCheckingRequired = false;

        view.SetVirtualHostNameToFolderMapping(host, contentDirectory, CoreWebView2HostResourceAccessKind.DenyCors);

        view.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        view.WebResourceRequested += (_, e) =>
        {
            if (!IsRequestAllowed(e.Request.Uri))
            {
                LogBlocked("request", e.Request.Uri);
                e.Response = Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            }
        };

        view.NavigationStarting += (_, e) =>
        {
            if (!IsOwnPage(e.Uri))
            {
                e.Cancel = true;
                LogBlocked("navigation", e.Uri);
            }
            else
            {
                _ownNavigation = e.NavigationId;
            }
        };
        view.NavigationCompleted += (_, e) =>
        {
            if (e.NavigationId == _ownNavigation)
            {
                PageLoaded?.Invoke(e);
            }
        };
        view.FrameNavigationStarting += (_, e) =>
        {
            if (!IsFrameAllowed(e.Uri))
            {
                e.Cancel = true;
                LogBlocked("frame", e.Uri);
            }
        };
        view.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            LogBlocked("popup", e.Uri);
        };
        view.DownloadStarting += (_, e) =>
        {
            LogBlocked("download", e.DownloadOperation.Uri);
            e.Cancel = true;
            e.Handled = true;
        };
        view.PermissionRequested += (_, e) =>
        {
            LogBlocked("permission", e.PermissionKind.ToString());
            e.State = CoreWebView2PermissionState.Deny;
            e.SavesInProfile = false;
            e.Handled = true;
        };
        view.LaunchingExternalUriScheme += (_, e) =>
        {
            e.Cancel = true;
            LogBlocked("link to another app", e.Uri);
        };
        view.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        view.ClientCertificateRequested += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
        };
        view.ServerCertificateErrorDetected += (_, e) => e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        view.ScreenCaptureStarting += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
        };
        view.NotificationReceived += (_, e) => e.Handled = true;
        view.SaveAsUIShowing += (_, e) =>
        {
            e.Cancel = true;
            e.SuppressDefaultDialog = true;
        };
    }

    private bool IsOwnPage(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && string.Equals(uri.GetLeftPart(UriPartial.Authority), _origin, StringComparison.OrdinalIgnoreCase);

    private bool IsRequestAllowed(string address) =>
        IsOwnPage(address)
        || (_allowNetwork && Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" or "wss" or "ws" && WebAddresses.IsPublic(uri));

    private bool IsFrameAllowed(string address) =>
        address.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
        || address.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
        || address.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)
        || IsRequestAllowed(address);

    private void LogBlocked(string what, string detail)
    {
        if (_loggedBlocks++ < MaxLoggedBlocks)
        {
            Log.Info($"Blocked {what}: {(detail.Length > 120 ? detail[..120] : detail)}");
        }
    }
}

internal static class PageScripts
{
    // WebView2 can mute but has no volume or frame rate setting, so do it in the page
    public const string Setup = """
        (() => {
          // already switched off, this just hides the object
          try { delete window.chrome.webview; } catch { }

          const state = { volume: 1, interval: 0 };

          const media = HTMLMediaElement.prototype;
          const volume = Object.getOwnPropertyDescriptor(media, 'volume');
          const wanted = new WeakMap();
          const known = new Set();
          const applyMedia = element => volume.set.call(element, (wanted.get(element) ?? 1) * state.volume);
          const track = element => {
            if (!wanted.has(element)) { wanted.set(element, volume.get.call(element)); known.add(new WeakRef(element)); }
            applyMedia(element);
          };
          Object.defineProperty(media, 'volume', {
            configurable: true, enumerable: true,
            get() { return wanted.get(this) ?? volume.get.call(this); },
            set(value) { volume.set.call(this, value); track(this); wanted.set(this, Number(value)); applyMedia(this); },
          });
          const play = media.play;
          media.play = function () { track(this); return play.call(this); };
          document.addEventListener('play', e => { if (e.target instanceof HTMLMediaElement) track(e.target); }, true);

          const gains = new Map();
          const connect = AudioNode.prototype.connect;
          AudioNode.prototype.connect = function (target, ...rest) {
            if (target instanceof AudioDestinationNode && !(target.context instanceof OfflineAudioContext)) {
              let gain = gains.get(target.context);
              if (!gain) {
                gain = target.context.createGain();
                gain.gain.value = state.volume;
                connect.call(gain, target);
                gains.set(target.context, gain);
              }
              if (this !== gain) { connect.call(this, gain, ...rest); return target; }
            }
            return connect.call(this, target, ...rest);
          };

          const request = window.requestAnimationFrame.bind(window);
          const cancel = window.cancelAnimationFrame.bind(window);
          let waiting = new Map(), next = 1, last = -Infinity, running = false;
          const tick = now => {
            if (state.interval && now - last < state.interval - 1) { request(tick); return; }
            last = state.interval ? Math.max(last + state.interval, now - state.interval) : now;
            const batch = waiting;
            waiting = new Map();
            running = false;
            for (const callback of batch.values()) {
              try { callback(now); } catch (e) { reportError(e); }
            }
          };
          window.requestAnimationFrame = callback => {
            if (!state.interval && !waiting.size) return -request(callback);
            const id = next++;
            waiting.set(id, callback);
            if (!running) { running = true; request(tick); }
            return id;
          };
          window.cancelAnimationFrame = id => { if (id < 0) cancel(-id); else waiting.delete(id); };

          Object.defineProperty(window, '__wallpaper', { value: Object.freeze({
            set(volumeLevel, fps) {
              state.volume = volumeLevel;
              state.interval = fps > 0 ? 1000 / fps : 0;
              for (const ref of known) { const element = ref.deref(); if (element) applyMedia(element); else known.delete(ref); }
              for (const gain of gains.values()) gain.gain.value = volumeLevel;
            },
          }) });
        })();
        """;

    public static string Apply(WallpaperSettings settings) => string.Create(
        CultureInfo.InvariantCulture, $"window.__wallpaper?.set({settings.Volume / 100.0}, {settings.FrameRateCap})");
}
