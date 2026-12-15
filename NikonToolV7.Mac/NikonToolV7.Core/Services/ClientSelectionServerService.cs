using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AIPhotoManagerPro.Services
{
    public class ClientPickedPhoto
    {
        public string FileName { get; set; } = "";
        public string Note { get; set; } = "";
    }

    public class ClientSelectionSubmission
    {
        public string ClientName { get; set; } = "";
        public DateTime SubmittedAt { get; set; } = DateTime.Now;
        public List<ClientPickedPhoto> Picks { get; set; } = new();
    }

    public class ClientGalleryPhotoEntry
    {
        public int Index { get; set; }
        public string FileName { get; set; } = "";
        public string FullPath { get; set; } = "";
    }

    /// <summary>
    /// Máy chủ Web nội bộ (HttpListener) cho phép tạo Link gửi khách xem & tích chọn ảnh trên điện thoại/máy tính,
    /// tự động đóng dấu bản quyền nhẹ trên bản xem trước và đồng bộ danh sách ảnh khách chốt về phần mềm.
    /// </summary>
    public sealed class ClientSelectionServerService : IDisposable
    {
        private HttpListener? _listener;
        private CancellationTokenSource? _cts;
        private readonly ConcurrentDictionary<string, byte[]> _previewCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, byte[]> _thumbCache = new(StringComparer.OrdinalIgnoreCase);
        private List<ClientGalleryPhotoEntry> _photos = new();

        public bool IsRunning { get; private set; }
        public int Port { get; private set; }
        public string Token { get; private set; } = "";
        public string AlbumTitle { get; private set; } = "Chọn Ảnh Studio";
        public string WatermarkText { get; private set; } = "";
        public int PreviewMaxDim { get; private set; } = 1400;
        public string LocalUrl => $"http://localhost:{Port}/{Token}/";
        public string LanUrl => $"http://{GetLocalLanIp()}:{Port}/{Token}/";

        public event Action<ClientSelectionSubmission>? OnClientSubmitted;
        public event Action<string>? OnServerLog;

        public void Start(string sourceFolder, string albumTitle, string watermarkText, int previewMaxDim = 1400, string? fixedToken = null, int? preferredPort = null)
        {
            Stop();

            AlbumTitle = string.IsNullOrWhiteSpace(albumTitle) ? Path.GetFileName(sourceFolder) : albumTitle.Trim();
            WatermarkText = watermarkText?.Trim() ?? "";
            PreviewMaxDim = Math.Clamp(previewMaxDim, 800, 2000);
            Token = string.IsNullOrWhiteSpace(fixedToken) ? Guid.NewGuid().ToString("N").Substring(0, 8) : fixedToken;

            // Build unique list of displayable photos (prefer JPG/PNG over RAW for same base name)
            var allFiles = Directory.EnumerateFiles(sourceFolder)
                .Where(f => ImageService.IsSupportedImage(f))
                .OrderBy(f => Path.GetFileName(f) ?? "", NaturalStringComparer.Instance)
                .ToList();

            var selectedFiles = new List<string>();
            var seenBase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in allFiles.Where(p => ImageService.IsStandardImageExtension(Path.GetExtension(p))))
            {
                selectedFiles.Add(f);
                seenBase.Add(Path.GetFileNameWithoutExtension(f));
            }
            foreach (var f in allFiles.Where(p => ImageService.IsRawExtension(Path.GetExtension(p))))
            {
                string b = Path.GetFileNameWithoutExtension(f);
                if (!seenBase.Contains(b))
                    selectedFiles.Add(f);
            }

            _photos = selectedFiles
                .Select((path, idx) => new ClientGalleryPhotoEntry
                {
                    Index = idx + 1,
                    FileName = Path.GetFileName(path) ?? $"Photo_{idx + 1}.jpg",
                    FullPath = path
                })
                .ToList();

            _previewCache.Clear();
            _thumbCache.Clear();

            Port = preferredPort.HasValue && preferredPort.Value > 0 ? FindAvailablePort(preferredPort.Value) : FindAvailablePort(8787);
            _listener = new HttpListener();
            // Try wildcard binding first for LAN access; fallback to localhost if non-admin blocks '+'
            try
            {
                _listener.Prefixes.Add($"http://+:{Port}/{Token}/");
                _listener.Start();
            }
            catch
            {
                _listener.Close();
                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://127.0.0.1:{Port}/{Token}/");
                _listener.Prefixes.Add($"http://localhost:{Port}/{Token}/");
                _listener.Start();
                OnServerLog?.Invoke("Lưu ý: Chạy quyền Administrator để mở link qua WiFi/LAN cho điện thoại. Hiện đang chạy chế độ máy nội bộ (localhost).");
            }

            IsRunning = true;
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => ListenLoopAsync(_cts.Token));
        }

        public void Stop()
        {
            IsRunning = false;
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); _listener?.Close(); } catch { }
            _cts?.Dispose();
            _cts = null;
            _listener = null;
        }

        private async Task ListenLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener != null && _listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync();
                }
                catch
                {
                    break;
                }

                _ = Task.Run(() => HandleRequestAsync(ctx), ct);
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext ctx)
        {
            try
            {
                string path = ctx.Request.Url?.AbsolutePath ?? "/";
                string prefix = $"/{Token}/";
                string rel = path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    ? path.Substring(prefix.Length)
                    : path.TrimStart('/');

                if (string.IsNullOrEmpty(rel) || rel.Equals("index.html", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteTextAsync(ctx.Response, BuildGalleryHtml(), "text/html; charset=utf-8");
                    return;
                }

                if (rel.Equals("api/photos", StringComparison.OrdinalIgnoreCase))
                {
                    var payload = _photos.Select(p => new { index = p.Index, name = p.FileName }).ToList();
                    string json = JsonSerializer.Serialize(new { album = AlbumTitle, count = payload.Count, photos = payload });
                    await WriteTextAsync(ctx.Response, json, "application/json; charset=utf-8");
                    return;
                }

                if (rel.StartsWith("img/", StringComparison.OrdinalIgnoreCase))
                {
                    string fileName = Uri.UnescapeDataString(rel.Substring(4));
                    bool isThumb = string.Equals(ctx.Request.QueryString["t"], "1", StringComparison.Ordinal);
                    byte[]? jpgBytes = GetOrBuildWebJpeg(fileName, isThumb);
                    if (jpgBytes == null)
                    {
                        ctx.Response.StatusCode = 404;
                        ctx.Response.Close();
                        return;
                    }

                    ctx.Response.ContentType = "image/jpeg";
                    ctx.Response.ContentLength64 = jpgBytes.Length;
                    ctx.Response.Headers["Cache-Control"] = "public, max-age=3600";
                    await ctx.Response.OutputStream.WriteAsync(jpgBytes, 0, jpgBytes.Length);
                    ctx.Response.Close();
                    return;
                }

                if (rel.Equals("api/submit", StringComparison.OrdinalIgnoreCase) &&
                    ctx.Request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
                {
                    using var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    string body = await sr.ReadToEndAsync();
                    var submission = ParseSubmission(body);
                    OnClientSubmitted?.Invoke(submission);
                    OnServerLog?.Invoke($"Khách '{submission.ClientName}' vừa gửi chọn {submission.Picks.Count} ảnh!");

                    string respJson = JsonSerializer.Serialize(new { ok = true, count = submission.Picks.Count });
                    await WriteTextAsync(ctx.Response, respJson, "application/json; charset=utf-8");
                    return;
                }

                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
            }
            catch
            {
                try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
            }
        }

        private byte[]? GetOrBuildWebJpeg(string fileName, bool isThumb)
        {
            var cache = isThumb ? _thumbCache : _previewCache;
            if (cache.TryGetValue(fileName, out var cached))
                return cached;

            var entry = _photos.FirstOrDefault(p => p.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;

            int maxDim = isThumb ? 420 : PreviewMaxDim;
            long quality = isThumb ? 75L : 86L;

            byte[]? bytes;
            if (!isThumb && !string.IsNullOrWhiteSpace(WatermarkText))
            {
                var opt = new WatermarkOptions
                {
                    WatermarkText = WatermarkText,
                    PositionMode = 4, // DiagonalTiledGrid
                    OpacityPercent = 40,
                    ScalePercent = 100,
                    MaxDimension = maxDim,
                    JpegQuality = quality,
                    StampFileName = true
                };
                bytes = ImageService.RenderWatermarkedJpegBytes(entry.FullPath, opt);
            }
            else
            {
                bytes = ImageService.RenderResizedJpegBytes(entry.FullPath, maxDim, quality);
            }

            if (bytes != null && cache.Count < 800)
                cache.TryAdd(fileName, bytes);

            return bytes;
        }

        private static ClientSelectionSubmission ParseSubmission(string json)
        {
            var result = new ClientSelectionSubmission { SubmittedAt = DateTime.Now };
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("clientName", out var cn))
                result.ClientName = cn.GetString()?.Trim() ?? "Khách hàng";

            if (root.TryGetProperty("picks", out var picks) && picks.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in picks.EnumerateArray())
                {
                    string name = p.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    string note = p.TryGetProperty("note", out var ntEl) ? (ntEl.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        result.Picks.Add(new ClientPickedPhoto { FileName = name, Note = note });
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(result.ClientName))
                result.ClientName = "Khách hàng";

            return result;
        }

        private static async Task WriteTextAsync(HttpListenerResponse resp, string text, string contentType)
        {
            byte[] buf = Encoding.UTF8.GetBytes(text);
            resp.ContentType = contentType;
            resp.ContentLength64 = buf.Length;
            await resp.OutputStream.WriteAsync(buf, 0, buf.Length);
            resp.Close();
        }

        private static int FindAvailablePort(int startPort)
        {
            for (int p = startPort; p < startPort + 50; p++)
            {
                try
                {
                    var tcp = new TcpListener(IPAddress.Loopback, p);
                    tcp.Start();
                    tcp.Stop();
                    return p;
                }
                catch { }
            }
            return startPort;
        }

        public static string GetLocalLanIp()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.IsLoopback(ua.Address))
                        {
                            return ua.Address.ToString();
                        }
                    }
                }
            }
            catch { }
            return "127.0.0.1";
        }

        private string BuildGalleryHtml()
        {
            string safeTitle = WebUtility.HtmlEncode(AlbumTitle);
            return $@"<!DOCTYPE html>
<html lang=""vi"">
<head>
<meta charset=""utf-8""/>
<meta name=""viewport"" content=""width=device-width, initial-scale=1.0""/>
<title>{safeTitle} - Chọn Ảnh Studio</title>
<style>
  :root {{ --bg:#141518; --card:#1f2127; --border:#32353f; --gold:#d99b16; --gold2:#f4c150; --green:#2ea043; --text:#eef1f6; --muted:#9aa3b2; }}
  * {{ box-sizing:border-box; margin:0; padding:0; font-family:'Segoe UI',system-ui,sans-serif; }}
  body {{ background:var(--bg); color:var(--text); padding-bottom:84px; }}
  header {{ position:sticky; top:0; z-index:20; background:rgba(24,26,32,0.95); backdrop-filter:blur(10px); border-bottom:1px solid var(--border); padding:12px 16px; display:flex; flex-wrap:wrap; align-items:center; justify-content:space-between; gap:10px; }}
  .brand h1 {{ font-size:16px; color:var(--gold2); }}
  .brand p {{ font-size:12px; color:var(--muted); margin-top:2px; }}
  .tabs {{ display:flex; gap:8px; }}
  .tab {{ background:#2a2d36; color:var(--text); border:1px solid var(--border); padding:7px 14px; border-radius:20px; font-size:13px; cursor:pointer; }}
  .tab.active {{ background:var(--gold); color:#141518; font-weight:700; border-color:var(--gold2); }}
  .grid {{ display:grid; grid-template-columns:repeat(auto-fill, minmax(170px, 1fr)); gap:12px; padding:16px; max-width:1400px; margin:0 auto; }}
  .card {{ background:var(--card); border:2px solid var(--border); border-radius:8px; overflow:hidden; transition:0.15s; position:relative; }}
  .card.picked {{ border-color:var(--gold); box-shadow:0 0 0 1px var(--gold); }}
  .thumb-wrap {{ position:relative; aspect-ratio:3/2; background:#0d0e11; cursor:pointer; overflow:hidden; }}
  .thumb-wrap img {{ width:100%; height:100%; object-fit:cover; display:block; }}
  .pick-btn {{ position:absolute; top:8px; right:8px; width:34px; height:34px; border-radius:50%; border:1px solid rgba(255,255,255,0.3); background:rgba(0,0,0,0.65); color:#fff; font-size:17px; cursor:pointer; display:flex; align-items:center; justify-content:center; }}
  .card.picked .pick-btn {{ background:var(--gold); color:#141518; border-color:var(--gold2); font-weight:bold; }}
  .card-foot {{ padding:8px 10px; display:flex; align-items:center; justify-content:space-between; gap:6px; }}
  .fname {{ font-size:12px; font-weight:600; white-space:nowrap; overflow:hidden; text-overflow:ellipsis; }}
  .note-ind {{ font-size:11px; color:#4ec9b0; }}
  footer {{ position:fixed; bottom:0; left:0; right:0; z-index:25; background:#1c1e24; border-top:1px solid var(--border); padding:10px 16px; display:flex; align-items:center; justify-content:space-between; gap:10px; flex-wrap:wrap; }}
  .client-input {{ background:#121317; border:1px solid var(--border); color:#fff; padding:8px 12px; border-radius:6px; font-size:13px; width:200px; }}
  .btn-submit {{ background:var(--green); color:#fff; border:none; padding:10px 20px; border-radius:6px; font-size:14px; font-weight:700; cursor:pointer; }}
  .btn-submit:disabled {{ opacity:0.5; cursor:not-allowed; }}
  .modal {{ display:none; position:fixed; inset:0; z-index:50; background:rgba(0,0,0,0.94); flex-direction:column; }}
  .modal.open {{ display:flex; }}
  .modal-top {{ padding:12px 16px; display:flex; justify-content:space-between; align-items:center; border-bottom:1px solid #2b2d35; }}
  .modal-body {{ flex:1; display:flex; align-items:center; justify-content:center; position:relative; overflow:hidden; padding:12px; }}
  .modal-body img {{ max-width:100%; max-height:100%; object-fit:contain; }}
  .nav-btn {{ position:absolute; top:50%; transform:translateY(-50%); background:rgba(255,255,255,0.14); color:#fff; border:none; width:44px; height:54px; font-size:24px; border-radius:6px; cursor:pointer; }}
  .nav-prev {{ left:12px; }} .nav-next {{ right:12px; }}
  .modal-bot {{ padding:12px 16px; background:#181a20; border-top:1px solid #2b2d35; display:flex; gap:10px; align-items:center; justify-content:center; flex-wrap:wrap; }}
  .btn-pick-lg {{ background:#2a2d36; color:#fff; border:1px solid var(--border); padding:9px 18px; border-radius:6px; font-size:14px; font-weight:600; cursor:pointer; }}
  .btn-pick-lg.active {{ background:var(--gold); color:#141518; border-color:var(--gold2); }}
</style>
</head>
<body>
<header>
  <div class=""brand"">
    <h1>{safeTitle}</h1>
    <p id=""subInfo"">Đang tải danh sách ảnh...</p>
  </div>
  <div class=""tabs"">
    <button class=""tab active"" id=""tabAll"" onclick=""setTab('all')"">Tất cả (<span id=""cntAll"">0</span>)</button>
    <button class=""tab"" id=""tabPicked"" onclick=""setTab('picked')"">Đã chọn (<span id=""cntPicked"">0</span>)</button>
  </div>
</header>

<div class=""grid"" id=""grid""></div>

<footer>
  <div style=""display:flex;align-items:center;gap:10px;flex-wrap:wrap;"">
    <input class=""client-input"" id=""clientName"" placeholder=""Tên của bạn (VD: Anh Minh)...""/>
    <span id=""footerCount"" style=""font-size:13px;color:var(--gold2);font-weight:600;"">Đã chọn: 0 ảnh</span>
  </div>
  <button class=""btn-submit"" id=""btnSubmit"" onclick=""submitPicks()"">Gửi danh sách ảnh đã chọn</button>
</footer>

<div class=""modal"" id=""modal"">
  <div class=""modal-top"">
    <span id=""modalTitle"" style=""font-weight:700;font-size:14px;""></span>
    <button class=""tab"" onclick=""closeModal()"">Đóng (ESC)</button>
  </div>
  <div class=""modal-body"">
    <button class=""nav-btn nav-prev"" onclick=""stepModal(-1)"">‹</button>
    <img id=""modalImg"" src=""""/>
    <button class=""nav-btn nav-next"" onclick=""stepModal(1)"">›</button>
  </div>
  <div class=""modal-bot"">
    <button class=""btn-pick-lg"" id=""modalPickBtn"" onclick=""toggleCurrentModalPick()"">♥ Chọn ảnh này</button>
    <input class=""client-input"" id=""modalNote"" style=""width:280px;"" placeholder=""Ghi chú chỉnh sửa cho thợ (tùy chọn)..."" oninput=""saveModalNote()""/>
  </div>
</div>

<script>
let photos = [];
let picks = JSON.parse(localStorage.getItem('nikon_picks_{Token}') || '{{}}');
let currentTab = 'all';
let modalIdx = 0;

fetch('api/photos').then(r => r.json()).then(data => {{
  photos = data.photos || [];
  document.getElementById('cntAll').innerText = photos.length;
  document.getElementById('subInfo').innerText = 'Nhấn vào ảnh để phóng to • Nhấn ♥ để chọn ảnh yêu thích';
  renderGrid();
}});

function saveState() {{ localStorage.setItem('nikon_picks_{Token}', JSON.stringify(picks)); }}

function setTab(t) {{
  currentTab = t;
  document.getElementById('tabAll').classList.toggle('active', t === 'all');
  document.getElementById('tabPicked').classList.toggle('active', t === 'picked');
  renderGrid();
}}

function togglePick(name, ev) {{
  if (ev) ev.stopPropagation();
  if (picks[name] !== undefined) delete picks[name];
  else picks[name] = '';
  saveState();
  renderGrid();
}}

function renderGrid() {{
  const pickedCount = Object.keys(picks).length;
  document.getElementById('cntPicked').innerText = pickedCount;
  document.getElementById('footerCount').innerText = 'Đã chọn: ' + pickedCount + ' ảnh';
  const list = currentTab === 'picked' ? photos.filter(p => picks[p.name] !== undefined) : photos;
  const g = document.getElementById('grid');
  g.innerHTML = list.map(p => {{
    const isPicked = picks[p.name] !== undefined;
    const hasNote = isPicked && picks[p.name].trim().length > 0;
    return `<div class=""card ${{isPicked ? 'picked' : ''}}"">
      <div class=""thumb-wrap"" onclick=""openModal('${{p.name}}')"">
        <img loading=""lazy"" src=""img/${{encodeURIComponent(p.name)}}?t=1"" alt=""${{p.name}}""/>
        <button class=""pick-btn"" onclick=""togglePick('${{p.name}}', event)"">${{isPicked ? '♥' : '♡'}}</button>
      </div>
      <div class=""card-foot"">
        <span class=""fname"" title=""${{p.name}}"">${{p.name}}</span>
        ${{hasNote ? '<span class=""note-ind"">✎ Có ghi chú</span>' : ''}}
      </div>
    </div>`;
  }}).join('');
}}

function openModal(name) {{
  const list = currentTab === 'picked' ? photos.filter(p => picks[p.name] !== undefined) : photos;
  modalIdx = Math.max(0, list.findIndex(p => p.name === name));
  document.getElementById('modal').classList.add('open');
  updateModal(list);
}}

function closeModal() {{ document.getElementById('modal').classList.remove('open'); }}

function stepModal(dir) {{
  const list = currentTab === 'picked' ? photos.filter(p => picks[p.name] !== undefined) : photos;
  if (list.length === 0) return;
  modalIdx = (modalIdx + dir + list.length) % list.length;
  updateModal(list);
}}

function updateModal(list) {{
  const p = list[modalIdx];
  if (!p) return;
  document.getElementById('modalTitle').innerText = p.name + ' (' + (modalIdx + 1) + '/' + list.length + ')';
  document.getElementById('modalImg').src = 'img/' + encodeURIComponent(p.name);
  const isPicked = picks[p.name] !== undefined;
  const btn = document.getElementById('modalPickBtn');
  btn.classList.toggle('active', isPicked);
  btn.innerText = isPicked ? '♥ Đã chọn (Nhấn để bỏ)' : '♡ Chọn ảnh này';
  const noteEl = document.getElementById('modalNote');
  noteEl.value = isPicked ? picks[p.name] : '';
  noteEl.dataset.name = p.name;
}}

function toggleCurrentModalPick() {{
  const list = currentTab === 'picked' ? photos.filter(p => picks[p.name] !== undefined) : photos;
  const p = list[modalIdx];
  if (!p) return;
  togglePick(p.name);
  updateModal(list);
}}

function saveModalNote() {{
  const noteEl = document.getElementById('modalNote');
  const name = noteEl.dataset.name;
  if (!name) return;
  if (picks[name] === undefined) picks[name] = '';
  picks[name] = noteEl.value;
  saveState();
  renderGrid();
}}

document.addEventListener('keydown', e => {{
  if (!document.getElementById('modal').classList.contains('open')) return;
  if (e.key === 'Escape') closeModal();
  if (e.key === 'ArrowLeft') stepModal(-1);
  if (e.key === 'ArrowRight') stepModal(1);
}});

async function submitPicks() {{
  const names = Object.keys(picks);
  if (names.length === 0) {{ alert('Bạn chưa chọn ảnh nào!'); return; }}
  const clientName = document.getElementById('clientName').value.trim() || 'Khách hàng';
  const btn = document.getElementById('btnSubmit');
  btn.disabled = true; btn.innerText = 'Đang gửi...';
  try {{
    const res = await fetch('api/submit', {{
      method: 'POST',
      headers: {{ 'Content-Type': 'application/json' }},
      body: JSON.stringify({{ clientName, picks: names.map(n => ({{ name: n, note: picks[n] || '' }})) }})
    }});
    const data = await res.json();
    if (data.ok) alert('Đã gửi thành công ' + data.count + ' ảnh cho Studio! Cảm ơn bạn.');
  }} catch (err) {{
    alert('Không gửi được, vui lòng thử lại hoặc báo cho Studio.');
  }} finally {{
    btn.disabled = false; btn.innerText = 'Gửi danh sách ảnh đã chọn';
  }}
}}
</script>
</body>
</html>";
        }

        public void Dispose() => Stop();
    }

    // ==================== PERSISTENT LINK SESSION, URL SHORTENER & HEADLESS HOST ====================
    public class PersistentLinkSession
    {
        public string SessionId { get; set; } = "";
        public string Token { get; set; } = "";
        public string SourceFolder { get; set; } = "";
        public string AlbumTitle { get; set; } = "";
        public string WatermarkText { get; set; } = "";
        public int PreviewMaxDim { get; set; } = 1400;
        public int Port { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? ExpiresAt { get; set; } // null = Unlimited until manually deleted
        public bool EnableOnlineTunnel { get; set; }
        public string LanUrl { get; set; } = "";
        public string LocalUrl { get; set; } = "";
        public string PublicUrl { get; set; } = "";
        public string ShortUrl { get; set; } = "";
        public string StatusMessage { get; set; } = "";
        public int HostPid { get; set; }
        public int TunnelPid { get; set; }

        public bool IsExpired => ExpiresAt.HasValue && DateTime.Now >= ExpiresAt.Value;
        public string ExpiryLabel => ExpiresAt.HasValue
            ? $"Hết hạn: {ExpiresAt.Value:dd/MM/yyyy HH:mm}"
            : "Vĩnh viễn (Đến khi tự xóa)";
        public string DisplayTitle => $"{AlbumTitle} ({ExpiryLabel})";
    }

    public static class ClientLinkStore
    {
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(4) };

        public static string GetSessionsDir()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NikonStudioTool", "Links");
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static string GetSessionPath(string sessionId) => Path.Combine(GetSessionsDir(), $"{sessionId}.json");
        public static string GetPicksPath(string sessionId) => Path.Combine(GetSessionsDir(), $"{sessionId}_picks.json");

        public static void SaveSession(PersistentLinkSession session)
        {
            string json = JsonSerializer.Serialize(session, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(GetSessionPath(session.SessionId), json, Encoding.UTF8);
        }

        public static PersistentLinkSession? LoadSession(string sessionId)
        {
            string path = GetSessionPath(sessionId);
            if (!File.Exists(path)) return null;
            try
            {
                return JsonSerializer.Deserialize<PersistentLinkSession>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch { return null; }
        }

        public static List<PersistentLinkSession> LoadAllActiveSessions()
        {
            var list = new List<PersistentLinkSession>();
            foreach (var file in Directory.EnumerateFiles(GetSessionsDir(), "*.json"))
            {
                if (file.EndsWith("_picks.json", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var s = JsonSerializer.Deserialize<PersistentLinkSession>(File.ReadAllText(file, Encoding.UTF8));
                    if (s == null) continue;
                    if (s.IsExpired)
                    {
                        DeleteAndStopSession(s);
                        continue;
                    }
                    list.Add(s);
                }
                catch { }
            }
            return list.OrderByDescending(s => s.CreatedAt).ToList();
        }

        public static void SaveSubmission(string sessionId, ClientSelectionSubmission sub)
        {
            string json = JsonSerializer.Serialize(sub, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(GetPicksPath(sessionId), json, Encoding.UTF8);
        }

        public static ClientSelectionSubmission? LoadSubmission(string sessionId)
        {
            string p = GetPicksPath(sessionId);
            if (!File.Exists(p)) return null;
            try
            {
                return JsonSerializer.Deserialize<ClientSelectionSubmission>(File.ReadAllText(p, Encoding.UTF8));
            }
            catch { return null; }
        }

        public static void DeleteAndStopSession(PersistentLinkSession session)
        {
            TryKillPid(session.TunnelPid);
            TryKillPid(session.HostPid);
            try { if (File.Exists(GetSessionPath(session.SessionId))) File.Delete(GetSessionPath(session.SessionId)); } catch { }
            try { if (File.Exists(GetPicksPath(session.SessionId))) File.Delete(GetPicksPath(session.SessionId)); } catch { }
        }

        public static bool IsProcessAlive(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                var p = Process.GetProcessById(pid);
                return !p.HasExited;
            }
            catch { return false; }
        }

        private static void TryKillPid(int pid)
        {
            if (pid <= 0) return;
            try
            {
                var p = Process.GetProcessById(pid);
                if (!p.HasExited) p.Kill(entireProcessTree: true);
            }
            catch { }
        }

        public static string? FindCloudflaredExe()
        {
            string local1 = Path.Combine(AppContext.BaseDirectory, "cloudflared.exe");
            if (File.Exists(local1)) return local1;
            string local2 = Path.Combine(AppContext.BaseDirectory, "tools", "cloudflared.exe");
            if (File.Exists(local2)) return local2;
            string pf64 = @"C:\Program Files\cloudflared\cloudflared.exe";
            if (File.Exists(pf64)) return pf64;
            string pf86 = @"C:\Program Files (x86)\cloudflared\cloudflared.exe";
            if (File.Exists(pf86)) return pf86;

            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (var dir in pathEnv.Split(';'))
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    string cand = Path.Combine(dir.Trim(), "cloudflared.exe");
                    if (File.Exists(cand)) return cand;
                }
            }
            return null;
        }

        public static async Task<string?> ShortenUrlAsync(string longUrl)
        {
            if (string.IsNullOrWhiteSpace(longUrl) || !longUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return null;

            string encoded = Uri.EscapeDataString(longUrl);

            // Provider 1: is.gd
            try
            {
                string resp = (await _http.GetStringAsync($"https://is.gd/create.php?format=simple&url={encoded}")).Trim();
                if (resp.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return resp;
            }
            catch { }

            // Provider 2: tinyurl.com fallback
            try
            {
                string resp = (await _http.GetStringAsync($"https://tinyurl.com/api-create.php?url={encoded}")).Trim();
                if (resp.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return resp;
            }
            catch { }

            return null;
        }

        public static int LaunchBackgroundHost(string sessionId)
        {
            string? exePath = Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrEmpty(exePath)) return 0;

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--serve-link \"{sessionId}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            var p = Process.Start(psi);
            return p?.Id ?? 0;
        }
    }

    public static class ClientLinkHostRunner
    {
        public static async Task RunHeadlessAsync(string sessionId)
        {
            var session = ClientLinkStore.LoadSession(sessionId);
            if (session == null || session.IsExpired || !Directory.Exists(session.SourceFolder))
                return;

            using var server = new ClientSelectionServerService();
            server.OnClientSubmitted += sub => ClientLinkStore.SaveSubmission(sessionId, sub);
            server.Start(session.SourceFolder, session.AlbumTitle, session.WatermarkText, session.PreviewMaxDim, session.Token, session.Port);

            session.HostPid = Environment.ProcessId;
            session.Port = server.Port;
            session.LanUrl = server.LanUrl;
            session.LocalUrl = server.LocalUrl;
            session.StatusMessage = $"Đang chạy ngầm tại cổng {server.Port}.";
            ClientLinkStore.SaveSession(session);

            Process? tunnelProc = null;
            if (session.EnableOnlineTunnel)
            {
                string? cfExe = ClientLinkStore.FindCloudflaredExe();
                if (cfExe != null)
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = cfExe,
                        Arguments = $"tunnel --url http://127.0.0.1:{server.Port} --protocol http2 --no-autoupdate",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };
                    tunnelProc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                    var urlRegex = new Regex(@"https://[a-zA-Z0-9\-]+\.trycloudflare\.com", RegexOptions.Compiled);
                    bool urlCaptured = false;

                    DataReceivedEventHandler onLine = async (_, ev) =>
                    {
                        if (string.IsNullOrEmpty(ev.Data) || urlCaptured) return;
                        var m = urlRegex.Match(ev.Data);
                        if (m.Success)
                        {
                            urlCaptured = true;
                            string pub = $"{m.Value}/{session.Token}/";
                            // Save PublicUrl immediately (in ~3-4s) before calling URL shortener!
                            session.PublicUrl = pub;
                            session.StatusMessage = "Đã có Link Online! Đang rút gọn link...";
                            ClientLinkStore.SaveSession(session);

                            string? shortLink = await ClientLinkStore.ShortenUrlAsync(pub);
                            session.ShortUrl = shortLink ?? "";
                            session.StatusMessage = string.IsNullOrEmpty(shortLink)
                                ? "Link Online đã sẵn sàng (chạy ngầm kể cả khi tắt phần mềm)."
                                : "Link Online & Rút gọn đã sẵn sàng (chạy ngầm kể cả khi tắt phần mềm).";
                            ClientLinkStore.SaveSession(session);
                        }
                    };

                    tunnelProc.OutputDataReceived += onLine;
                    tunnelProc.ErrorDataReceived += onLine;
                    tunnelProc.Start();
                    tunnelProc.BeginOutputReadLine();
                    tunnelProc.BeginErrorReadLine();
                    session.TunnelPid = tunnelProc.Id;
                    ClientLinkStore.SaveSession(session);
                }
            }

            // Keep alive until expired or session file is deleted by user
            while (true)
            {
                await Task.Delay(2000);
                var latest = ClientLinkStore.LoadSession(sessionId);
                if (latest == null || latest.IsExpired)
                    break;
            }

            try
            {
                if (tunnelProc != null && !tunnelProc.HasExited)
                    tunnelProc.Kill(entireProcessTree: true);
            }
            catch { }
            server.Stop();
        }
    }

    // ==================== WEBSITE UPLOAD & 24/7 SYNC SERVICE (CÁCH 1) ====================
    public class WebProofingAlbumSession
    {
        public string AlbumId { get; set; } = "";
        public string Secret { get; set; } = "";
        public string WebBaseUrl { get; set; } = "";
        public string DriveScriptUrl { get; set; } = "";
        public string DriveFolderId { get; set; } = "";
        public string ShareUrl { get; set; } = "";
        public string ShortUrl { get; set; } = "";
        public string AlbumTitle { get; set; } = "";
        public string SourceFolder { get; set; } = "";
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? ExpiresAt { get; set; }

        public bool IsExpired => ExpiresAt.HasValue && DateTime.Now >= ExpiresAt.Value;
        public string ExpiryLabel => ExpiresAt.HasValue
            ? $"Hạn: {ExpiresAt.Value:dd/MM/yyyy HH:mm}"
            : "Vĩnh viễn (Đến khi xóa)";
        public string DisplayUrl => !string.IsNullOrWhiteSpace(ShortUrl) ? ShortUrl : ShareUrl;
        public string DisplayTitle => $"{AlbumTitle} [{ExpiryLabel}]";
    }

    public static class WebProofingClientService
    {
        public const string DefaultWebBaseUrl = "https://rolieu.io.vn/web_chon_anh/";
        public const string DefaultDriveScriptUrl = "https://script.google.com/macros/s/AKfycbwMTMj_CgRpbiQ6Vzc_gCq3HWbyMx9s-vjAplkPCJo2JZXpy7wJQzopnywBOGCo6XaJNw/exec";

        private static readonly HttpClient _webHttp = new() { Timeout = TimeSpan.FromSeconds(45) };

        public static string GetConfigPath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NikonStudioTool");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "web_proofing_url.txt");
        }

        public static string GetSavedWebBaseUrl() => DefaultWebBaseUrl;

        public static void SaveWebBaseUrl(string url) { }

        public static string GetSavedDriveScriptUrl() => DefaultDriveScriptUrl;

        public static void SaveDriveScriptUrl(string url) { }

        private static string EnsureTrailingSlash(string url)
            => url.EndsWith("index.php", StringComparison.OrdinalIgnoreCase)
                ? url
                : (url.EndsWith("/") ? url : url + "/");

        private static string GetWebSessionsDir()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NikonStudioTool", "WebLinks");
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static void SaveWebSession(WebProofingAlbumSession s)
        {
            string json = JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(GetWebSessionsDir(), $"{s.AlbumId}.json"), json, Encoding.UTF8);
        }

        public static void DeleteLocalWebSession(string albumId)
        {
            string p = Path.Combine(GetWebSessionsDir(), $"{albumId}.json");
            try { if (File.Exists(p)) File.Delete(p); } catch { }
        }

        public static List<WebProofingAlbumSession> LoadAllWebSessions()
        {
            var list = new List<WebProofingAlbumSession>();
            foreach (var f in Directory.EnumerateFiles(GetWebSessionsDir(), "*.json"))
            {
                try
                {
                    var s = JsonSerializer.Deserialize<WebProofingAlbumSession>(File.ReadAllText(f, Encoding.UTF8));
                    if (s == null) continue;
                    if (s.IsExpired)
                    {
                        try { File.Delete(f); } catch { }
                        continue;
                    }
                    list.Add(s);
                }
                catch { }
            }
            return list.OrderByDescending(s => s.CreatedAt).ToList();
        }

        public static async Task<WebProofingAlbumSession> CreateAndUploadAlbumAsync(
            string webBaseUrl,
            string? driveScriptUrl,
            string sourceFolder,
            string albumTitle,
            string watermarkText,
            int maxDim,
            int expiryHours,
            bool autoShorten,
            IProgress<(int Done, int Total, string FileName)>? progress,
            CancellationToken ct)
        {
            string baseUrl = EnsureTrailingSlash(webBaseUrl.Trim());
            SaveWebBaseUrl(baseUrl);
            string scriptUrl = (driveScriptUrl ?? "").Trim();
            SaveDriveScriptUrl(scriptUrl);
            expiryHours = Math.Clamp(expiryHours <= 0 ? 168 : expiryHours, 1, 168);

            // 1. Create Album on Web
            string createEndpoint = baseUrl.Contains("?") ? $"{baseUrl}&api=create" : $"{baseUrl}?api=create";
            string createPayload = JsonSerializer.Serialize(new
            {
                title = string.IsNullOrWhiteSpace(albumTitle) ? Path.GetFileName(sourceFolder) : albumTitle.Trim(),
                expiry_hours = expiryHours
            });

            using var createResp = await _webHttp.PostAsync(
                createEndpoint,
                new StringContent(createPayload, Encoding.UTF8, "application/json"),
                ct);

            string createBody = await createResp.Content.ReadAsStringAsync(ct);
            if (!createResp.IsSuccessStatusCode)
                throw new Exception($"Website trả về lỗi {(int)createResp.StatusCode}: {createBody}");

            using var doc = JsonDocument.Parse(createBody);
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
                throw new Exception($"Không tạo được Album trên Web: {createBody}");

            string albumId = root.GetProperty("id").GetString() ?? "";
            string secret = root.GetProperty("secret").GetString() ?? "";
            string shareUrl = root.GetProperty("share_url").GetString() ?? $"{baseUrl}?id={albumId}";
            long expUnix = root.TryGetProperty("expires_at", out var expEl) ? expEl.GetInt64() : 0;

            var session = new WebProofingAlbumSession
            {
                AlbumId = albumId,
                Secret = secret,
                WebBaseUrl = baseUrl,
                DriveScriptUrl = scriptUrl,
                ShareUrl = shareUrl,
                AlbumTitle = string.IsNullOrWhiteSpace(albumTitle) ? Path.GetFileName(sourceFolder) : albumTitle.Trim(),
                SourceFolder = sourceFolder,
                CreatedAt = DateTime.Now,
                ExpiresAt = expUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(expUnix).LocalDateTime : null
            };

            // 2. Collect unique displayable photos
            var allFiles = Directory.EnumerateFiles(sourceFolder)
                .Where(f => ImageService.IsSupportedImage(f))
                .OrderBy(f => Path.GetFileName(f) ?? "", NaturalStringComparer.Instance)
                .ToList();

            var toUpload = new List<string>();
            var seenBase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in allFiles.Where(p => ImageService.IsStandardImageExtension(Path.GetExtension(p))))
            {
                toUpload.Add(f);
                seenBase.Add(Path.GetFileNameWithoutExtension(f));
            }
            foreach (var f in allFiles.Where(p => ImageService.IsRawExtension(Path.GetExtension(p))))
            {
                string b = Path.GetFileNameWithoutExtension(f);
                if (!seenBase.Contains(b)) toUpload.Add(f);
            }

            // 3. Render lightweight watermarked JPEGs & upload either to Google Drive (0 MB on host) or directly to host
            int done = 0;
            int total = toUpload.Count;

            if (!string.IsNullOrEmpty(scriptUrl))
            {
                // Create folder on Admin's Google Drive via Apps Script
                string folderPayload = JsonSerializer.Serialize(new
                {
                    action = "create_folder",
                    title = session.AlbumTitle
                });
                using var fResp = await _webHttp.PostAsync(scriptUrl, new StringContent(folderPayload, Encoding.UTF8, "application/json"), ct);
                string fBody = await fResp.Content.ReadAsStringAsync(ct);
                using var fDoc = JsonDocument.Parse(fBody);
                if (!fDoc.RootElement.TryGetProperty("ok", out var fOk) || !fOk.GetBoolean())
                    throw new Exception($"Không tạo được thư mục trên Google Drive: {fBody}");

                string driveFolderId = fDoc.RootElement.GetProperty("folderId").GetString() ?? "";
                session.DriveFolderId = driveFolderId;

                var uploadedList = new ConcurrentBag<(int Order, string Name, string DriveId)>();
                using var sem = new SemaphoreSlim(3);
                var indexed = toUpload.Select((path, i) => (Path: path, Order: i)).ToList();

                var driveTasks = indexed.Select(async item =>
                {
                    await sem.WaitAsync(ct);
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        string fileName = Path.GetFileName(item.Path);
                        byte[]? jpgBytes = await Task.Run(() => BuildWebPreviewJpeg(item.Path, watermarkText, maxDim), ct);
                        if (jpgBytes != null && jpgBytes.Length > 0)
                        {
                            string upPayload = JsonSerializer.Serialize(new
                            {
                                action = "upload_photo",
                                folderId = driveFolderId,
                                fileName = fileName,
                                base64Data = Convert.ToBase64String(jpgBytes)
                            });
                            using var uResp = await _webHttp.PostAsync(scriptUrl, new StringContent(upPayload, Encoding.UTF8, "application/json"), ct);
                            string uBody = await uResp.Content.ReadAsStringAsync(ct);
                            using var uDoc = JsonDocument.Parse(uBody);
                            if (uDoc.RootElement.TryGetProperty("ok", out var uOk) && uOk.GetBoolean())
                            {
                                string fid = uDoc.RootElement.GetProperty("fileId").GetString() ?? "";
                                if (!string.IsNullOrEmpty(fid))
                                    uploadedList.Add((item.Order, fileName, fid));
                            }
                        }

                        int cur = Interlocked.Increment(ref done);
                        progress?.Report((cur, total, fileName));
                    }
                    finally
                    {
                        sem.Release();
                    }
                }).ToList();

                await Task.WhenAll(driveTasks);

                // Register lightweight {name, drive_id} JSON list on hosting (0 MB image storage on host!)
                string regUrl = baseUrl.Contains("?") ? $"{baseUrl}&api=register_photos" : $"{baseUrl}?api=register_photos";
                var orderedPhotos = uploadedList
                    .OrderBy(x => x.Order)
                    .Select(x => new { name = x.Name, drive_id = x.DriveId })
                    .ToList();

                string regPayload = JsonSerializer.Serialize(new
                {
                    id = albumId,
                    secret = secret,
                    drive_folder_id = driveFolderId,
                    photos = orderedPhotos
                });
                using var regResp = await _webHttp.PostAsync(regUrl, new StringContent(regPayload, Encoding.UTF8, "application/json"), ct);
                regResp.EnsureSuccessStatusCode();
            }
            else
            {
                string uploadEndpoint = baseUrl.Contains("?") ? $"{baseUrl}&api=upload" : $"{baseUrl}?api=upload";
                using var sem = new SemaphoreSlim(4);

                var tasks = toUpload.Select(async filePath =>
                {
                    await sem.WaitAsync(ct);
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        string fileName = Path.GetFileName(filePath);
                        byte[]? jpgBytes = await Task.Run(() => BuildWebPreviewJpeg(filePath, watermarkText, maxDim), ct);
                        if (jpgBytes != null && jpgBytes.Length > 0)
                        {
                            using var form = new MultipartFormDataContent();
                            form.Add(new StringContent(albumId), "id");
                            form.Add(new StringContent(secret), "secret");
                            form.Add(new StringContent(fileName), "filename");
                            var fileContent = new ByteArrayContent(jpgBytes);
                            fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
                            form.Add(fileContent, "file", Path.GetFileNameWithoutExtension(fileName) + ".jpg");

                            using var upResp = await _webHttp.PostAsync(uploadEndpoint, form, ct);
                            upResp.EnsureSuccessStatusCode();
                        }

                        int cur = Interlocked.Increment(ref done);
                        progress?.Report((cur, total, fileName));
                    }
                    finally
                    {
                        sem.Release();
                    }
                }).ToList();

                await Task.WhenAll(tasks);
            }

            if (autoShorten)
            {
                session.ShortUrl = await ClientLinkStore.ShortenUrlAsync(session.ShareUrl) ?? "";
            }

            SaveWebSession(session);
            return session;
        }

        private static byte[]? BuildWebPreviewJpeg(string filePath, string watermarkText, int maxDim)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(watermarkText))
                {
                    var opt = new WatermarkOptions
                    {
                        WatermarkText = watermarkText,
                        PositionMode = 4,
                        OpacityPercent = 40,
                        ScalePercent = 100,
                        MaxDimension = maxDim,
                        JpegQuality = 82,
                        StampFileName = true
                    };
                    return ImageService.RenderWatermarkedJpegBytes(filePath, opt);
                }
                else
                {
                    return ImageService.RenderResizedJpegBytes(filePath, maxDim, 82L);
                }
            }
            catch
            {
                return null;
            }
        }

        public static async Task<(bool HasPicks, string ClientName, string SubmittedAt, List<ClientPickedPhoto> Picks)> FetchClientPicksAsync(WebProofingAlbumSession session)
        {
            string url = session.WebBaseUrl.Contains("?")
                ? $"{session.WebBaseUrl}&api=picks&id={Uri.EscapeDataString(session.AlbumId)}&secret={Uri.EscapeDataString(session.Secret)}"
                : $"{session.WebBaseUrl}?api=picks&id={Uri.EscapeDataString(session.AlbumId)}&secret={Uri.EscapeDataString(session.Secret)}";

            string json = await _webHttp.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            bool hasPicks = root.TryGetProperty("has_picks", out var hp) && hp.GetBoolean();
            string clientName = root.TryGetProperty("clientName", out var cn) ? (cn.GetString() ?? "Khách hàng") : "Khách hàng";
            string submittedAt = root.TryGetProperty("submittedAt", out var sa) ? (sa.GetString() ?? "") : "";

            var list = new List<ClientPickedPhoto>();
            if (root.TryGetProperty("picks", out var picksEl) && picksEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in picksEl.EnumerateArray())
                {
                    string name = p.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    string note = p.TryGetProperty("note", out var ntEl) ? (ntEl.GetString() ?? "") : "";
                    if (!string.IsNullOrWhiteSpace(name))
                        list.Add(new ClientPickedPhoto { FileName = name, Note = note });
                }
            }

            return (hasPicks, clientName, submittedAt, list);
        }

        public static async Task DeleteAlbumOnWebAsync(WebProofingAlbumSession session)
        {
            try
            {
                string delUrl = session.WebBaseUrl.Contains("?")
                    ? $"{session.WebBaseUrl}&api=delete"
                    : $"{session.WebBaseUrl}?api=delete";

                string payload = JsonSerializer.Serialize(new { id = session.AlbumId, secret = session.Secret });
                await _webHttp.PostAsync(delUrl, new StringContent(payload, Encoding.UTF8, "application/json"));
            }
            catch { }

            if (!string.IsNullOrEmpty(session.DriveScriptUrl) && !string.IsNullOrEmpty(session.DriveFolderId))
            {
                try
                {
                    string drvPayload = JsonSerializer.Serialize(new { action = "delete_folder", folderId = session.DriveFolderId });
                    await _webHttp.PostAsync(session.DriveScriptUrl, new StringContent(drvPayload, Encoding.UTF8, "application/json"));
                }
                catch { }
            }

            DeleteLocalWebSession(session.AlbumId);
        }
    }
}
