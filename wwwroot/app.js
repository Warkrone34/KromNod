let serverData = null;
let previewMode = new URLSearchParams(location.search).get("preview") === "1";
let currentView = new URLSearchParams(location.search).get("tab") || "lighting";
let latestHistory = [];
let modalResolve = null;
let toastTimer = null;
let auraEnabled = true;

function send(msg) {
  if (previewMode) return;
  if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(msg);
}

function lang() { return (serverData?.appState?.language) || "tr"; }
function t(key) { return (I18N[lang()] || I18N.tr)[key] || key; }
function esc(s) { return String(s ?? "").replace(/[&<>"']/g, m => ({ "&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;" }[m])); }

function applyThemeAndAccent(mode, accentKey) {
  const acc = ACCENTS.find(a => a.key === accentKey) || ACCENTS[0];
  const root = document.documentElement;
  root.setAttribute("data-theme", mode);
  root.style.setProperty("--accent", mode === "light" ? acc.light : acc.dark);
  root.style.setProperty("--aura1", acc.a1);
  root.style.setProperty("--aura2", acc.a2);
  root.style.setProperty("--accent-soft", mode === "light" ? acc.a1 + "1e" : acc.dark + "28");
  root.style.setProperty("--accent-ink", mode === "light" ? "#FFFFFF" : "#0B0D10");
}

function applyTranslations() {
  document.documentElement.lang = lang();
  document.querySelectorAll("[data-i18n]").forEach(el => {
    const val = t(el.dataset.i18n);
    if (val) el.textContent = val;
  });
  document.getElementById("btn-quick-lang").textContent = lang().toUpperCase();
  const titleMap = {
    lighting: ["titleLighting", "subLighting"],
    devices: ["titleDevices", "subDevices"],
    monitor: ["titleMonitor", "subMonitor"],
    settings: ["titleSettings", "subSettings"]
  };
  const [tk, sk] = titleMap[currentView] || titleMap.lighting;
  document.getElementById("page-title").textContent = t(tk);
  document.getElementById("page-sub").textContent = t(sk);
}

function switchView(v) {
  currentView = v;
  document.querySelectorAll(".nav-btn").forEach(b => b.classList.toggle("active", b.dataset.view === v));
  document.querySelectorAll(".view").forEach(s => s.classList.toggle("active", s.id === "view-" + v));
  applyTranslations();
  if (v === "monitor") setTimeout(drawTelemetryChart, 30);
}

function showToast(msg) {
  const el = document.getElementById("toast");
  el.textContent = msg; el.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { el.hidden = true; }, 2800);
}

function openModal(title) {
  return new Promise(res => {
    modalResolve = res;
    document.getElementById("modal-title").textContent = title;
    const inp = document.getElementById("modal-inp");
    inp.placeholder = t("modalPlaceholder");
    inp.value = "";
    document.getElementById("modal-bg").hidden = false;
    setTimeout(() => inp.focus(), 20);
  });
}

function closeModal(val) {
  document.getElementById("modal-bg").hidden = true;
  if (modalResolve) { const r = modalResolve; modalResolve = null; r(val); }
}

function renderAll() {
  if (!serverData) return;
  const app = serverData.appState;
  auraEnabled = app.auraEnabled !== false;
  applyThemeAndAccent(app.themeMode || "dark", app.accentKey || "KEHRIBAR");
  applyTranslations();

  const g = app.globalState;
  document.getElementById("chk-sync").checked = !!app.syncAll;
  document.getElementById("chk-autosync").checked = app.autoSync !== false;
  document.getElementById("sync-status-label").textContent = app.syncAll ? t("syncLocked") : t("syncIndependent");

  // Detected motherboard badge & MSI elevation banner
  const pc = serverData.pcInfo || {};
  const boardBadge = document.getElementById("board-badge");
  if (pc.motherboardModel) {
    boardBadge.textContent = pc.conflictGuardActive
      ? `${pc.motherboardModel} · ${lang() === "en" ? "Conflict Guard" : "Çakışma Korumalı"}`
      : pc.motherboardModel;
    boardBadge.hidden = false;
  } else {
    boardBadge.hidden = true;
  }
  const msiProv = serverData.providers?.msi || {};
  const needMsiAdmin = !!msiProv.dllPresent && !serverData.isElevated && !msiProv.connected;
  document.getElementById("msi-uac-bar").hidden = !needMsiAdmin;
  const hasPcLight = (app.devices || []).some(d => d.protocol === "msi" || d.protocol === "openrgb" || d.protocol === "razer");
  document.getElementById("pc-guide-bar").hidden = previewMode || needMsiAdmin || hasPcLight;
  document.getElementById("btn-power").classList.toggle("on", !!g.power);

  document.getElementById("pk-primary").value = g.primaryHex;
  document.getElementById("hx-primary").value = g.primaryHex;
  document.getElementById("pk-secondary").value = g.secondaryHex;
  document.getElementById("hx-secondary").value = g.secondaryHex;
  document.getElementById("pk-tertiary").value = g.tertiaryHex;
  document.getElementById("hx-tertiary").value = g.tertiaryHex;
  document.getElementById("rng-brightness").value = g.brightness;
  document.getElementById("lbl-brightness").textContent = `${g.brightness}%`;
  document.getElementById("rng-speed").value = g.speed;
  document.getElementById("lbl-speed").textContent = `${g.speed}%`;
  document.getElementById("rng-spread").value = g.waveSpread;
  document.getElementById("lbl-spread").textContent = `${g.waveSpread}%`;
  document.getElementById("rng-kelvin").value = g.kelvin;
  document.getElementById("lbl-kelvin").textContent = `${g.kelvin} K`;
  document.getElementById("kelvin-row").style.display = g.effect === "daylight" ? "block" : "none";

  // Effects
  const efGrid = document.getElementById("effect-grid");
  efGrid.innerHTML = "";
  for (const ef of EFFECTS) {
    const b = document.createElement("button");
    b.className = "ef-card" + (g.effect === ef.id ? " active" : "");
    b.innerHTML = `<div class="ef-bar" style="background:${ef.grad}"></div><div class="ef-name">${lang() === "en" ? ef.en : ef.tr}</div>`;
    b.onclick = () => { g.effect = ef.id; g.power = true; renderAll(); send({ action: "updateLighting", deviceId: "all", effect: ef.id, power: true }); };
    efGrid.appendChild(b);
  }

  // Swatches
  const swGrid = document.getElementById("swatch-grid");
  swGrid.innerHTML = "";
  for (const c of app.savedColors || []) {
    const el = document.createElement("div");
    el.className = "swatch";
    el.innerHTML = `<div class="sw-dot" style="background:${c.hex}"></div><div class="sw-name">${esc(c.name)}</div><button class="del-x">×</button>`;
    el.onclick = e => {
      if (e.target.classList.contains("del-x")) return;
      g.primaryHex = c.hex; g.power = true; renderAll();
      send({ action: "updateLighting", deviceId: "all", primaryHex: c.hex, power: true });
    };
    el.querySelector(".del-x").onclick = e => { e.stopPropagation(); send({ action: "deleteColor", id: c.id }); };
    swGrid.appendChild(el);
  }

  // Presets
  const pGrid = document.getElementById("preset-grid");
  pGrid.innerHTML = "";
  for (const p of app.presets || []) {
    const ef = EFFECTS.find(x => x.id === p.effect);
    const el = document.createElement("div");
    el.className = "preset" + (app.activePresetId === p.id ? " active" : "");
    el.innerHTML = `<div class="preset-bar" style="background:linear-gradient(90deg,${p.primaryHex},${p.secondaryHex},${p.tertiaryHex || p.primaryHex})"></div><div class="preset-name">${esc(p.name)}</div><div class="preset-meta">${ef ? (lang()==="en"?ef.en:ef.tr) : p.effect} · ${p.brightness}%</div><button class="del-x">×</button>`;
    el.onclick = e => {
      if (e.target.classList.contains("del-x")) return;
      send({ action: "applyPreset", id: p.id });
    };
    el.querySelector(".del-x").onclick = e => { e.stopPropagation(); send({ action: "deletePreset", id: p.id }); };
    pGrid.appendChild(el);
  }

  // Live Sync Stage nodes
  const devs = (app.devices || []).slice().sort((a,b) => a.zoneOrder - b.zoneOrder);
  const connectedCount = devs.filter(d => d.connected).length;
  document.getElementById("connected-summary").textContent = `${connectedCount} / ${devs.length} ${lang() === "en" ? "connected" : "bağlı"}`;
  document.getElementById("stage-proto-count").textContent = `${devs.length}`;

  const stageNodes = document.getElementById("stage-nodes");
  stageNodes.innerHTML = "";
  if (devs.length === 0) {
    stageNodes.innerHTML = `<div class="empty">${t("noDevices")}</div>`;
  } else {
    for (const d of devs) {
      const n = document.createElement("div");
      n.className = "stage-node";
      n.dataset.id = d.id;
      const hex = d.liveHex && d.liveHex !== "#000000" ? d.liveHex : g.primaryHex;
      const latLabel = app.autoSync !== false && d.measuredLatencyMs > 0
        ? `AUTO ~${Math.round(d.measuredLatencyMs)}ms`
        : `${d.latencyOffsetMs >= 0 ? "+" : ""}${d.latencyOffsetMs}ms`;
      n.innerHTML = `<div class="node-orb" style="background:${hex};box-shadow:0 0 16px ${hex}88"></div><div class="node-meta"><div class="node-name">${esc(d.name)}</div><div class="node-sub">${esc(d.protocol.toUpperCase())} · ${latLabel}</div></div>`;
      stageNodes.appendChild(n);
    }
    const lineCols = devs.map(d => d.liveHex && d.liveHex !== "#000000" ? d.liveHex : g.primaryHex);
    document.getElementById("stage-wave-line").style.background = lineCols.length > 1
      ? `linear-gradient(90deg, ${lineCols.join(",")})`
      : lineCols[0];
  }

  // Devices View
  const prov = serverData.providers || {};
  if (prov.openrgb) document.getElementById("st-openrgb").textContent = prov.openrgb.message;
  if (prov.razer) document.getElementById("st-razer").textContent = prov.razer.message;
  if (prov.msi) document.getElementById("st-msi").textContent = prov.msi.message;
  const sp = serverData.serialPorts || [];
  document.getElementById("serial-hint").textContent = sp.length ? `COM: ${sp.join(", ")}` : "COM: -";

  const bleBox = document.getElementById("ble-results");
  bleBox.innerHTML = "";
  for (const b of serverData.bleDiscovered || []) {
    const row = document.createElement("div");
    row.className = "ble-row";
    row.innerHTML = `<span><strong>${esc(b.name)}</strong> · ${esc(b.macDisplay)} · ${b.rssi} dBm</span><button class="btn btn-sm btn-primary">${t("addBtn")}</button>`;
    row.querySelector("button").onclick = () => send({ action: "addDevice", name: b.name, protocol: b.suggestedProtocol, address: b.macDisplay, ledCount: 30 });
    bleBox.appendChild(row);
  }

  document.getElementById("cfg-count").textContent = `${devs.length}`;
  const devList = document.getElementById("device-list");
  devList.innerHTML = "";
  if (devs.length === 0) {
    devList.innerHTML = `<div class="empty">${t("noDevices")}</div>`;
  } else {
    for (const d of devs) {
      const card = document.createElement("div");
      card.className = "dev-card";
      card.innerHTML = `
        <div class="dev-top">
          <div class="dev-id">
            <span class="dot ${d.connected ? "ok" : ""}"></span>
            <div>
              <div class="dev-name">${esc(d.name)}</div>
              <div class="dev-sub">${esc(d.protocol.toUpperCase())} · ${esc(d.address)} · ${d.ledCount} LED</div>
            </div>
          </div>
          <div style="display:flex;gap:8px;align-items:center;">
            <label class="switch-row"><input type="checkbox" ${d.enabled ? "checked" : ""} /><span class="switch"></span></label>
            <button class="btn btn-sm btn-danger">${t("remove")}</button>
          </div>
        </div>
        <div class="dev-cal">
          <div class="cal-item"><span>${t("latencyOffset")}: <strong>${d.latencyOffsetMs >= 0 ? "+" : ""}${d.latencyOffsetMs} ms</strong></span><input type="range" class="cal-lat" min="-200" max="200" step="5" value="${d.latencyOffsetMs}" /></div>
          <div class="cal-item"><span>${t("zoneOrder")}: <strong>#${d.zoneOrder + 1}</strong></span><input type="number" class="cal-ord" min="0" max="32" value="${d.zoneOrder}" /></div>
          <div class="cal-item"><span>R: <strong>${Math.round(d.calR * 100)}%</strong></span><input type="range" class="cal-r" min="20" max="150" value="${Math.round(d.calR * 100)}" /></div>
          <div class="cal-item"><span>G: <strong>${Math.round(d.calG * 100)}%</strong></span><input type="range" class="cal-g" min="20" max="150" value="${Math.round(d.calG * 100)}" /></div>
          <div class="cal-item"><span>B: <strong>${Math.round(d.calB * 100)}%</strong></span><input type="range" class="cal-b" min="20" max="150" value="${Math.round(d.calB * 100)}" /></div>
        </div>
      `;
      card.querySelector('input[type="checkbox"]').onchange = e => send({ action: "updateDevice", id: d.id, enabled: e.target.checked });
      card.querySelector(".btn-danger").onclick = () => send({ action: "removeDevice", id: d.id });
      card.querySelector(".cal-lat").onchange = e => send({ action: "updateDevice", id: d.id, latencyOffsetMs: +e.target.value });
      card.querySelector(".cal-ord").onchange = e => send({ action: "updateDevice", id: d.id, zoneOrder: +e.target.value });
      card.querySelector(".cal-r").onchange = e => send({ action: "updateDevice", id: d.id, calR: +e.target.value / 100 });
      card.querySelector(".cal-g").onchange = e => send({ action: "updateDevice", id: d.id, calG: +e.target.value / 100 });
      card.querySelector(".cal-b").onchange = e => send({ action: "updateDevice", id: d.id, calB: +e.target.value / 100 });
      devList.appendChild(card);
    }
  }

  // Settings View
  document.getElementById("seg-dark").classList.toggle("active", app.themeMode !== "light");
  document.getElementById("seg-light").classList.toggle("active", app.themeMode === "light");
  document.getElementById("seg-tr").classList.toggle("active", lang() === "tr");
  document.getElementById("seg-en").classList.toggle("active", lang() === "en");
  document.getElementById("chk-aura").checked = auraEnabled;
  document.getElementById("chk-autostart").checked = !!app.autostartEnabled;

  const accGrid = document.getElementById("accent-grid");
  accGrid.innerHTML = "";
  for (const a of ACCENTS) {
    const b = document.createElement("button");
    b.className = "accent-btn" + (app.accentKey === a.key ? " active" : "");
    b.innerHTML = `<span class="acc-dot" style="background:${a.dark}"></span><span>${lang() === "en" ? a.en : a.tr}</span>`;
    b.onclick = () => {
      app.accentKey = a.key; renderAll();
      send({ action: "setUiPrefs", accentKey: a.key });
    };
    accGrid.appendChild(b);
  }
}

function updateLiveFrames(frames) {
  if (!frames) return;
  const cols = [];
  for (const f of frames) {
    const orb = document.querySelector(`.stage-node[data-id="${f.id}"] .node-orb`);
    if (orb) {
      orb.style.background = f.hex;
      orb.style.boxShadow = f.hex === "#000000" ? "none" : `0 0 16px ${f.hex}99`;
    }
    cols.push(f.hex);
  }
  const line = document.getElementById("stage-wave-line");
  if (line && cols.length) {
    line.style.background = cols.length > 1 ? `linear-gradient(90deg, ${cols.join(",")})` : cols[0];
  }
}

function renderTelemetry(snap, history) {
  if (!snap) return;
  document.getElementById("m-cpu-temp").textContent = snap.cpuTempC != null ? `${snap.cpuTempC.toFixed(1)} °C` : "-- °C";
  document.getElementById("m-cpu-name").textContent = snap.cpuName || "CPU";
  document.getElementById("m-cpu-load").textContent = snap.cpuLoadPct != null ? `${snap.cpuLoadPct.toFixed(0)} %` : "-- %";
  document.getElementById("m-gpu-temp").textContent = snap.gpuTempC != null ? `${snap.gpuTempC.toFixed(0)} °C` : "-- °C";
  document.getElementById("m-gpu-name").textContent = snap.gpuName || "GPU";
  document.getElementById("m-gpu-load").textContent = snap.gpuLoadPct != null ? `${snap.gpuLoadPct.toFixed(0)} %` : "-- %";
  const pw = snap.gpuPowerW != null ? `${snap.gpuPowerW.toFixed(1)} W` : "-- W";
  const vr = snap.gpuVramUsedMb != null ? `${Math.round(snap.gpuVramUsedMb)}/${Math.round(snap.gpuVramTotalMb)} MB` : "-- MB";
  document.getElementById("m-gpu-power").textContent = `${pw} · VRAM ${vr}`;
  document.getElementById("hwinfo-hint").hidden = !snap.monitorNote;

  const fGrid = document.getElementById("fan-grid");
  const fans = snap.fans || [];
  document.getElementById("m-fan-count").textContent = `${fans.length}`;
  if (fans.length === 0) {
    fGrid.innerHTML = `<div class="empty">${t("emptyFans")}</div>`;
  } else {
    fGrid.innerHTML = "";
    for (const f of fans) {
      const c = document.createElement("div");
      c.className = "fan-card";
      c.innerHTML = `<div class="fan-cat">${esc(f.category)}</div><div class="fan-name">${esc(f.name)}</div><div class="fan-rpm">${f.percent != null ? Math.round(f.percent) + " %" : Math.round(f.rpm) + " RPM"}</div>`;
      fGrid.appendChild(c);
    }
  }

  latestHistory = history || [];
  drawTelemetryChart();
}

function drawTelemetryChart() {
  const cv = document.getElementById("telemetryCanvas");
  if (!cv) return;
  const r = cv.getBoundingClientRect();
  if (r.width === 0) return;
  const dpr = window.devicePixelRatio || 1;
  cv.width = r.width * dpr; cv.height = r.height * dpr;
  const ctx = cv.getContext("2d"); ctx.scale(dpr, dpr);
  const w = r.width, h = r.height;
  const pad = { l: 38, r: 44, t: 16, b: 22 };
  const pw = w - pad.l - pad.r, ph = h - pad.t - pad.b;

  ctx.clearRect(0, 0, w, h);
  ctx.strokeStyle = "rgba(255,255,255,0.06)"; ctx.lineWidth = 1;
  ctx.font = "10.5px Segoe UI, sans-serif"; ctx.fillStyle = "#8a8580";
  for (let i = 0; i <= 4; i++) {
    const y = pad.t + (ph * i) / 4;
    ctx.beginPath(); ctx.moveTo(pad.l, y); ctx.lineTo(w - pad.r, y); ctx.stroke();
    ctx.textAlign = "right"; ctx.fillText(`${100 - i * 20}°`, pad.l - 6, y + 3);
    ctx.textAlign = "left"; ctx.fillText(`${2800 - i * 700}`, w - pad.r + 6, y + 3);
  }
  if (latestHistory.length < 2) return;
  const plot = (fn, min, max, col) => {
    ctx.beginPath(); ctx.strokeStyle = col; ctx.lineWidth = 2;
    let started = false;
    latestHistory.forEach((p, i) => {
      const v = fn(p); if (v == null) { started = false; return; }
      const x = pad.l + (i / (latestHistory.length - 1)) * pw;
      const y = pad.t + ph * (1 - Math.max(0, Math.min(1, (v - min) / (max - min))));
      if (!started) { ctx.moveTo(x, y); started = true; } else ctx.lineTo(x, y);
    });
    ctx.stroke();
  };
  plot(p => p.cpuTemp, 20, 100, "#EE8568");
  plot(p => p.gpuTemp, 20, 100, "#5EC7D4");
  plot(p => p.cpuFanRpm, 0, 2800, "#7EC99F");
  plot(p => p.caseFanAvgRpm, 0, 2800, "#ECA946");
}

// Low-CPU Analog Ambient Aura Canvas (inspired by DropNod)
(function initAura() {
  const cv = document.getElementById("auraCanvas");
  const ctx = cv.getContext("2d");
  const t0 = performance.now();
  function hexRgb(h) {
    const s = h.replace("#", "");
    return [parseInt(s.slice(0,2),16), parseInt(s.slice(2,4),16), parseInt(s.slice(4,6),16)];
  }
  function orb(x, y, rad, rgb, a) {
    const g = ctx.createRadialGradient(x, y, 0, x, y, rad);
    g.addColorStop(0, `rgba(${rgb[0]},${rgb[1]},${rgb[2]},${a})`);
    g.addColorStop(0.55, `rgba(${rgb[0]},${rgb[1]},${rgb[2]},${a*0.32})`);
    g.addColorStop(1, `rgba(${rgb[0]},${rgb[1]},${rgb[2]},0)`);
    ctx.fillStyle = g; ctx.beginPath(); ctx.arc(x, y, rad, 0, Math.PI*2); ctx.fill();
  }
  function frame(now) {
    const w = Math.max(1, Math.round(innerWidth * 0.25));
    const h = Math.max(1, Math.round(innerHeight * 0.25));
    if (cv.width !== w || cv.height !== h) { cv.width = w; cv.height = h; }
    ctx.clearRect(0, 0, w, h);
    if (auraEnabled) {
      const style = getComputedStyle(document.documentElement);
      const c1 = hexRgb(style.getPropertyValue("--aura1").trim() || "#C45D1A");
      const c2 = hexRgb(style.getPropertyValue("--aura2").trim() || "#E5BC4C");
      const sec = (now - t0) / 1000;
      const isDark = document.documentElement.getAttribute("data-theme") !== "light";
      const alpha = isDark ? 0.24 : 0.14;
      orb(w * (0.2 + 0.6 * (0.5 + 0.5 * Math.sin(sec / 7))), h * (0.22 + 0.5 * (0.5 + 0.5 * Math.cos(sec / 9))), Math.max(w,h) * 0.65, c1, alpha);
      orb(w * (0.8 - 0.6 * (0.5 + 0.5 * Math.sin(sec / 11))), h * (0.78 - 0.5 * (0.5 + 0.5 * Math.cos(sec / 8))), Math.max(w,h) * 0.6, c2, alpha * 0.8);
    }
    setTimeout(() => requestAnimationFrame(frame), 110);
  }
  requestAnimationFrame(frame);
})();

// UI Events
document.querySelectorAll(".nav-btn").forEach(b => b.onclick = () => switchView(b.dataset.view));
document.getElementById("chk-sync").onchange = e => { if (serverData) { serverData.appState.syncAll = e.target.checked; renderAll(); } send({ action: "setSync", syncAll: e.target.checked }); };
document.getElementById("chk-autosync").onchange = e => { if (serverData) { serverData.appState.autoSync = e.target.checked; renderAll(); } send({ action: "setAutoSync", autoSync: e.target.checked }); };
document.getElementById("btn-msi-uac").onclick = () => send({ action: "restartAsAdmin" });
document.getElementById("btn-pc-guide-openrgb").onclick = () => send({ action: "connectOpenRgb", host: "127.0.0.1", port: 6742 });
document.getElementById("btn-auto-detect-pc").onclick = () => send({ action: "autoDetectPc" });
document.getElementById("btn-power").onclick = () => { if (!serverData) return; const g = serverData.appState.globalState; g.power = !g.power; renderAll(); send({ action: "updateLighting", deviceId: "all", power: g.power }); };
document.getElementById("btn-all-off").onclick = () => send({ action: "turnAllOff" });

let deb = null;
function pushLight(field, val) {
  if (!serverData) return;
  serverData.appState.globalState[field] = val;
  clearTimeout(deb);
  deb = setTimeout(() => { const m = { action: "updateLighting", deviceId: "all", power: true }; m[field] = val; send(m); }, 40);
}
["primary","secondary","tertiary"].forEach(k => {
  const f = k + "Hex";
  document.getElementById("pk-" + k).oninput = e => { const v = e.target.value.toUpperCase(); document.getElementById("hx-" + k).value = v; pushLight(f, v); };
  document.getElementById("hx-" + k).onchange = e => { const v = e.target.value.trim().toUpperCase(); if (/^#[0-9A-F]{6}$/.test(v)) { document.getElementById("pk-" + k).value = v; pushLight(f, v); } };
});
document.getElementById("rng-brightness").oninput = e => { document.getElementById("lbl-brightness").textContent = `${e.target.value}%`; pushLight("brightness", +e.target.value); };
document.getElementById("rng-speed").oninput = e => { document.getElementById("lbl-speed").textContent = `${e.target.value}%`; pushLight("speed", +e.target.value); };
document.getElementById("rng-spread").oninput = e => { document.getElementById("lbl-spread").textContent = `${e.target.value}%`; pushLight("waveSpread", +e.target.value); };
document.getElementById("rng-kelvin").oninput = e => { document.getElementById("lbl-kelvin").textContent = `${e.target.value} K`; pushLight("kelvin", +e.target.value); };

document.getElementById("btn-save-color").onclick = async () => { const n = await openModal(t("modalColorTitle")); if (n !== null) send({ action: "saveColor", hex: serverData.appState.globalState.primaryHex, name: n }); };
document.getElementById("btn-save-preset").onclick = async () => { const n = await openModal(t("modalPresetTitle")); if (n && n.trim()) send({ action: "savePreset", name: n.trim() }); };
document.getElementById("btn-import-msi").onclick = () => send({ action: "importMsiColors" });
document.getElementById("btn-ble-scan").onclick = () => send({ action: "bleScan" });
document.getElementById("btn-scan-govee").onclick = () => send({ action: "discoverGovee" });
document.getElementById("btn-conn-openrgb").onclick = () => send({ action: "connectOpenRgb", host: "127.0.0.1", port: 6742 });
document.getElementById("btn-conn-razer").onclick = () => send({ action: "connectRazer" });
document.getElementById("btn-conn-msi").onclick = () => send({ action: "connectMsi" });
document.getElementById("btn-add-device").onclick = () => {
  const name = document.getElementById("add-name").value.trim() || "LED Strip";
  const proto = document.getElementById("add-proto").value;
  const addr = document.getElementById("add-addr").value.trim();
  const leds = parseInt(document.getElementById("add-leds").value, 10) || 30;
  if (!addr) return showToast("Address required");
  send({ action: "addDevice", name, protocol: proto, address: addr, ledCount: leds });
  document.getElementById("add-name").value = "";
  document.getElementById("add-addr").value = "";
};

document.getElementById("seg-dark").onclick = () => { if (serverData) { serverData.appState.themeMode = "dark"; renderAll(); } send({ action: "setUiPrefs", themeMode: "dark" }); };
document.getElementById("seg-light").onclick = () => { if (serverData) { serverData.appState.themeMode = "light"; renderAll(); } send({ action: "setUiPrefs", themeMode: "light" }); };
document.getElementById("seg-tr").onclick = () => { if (serverData) { serverData.appState.language = "tr"; renderAll(); } send({ action: "setUiPrefs", language: "tr" }); };
document.getElementById("seg-en").onclick = () => { if (serverData) { serverData.appState.language = "en"; renderAll(); } send({ action: "setUiPrefs", language: "en" }); };
document.getElementById("btn-quick-lang").onclick = () => { const nl = lang() === "tr" ? "en" : "tr"; if (serverData) { serverData.appState.language = nl; renderAll(); } send({ action: "setUiPrefs", language: nl }); };
document.getElementById("btn-quick-theme").onclick = () => { const nm = serverData?.appState?.themeMode === "light" ? "dark" : "light"; if (serverData) { serverData.appState.themeMode = nm; renderAll(); } send({ action: "setUiPrefs", themeMode: nm }); };
document.getElementById("chk-aura").onchange = e => { auraEnabled = e.target.checked; send({ action: "setUiPrefs", auraEnabled: e.target.checked }); };
document.getElementById("chk-autostart").onchange = e => send({ action: "setAutostart", enabled: e.target.checked });
document.getElementById("btn-admin-restart").onclick = () => send({ action: "restartAsAdmin" });
document.getElementById("modal-cancel").onclick = () => closeModal(null);
document.getElementById("modal-ok").onclick = () => closeModal(document.getElementById("modal-inp").value);

if (window.chrome && window.chrome.webview) {
  window.chrome.webview.addEventListener("message", ev => {
    const m = ev.data;
    if (!m) return;
    if (m.type === "state") { serverData = m.data; renderAll(); }
    else if (m.type === "frames") updateLiveFrames(m.data);
    else if (m.type === "telemetry") renderTelemetry(m.data, m.history);
    else if (m.type === "toast") showToast(m.message);
  });
}

// Strict headless screenshot preview dataset (zero personal data)
if (previewMode) {
  serverData = {
    isElevated: false,
    serialPorts: ["COM3"],
    bleDiscovered: [],
    providers: {
      openrgb: { connected: true, message: "2 OpenRGB devices connected" },
      razer: { connected: false, message: "Ready" },
      msi: { dllPresent: false, connected: false, paused: false, message: "Optional SDK ready" }
    },
    appState: {
      themeMode: "dark",
      accentKey: "KEHRIBAR",
      auraEnabled: true,
      language: "tr",
      autostartEnabled: true,
      syncAll: true,
      activePresetId: "pre-amber-flow",
      globalState: { power: true, effect: "tri_palette", primaryHex: "#ECA946", secondaryHex: "#5EC7D4", tertiaryHex: "#EE8568", brightness: 92, speed: 46, waveSpread: 55, kelvin: 4200 },
      devices: [
        { id: "d1", name: "Motherboard ARGB", protocol: "openrgb", address: "0", ledCount: 24, enabled: true, connected: true, zoneOrder: 0, latencyOffsetMs: 0, calR: 1, calG: 1, calB: 1, liveHex: "#ECA946" },
        { id: "d2", name: "Desk Strip Left", protocol: "ble_melk", address: "00:00:00:00:01:A1", ledCount: 60, enabled: true, connected: true, zoneOrder: 1, latencyOffsetMs: 35, calR: 1, calG: 0.96, calB: 0.88, liveHex: "#E8934E" },
        { id: "d3", name: "Desk Strip Right", protocol: "ble_melk", address: "00:00:00:00:01:B2", ledCount: 60, enabled: true, connected: true, zoneOrder: 2, latencyOffsetMs: 35, calR: 1, calG: 0.96, calB: 0.88, liveHex: "#C97C72" },
        { id: "d4", name: "Monitor Backlight", protocol: "wled", address: "192.168.1.50", ledCount: 90, enabled: true, connected: true, zoneOrder: 3, latencyOffsetMs: -15, calR: 1, calG: 1, calB: 1, liveHex: "#78B2B8" },
        { id: "d5", name: "Mechanical Keyboard", protocol: "openrgb", address: "1", ledCount: 84, enabled: true, connected: true, zoneOrder: 4, latencyOffsetMs: 0, calR: 1, calG: 1, calB: 1, liveHex: "#5EC7D4" }
      ],
      savedColors: [
        { id: "c1", name: "Kehribar", hex: "#ECA946" }, { id: "c2", name: "Terakota", hex: "#EE8568" },
        { id: "c3", name: "Gül Kurusu", hex: "#EB92A6" }, { id: "c4", name: "Adaçayı", hex: "#7EC99F" },
        { id: "c5", name: "Kaşmir", hex: "#D8C1A2" }, { id: "c6", name: "Turkuaz", hex: "#5EC7D4" },
        { id: "c7", name: "Gök Mavisi", hex: "#7EB2F0" }, { id: "c8", name: "Sıcak Beyaz", hex: "#FFE3BE" }
      ],
      presets: [
        { id: "pre-amber-flow", name: "Kehribar Akış", effect: "tri_palette", primaryHex: "#ECA946", secondaryHex: "#EE8568", tertiaryHex: "#5EC7D4", brightness: 92 },
        { id: "pre-aurora", name: "Kuzey Işıkları", effect: "aurora", primaryHex: "#7EC99F", secondaryHex: "#5EC7D4", tertiaryHex: "#7EB2F0", brightness: 90 },
        { id: "pre-fire", name: "Şömine", effect: "fire", primaryHex: "#FF5A1F", secondaryHex: "#ECA946", tertiaryHex: "#8A1C00", brightness: 95 },
        { id: "pre-cinema", name: "Gece Sinema", effect: "cinema", primaryHex: "#ECA946", secondaryHex: "#4D260A", tertiaryHex: "#D8C1A2", brightness: 35 },
        { id: "pre-thermal", name: "Sıcaklık Takip", effect: "thermal", primaryHex: "#7EC99F", secondaryHex: "#ECA946", tertiaryHex: "#EE8568", brightness: 95 },
        { id: "pre-audio", name: "Müzik Nabzı", effect: "audio_pulse", primaryHex: "#ECA946", secondaryHex: "#5EC7D4", tertiaryHex: "#EB92A6", brightness: 100 }
      ]
    }
  };
  switchView(currentView);
  renderAll();
} else {
  send({ action: "getState" });
}
window.addEventListener("resize", drawTelemetryChart);
