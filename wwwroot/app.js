let serverData = null;
let previewMode = new URLSearchParams(location.search).get("preview") === "1";
let previewOnboarding = new URLSearchParams(location.search).get("onboarding") === "1";
let currentView = new URLSearchParams(location.search).get("tab") || "lighting";
let latestHistory = [];
let modalResolve = null;
let toastTimer = null;
let auraEnabled = true;
let activeColorSlot = "primary"; // primary | secondary | tertiary
let selectedTarget = "all"; // "all" | device.id
let copiedHex = null; // 1-click Copy / Paste color across zones
let pbOpen = false;
let pbDraft = {}; // device.id -> hex
let pbCopied = null;
let wheelVal = 0.88;
let obStep = 1;
let obManuallyOpened = false;
let wheelDrawn = false;
let deb = null;

const COLOR_USING_EFFECTS = new Set(["static", "breathing", "dual_fade", "tri_palette", "comet", "twinkle", "heartbeat", "strobe", "audio_pulse"]);

function send(msg) {
  if (previewMode) return;
  if (window.chrome && window.chrome.webview) window.chrome.webview.postMessage(msg);
}

function lang() { return (serverData?.appState?.language) || "tr"; }
function t(key) { return (I18N[lang()] || I18N.tr)[key] || key; }
function esc(s) { return String(s ?? "").replace(/[&<>"']/g, m => ({ "&":"&amp;","<":"&lt;",">":"&gt;",'"':"&quot;","'":"&#39;" }[m])); }
function palName(p) { return p.source === "preset" && I18N[lang()]["pal_" + p.id] ? t("pal_" + p.id) : p.name; }

function applyThemeAndAccent(mode, accentKey) {
  const acc = ACCENTS.find(a => a.key === accentKey) || ACCENTS[0];
  const root = document.documentElement;
  root.setAttribute("data-theme", mode);
  root.style.setProperty("--accent", mode === "light" ? acc.light : acc.dark);
  root.style.setProperty("--aura1", acc.a1);
  root.style.setProperty("--aura2", acc.a2);
  root.style.setProperty("--accent-soft", mode === "light" ? acc.light + "1a" : acc.dark + "24");
  root.style.setProperty("--accent-ink", mode === "light" ? "#FFFFFF" : "#0B0D10");
}

function applyTranslations() {
  document.documentElement.lang = lang();
  document.querySelectorAll("[data-i18n]").forEach(el => {
    const val = t(el.dataset.i18n);
    if (val) el.textContent = val;
  });
  document.querySelectorAll("[data-i18n-ph]").forEach(el => {
    const val = t(el.dataset.i18nPh);
    if (val) el.placeholder = val;
  });
  document.getElementById("btn-quick-lang").textContent = lang().toUpperCase();
  const titleMap = {
    lighting: ["titleLighting", "subLighting"],
    palettes: ["titlePalettes", "subPalettes"],
    effects: ["titleEffects", "subEffects"],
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
  toastTimer = setTimeout(() => { el.hidden = true; }, 2600);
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

function devEffectiveTriplet(d) {
  const app = serverData.appState;
  const st = app.syncAll ? app.globalState : (d.state || app.globalState);
  if (!d.useOwnColors) return [st.primaryHex, st.secondaryHex, st.tertiaryHex];
  return [
    d.ownPrimaryHex || st.primaryHex,
    d.ownSecondaryHex || st.secondaryHex,
    d.ownTertiaryHex || st.tertiaryHex
  ];
}

function activeDevice() {
  if (selectedTarget === "all" || !serverData) return null;
  const d = (serverData.appState.devices || []).find(x => x.id === selectedTarget);
  if (!d) selectedTarget = "all";
  return d || null;
}

function activeSlotHex() {
  const g = serverData.appState.globalState;
  const dev = activeDevice();
  if (!dev) return g[activeColorSlot + "Hex"] || g.primaryHex;
  const tri = devEffectiveTriplet(dev);
  const idx = activeColorSlot === "secondary" ? 1 : activeColorSlot === "tertiary" ? 2 : 0;
  return tri[idx];
}

function renderAll() {
  if (!serverData) return;
  const app = serverData.appState;
  auraEnabled = app.auraEnabled !== false;
  applyThemeAndAccent(app.themeMode || "dark", app.accentKey || "KEHRIBAR");
  applyTranslations();

  const g = app.globalState;
  const devs = (app.devices || []).slice().sort((a, b) => a.zoneOrder - b.zoneOrder);
  const connectedCount = devs.filter(d => d.connected).length;

  document.getElementById("connected-summary").textContent = `${connectedCount} / ${devs.length} ${lang() === "en" ? "connected" : "bağlı"}`;
  document.getElementById("sync-status-label").textContent = app.syncAll ? t("syncLocked") : t("syncIndependent");
  document.getElementById("btn-power").classList.toggle("on", !!g.power);

  // Motherboard badge & notices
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
  const hasPcLight = devs.some(d => d.protocol === "msi" || d.protocol === "openrgb" || d.protocol === "razer");
  document.getElementById("pc-guide-bar").hidden = previewMode || needMsiAdmin || hasPcLight;

  // VIEW 1: Zone Cards
  renderZoneCards(devs);

  // Selected target header & Color Wheel
  const selDev = activeDevice();
  const targetChip = document.getElementById("selected-target-chip");
  targetChip.textContent = `${t("selectedPrefix")} ${selDev ? selDev.name : t("allLights")}`;
  document.getElementById("btn-reset-zone").hidden = !(selDev && selDev.useOwnColors);

  const tri = selDev ? devEffectiveTriplet(selDev) : [g.primaryHex, g.secondaryHex, g.tertiaryHex];
  document.getElementById("dot-primary").style.background = tri[0];
  document.getElementById("code-primary").textContent = tri[0];
  document.getElementById("dot-secondary").style.background = tri[1];
  document.getElementById("code-secondary").textContent = tri[1];
  document.getElementById("dot-tertiary").style.background = tri[2];
  document.getElementById("code-tertiary").textContent = tri[2];
  document.querySelectorAll(".ctab").forEach(b => b.classList.toggle("active", b.dataset.slot === activeColorSlot));
  syncColorStudioFromHex(activeSlotHex());

  document.getElementById("rng-brightness").value = g.brightness;
  document.getElementById("lbl-brightness").textContent = `${g.brightness}%`;
  document.getElementById("rng-speed").value = g.speed;
  document.getElementById("lbl-speed").textContent = `${g.speed}%`;
  document.getElementById("rng-spread").value = g.waveSpread;
  document.getElementById("lbl-spread").textContent = `${g.waveSpread}%`;
  document.getElementById("rng-kelvin").value = g.kelvin;
  document.getElementById("lbl-kelvin").textContent = `${g.kelvin} K`;
  document.getElementById("kelvin-row").style.display = g.effect === "daylight" ? "block" : "none";

  // Saved colors
  const swGrid = document.getElementById("swatch-grid");
  swGrid.innerHTML = "";
  for (const c of app.savedColors || []) {
    const el = document.createElement("div");
    el.className = "swatch";
    el.title = `${c.name} · ${c.hex}`;
    el.innerHTML = `<div class="sw-dot" style="background:${c.hex}"></div><div class="sw-name">${esc(c.name)}</div><button class="del-x">×</button>`;
    el.onclick = e => {
      if (e.target.classList.contains("del-x")) return;
      applyColorToSelection(c.hex, true);
    };
    el.querySelector(".del-x").onclick = e => { e.stopPropagation(); send({ action: "deleteColor", id: c.id }); };
    swGrid.appendChild(el);
  }

  // VIEW 2: Palettes & Builder
  renderPalettesView(devs);

  // VIEW 3: Effects & Sync Stage
  document.getElementById("chk-sync").checked = !!app.syncAll;
  document.getElementById("chk-autosync").checked = app.autoSync !== false;
  document.getElementById("stage-proto-count").textContent = `${devs.length}`;

  renderScreenCard(app, g, devs);

  const efGrid = document.getElementById("effect-grid");
  efGrid.innerHTML = "";
  for (const ef of EFFECTS) {
    const b = document.createElement("button");
    b.className = "ef-card" + (g.effect === ef.id ? " active" : "");
    b.innerHTML = `<div class="ef-bar" style="background:${ef.grad}"></div><div class="ef-name">${lang() === "en" ? ef.en : ef.tr}</div>`;
    b.onclick = () => { g.effect = ef.id; g.power = true; renderAll(); send({ action: "updateLighting", deviceId: "all", effect: ef.id, power: true }); };
    efGrid.appendChild(b);
  }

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

  const stageNodes = document.getElementById("stage-nodes");
  stageNodes.innerHTML = "";
  if (devs.length === 0) {
    stageNodes.innerHTML = `<div class="empty">${t("noDevices")}</div>`;
  } else {
    for (const d of devs) {
      const n = document.createElement("div");
      n.className = "stage-node";
      n.dataset.id = d.id;
      const hex = d.liveHex && d.liveHex !== "#000000" ? d.liveHex : devEffectiveTriplet(d)[0];
      const latLabel = app.autoSync !== false && d.measuredLatencyMs > 0
        ? `AUTO ~${Math.round(d.measuredLatencyMs)}ms`
        : `${d.latencyOffsetMs >= 0 ? "+" : ""}${d.latencyOffsetMs}ms`;
      n.innerHTML = `<div class="node-orb" style="background:${hex};box-shadow:0 0 14px ${hex}77"></div><div class="node-meta"><div class="node-name">${esc(d.name)}</div><div class="node-sub">${esc(d.protocol.toUpperCase())} · ${latLabel}</div></div>`;
      stageNodes.appendChild(n);
    }
    const lineCols = devs.map(d => d.liveHex && d.liveHex !== "#000000" ? d.liveHex : devEffectiveTriplet(d)[0]);
    document.getElementById("stage-wave-line").style.background = lineCols.length > 1
      ? `linear-gradient(90deg, ${lineCols.join(",")})`
      : lineCols[0];
  }

  // VIEW 4: Devices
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

  // VIEW 6: Settings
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
    b.innerHTML = `<span class="acc-dot" style="background:${app.themeMode === "light" ? a.light : a.dark}"></span><span>${lang() === "en" ? a.en : a.tr}</span>`;
    b.onclick = () => {
      app.accentKey = a.key; renderAll();
      send({ action: "setUiPrefs", accentKey: a.key });
    };
    accGrid.appendChild(b);
  }
  renderOnboarding();
}

// ---------- VIEW 1: Clean Zone Selector Cards ----------
function renderScreenCard(app, g, devs) {
  const on = g.effect === "screen_ambient";
  document.getElementById("screen-card").hidden = !on;
  // Bu efektte hız kaydırıcısı renk geçişinin yumuşaklığını ayarlar.
  document.querySelector('[data-i18n="speed"]').textContent = t(on ? "screenResponse" : "speed");
  if (!on) return;

  const screens = serverData.screens || [];
  const sel = document.getElementById("sel-screen");
  const current = screens.some(s => s.id === app.screenMonitor) ? app.screenMonitor : screens.find(s => s.primary)?.id;
  sel.innerHTML = screens.map(s =>
    `<option value="${esc(s.id)}" ${s.id === current ? "selected" : ""}>${t("screenName")} ${esc(s.number)} · ${s.width}×${s.height}${s.primary ? ` (${t("screenPrimary")})` : ""}</option>`).join("");
  sel.onchange = () => { app.screenMonitor = sel.value; send({ action: "setScreenMonitor", id: sel.value }); };

  const box = document.getElementById("screen-zones");
  box.innerHTML = "";
  for (const d of devs.filter(x => x.enabled)) {
    const row = document.createElement("label");
    row.className = "screen-field";
    row.innerHTML = `<span title="${esc(d.name)}">${esc(d.name)}</span><select>${["full", "left", "right", "top", "bottom"].map(z =>
      `<option value="${z}" ${z === (d.screenZone || "full") ? "selected" : ""}>${t("zone_" + z)}</option>`).join("")}</select>`;
    row.querySelector("select").onchange = e => { d.screenZone = e.target.value; send({ action: "updateDevice", id: d.id, screenZone: e.target.value }); };
    box.appendChild(row);
  }
}

function renderZoneCards(devs) {
  const wrap = document.getElementById("zone-cards");
  document.getElementById("zone-count-pill").textContent = `${devs.length}`;
  wrap.innerHTML = "";

  const gHex = serverData.appState.globalState.primaryHex;
  const allCard = document.createElement("div");
  allCard.className = "zone-card all-card" + (selectedTarget === "all" ? " active" : "");
  allCard.innerHTML = `
    <div class="zone-card-left">
      <div class="zone-orb" style="background:${gHex};box-shadow:0 0 12px ${gHex}66"></div>
      <div class="zone-card-meta">
        <div class="zone-card-name">${esc(t("allLights"))}</div>
        <div class="zone-card-sub">${esc(t("allLightsSub"))}</div>
      </div>
    </div>
  `;
  allCard.onclick = () => { selectedTarget = "all"; renderAll(); };
  wrap.appendChild(allCard);

  if (devs.length === 0) {
    const empty = document.createElement("div");
    empty.className = "empty";
    empty.textContent = t("noDevices");
    wrap.appendChild(empty);
    return;
  }

  for (const d of devs) {
    const hex = devEffectiveTriplet(d)[0];
    const card = document.createElement("div");
    card.className = "zone-card" + (selectedTarget === d.id ? " active" : "");
    card.dataset.id = d.id;
    const pasteBtn = copiedHex
      ? `<button class="btn btn-xs btn-paste" data-a="paste" title="${copiedHex}">${esc(t("pasteBtn"))}</button>`
      : "";
    card.innerHTML = `
      <div class="zone-card-left">
        <div class="zone-orb" style="background:${hex};box-shadow:0 0 12px ${hex}66"></div>
        <div class="zone-card-meta">
          <div class="zone-card-name" title="${esc(t("zoneHintDouble"))}">${esc(d.name)}</div>
          <div class="zone-card-sub">
            <span class="dot ${d.connected ? "ok" : ""}"></span>
            <span>${esc(d.protocol.toUpperCase())}${d.useOwnColors ? " · " + esc(t("ownColor")) : ""}</span>
          </div>
        </div>
      </div>
      <div class="zone-card-acts">
        <button class="btn btn-xs btn-secondary" data-a="copy">${esc(t("copyBtn"))}</button>
        ${pasteBtn}
      </div>
    `;
    card.onclick = e => {
      if (e.target.closest("button")) return;
      selectedTarget = d.id;
      renderAll();
    };
    card.querySelector(".zone-card-name").ondblclick = async e => {
      e.stopPropagation();
      const n = await openModal(t("modalZoneTitle"));
      if (n && n.trim()) {
        d.name = n.trim();
        renderAll();
        send({ action: "updateDevice", id: d.id, name: n.trim() });
      }
    };
    card.querySelector('[data-a="copy"]').onclick = e => {
      e.stopPropagation();
      copiedHex = hex.toUpperCase();
      navigator.clipboard?.writeText(copiedHex).catch(() => {});
      showToast(`${t("copiedFrom")}: ${copiedHex}`);
      renderZoneCards(devs);
    };
    const pBtn = card.querySelector('[data-a="paste"]');
    if (pBtn) {
      pBtn.onclick = e => {
        e.stopPropagation();
        const c = copiedHex;
        d.useOwnColors = true;
        d.ownPrimaryHex = c;
        if (!d.ownSecondaryHex) d.ownSecondaryHex = c;
        if (!d.ownTertiaryHex) d.ownTertiaryHex = c;
        showToast(`${t("pastedTo")} → ${d.name} (${c})`);
        selectedTarget = d.id;
        renderAll();
        send({ action: "setDeviceColors", id: d.id, useOwn: true, primaryHex: c, secondaryHex: c, tertiaryHex: c });
      };
    }
    wrap.appendChild(card);
  }
}

function bandInk(hex) {
  const [r, g, b] = hexToRgb(hex).map(v => {
    const c = v / 255;
    return c <= 0.04045 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4);
  });
  const lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;
  return lum > 0.32 ? "color:#141210;text-shadow:none;" : "color:rgba(255,255,255,0.95);text-shadow:0 1px 3px rgba(0,0,0,0.65);";
}

// ---------- VIEW 2: Palettes & Custom Builder ----------
function renderPalettesView(devs) {
  const builder = document.getElementById("palette-builder");
  builder.hidden = !pbOpen;
  const openBtn = document.getElementById("btn-open-pal-builder");
  if (openBtn) openBtn.hidden = pbOpen;
  if (pbOpen) {
    const rows = document.getElementById("pb-rows");
    rows.innerHTML = "";
    const swatches = serverData.appState.savedColors || [];
    if (devs.length === 0) {
      rows.innerHTML = `<div class="empty">${t("noDevices")}</div>`;
    } else {
      for (const d of devs) {
        if (!pbDraft[d.id]) pbDraft[d.id] = devEffectiveTriplet(d)[0];
        const hex = pbDraft[d.id];
        const row = document.createElement("div");
        row.className = "pb-row";
        const chipsHtml = swatches.map(s => `<button type="button" class="pb-chip" data-hex="${s.hex}" title="${esc(s.name)}" style="background:${s.hex}"></button>`).join("");
        const pasteHtml = pbCopied ? `<button type="button" class="btn btn-xs btn-paste" data-a="paste">${esc(t("pasteBtn"))}</button>` : "";
        row.innerHTML = `
          <div><div class="pb-row-name">${esc(d.name)}</div><div class="pb-row-sub">${esc(d.protocol.toUpperCase())}</div></div>
          <div class="pb-pick">
            <input type="color" value="${hex.toLowerCase()}" />
            <span class="pb-hex">${hex}</span>
          </div>
          <div class="pb-chips">${chipsHtml}</div>
          <div class="zone-card-acts">
            <button type="button" class="btn btn-xs btn-secondary" data-a="copy">${esc(t("copyBtn"))}</button>
            ${pasteHtml}
          </div>
        `;
        const colInp = row.querySelector('input[type="color"]');
        const hexLbl = row.querySelector(".pb-hex");
        colInp.oninput = () => {
          pbDraft[d.id] = colInp.value.toUpperCase();
          hexLbl.textContent = pbDraft[d.id];
        };
        row.querySelectorAll(".pb-chip").forEach(ch => {
          ch.onclick = () => {
            pbDraft[d.id] = ch.dataset.hex.toUpperCase();
            colInp.value = pbDraft[d.id].toLowerCase();
            hexLbl.textContent = pbDraft[d.id];
          };
        });
        row.querySelector('[data-a="copy"]').onclick = () => {
          pbCopied = pbDraft[d.id];
          showToast(`${t("copiedFrom")}: ${pbCopied}`);
          renderPalettesView(devs);
        };
        const pBtn = row.querySelector('[data-a="paste"]');
        if (pBtn) pBtn.onclick = () => {
          pbDraft[d.id] = pbCopied;
          renderPalettesView(devs);
        };
        rows.appendChild(row);
      }
    }
  }

  const pg = document.getElementById("palette-grid");
  pg.innerHTML = "";
  const palettes = serverData.appState.palettes || [];
  const groupIds = [...new Set(devs.map(d => d.groupId))];
  for (const p of palettes) {
    const card = document.createElement("div");
    card.className = "palette-card";
    const entries = p.entries || [];
    const bandsHtml = entries.map((e, i) => {
      let lbl = `#${i + 1}`;
      if (e.target.startsWith("device:")) {
        const dv = devs.find(x => x.id === e.target.slice(7));
        lbl = dv ? dv.name : e.primaryHex;
      } else if (e.target.startsWith("group:")) {
        lbl = e.target.slice(6) === "g-inner" ? (lang() === "en" ? "PC" : "PC") : "LED";
      } else if (e.target.startsWith("slot:")) {
        const sIdx = parseInt(e.target.slice(5), 10);
        lbl = devs.filter(d => groupIds.indexOf(d.groupId) === sIdx).map(d => d.name).join(" + ") || e.primaryHex;
      }
      return `<div class="pal-band" style="background:${e.primaryHex}" title="${esc(lbl)} · ${e.primaryHex}"><span style="${bandInk(e.primaryHex)}">${esc(lbl)}</span></div>`;
    }).join("");
    card.innerHTML = `
      <div class="palette-head">
        <div class="palette-name">${esc(palName(p))}</div>
        <button class="btn btn-xs btn-danger" data-a="del">×</button>
      </div>
      <div class="palette-swatches">${bandsHtml}</div>
      <div class="palette-actions">
        <button class="btn btn-sm btn-primary" data-a="apply">${esc(t("applyBtn"))}</button>
        <button class="btn btn-sm btn-secondary" data-a="upd" title="${esc(t("updatePalHint"))}">${esc(t("updateBtn"))}</button>
        <button class="btn btn-sm btn-secondary" data-a="dup">${esc(t("duplicateBtn"))}</button>
      </div>
    `;
    card.querySelector('[data-a="apply"]').onclick = () => {
      if (previewMode) {
        entries.forEach(e => {
          if (e.target.startsWith("device:")) {
            const d = devs.find(x => x.id === e.target.slice(7));
            if (d) { d.useOwnColors = true; d.ownPrimaryHex = e.primaryHex; }
          } else if (e.target.startsWith("slot:")) {
            for (const d of devs.filter(x => groupIds.indexOf(x.groupId) === +e.target.slice(5))) { d.useOwnColors = true; d.ownPrimaryHex = e.primaryHex; }
          }
        });
        showToast(palName(p));
        renderAll();
      } else {
        send({ action: "applyPalette", id: p.id });
        showToast(palName(p));
      }
    };
    card.querySelector('[data-a="upd"]').onclick = () => send({ action: "updatePalette", id: p.id });
    card.querySelector('[data-a="dup"]').onclick = async () => {
      const n = await openModal(t("modalPaletteTitle"));
      if (n !== null) send({ action: "duplicatePalette", id: p.id, name: n.trim() });
    };
    card.querySelector('[data-a="del"]').onclick = () => send({ action: "deletePalette", id: p.id });
    pg.appendChild(card);
  }
}

// ---------- Interactive Color Wheel + RGB/HSV Helpers ----------
function hexToRgb(hex) {
  const s = (hex || "#E07B10").replace("#", "");
  return [parseInt(s.slice(0,2),16)||0, parseInt(s.slice(2,4),16)||0, parseInt(s.slice(4,6),16)||0];
}
function rgbToHex(r, g, b) {
  return "#" + [r,g,b].map(v => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2,"0")).join("").toUpperCase();
}
function rgbToHsv(r, g, b) {
  r /= 255; g /= 255; b /= 255;
  const max = Math.max(r,g,b), min = Math.min(r,g,b), d = max - min;
  let h = 0;
  if (d !== 0) {
    if (max === r) h = ((g - b) / d + (g < b ? 6 : 0));
    else if (max === g) h = ((b - r) / d + 2);
    else h = ((r - g) / d + 4);
    h *= 60;
  }
  const s = max === 0 ? 0 : d / max;
  return [h, s, max];
}
function hsvToRgb(h, s, v) {
  h = ((h % 360) + 360) % 360;
  const c = v * s, x = c * (1 - Math.abs((h / 60) % 2 - 1)), m = v - c;
  let r=0,g=0,b=0;
  if (h < 60) [r,g,b]=[c,x,0];
  else if (h < 120) [r,g,b]=[x,c,0];
  else if (h < 180) [r,g,b]=[0,c,x];
  else if (h < 240) [r,g,b]=[0,x,c];
  else if (h < 300) [r,g,b]=[x,0,c];
  else [r,g,b]=[c,0,x];
  return [Math.round((r+m)*255), Math.round((g+m)*255), Math.round((b+m)*255)];
}

function drawColorWheel() {
  if (wheelDrawn) return;
  const cv = document.getElementById("colorWheel");
  if (!cv) return;
  const ctx = cv.getContext("2d");
  const w = cv.width, h = cv.height, cx = w / 2, cy = h / 2, r = cx - 1;
  const img = ctx.createImageData(w, h);
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const dx = x - cx, dy = y - cy;
      const dist = Math.hypot(dx, dy);
      if (dist <= r) {
        let ang = Math.atan2(dy, dx) * (180 / Math.PI);
        if (ang < 0) ang += 360;
        const [rr, gg, bb] = hsvToRgb(ang, dist / r, 1);
        const idx = (y * w + x) * 4;
        img.data[idx] = rr; img.data[idx + 1] = gg; img.data[idx + 2] = bb;
        img.data[idx + 3] = dist > r - 1.5 ? Math.round((r - dist) / 1.5 * 255) : 255;
      }
    }
  }
  ctx.putImageData(img, 0, 0);
  wheelDrawn = true;
}

function syncColorStudioFromHex(hex) {
  drawColorWheel();
  const [r, g, b] = hexToRgb(hex);
  const [h, s, v] = rgbToHsv(r, g, b);
  wheelVal = Math.max(0.05, v);

  document.getElementById("hex-preview").style.background = hex;
  document.getElementById("hx-active").value = hex;
  document.getElementById("pk-active").value = hex;
  document.getElementById("rng-ch-r").value = r;
  document.getElementById("lbl-ch-r").textContent = r;
  document.getElementById("rng-ch-g").value = g;
  document.getElementById("lbl-ch-g").textContent = g;
  document.getElementById("rng-ch-b").value = b;
  document.getElementById("lbl-ch-b").textContent = b;
  document.getElementById("rng-ch-v").value = Math.round(wheelVal * 100);
  document.getElementById("lbl-ch-v").textContent = `${Math.round(wheelVal * 100)}%`;
  document.getElementById("hsv-readout").textContent = `H ${Math.round(h)}° · S ${Math.round(s * 100)}% · V ${Math.round(v * 100)}%`;

  const cur = document.getElementById("wheel-cursor");
  if (cur) {
    const rad = 91 * s;
    const angle = h * (Math.PI / 180);
    cur.style.left = `${92 + rad * Math.cos(angle)}px`;
    cur.style.top = `${92 + rad * Math.sin(angle)}px`;
    cur.style.background = hex;
  }
}

function applyColorToSelection(hex, immediate = false) {
  if (!serverData) return;
  hex = hex.toUpperCase();
  const g = serverData.appState.globalState;
  const field = activeColorSlot + "Hex";
  const dev = activeDevice();

  if (dev) {
    const tri = devEffectiveTriplet(dev);
    dev.useOwnColors = true;
    dev.ownPrimaryHex = activeColorSlot === "primary" ? hex : tri[0];
    dev.ownSecondaryHex = activeColorSlot === "secondary" ? hex : tri[1];
    dev.ownTertiaryHex = activeColorSlot === "tertiary" ? hex : tri[2];
    document.getElementById("dot-" + activeColorSlot).style.background = hex;
    document.getElementById("code-" + activeColorSlot).textContent = hex;
    document.getElementById("btn-reset-zone").hidden = false;
    syncColorStudioFromHex(hex);
    const orb = document.querySelector(`.zone-card[data-id="${dev.id}"] .zone-orb`);
    if (orb && activeColorSlot === "primary") {
      orb.style.background = hex;
      orb.style.boxShadow = `0 0 12px ${hex}66`;
    }
    const payload = {
      action: "setDeviceColors", id: dev.id, useOwn: true,
      primaryHex: dev.ownPrimaryHex, secondaryHex: dev.ownSecondaryHex, tertiaryHex: dev.ownTertiaryHex
    };
    clearTimeout(deb);
    if (immediate) send(payload);
    else deb = setTimeout(() => send(payload), 40);
    return;
  }

  g[field] = hex;
  g.power = true;
  (serverData.appState.devices || []).forEach(d => { d.useOwnColors = false; });

  let switchToStatic = false;
  if (activeColorSlot === "primary" && !COLOR_USING_EFFECTS.has(g.effect)) {
    g.effect = "static";
    switchToStatic = true;
  }

  document.getElementById("dot-" + activeColorSlot).style.background = hex;
  document.getElementById("code-" + activeColorSlot).textContent = hex;
  syncColorStudioFromHex(hex);
  if (activeColorSlot === "primary") {
    document.querySelectorAll(".zone-orb").forEach(o => { o.style.background = hex; o.style.boxShadow = `0 0 12px ${hex}66`; });
  }
  if (switchToStatic) renderAll();

  const payload = { action: "updateLighting", deviceId: "all", power: true };
  payload[field] = hex;
  if (switchToStatic) payload.effect = "static";
  clearTimeout(deb);
  if (immediate) send(payload);
  else deb = setTimeout(() => send(payload), 40);
}

// ---------- Onboarding Wizard ----------
function setObStep(step) {
  obStep = step;
  document.querySelectorAll(".ob-step").forEach(el => el.classList.toggle("active", +el.dataset.step <= step));
  document.querySelectorAll(".ob-pane").forEach((el, idx) => el.classList.toggle("active", idx + 1 === step));
}

function renderOnboarding() {
  const overlay = document.getElementById("onboarding-overlay");
  if (!overlay || !serverData) return;
  const app = serverData.appState;
  const shouldShow = previewOnboarding || obManuallyOpened || (!previewMode && !app.onboardingCompleted);
  overlay.hidden = !shouldShow;
  if (!shouldShow) return;

  document.getElementById("ob-lang-tr").classList.toggle("active", lang() === "tr");
  document.getElementById("ob-lang-en").classList.toggle("active", lang() === "en");
  document.getElementById("ob-chk-autosync").checked = app.autoSync !== false;
  document.getElementById("ob-chk-autostart").checked = !!app.autostartEnabled;

  const pc = serverData.pcInfo || {};
  document.getElementById("ob-board-name").textContent = pc.motherboardModel || "PC";
  const msi = serverData.providers?.msi || {};
  const pcBox = document.getElementById("ob-pc-status");
  if (msi.connected) {
    pcBox.innerHTML = `<span style="color:var(--ok);font-weight:600;">✓ ${esc(msi.message)}</span>`;
  } else if (msi.dllPresent && !serverData.isElevated) {
    pcBox.innerHTML = `<span>${esc(t("msiNeedAdmin"))}</span><button class="btn btn-sm btn-primary" id="ob-btn-uac">${esc(t("msiEnableAdmin"))}</button>`;
    const uBtn = document.getElementById("ob-btn-uac");
    if (uBtn) uBtn.onclick = () => send({ action: "restartAsAdmin" });
  } else {
    pcBox.innerHTML = `<span>${esc(serverData.providers?.openrgb?.message || t("pcGuideText"))}</span><button class="btn btn-sm btn-secondary" id="ob-btn-orgb">${esc(t("connectOpenRgb"))}</button>`;
    const oBtn = document.getElementById("ob-btn-orgb");
    if (oBtn) oBtn.onclick = () => send({ action: "connectOpenRgb", host: "127.0.0.1", port: 6742 });
  }

  const bleList = document.getElementById("ob-ble-list");
  bleList.innerHTML = "";
  const found = serverData.bleDiscovered || [];
  if (found.length === 0) {
    bleList.innerHTML = `<div class="empty">${serverData.bleScanning ? (lang()==="en"?"Scanning Bluetooth LE...":"Bluetooth LE taranıyor...") : t("noBleFound")}</div>`;
  } else {
    for (const b of found) {
      const already = (app.devices || []).some(d => d.address.toUpperCase() === (b.macDisplay || "").toUpperCase());
      const row = document.createElement("div");
      row.className = "ble-row";
      row.innerHTML = `<span><strong>${esc(b.name)}</strong> · ${esc(b.macDisplay)} · ${b.rssi} dBm</span><button class="btn btn-sm ${already?"btn-secondary":"btn-primary"}" ${already?"disabled":""}>${already ? "✓" : t("addBtn")}</button>`;
      if (!already) row.querySelector("button").onclick = () => send({ action: "addDevice", name: b.name, protocol: b.suggestedProtocol, address: b.macDisplay, ledCount: 30 });
      bleList.appendChild(row);
    }
  }

  const obAcc = document.getElementById("ob-accent-grid");
  obAcc.innerHTML = "";
  for (const a of ACCENTS) {
    const b = document.createElement("button");
    b.className = "accent-btn" + (app.accentKey === a.key ? " active" : "");
    b.innerHTML = `<span class="acc-dot" style="background:${a.dark}"></span><span>${lang() === "en" ? a.en : a.tr}</span>`;
    b.onclick = () => { app.accentKey = a.key; renderAll(); send({ action: "setUiPrefs", accentKey: a.key }); };
    obAcc.appendChild(b);
  }
}

function updateLiveFrames(frames) {
  if (!frames) return;
  const cols = [];
  for (const f of frames) {
    const orb = document.querySelector(`.stage-node[data-id="${f.id}"] .node-orb`);
    if (orb) {
      orb.style.background = f.hex;
      orb.style.boxShadow = f.hex === "#000000" ? "none" : `0 0 14px ${f.hex}88`;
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
  ctx.strokeStyle = "rgba(128,120,112,0.14)"; ctx.lineWidth = 1;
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
  plot(p => p.cpuTemp, 20, 100, "#C85A3A");
  plot(p => p.gpuTemp, 20, 100, "#1FA8B8");
  plot(p => p.cpuFanRpm, 0, 2800, "#189A68");
  plot(p => p.caseFanAvgRpm, 0, 2800, "#E07B10");
}

// Low-CPU Analog Ambient Aura Canvas (renk-uyumu alpha limits: 0.16 dark / 0.07 light)
(function initAura() {
  const cv = document.getElementById("auraCanvas");
  const ctx = cv.getContext("2d");
  const t0 = performance.now();
  function hexRgb(h) {
    const s = h.replace("#", "");
    return [parseInt(s.slice(0,2),16)||0, parseInt(s.slice(2,4),16)||0, parseInt(s.slice(4,6),16)||0];
  }
  function orb(x, y, rad, rgb, a) {
    const g = ctx.createRadialGradient(x, y, 0, x, y, rad);
    g.addColorStop(0, `rgba(${rgb[0]},${rgb[1]},${rgb[2]},${a})`);
    g.addColorStop(0.55, `rgba(${rgb[0]},${rgb[1]},${rgb[2]},${a*0.35})`);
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
      const c1 = hexRgb(style.getPropertyValue("--aura1").trim() || "#C45D0A");
      const c2 = hexRgb(style.getPropertyValue("--aura2").trim() || "#E09628");
      const sec = (now - t0) / 1000;
      const isDark = document.documentElement.getAttribute("data-theme") !== "light";
      const alpha = isDark ? 0.16 : 0.07;
      orb(w * (0.2 + 0.6 * (0.5 + 0.5 * Math.sin(sec / 23))), h * (0.22 + 0.5 * (0.5 + 0.5 * Math.cos(sec / 29))), Math.max(w,h) * 0.62, c1, alpha);
      orb(w * (0.8 - 0.6 * (0.5 + 0.5 * Math.sin(sec / 31))), h * (0.78 - 0.5 * (0.5 + 0.5 * Math.cos(sec / 26))), Math.max(w,h) * 0.58, c2, alpha * 0.85);
    }
    setTimeout(() => requestAnimationFrame(frame), 110);
  }
  requestAnimationFrame(frame);
})();

// ---------- Event Bindings ----------
document.querySelectorAll(".nav-btn").forEach(b => b.onclick = () => switchView(b.dataset.view));
document.getElementById("chk-sync").onchange = e => { if (serverData) { serverData.appState.syncAll = e.target.checked; renderAll(); } send({ action: "setSync", syncAll: e.target.checked }); };
document.getElementById("chk-autosync").onchange = e => { if (serverData) { serverData.appState.autoSync = e.target.checked; renderAll(); } send({ action: "setAutoSync", autoSync: e.target.checked }); };
document.getElementById("btn-msi-uac").onclick = () => send({ action: "restartAsAdmin" });
document.getElementById("btn-pc-guide-openrgb").onclick = () => send({ action: "connectOpenRgb", host: "127.0.0.1", port: 6742 });
document.getElementById("btn-auto-detect-pc").onclick = () => send({ action: "autoDetectPc" });
document.getElementById("btn-power").onclick = () => { if (!serverData) return; const g = serverData.appState.globalState; g.power = !g.power; renderAll(); send({ action: "updateLighting", deviceId: "all", power: g.power }); };
document.getElementById("btn-all-off").onclick = () => send({ action: "turnAllOff" });

document.getElementById("btn-reset-zone").onclick = () => {
  const dev = activeDevice();
  if (!dev) return;
  dev.useOwnColors = false;
  renderAll();
  send({ action: "setDeviceColors", id: dev.id, useOwn: false });
};

function pushLight(field, val) {
  if (!serverData) return;
  serverData.appState.globalState[field] = val;
  clearTimeout(deb);
  deb = setTimeout(() => { const m = { action: "updateLighting", deviceId: "all", power: true }; m[field] = val; send(m); }, 40);
}

document.querySelectorAll(".ctab").forEach(btn => {
  btn.onclick = () => { activeColorSlot = btn.dataset.slot; renderAll(); };
});

(function initWheelEvents() {
  const cv = document.getElementById("colorWheel");
  if (!cv) return;
  let dragging = false;
  function pickAt(e) {
    const rect = cv.getBoundingClientRect();
    const cx = rect.width / 2, cy = rect.height / 2;
    const dx = e.clientX - rect.left - cx, dy = e.clientY - rect.top - cy;
    const dist = Math.min(cx - 1, Math.hypot(dx, dy));
    let ang = Math.atan2(dy, dx) * (180 / Math.PI);
    if (ang < 0) ang += 360;
    const sat = Math.max(0, Math.min(1, dist / (cx - 1)));
    const [r, g, b] = hsvToRgb(ang, sat, Math.max(0.15, wheelVal));
    applyColorToSelection(rgbToHex(r, g, b), false);
  }
  cv.addEventListener("pointerdown", e => { dragging = true; cv.setPointerCapture(e.pointerId); pickAt(e); });
  cv.addEventListener("pointermove", e => { if (dragging) pickAt(e); });
  cv.addEventListener("pointerup", e => { if (dragging) { dragging = false; pickAt(e); } });
})();

["r","g","b"].forEach(ch => {
  document.getElementById("rng-ch-" + ch).oninput = () => {
    const r = +document.getElementById("rng-ch-r").value;
    const g = +document.getElementById("rng-ch-g").value;
    const b = +document.getElementById("rng-ch-b").value;
    applyColorToSelection(rgbToHex(r, g, b), false);
  };
});
document.getElementById("rng-ch-v").oninput = e => {
  wheelVal = Math.max(0.05, +e.target.value / 100);
  const [r, g, b] = hexToRgb(document.getElementById("hx-active").value);
  const [h, s] = rgbToHsv(r, g, b);
  const [nr, ng, nb] = hsvToRgb(h, s, wheelVal);
  applyColorToSelection(rgbToHex(nr, ng, nb), false);
};
document.getElementById("pk-active").oninput = e => applyColorToSelection(e.target.value, false);
document.getElementById("hx-active").onchange = e => {
  const v = e.target.value.trim().toUpperCase();
  if (/^#[0-9A-F]{6}$/.test(v)) applyColorToSelection(v, true);
};

document.getElementById("rng-brightness").oninput = e => { document.getElementById("lbl-brightness").textContent = `${e.target.value}%`; pushLight("brightness", +e.target.value); };
document.getElementById("rng-speed").oninput = e => { document.getElementById("lbl-speed").textContent = `${e.target.value}%`; pushLight("speed", +e.target.value); };
document.getElementById("rng-spread").oninput = e => { document.getElementById("lbl-spread").textContent = `${e.target.value}%`; pushLight("waveSpread", +e.target.value); };
document.getElementById("rng-kelvin").oninput = e => { document.getElementById("lbl-kelvin").textContent = `${e.target.value} K`; pushLight("kelvin", +e.target.value); };

document.getElementById("btn-save-color").onclick = async () => {
  const n = await openModal(t("modalColorTitle"));
  if (n !== null) send({ action: "saveColor", hex: activeSlotHex(), name: n });
};
document.getElementById("btn-save-preset").onclick = async () => {
  const n = await openModal(t("modalPresetTitle"));
  if (n && n.trim()) send({ action: "savePreset", name: n.trim() });
};
document.getElementById("btn-import-msi").onclick = () => send({ action: "importMsiColors" });

// Palette Builder controls
document.getElementById("btn-open-pal-builder").onclick = () => {
  pbOpen = true; pbDraft = {}; pbCopied = null;
  (serverData?.appState?.devices || []).forEach(d => { pbDraft[d.id] = devEffectiveTriplet(d)[0]; });
  document.getElementById("pb-name-inp").value = "";
  renderPalettesView((serverData?.appState?.devices || []).slice().sort((a,b) => a.zoneOrder - b.zoneOrder));
  document.getElementById("pb-name-inp").focus();
};
document.getElementById("btn-cancel-pal-builder").onclick = () => { pbOpen = false; renderAll(); };
document.getElementById("btn-commit-pal-builder").onclick = () => {
  const name = document.getElementById("pb-name-inp").value.trim();
  if (!name) return showToast(t("modalPlaceholder"));
  const devs = (serverData?.appState?.devices || []).slice().sort((a,b) => a.zoneOrder - b.zoneOrder);
  const entries = devs.map(d => {
    const h = (pbDraft[d.id] || devEffectiveTriplet(d)[0]).toUpperCase();
    return { target: `device:${d.id}`, primaryHex: h, secondaryHex: h, tertiaryHex: h };
  });
  if (previewMode) {
    serverData.appState.palettes.unshift({ id: "user-" + Date.now(), name, source: "user", entries });
    pbOpen = false; renderAll(); return;
  }
  send({ action: "savePalette", name, entries });
  pbOpen = false;
  renderAll();
};

// Devices / Settings / Onboarding bindings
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

document.getElementById("ob-lang-tr").onclick = () => { if (serverData) { serverData.appState.language = "tr"; renderAll(); } send({ action: "setUiPrefs", language: "tr" }); };
document.getElementById("ob-lang-en").onclick = () => { if (serverData) { serverData.appState.language = "en"; renderAll(); } send({ action: "setUiPrefs", language: "en" }); };
document.getElementById("ob-skip").onclick = () => { obManuallyOpened = false; previewOnboarding = false; if (serverData) serverData.appState.onboardingCompleted = true; renderAll(); send({ action: "setUiPrefs", onboardingCompleted: true }); };
document.getElementById("ob-start-scan").onclick = () => { setObStep(2); send({ action: "autoDetectPc" }); send({ action: "bleScan" }); };
document.getElementById("ob-rescan-ble").onclick = () => send({ action: "bleScan" });
document.getElementById("ob-back-1").onclick = () => setObStep(1);
document.getElementById("ob-next-3").onclick = () => setObStep(3);
document.getElementById("ob-back-2").onclick = () => setObStep(2);
document.getElementById("ob-chk-autosync").onchange = e => { if (serverData) serverData.appState.autoSync = e.target.checked; send({ action: "setAutoSync", autoSync: e.target.checked }); };
document.getElementById("ob-chk-autostart").onchange = e => send({ action: "setAutostart", enabled: e.target.checked });
document.getElementById("ob-finish").onclick = () => { obManuallyOpened = false; previewOnboarding = false; if (serverData) serverData.appState.onboardingCompleted = true; renderAll(); send({ action: "setUiPrefs", onboardingCompleted: true }); };
document.getElementById("btn-reopen-wizard").onclick = () => { obManuallyOpened = true; setObStep(1); renderAll(); };

if (window.chrome && window.chrome.webview) {
  window.chrome.webview.addEventListener("message", ev => {
    const m = ev.data;
    if (!m) return;
    if (m.type === "state") { serverData = m.data; renderAll(); }
    else if (m.type === "frames") { updateLiveFrames(m.data); document.getElementById("screen-protected").hidden = !m.screenProtected; }
    else if (m.type === "telemetry") renderTelemetry(m.data, m.history);
    else if (m.type === "toast") showToast(m.message);
  });
}

// Strict headless screenshot preview dataset (zero personal data)
if (previewMode) {
  serverData = {
    isElevated: true,
    pcInfo: { motherboardModel: "Sample B850 Board", conflictGuardActive: true },
    serialPorts: ["COM3"],
    bleDiscovered: [],
    screens: [
      { id: "s2", number: "2", width: 1920, height: 1080, primary: false },
      { id: "s1", number: "1", width: 2560, height: 1440, primary: true }
    ],
    providers: {
      openrgb: { connected: true, message: "2 OpenRGB zones connected" },
      razer: { connected: false, message: "Ready" },
      msi: { dllPresent: false, connected: false, paused: false, message: "Optional SDK ready" }
    },
    appState: {
      themeMode: new URLSearchParams(location.search).get("theme") || "dark",
      accentKey: "KEHRIBAR",
      auraEnabled: true,
      language: "tr",
      autostartEnabled: true,
      onboardingCompleted: true,
      syncAll: true,
      autoSync: true,
      activePresetId: "pre-amber-flow",
      globalState: { power: true, effect: new URLSearchParams(location.search).get("effect") || "static", primaryHex: "#FFBF00", secondaryHex: "#E2725B", tertiaryHex: "#CBB59B", brightness: 92, speed: 46, waveSpread: 35, kelvin: 4200 },
      groups: [{ id: "g-outer", name: "" }, { id: "g-inner", name: "" }],
      devices: [
        { id: "d1", groupId: "g-inner", name: "CPU Fan", protocol: "openrgb", address: "0:0", ledCount: 16, enabled: true, connected: true, zoneOrder: 0, latencyOffsetMs: 0, calR: 1, calG: 1, calB: 1, useOwnColors: true, ownPrimaryHex: "#B06270", liveHex: "#B06270" },
        { id: "d2", groupId: "g-inner", name: "Kasa Fanları", protocol: "openrgb", address: "0:1", ledCount: 24, enabled: true, connected: true, zoneOrder: 1, latencyOffsetMs: 0, calR: 1, calG: 1, calB: 1, useOwnColors: true, ownPrimaryHex: "#E2725B", liveHex: "#E2725B" },
        { id: "d3", groupId: "g-outer", name: "Masa Şerit Sol", protocol: "ble_melk", address: "00:00:00:00:01:A1", ledCount: 60, enabled: true, connected: true, zoneOrder: 2, latencyOffsetMs: 35, calR: 1, calG: 0.96, calB: 0.88, useOwnColors: true, ownPrimaryHex: "#FFBF00", liveHex: "#FFBF00" },
        { id: "d4", groupId: "g-outer", name: "Masa Şerit Sağ", protocol: "ble_melk", address: "00:00:00:00:01:B2", ledCount: 60, enabled: true, connected: true, zoneOrder: 3, latencyOffsetMs: 35, calR: 1, calG: 0.96, calB: 0.88, useOwnColors: true, ownPrimaryHex: "#FFBF00", liveHex: "#FFBF00" }
      ],
      savedColors: [
        { id: "c-red", name: "Kırmızı", hex: "#FF0000", source: "preset" },
        { id: "c-orange", name: "Turuncu", hex: "#FF7A00", source: "preset" },
        { id: "c-amber", name: "Kehribar", hex: "#FFBF00", source: "preset" },
        { id: "c-yellow", name: "Sarı", hex: "#FFE600", source: "preset" },
        { id: "c-lime", name: "Limon Yeşili", hex: "#A6FF00", source: "preset" },
        { id: "c-green", name: "Yeşil", hex: "#00FF00", source: "preset" },
        { id: "c-emerald", name: "Zümrüt", hex: "#50C878", source: "preset" },
        { id: "c-mint", name: "Nane", hex: "#5CFFB0", source: "preset" },
        { id: "c-cyan", name: "Turkuaz", hex: "#40E0D0", source: "preset" },
        { id: "c-aqua", name: "Camgöbeği", hex: "#00FFFF", source: "preset" },
        { id: "c-sky", name: "Gök Mavisi", hex: "#38A8FF", source: "preset" },
        { id: "c-blue", name: "Mavi", hex: "#0000FF", source: "preset" },
        { id: "c-navy", name: "Lacivert", hex: "#000080", source: "preset" },
        { id: "c-purple", name: "Mor", hex: "#8000FF", source: "preset" },
        { id: "c-lilac", name: "Lila", hex: "#C8A2FF", source: "preset" },
        { id: "c-magenta", name: "Macenta", hex: "#FF00FF", source: "preset" },
        { id: "c-pink", name: "Pembe", hex: "#FF4FA3", source: "preset" },
        { id: "c-rose", name: "Gül Kurusu", hex: "#C0737A", source: "preset" },
        { id: "c-bordo", name: "Bordo", hex: "#800020", source: "preset" },
        { id: "c-terra", name: "Terakota", hex: "#E2725B", source: "preset" },
        { id: "c-coral", name: "Mercan", hex: "#FF7F50", source: "preset" },
        { id: "c-sage", name: "Adaçayı", hex: "#9CAF88", source: "preset" },
        { id: "c-cash", name: "Kaşmir", hex: "#CBB59B", source: "preset" },
        { id: "c-warm", name: "Sıcak Beyaz", hex: "#FFD9A8", source: "preset" },
        { id: "c-white", name: "Beyaz", hex: "#FFFFFF", source: "preset" }
      ],
      palettes: [
        { id: "pal-amber", name: "Kehribar & Kömür", source: "preset", entries: [{ target: "slot:0", primaryHex: "#FFBF00" }, { target: "slot:1", primaryHex: "#FF7A00" }, { target: "slot:2", primaryHex: "#FFD9A8" }, { target: "slot:3", primaryHex: "#B35900" }] },
        { id: "pal-rose", name: "Gül Kurusu & Kaşmir", source: "preset", entries: [{ target: "slot:0", primaryHex: "#C0737A" }, { target: "slot:1", primaryHex: "#CBB59B" }, { target: "slot:2", primaryHex: "#8B4A58" }, { target: "slot:3", primaryHex: "#E8C4B8" }] },
        { id: "pal-terra", name: "Sonbahar Terakota", source: "preset", entries: [{ target: "slot:0", primaryHex: "#E2725B" }, { target: "slot:1", primaryHex: "#FFBF00" }, { target: "slot:2", primaryHex: "#A33B20" }, { target: "slot:3", primaryHex: "#CBB59B" }] },
        { id: "pal-sage", name: "Adaçayı & Krem", source: "preset", entries: [{ target: "slot:0", primaryHex: "#9CAF88" }, { target: "slot:1", primaryHex: "#FFD9A8" }, { target: "slot:2", primaryHex: "#52704D" }, { target: "slot:3", primaryHex: "#CBB59B" }] },
        { id: "pal-sea", name: "Kuzey Denizi", source: "preset", entries: [{ target: "slot:0", primaryHex: "#40E0D0" }, { target: "slot:1", primaryHex: "#38A8FF" }, { target: "slot:2", primaryHex: "#50C878" }, { target: "slot:3", primaryHex: "#0050B3" }] },
        { id: "pal-bordo", name: "Gece Bordo", source: "preset", entries: [{ target: "slot:0", primaryHex: "#800020" }, { target: "slot:1", primaryHex: "#C0737A" }, { target: "slot:2", primaryHex: "#FFBF00" }, { target: "slot:3", primaryHex: "#5C142B" }] },
        { id: "pal-dusk", name: "Gün Batımı", source: "preset", entries: [{ target: "slot:0", primaryHex: "#FF5A1F" }, { target: "slot:1", primaryHex: "#FF4FA3" }, { target: "slot:2", primaryHex: "#FFBF00" }, { target: "slot:3", primaryHex: "#8000FF" }] },
        { id: "pal-deep", name: "Derin Okyanus", source: "preset", entries: [{ target: "slot:0", primaryHex: "#0000FF" }, { target: "slot:1", primaryHex: "#00FFFF" }, { target: "slot:2", primaryHex: "#000080" }, { target: "slot:3", primaryHex: "#40E0D0" }] },
        { id: "pal-pine", name: "Çam Ormanı", source: "preset", entries: [{ target: "slot:0", primaryHex: "#00A84F" }, { target: "slot:1", primaryHex: "#A6FF00" }, { target: "slot:2", primaryHex: "#50C878" }, { target: "slot:3", primaryHex: "#FFBF00" }] },
        { id: "pal-arctic", name: "Buzul", source: "preset", entries: [{ target: "slot:0", primaryHex: "#00FFFF" }, { target: "slot:1", primaryHex: "#FFFFFF" }, { target: "slot:2", primaryHex: "#38A8FF" }, { target: "slot:3", primaryHex: "#C8E8FF" }] },
        { id: "pal-ember", name: "Ateş & Köz", source: "preset", entries: [{ target: "slot:0", primaryHex: "#FF0000" }, { target: "slot:1", primaryHex: "#FF7A00" }, { target: "slot:2", primaryHex: "#FFBF00" }, { target: "slot:3", primaryHex: "#800020" }] },
        { id: "pal-blossom", name: "Kiraz Çiçeği", source: "preset", entries: [{ target: "slot:0", primaryHex: "#FF4FA3" }, { target: "slot:1", primaryHex: "#FFFFFF" }, { target: "slot:2", primaryHex: "#C8A2FF" }, { target: "slot:3", primaryHex: "#C0737A" }] },
        { id: "pal-neon", name: "Neon Gece", source: "preset", entries: [{ target: "slot:0", primaryHex: "#FF00FF" }, { target: "slot:1", primaryHex: "#00FFFF" }, { target: "slot:2", primaryHex: "#A6FF00" }, { target: "slot:3", primaryHex: "#FF7A00" }] },
        { id: "pal-mix", name: "Gökkuşağı", source: "preset", entries: [{ target: "slot:0", primaryHex: "#FF0000" }, { target: "slot:1", primaryHex: "#0000FF" }, { target: "slot:2", primaryHex: "#00FF00" }, { target: "slot:3", primaryHex: "#FFE600" }] }
      ],
      presets: [
        { id: "pre-amber-flow", name: "Kehribar Akış", effect: "tri_palette", primaryHex: "#FFBF00", secondaryHex: "#E2725B", tertiaryHex: "#CBB59B", brightness: 92 },
        { id: "pre-aurora", name: "Kuzey Işıkları", effect: "aurora", primaryHex: "#7D9B76", secondaryHex: "#1FA8B8", tertiaryHex: "#4A90E2", brightness: 90 },
        { id: "pre-fire", name: "Şömine", effect: "fire", primaryHex: "#D94E16", secondaryHex: "#FFBF00", tertiaryHex: "#7A1C08", brightness: 95 },
        { id: "pre-cinema", name: "Gece Sinema", effect: "cinema", primaryHex: "#FFBF00", secondaryHex: "#4D260A", tertiaryHex: "#CBB59B", brightness: 35 },
        { id: "pre-thermal", name: "Sıcaklık Takip", effect: "thermal", primaryHex: "#189A68", secondaryHex: "#FFBF00", tertiaryHex: "#E2725B", brightness: 95 },
        { id: "pre-audio", name: "Müzik Nabzı", effect: "audio_pulse", primaryHex: "#FFBF00", secondaryHex: "#1FA8B8", tertiaryHex: "#B06270", brightness: 100 }
      ]
    }
  };
  switchView(currentView);
  if (new URLSearchParams(location.search).get("builder") === "1") pbOpen = true;
  renderAll();
} else {
  send({ action: "getState" });
}
window.addEventListener("resize", drawTelemetryChart);
