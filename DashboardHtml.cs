namespace LocalPrintBridge
{
    /// <summary>
    /// Nội dung Mini Local Web Dashboard nhúng trực tiếp để chạy single-file không cần wwwroot hay CDN.
    /// </summary>
    public static class DashboardHtml
    {
        public const string Content = """
<!DOCTYPE html>
<html lang="vi">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>WebPOS Print Bridge — Bảng điều khiển</title>
<style>
* { box-sizing: border-box; }
body { margin: 0; font-family: "Segoe UI", Arial, sans-serif; background: #f3f5f8; color: #1f2937; font-size: 14px; }
header { background: #1e3a5f; color: #fff; padding: 16px 24px; display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 12px; }
header h1 { margin: 0; font-size: 18px; font-weight: 600; }
main { max-width: 1100px; margin: 0 auto; padding: 20px; display: grid; gap: 16px; }
.card { background: #fff; border: 1px solid #e2e8f0; border-radius: 8px; padding: 16px; box-shadow: 0 1px 2px rgba(0,0,0,.04); }
.card h2 { margin: 0 0 12px; font-size: 15px; color: #1e3a5f; border-bottom: 1px solid #edf2f7; padding-bottom: 8px; }
.grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(170px, 1fr)); gap: 12px; }
.stat { background: #f8fafc; border: 1px solid #edf2f7; border-radius: 6px; padding: 10px 12px; }
.stat .label { color: #64748b; font-size: 12px; margin-bottom: 4px; }
.stat .value { font-size: 16px; font-weight: 600; }
.badge { display: inline-block; padding: 2px 10px; border-radius: 999px; font-size: 12px; font-weight: 600; }
.badge.green { background: #dcfce7; color: #166534; }
.badge.yellow { background: #fef9c3; color: #854d0e; }
.badge.gray { background: #e2e8f0; color: #475569; }
.badge.red { background: #fee2e2; color: #991b1b; }
.row { display: flex; align-items: center; gap: 10px; padding: 8px 0; border-bottom: 1px dashed #e2e8f0; }
.row:last-child { border-bottom: none; }
.grow { flex: 1 1 auto; min-width: 0; word-break: break-word; }
.muted { color: #64748b; font-size: 13px; }
button { background: #1e3a5f; color: #fff; border: none; border-radius: 6px; padding: 8px 14px; font-size: 13px; cursor: pointer; }
button:hover { background: #274b76; }
button:disabled { opacity: .6; cursor: not-allowed; }
button.secondary { background: #e2e8f0; color: #1f2937; }
button.secondary:hover { background: #cbd5e1; }
button.small { padding: 5px 10px; font-size: 12px; }
input, select { border: 1px solid #cbd5e1; border-radius: 6px; padding: 7px 9px; font-size: 13px; width: 100%; background: #fff; }
label { display: block; font-size: 12px; color: #475569; margin-bottom: 4px; }
.field { margin-bottom: 10px; }
.form-row { display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: 12px; }
.banner { padding: 10px 14px; border-radius: 6px; margin-bottom: 12px; font-size: 13px; display: none; }
.banner.ok { background: #dcfce7; color: #166534; display: block; }
.banner.err { background: #fee2e2; color: #991b1b; display: block; }
.banner.warn { background: #fef9c3; color: #854d0e; }
pre.logs { background: #0f172a; color: #e2e8f0; border-radius: 6px; padding: 12px; font-size: 12px; max-height: 320px; overflow: auto; white-space: pre-wrap; margin: 10px 0 0; }
.actions { display: flex; gap: 8px; flex-wrap: wrap; }
</style>
</head>
<body>
<header>
  <h1>WebPOS Print Bridge — Bảng điều khiển</h1>
  <span id="global-status" class="badge gray">Đang tải...</span>
</header>
<main>
  <div id="notify-banner" class="banner"></div>

  <section class="card">
    <h2>Trạng thái tổng quan</h2>
    <div class="grid">
      <div class="stat"><div class="label">Phiên bản</div><div class="value" id="h-version">-</div></div>
      <div class="stat"><div class="label">Cổng Local API</div><div class="value" id="h-port">-</div></div>
      <div class="stat"><div class="label">Cloud</div><div class="value"><span id="h-cloud" class="badge gray">-</span></div></div>
      <div class="stat"><div class="label">Hàng đợi đang hoạt động</div><div class="value" id="h-active">-</div></div>
      <div class="stat"><div class="label">Job đã cache</div><div class="value" id="h-cached">-</div></div>
      <div class="stat"><div class="label">Dead-Letter Queue</div><div class="value" id="h-dlq">-</div></div>
    </div>
  </section>

  <section class="card">
    <h2>Máy in USB &amp; Quét máy in LAN</h2>
    <div class="actions" style="margin-bottom:10px;">
      <button id="btn-discover">Quét máy in LAN</button>
      <button id="btn-refresh-printers" class="secondary">Tải lại máy in USB</button>
    </div>
    <div id="usb-printers"></div>
    <div style="margin-top:12px;">
      <div class="muted" style="margin-bottom:4px;">Kết quả quét LAN:</div>
      <div id="lan-printers"></div>
    </div>
  </section>

  <section class="card">
    <h2>Trạng thái máy in &amp; Circuit Breaker</h2>
    <div class="form-row">
      <div class="field">
        <label for="st-type">Loại máy in</label>
        <select id="st-type">
          <option value="LAN">LAN</option>
          <option value="USB">USB</option>
        </select>
      </div>
      <div class="field">
        <label for="st-target">Target</label>
        <input id="st-target" type="text" placeholder="192.168.1.50:9100 hoặc tên máy in USB">
      </div>
    </div>
    <div class="actions" style="margin-bottom:10px;">
      <button id="btn-check-status">Kiểm tra trạng thái</button>
    </div>
    <div id="status-result"></div>
    <div class="muted" style="margin: 12px 0 4px;">Circuit Breaker:</div>
    <div class="actions" style="margin-bottom:6px;">
      <button id="btn-refresh-circuits" class="secondary small">Tải lại mạch</button>
      <button id="btn-reset-all-circuits" class="secondary small">Reset toàn bộ</button>
    </div>
    <div id="circuit-list"></div>
  </section>

  <section class="card">
    <h2>Hàng đợi Bill lỗi (DLQ)</h2>
    <div class="form-row">
      <div class="field">
        <label for="dlq-target">Máy in đích thay thế (tùy chọn)</label>
        <input id="dlq-target" type="text" placeholder="Để trống để in lại trên máy in gốc">
      </div>
    </div>
    <div class="actions" style="margin-bottom:10px;">
      <button id="btn-refresh-dlq">Tải lại</button>
    </div>
    <div id="dlq-list"></div>
  </section>

  <section class="card">
    <h2>Cổng COM &amp; Thẻ rung (Pager)</h2>
    <div id="serial-list"></div>
    <div class="form-row" style="margin-top:12px;">
      <div class="field">
        <label for="pager-id">PagerId</label>
        <input id="pager-id" type="number" min="1" value="1">
      </div>
      <div class="field">
        <label for="pager-com">Cổng COM</label>
        <select id="pager-com"></select>
      </div>
    </div>
    <div class="field">
      <label for="pager-b64">Base64Command</label>
      <input id="pager-b64" type="text" placeholder="Chuỗi lệnh Base64 ví dụ: AAECAw==">
    </div>
    <div class="actions">
      <button id="btn-ring">Rung thử</button>
      <button id="btn-refresh-serial" class="secondary">Tải lại cổng COM</button>
    </div>
  </section>

  <section class="card">
    <h2>Cấu hình hệ thống</h2>
    <div id="restart-warning" class="banner warn">Đã lưu cấu hình. Thay đổi cổng (Port) cần khởi động lại ứng dụng để có hiệu lực.</div>
    <div class="form-row">
      <div class="field">
        <label for="cfg-port">Port</label>
        <input id="cfg-port" type="number" min="1024" max="65535">
      </div>
      <div class="field">
        <label for="cfg-ws">CloudWsUrl</label>
        <input id="cfg-ws" type="text">
      </div>
    </div>
    <div class="field">
      <label for="cfg-token">BranchToken</label>
      <input id="cfg-token" type="text" autocomplete="off">
    </div>
    <div class="form-row">
      <div class="field">
        <label for="cfg-timeout">ConnectTimeoutMs</label>
        <input id="cfg-timeout" type="number" min="1">
      </div>
      <div class="field">
        <label for="cfg-retries">MaxRetries</label>
        <input id="cfg-retries" type="number" min="1">
      </div>
      <div class="field">
        <label for="cfg-mininterval">MinIntervalMs (Pager)</label>
        <input id="cfg-mininterval" type="number" min="0" max="2000">
      </div>
      <div class="field">
        <label for="cfg-retention">RetentionDays</label>
        <input id="cfg-retention" type="number" min="1">
      </div>
    </div>
    <div class="actions">
      <button id="btn-save-config">Lưu &amp; Áp dụng nóng</button>
      <button id="btn-refresh-config" class="secondary">Tải lại cấu hình</button>
    </div>
  </section>

  <section class="card">
    <h2>Log gần nhất</h2>
    <div class="form-row">
      <div class="field">
        <label for="log-prefix">Loại log</label>
        <select id="log-prefix">
          <option value="CloudLog">CloudLog</option>
          <option value="QueueError">QueueError</option>
          <option value="ErrorLog">ErrorLog</option>
          <option value="PagerLog">PagerLog</option>
          <option value="PagerErrorLog">PagerErrorLog</option>
        </select>
      </div>
    </div>
    <div class="actions">
      <button id="btn-load-logs">Tải log</button>
    </div>
    <pre id="log-content" class="logs">Chưa tải log.</pre>
  </section>
</main>
<script>
const $ = (id) => document.getElementById(id);

function showNotify(message, type) {
  const banner = $('notify-banner');
  banner.textContent = message;
  banner.className = 'banner ' + (type || 'ok');
  setTimeout(() => { if (banner.textContent === message) banner.className = 'banner'; }, 6000);
}

async function apiFetch(url, options = {}, retried = false) {
  const opts = Object.assign({}, options);
  const headers = new Headers(opts.headers || {});
  const savedKey = sessionStorage.getItem('bridgeKey');
  if (savedKey) headers.set('X-Bridge-Key', savedKey);
  opts.headers = headers;

  const res = await fetch(url, opts);
  if (res.status === 401 && !retried) {
    const entered = window.prompt('Nhập X-Bridge-Key để tiếp tục:');
    if (entered) {
      sessionStorage.setItem('bridgeKey', entered);
      return apiFetch(url, options, true);
    }
  }
  return res;
}

function el(tag, text, className) {
  const node = document.createElement(tag);
  if (text !== null && text !== undefined) node.textContent = text;
  if (className) node.className = className;
  return node;
}

async function loadHealth() {
  const badge = $('h-cloud');
  try {
    const res = await apiFetch('/api/health');
    if (!res.ok) throw new Error('HTTP ' + res.status);
    const data = await res.json();

    $('h-version').textContent = data.version || '-';
    $('h-port').textContent = data.port != null ? String(data.port) : '-';
    if (data.cloud && data.cloud.connected) {
      badge.textContent = 'Đã kết nối';
      badge.className = 'badge green';
    } else if (data.cloud && data.cloud.configured) {
      badge.textContent = 'Chưa kết nối';
      badge.className = 'badge yellow';
    } else {
      badge.textContent = 'Chưa cấu hình';
      badge.className = 'badge gray';
    }
    $('h-active').textContent = data.queues && data.queues.activePrinters != null ? String(data.queues.activePrinters) : '-';
    $('h-cached').textContent = data.queues && data.queues.cachedJobs != null ? String(data.queues.cachedJobs) : '-';
    $('h-dlq').textContent = data.queues && data.queues.deadLetterCount != null ? String(data.queues.deadLetterCount) : '-';

    const globalStatus = $('global-status');
    globalStatus.textContent = 'Đang chạy';
    globalStatus.className = 'badge green';
  } catch (e) {
    badge.textContent = 'Mất kết nối API';
    badge.className = 'badge gray';
    const globalStatus = $('global-status');
    globalStatus.textContent = 'Lỗi kết nối';
    globalStatus.className = 'badge red';
  }
}

async function loadPrinters() {
  const box = $('usb-printers');
  box.innerHTML = '';
  try {
    const res = await apiFetch('/api/printers');
    if (!res.ok) throw new Error('HTTP ' + res.status);
    const printers = await res.json();
    if (!Array.isArray(printers) || printers.length === 0) {
      box.appendChild(el('div', 'Không có máy in USB nào được cài đặt.', 'muted'));
      return;
    }
    printers.forEach((name) => {
      const row = el('div', null, 'row');
      row.appendChild(el('span', name, 'grow'));
      const btn = el('button', 'In thử', 'secondary small');
      btn.addEventListener('click', () => testPrint('USB', name, btn));
      row.appendChild(btn);
      box.appendChild(row);
    });
  } catch (e) {
    box.appendChild(el('div', 'Lỗi tải danh sách máy in: ' + e.message, 'muted'));
  }
}

async function discoverPrinters() {
  const btn = $('btn-discover');
  const box = $('lan-printers');
  btn.disabled = true;
  btn.textContent = 'Đang quét...';
  box.innerHTML = '';
  try {
    const res = await apiFetch('/api/printers/discover');
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || ('HTTP ' + res.status));
    const list = data.printers || [];
    if (list.length === 0) {
      box.appendChild(el('div', 'Không tìm thấy máy in LAN nào trong các subnet nội bộ.', 'muted'));
    } else {
      list.forEach((p) => {
        const target = p.ip + ':' + p.port;
        const row = el('div', null, 'row');
        row.appendChild(el('span', target + ' (' + p.latencyMs + ' ms)', 'grow'));
        const b = el('button', 'In thử', 'secondary small');
        b.addEventListener('click', () => testPrint('LAN', target, b));
        row.appendChild(b);
        box.appendChild(row);
      });
    }
  } catch (e) {
    box.appendChild(el('div', 'Lỗi quét máy in: ' + e.message, 'muted'));
  } finally {
    btn.disabled = false;
    btn.textContent = 'Quét máy in LAN';
  }
}

async function testPrint(type, target, btn) {
  if (btn) btn.disabled = true;
  try {
    const res = await apiFetch('/api/printers/test', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ type: type, target: target })
    });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || ('HTTP ' + res.status));
    showNotify('Đã gửi lệnh in thử tới ' + target, 'ok');
  } catch (e) {
    showNotify('Lỗi in thử: ' + e.message, 'err');
  } finally {
    if (btn) btn.disabled = false;
  }
}

async function loadSerialPorts() {
  const box = $('serial-list');
  const sel = $('pager-com');
  box.innerHTML = '';
  sel.innerHTML = '';
  const autoOpt = document.createElement('option');
  autoOpt.value = '';
  autoOpt.textContent = 'Tự động nhận diện';
  sel.appendChild(autoOpt);

  try {
    const res = await apiFetch('/api/serial-ports');
    if (!res.ok) throw new Error('HTTP ' + res.status);
    const data = await res.json();
    const ports = data.ports || [];
    const details = data.details || [];

    if (details.length > 0) {
      details.forEach((p) => {
        const row = el('div', null, 'row');
        let label = (p.portName || '');
        if (p.friendlyName && p.friendlyName !== p.portName) label += ' — ' + p.friendlyName;
        if (p.hardwareId) label += ' [' + p.hardwareId + ']';
        row.appendChild(el('span', label, 'grow'));
        if (p.isLikelyPager === true) row.appendChild(el('span', 'Gợi ý: Thẻ rung', 'badge green'));
        box.appendChild(row);
      });
    } else if (ports.length > 0) {
      ports.forEach((name) => box.appendChild(el('div', name, 'row')));
    } else {
      box.appendChild(el('div', 'Không tìm thấy cổng COM nào trên máy tính.', 'muted'));
    }

    const portNames = ports.length > 0 ? ports : details.map((p) => p.portName).filter(Boolean);
    portNames.forEach((name) => {
      if (portNames.indexOf(name) !== portNames.lastIndexOf(name)) return;
      const opt = document.createElement('option');
      opt.value = name;
      opt.textContent = name;
      sel.appendChild(opt);
    });
  } catch (e) {
    box.appendChild(el('div', 'Lỗi tải cổng COM: ' + e.message, 'muted'));
  }
}

async function ringPager() {
  const btn = $('btn-ring');
  const pagerId = parseInt($('pager-id').value, 10);
  const b64 = $('pager-b64').value.trim();
  const comPort = $('pager-com').value || null;

  if (!b64) {
    showNotify('Vui lòng nhập Base64Command.', 'err');
    return;
  }

  btn.disabled = true;
  try {
    const payload = {
      pagerId: isNaN(pagerId) ? 0 : pagerId,
      base64Command: b64,
      comPort: comPort
    };
    const res = await apiFetch('/api/pager/ring', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || ('HTTP ' + res.status));
    showNotify(data.message || 'Đã gửi lệnh rung thẻ.', 'ok');
  } catch (e) {
    showNotify('Lỗi rung thẻ: ' + e.message, 'err');
  } finally {
    btn.disabled = false;
  }
}

function readInt(id, name) {
  const value = parseInt($(id).value, 10);
  if (isNaN(value)) throw new Error(name + ' không hợp lệ.');
  return value;
}

async function loadConfig() {
  try {
    const res = await apiFetch('/api/config');
    if (!res.ok) throw new Error('HTTP ' + res.status);
    const cfg = await res.json();
    const server = cfg.ServerConfig || {};
    const cloud = cfg.CloudConfig || {};
    const printer = cfg.PrinterConfig || {};
    const pager = cfg.PagerConfig || {};
    const logging = cfg.LoggingConfig || {};

    $('cfg-port').value = server.Port != null ? server.Port : 1234;
    $('cfg-ws').value = cloud.CloudWsUrl || '';
    $('cfg-token').value = '';
    $('cfg-token').placeholder = cloud.hasBranchToken ? 'Đã lưu (để trống để giữ nguyên)' : 'Chưa có BranchToken';
    $('cfg-timeout').value = printer.ConnectTimeoutMs != null ? printer.ConnectTimeoutMs : 3000;
    $('cfg-retries').value = printer.MaxRetries != null ? printer.MaxRetries : 3;
    $('cfg-mininterval').value = pager.MinIntervalMs != null ? pager.MinIntervalMs : 250;
    $('cfg-retention').value = logging.RetentionDays != null ? logging.RetentionDays : 14;
  } catch (e) {
    showNotify('Lỗi tải cấu hình: ' + e.message, 'err');
  }
}

async function saveConfig() {
  const btn = $('btn-save-config');
  btn.disabled = true;
  $('restart-warning').style.display = 'none';
  try {
    const body = {
      ServerConfig: { Port: readInt('cfg-port', 'Port') },
      CloudConfig: { CloudWsUrl: $('cfg-ws').value.trim() },
      PrinterConfig: {
        ConnectTimeoutMs: readInt('cfg-timeout', 'ConnectTimeoutMs'),
        MaxRetries: readInt('cfg-retries', 'MaxRetries')
      },
      PagerConfig: { MinIntervalMs: readInt('cfg-mininterval', 'MinIntervalMs') },
      LoggingConfig: { RetentionDays: readInt('cfg-retention', 'RetentionDays') }
    };

    const token = $('cfg-token').value.trim();
    if (token) body.CloudConfig.BranchToken = token;

    const res = await apiFetch('/api/config', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body)
    });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || ('HTTP ' + res.status));

    showNotify('Đã lưu cấu hình và áp dụng nóng.', 'ok');
    if (data.requiresRestart === true) $('restart-warning').style.display = 'block';
    await loadHealth();
    await loadConfig();
  } catch (e) {
    showNotify('Lỗi lưu cấu hình: ' + e.message, 'err');
  } finally {
    btn.disabled = false;
  }
}

async function loadLogs() {
  const prefix = $('log-prefix').value;
  const box = $('log-content');
  box.textContent = 'Đang tải...';
  try {
    const res = await apiFetch('/api/logs?prefix=' + encodeURIComponent(prefix) + '&lines=100');
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || ('HTTP ' + res.status));
    const lines = data.lines || [];
    box.textContent = lines.length > 0 ? lines.join('\n') : 'Chưa có log nào cho hôm nay.';
  } catch (e) {
    box.textContent = 'Lỗi tải log: ' + e.message;
  }
}

function formatTime(value) {
  if (!value) return '-';
  const d = new Date(value);
  if (isNaN(d.getTime())) return String(value);
  return d.toLocaleString('vi-VN');
}

function statusBadges(s) {
  const badges = [];
  if (s.isOnline === false) badges.push(['Offline', 'red']);
  else badges.push(['Sẵn sàng', 'green']);
  if (s.isPaperOut) badges.push(['Hết giấy', 'red']);
  if (s.isPaperNearEnd) badges.push(['Sắp hết giấy', 'yellow']);
  if (s.isCoverOpen) badges.push(['Mở nắp', 'red']);
  if (s.isCutterError) badges.push(['Lỗi dao cắt', 'red']);
  if (s.isPaused) badges.push(['Tạm dừng', 'yellow']);
  if (s.isError) badges.push(['Lỗi', 'red']);
  if (s.sensorSupported === false) badges.push(['Không hỗ trợ cảm biến', 'gray']);
  return badges;
}

async function checkStatus() {
  const btn = $('btn-check-status');
  const box = $('status-result');
  const type = $('st-type').value;
  const target = $('st-target').value.trim();
  if (!target) {
    showNotify('Vui lòng nhập Target máy in.', 'err');
    return;
  }
  btn.disabled = true;
  box.innerHTML = '';
  try {
    const res = await apiFetch('/api/printers/status?type=' + encodeURIComponent(type) + '&target=' + encodeURIComponent(target));
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || ('HTTP ' + res.status));

    const row = el('div', null, 'row');
    const info = el('div', null, 'grow');
    info.appendChild(el('div', (data.target || target) + ' [' + (data.type || type) + ']'));
    info.appendChild(el('div', (data.message || '-') + ' · Kiểm tra lúc ' + formatTime(data.checkedAt), 'muted'));
    row.appendChild(info);
    const badges = el('div', null, 'actions');
    statusBadges(data).forEach((b) => badges.appendChild(el('span', b[0], 'badge ' + b[1])));
    row.appendChild(badges);
    box.appendChild(row);
  } catch (e) {
    box.appendChild(el('div', 'Lỗi kiểm tra trạng thái: ' + e.message, 'muted'));
  } finally {
    btn.disabled = false;
  }
}

function circuitBadgeClass(state) {
  if (state === 'Open') return 'red';
  if (state === 'HalfOpen') return 'yellow';
  return 'green';
}

async function loadCircuits() {
  const box = $('circuit-list');
  box.innerHTML = '';
  try {
    const res = await apiFetch('/api/printers/circuits');
    if (!res.ok) throw new Error('HTTP ' + res.status);
    const data = await res.json();
    const circuits = data.circuits || [];
    if (circuits.length === 0) {
      box.appendChild(el('div', 'Chưa có bản ghi Circuit Breaker nào.', 'muted'));
      return;
    }
    circuits.forEach((c) => {
      const row = el('div', null, 'row');
      const info = el('div', null, 'grow');
      info.appendChild(el('div', c.target || '-'));
      const parts = ['Lỗi liên tiếp: ' + (c.consecutiveFailures != null ? c.consecutiveFailures : 0)];
      if (c.openedUntil) parts.push('Mở đến: ' + formatTime(c.openedUntil));
      if (c.lastError) parts.push('Lỗi cuối: ' + c.lastError);
      info.appendChild(el('div', parts.join(' · '), 'muted'));
      row.appendChild(info);
      row.appendChild(el('span', c.state || 'Closed', 'badge ' + circuitBadgeClass(c.state)));
      const resetBtn = el('button', 'Reset mạch', 'secondary small');
      resetBtn.addEventListener('click', () => resetCircuit(c.target || null, resetBtn));
      row.appendChild(resetBtn);
      box.appendChild(row);
    });
  } catch (e) {
    box.appendChild(el('div', 'Lỗi tải Circuit Breaker: ' + e.message, 'muted'));
  }
}

async function resetCircuit(target, btn) {
  if (btn) btn.disabled = true;
  try {
    const url = '/api/printers/circuits/reset' + (target ? '?target=' + encodeURIComponent(target) : '');
    const res = await apiFetch(url, { method: 'POST' });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || ('HTTP ' + res.status));
    showNotify(data.message || 'Đã reset mạch in.', 'ok');
    await loadCircuits();
  } catch (e) {
    showNotify('Lỗi reset mạch: ' + e.message, 'err');
  } finally {
    if (btn) btn.disabled = false;
  }
}

function inferPrinterType(target) {
  const t = (target || '').trim();
  if (!t) return '';
  const lower = t.toLowerCase();
  if (lower.indexOf('usb:') === 0 || lower.indexOf('com:') === 0 || (t.indexOf('.') < 0 && lower.indexOf('http') !== 0)) {
    return 'USB';
  }
  return 'LAN';
}

async function loadDlq() {
  const box = $('dlq-list');
  box.innerHTML = '';
  try {
    const res = await apiFetch('/api/jobs/failed');
    if (!res.ok) throw new Error('HTTP ' + res.status);
    const data = await res.json();
    const jobs = data.jobs || [];
    if (data.count != null) $('h-dlq').textContent = String(data.count);
    if (jobs.length === 0) {
      box.appendChild(el('div', 'Không có bill lỗi nào trong hàng đợi.', 'muted'));
      return;
    }
    jobs.forEach((job) => {
      const row = el('div', null, 'row');
      const info = el('div', null, 'grow');
      info.appendChild(el('div', (job.target || '-') + ' [' + (job.type || '-') + ']'));
      info.appendChild(el('div',
        'Lỗi: ' + (job.errorMessage || '-') +
        ' · Thời gian: ' + formatTime(job.failedAt) +
        ' · Đã in lại: ' + (job.reprintedCount != null ? job.reprintedCount : 0), 'muted'));
      row.appendChild(info);
      const reprintBtn = el('button', 'In lại', 'secondary small');
      reprintBtn.addEventListener('click', () => reprintDlq(job.id, reprintBtn));
      row.appendChild(reprintBtn);
      const delBtn = el('button', 'Xóa', 'secondary small');
      delBtn.addEventListener('click', () => deleteDlq(job.id, delBtn));
      row.appendChild(delBtn);
      box.appendChild(row);
    });
  } catch (e) {
    box.appendChild(el('div', 'Lỗi tải hàng đợi bill lỗi: ' + e.message, 'muted'));
  }
}

async function reprintDlq(id, btn) {
  if (btn) btn.disabled = true;
  try {
    const overrideTarget = $('dlq-target').value.trim();
    const payload = {};
    if (overrideTarget) {
      payload.target = overrideTarget;
      payload.type = inferPrinterType(overrideTarget);
    }
    const res = await apiFetch('/api/jobs/failed/' + encodeURIComponent(id) + '/reprint', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || ('HTTP ' + res.status));
    showNotify(data.message || 'Đã đưa bill lỗi trở lại hàng đợi in.', 'ok');
    await loadDlq();
    await loadHealth();
  } catch (e) {
    showNotify('Lỗi in lại bill: ' + e.message, 'err');
  } finally {
    if (btn) btn.disabled = false;
  }
}

async function deleteDlq(id, btn) {
  if (btn) btn.disabled = true;
  try {
    const res = await apiFetch('/api/jobs/failed/' + encodeURIComponent(id), { method: 'DELETE' });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || ('HTTP ' + res.status));
    showNotify(data.message || 'Đã xóa bill lỗi khỏi DLQ.', 'ok');
    await loadDlq();
    await loadHealth();
  } catch (e) {
    showNotify('Lỗi xóa bill lỗi: ' + e.message, 'err');
  } finally {
    if (btn) btn.disabled = false;
  }
}

$('btn-discover').addEventListener('click', discoverPrinters);
$('btn-check-status').addEventListener('click', checkStatus);
$('btn-refresh-circuits').addEventListener('click', loadCircuits);
$('btn-reset-all-circuits').addEventListener('click', () => resetCircuit(null, $('btn-reset-all-circuits')));
$('btn-refresh-dlq').addEventListener('click', loadDlq);
$('btn-refresh-printers').addEventListener('click', loadPrinters);
$('btn-refresh-serial').addEventListener('click', loadSerialPorts);
$('btn-ring').addEventListener('click', ringPager);
$('btn-save-config').addEventListener('click', saveConfig);
$('btn-refresh-config').addEventListener('click', loadConfig);
$('btn-load-logs').addEventListener('click', loadLogs);

loadHealth();
loadPrinters();
loadCircuits();
loadDlq();
loadSerialPorts();
loadConfig();
setInterval(loadHealth, 5000);
</script>
</body>
</html>
""";
    }
}
