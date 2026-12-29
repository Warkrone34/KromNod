let serverData = null;
let previewMode = new URLSearchParams(location.search).get("preview") === "1";
let previewOnboarding = new URLSearchParams(location.search).get("onboarding") === "1";
let currentView = new URLSearchParams(location.search).get("tab") || "lighting";
let latestHistory = [];
let modalResolve = null;
let toastTimer = null;
let auraEnabled = true;
let activeColorSlot = "primary"; // primary | secondary | tertiary
let wheelVal = 1.0; // HSV V (0.05..1.0)
let obStep = 1;
let obManuallyOpened = false;

const COLOR_USING_EFFECTS = new Set(["static", "breathing", "dual_fade", "tri_palette", "comet", "twinkle", "heartbeat", "strobe", "audio_pulse"]);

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

  document.getElementById("dot-primary").style.background = g.primaryHex;
  document.getElementById("code-primary").textContent = g.primaryHex;
  document.getElementById("dot-secondary").style.background = g.secondaryHex;
  document.getElementById("code-secondary").textContent = g.secondaryHex;
  document.getElementById("dot-tertiary").style.background = g.tertiaryHex;
  document.getElementById("code-tertiary").textContent = g.tertiaryHex;
  document.querySelectorAll(".ctab").forEach(b => b.classList.toggle("active", b.dataset.slot === activeColorSlot));
  syncColorStudioFromHex(g[activeColorSlot + "Hex"] || g.primaryHex);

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
      applyColorToActiveSlot(c.hex, true);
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
  renderZonesAndPalettes();
  renderOnboarding();
}

// ---------- Zones, groups & palettes ----------
let zoneSig = "";

function grpName(g) { return g.name || t(g.id === "g-outer" ? "grpOuter" : "grpInner"); }
function palName(p) { return p.source === "preset" && I18N[lang()]["pal_" + p.id] ? t("pal_" + p.id) : p.name; }

function devEff(d) {
  const app = serverData.appState;
  const st = app.syncAll ? app.globalState : (d.state || app.globalState);
  if (!d.useOwnColors) return [st.primaryHex, st.secondaryHex, st.tertiaryHex];
  return [d.ownPrimaryHex || st.primaryHex, d.ownSecondaryHex || st.secondaryHex, d.ownTertiaryHex || st.tertiaryHex];
}

function zonesSignature() {
  const app = serverData.appState;
  return JSON.stringify([
    app.groups, app.palettes, app.syncAll, lang(),
    app.globalState.primaryHex, app.globalState.secondaryHex, app.globalState.tertiaryHex,
    (app.devices || []).map(d => [d.id, d.name, d.groupId, d.useOwnColors, d.ownPrimaryHex, d.ownSecondaryHex, d.ownTertiaryHex, !!d.connected, d.zoneOrder])
  ]);
}

function colorInputs(cols, titles, inherit, onInput) {
  const wrap = document.createElement("div");
  wrap.className = "zone-colors";
  cols.forEach((hex, i) => {
    const inp = document.createElement("input");
    inp.type = "color";
    inp.value = hex.toLowerCase();
    inp.title = `${titles[i]} ${hex}`;
    if (inherit) inp.classList.add("inherit");
    let timer = null;
    inp.oninput = () => { clearTimeout(timer); timer = setTimeout(() => onInput(i, inp.value.toUpperCase()), 45); };
    wrap.appendChild(inp);
  });
  return wrap;
}

function renderZonesAndPalettes() {
  const zg = document.getElementById("zone-groups");
  if (!zg || !serverData) return;
  const sig = zonesSignature();
  if (sig === zoneSig) return;
  zoneSig = sig;

  const app = serverData.appState;
  const slotTitles = [t("slotPrimary"), t("slotSecondary"), t("slotTertiary")];
  const slotKeys = ["primaryHex", "secondaryHex", "tertiaryHex"];
  const ownKeys = ["ownPrimaryHex", "ownSecondaryHex", "ownTertiaryHex"];
  const devs = (app.devices || []).slice().sort((a, b) => a.zoneOrder - b.zoneOrder);
  const groups = app.groups || [];

  // Group rows (set one color for all members)
  zg.innerHTML = "";
  for (const g of groups) {
    const members = devs.filter(d => d.groupId === g.id);
    if (members.length === 0) continue;
    const eff = devEff(members[0]);
    const row = document.createElement("div");
    row.className = "zone-row group";
    const nm = document.createElement("div");
    nm.className = "zone-name";
    nm.innerHTML = `<div><div class="t">${esc(grpName(g))}</div><div class="s">${members.length} ${t("zonesCount")}</div></div>`;
    const cols = colorInputs(eff, slotTitles, false, (i, hex) => {
      for (const d of members) { d.useOwnColors = true; slotKeys.forEach((k, j) => { d[ownKeys[j]] = j === i ? hex : devEff(d)[j]; }); }
      zoneSig = zonesSignature();
      const m = { action: "setGroupColors", groupId: g.id }; m[slotKeys[i]] = hex; send(m);
    });
    const act = document.createElement("div");
    act.className = "zone-actions";
    act.innerHTML = `<button class="btn btn-sm btn-secondary" data-a="ren">${t("rename")}</button>` +
      (groups.length > 1 ? `<button class="btn btn-sm btn-danger" data-a="del">×</button>` : "");
    act.querySelector('[data-a="ren"]').onclick = async () => { const n = await openModal(t("modalGroupTitle")); if (n && n.trim()) send({ action: "renameGroup", id: g.id, name: n.trim() }); };
    const del = act.querySelector('[data-a="del"]');
    if (del) del.onclick = () => send({ action: "deleteGroup", id: g.id });
    row.append(nm, cols, act);
    zg.appendChild(row);
  }
  const addG = document.createElement("button");
  addG.className = "btn btn-sm btn-secondary";
  addG.textContent = t("addGroup");
  addG.onclick = async () => { const n = await openModal(t("modalGroupTitle")); if (n && n.trim()) send({ action: "addGroup", name: n.trim() }); };
  zg.appendChild(addG);

  // Zone rows (one per device / fan header)
  const zl = document.getElementById("zone-list");
  zl.innerHTML = "";
  if (devs.length === 0) zl.innerHTML = `<div class="empty">${t("noDevices")}</div>`;
  for (const d of devs) {
    const eff = devEff(d);
    const row = document.createElement("div");
    row.className = "zone-row";
    const nm = document.createElement("div");
    nm.className = "zone-name";
    nm.innerHTML = `<span class="dot ${d.connected ? "ok" : ""}"></span><div style="min-width:0"><div class="t">${esc(d.name)}</div><div class="s">${esc(d.protocol.toUpperCase())}${d.useOwnColors ? " · " + t("ownColor") : ""}</div></div>`;
    nm.querySelector(".t").ondblclick = async () => { const n = await openModal(t("modalZoneTitle")); if (n && n.trim()) send({ action: "updateDevice", id: d.id, name: n.trim() }); };
    const cols = colorInputs(eff, slotTitles, !d.useOwnColors, (i, hex) => {
      d.useOwnColors = true;
      const cur = devEff(d);
      slotKeys.forEach((k, j) => { d[ownKeys[j]] = j === i ? hex : cur[j]; });
      zoneSig = zonesSignature();
      const m = { action: "setDeviceColors", id: d.id, useOwn: true }; m[slotKeys[i]] = hex; send(m);
    });

    const act = document.createElement("div");
    act.className = "zone-actions";
    const grpSel = document.createElement("select");
    grpSel.className = "zone-grp-sel";
    grpSel.title = t("groupLabel");
    grpSel.innerHTML = groups.map(g => `<option value="${esc(g.id)}" ${g.id === d.groupId ? "selected" : ""}>${esc(grpName(g))}</option>`).join("");
    grpSel.onchange = () => send({ action: "setDeviceGroup", id: d.id, groupId: grpSel.value });

    const cpSel = document.createElement("select");
    cpSel.title = t("copyTo");
    cpSel.innerHTML = `<option value="">${t("copyTo")}</option>` +
      groups.map(g => `<option value="g:${esc(g.id)}">▸ ${esc(grpName(g))}</option>`).join("") +
      devs.filter(x => x.id !== d.id).map(x => `<option value="d:${esc(x.id)}">${esc(x.name)}</option>`).join("");
    cpSel.onchange = () => {
      const v = cpSel.value; if (!v) return;
      send(v.startsWith("g:") ? { action: "copyColors", fromId: d.id, toGroupId: v.slice(2) } : { action: "copyColors", fromId: d.id, toId: v.slice(2) });
      cpSel.value = "";
    };

    const clip = document.createElement("button");
    clip.className = "btn btn-sm btn-secondary";
    clip.textContent = "⧉";
    clip.title = t("copyHex");
    clip.onclick = () => { navigator.clipboard?.writeText(eff.join(" ")).then(() => showToast(`${t("copied")}: ${eff.join(" ")}`)).catch(() => showToast(eff.join(" "))); };

    act.append(grpSel, cpSel, clip);
    if (d.useOwnColors) {
      const rst = document.createElement("button");
      rst.className = "btn btn-sm btn-secondary";
      rst.textContent = "↺";
      rst.title = t("resetOwn");
      rst.onclick = () => send({ action: "setDeviceColors", id: d.id, useOwn: false });
      act.appendChild(rst);
    }
    row.append(nm, cols, act);
    zl.appendChild(row);
  }

  // Palettes
  const pg = document.getElementById("palette-grid");
  pg.innerHTML = "";
  for (const p of app.palettes || []) {
    const card = document.createElement("div");
    card.className = "palette";
    const strips = (p.entries || []).map(e => {
      let label = "";
      if (e.target.startsWith("group:")) { const g = groups.find(x => x.id === e.target.slice(6)); label = g ? grpName(g) : "?"; }
      else { const dv = devs.find(x => x.id === e.target.slice(7)); label = dv ? dv.name : "?"; }
      return `<div class="palette-strip"><span class="lbl" title="${esc(label)}">${esc(label)}</span><span class="bar" style="background:linear-gradient(90deg,${e.primaryHex},${e.secondaryHex},${e.tertiaryHex})"></span></div>`;
    }).join("");
    card.innerHTML = `<div class="palette-name">${esc(palName(p))}</div><div class="palette-strips">${strips}</div>` +
      `<div class="palette-actions"><button class="btn btn-sm btn-primary" data-a="apply">${t("applyBtn")}</button>` +
      `<button class="btn btn-sm btn-secondary" data-a="upd" title="${esc(t("updatePalHint"))}">${t("updateBtn")}</button>` +
      `<button class="btn btn-sm btn-secondary" data-a="dup">${t("duplicateBtn")}</button>` +
      `<button class="btn btn-sm btn-danger" data-a="del">×</button></div>`;
    card.querySelector('[data-a="apply"]').onclick = () => send({ action: "applyPalette", id: p.id });
    card.querySelector('[data-a="upd"]').onclick = () => send({ action: "updatePalette", id: p.id });
    card.querySelector('[data-a="dup"]').onclick = async () => { const n = await openModal(t("modalPaletteTitle")); send({ action: "duplicatePalette", id: p.id, name: (n || "").trim() }); };
    card.querySelector('[data-a="del"]').onclick = () => send({ action: "deletePalette", id: p.id });
    pg.appendChild(card);
  }
}

// ---------- Interactive Color Wheel + RGB/HSV Studio ----------
function hexToRgb(hex) {
  const s = (hex || "#ECA946").replace("#", "");
  return [parseInt(s.slice(0,2),16)||0, parseInt(s.slice(2,4),16)||0, parseInt(s.slice(4,6),16)||0];
}
function rgbToHex(r, g, b) {
  return "#" + [r,g,b].map(v => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2,"0")).join("").toUpperCase();
}
function rgbToHsv(r, g, b) {
  r /= 255; g /= 255; b /= 255;
  const max = Math.max(r,g,b), min = Math.min(r,g,b), d = max - min;
  let h = 0;
  if (d > 0) {
    if (max === r) h = 60 * (((g - b) / d) % 6);
    else if (max === g) h = 60 * ((b - r) / d + 2);
    else h = 60 * ((r - g) / d + 4);
  }
  if (h < 0) h += 360;
  return [h, max === 0 ? 0 : d / max, max];
}
function hsvToRgb(h, s, v) {
  h = ((h % 360) + 360) % 360;
  const c = v * s, x = c * (1 - Math.abs((h / 60) % 2 - 1)), m = v - c;
  let r=0, g=0, b=0;
  if (h < 60) [r,g,b] = [c,x,0];
  else if (h < 120) [r,g,b] = [x,c,0];
  else if (h < 180) [r,g,b] = [0,c,x];
  else if (h < 240) [r,g,b] = [0,x,c];
  else if (h < 300) [r,g,b] = [x,0,c];
  else [r,g,b] = [c,0,x];
  return [Math.round((r+m)*255), Math.round((g+m)*255), Math.round((b+m)*255)];
}

let wheelDrawn = false;
function drawColorWheel() {
  const cv = document.getElementById("colorWheel");
  if (!cv || wheelDrawn) return;
  const ctx = cv.getContext("2d");
  const w = cv.width, h = cv.height, cx = w / 2, cy = h / 2, rad = cx - 1;
  const img = ctx.createImageData(w, h);
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const dx = x - cx, dy = y - cy;
      const dist = Math.hypot(dx, dy);
      if (dist <= rad) {
        let ang = Math.atan2(dy, dx) * (180 / Math.PI);
        if (ang < 0) ang += 360;
        const sat = Math.min(1, dist / rad);
        const [r, g, b] = hsvToRgb(ang, sat, 1);
        const idx = (y * w + x) * 4;
        img.data[idx] = r; img.data[idx+1] = g; img.data[idx+2] = b;
        img.data[idx+3] = dist > rad - 1.2 ? Math.round(Math.max(0, (rad - dist) / 1.2) * 255) : 255;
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

function applyColorToActiveSlot(hex, immediate = false) {
  if (!serverData) return;
  hex = hex.toUpperCase();
  const g = serverData.appState.globalState;
  const field = activeColorSlot + "Hex";
  g[field] = hex;
  g.power = true;

  // If currently on an effect that ignores primary color, switch cleanly to static so single color works immediately!
  let switchToStatic = false;
  if (activeColorSlot === "primary" && !COLOR_USING_EFFECTS.has(g.effect)) {
    g.effect = "static";
    switchToStatic = true;
  }

  document.getElementById("dot-" + activeColorSlot).style.background = hex;
  document.getElementById("code-" + activeColorSlot).textContent = hex;
  syncColorStudioFromHex(hex);
  if (switchToStatic) renderAll();

  const payload = { action: "updateLighting", deviceId: "all", power: true };
  payload[field] = hex;
  if (switchToStatic) payload.effect = "static";

  if (immediate) {
    clearTimeout(deb);
    send(payload);
  } else {
    clearTimeout(deb);
    deb = setTimeout(() => send(payload), 40);
  }
}

// ---------- First-Run Onboarding Intro Wizard ----------
function setObStep(step) {
  obStep = step;
  document.querySelectorAll(".ob-step").forEach(el => el.classList.toggle("active", +el.dataset.step === step));
  document.querySelectorAll(".ob-pane").forEach(el => el.classList.toggle("active", el.id === "ob-step-" + step));
}

function renderOnboarding() {
  if (!serverData) return;
  const app = serverData.appState;
  const overlay = document.getElementById("onboarding-overlay");
  const shouldShow = previewOnboarding || obManuallyOpened || (!previewMode && !app.onboardingCompleted && (app.devices || []).length === 0);
  overlay.hidden = !shouldShow;
  if (!shouldShow) return;

  document.getElementById("ob-lang-tr").classList.toggle("active", lang() === "tr");
  document.getElementById("ob-lang-en").classList.toggle("active", lang() === "en");
  document.getElementById("ob-chk-autosync").checked = app.autoSync !== false;
  document.getElementById("ob-chk-autostart").checked = !!app.autostartEnabled;

  const pc = serverData.pcInfo || {};
  document.getElementById("ob-board-name").textContent = pc.motherboardModel || "PC";
  const msi = serverData.providers?.msi || {};
  const hasPc = (app.devices || []).some(d => d.protocol === "msi" || d.protocol === "openrgb" || d.protocol === "razer");
  const pcBox = document.getElementById("ob-pc-status");
  if (hasPc) {
    pcBox.innerHTML = `<span style="color:var(--ok);font-weight:600;">✓ ${lang()==="en"?"PC lights connected":"PC ışıkları bağlandı"}</span>`;
  } else if (msi.dllPresent && !serverData.isElevated) {
    pcBox.innerHTML = `<span>${t("msiNeedAdmin")}</span><button class="btn btn-sm btn-primary" id="ob-btn-uac">${t("msiEnableAdmin")}</button>`;
    pcBox.querySelector("#ob-btn-uac").onclick = () => send({ action: "restartAsAdmin" });
  } else {
    pcBox.innerHTML = `<span>${t("pcGuideText")}</span><button class="btn btn-sm btn-secondary" id="ob-btn-orgb">${t("connectOpenRgb")}</button>`;
    pcBox.querySelector("#ob-btn-orgb").onclick = () => send({ action: "connectOpenRgb", host: "127.0.0.1", port: 6742 });
  }

  const bleList = document.getElementById("ob-ble-list");
  const found = serverData.bleDiscovered || [];
  if (found.length === 0) {
    bleList.innerHTML = `<div class="empty">${serverData.bleScanning ? (lang()==="en"?"Scanning Bluetooth LE...":"Bluetooth LE taranıyor...") : t("noBleFound")}</div>`;
  } else {
    bleList.innerHTML = "";
    for (const b of found) {
      const already = (app.devices || []).some(d => d.address.toUpperCase() === b.macDisplay.toUpperCase());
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
// Color Studio & Interactive Color Wheel bindings
document.querySelectorAll(".ctab").forEach(btn => {
  btn.onclick = () => {
    activeColorSlot = btn.dataset.slot;
    renderAll();
  };
});

(function initWheelEvents() {
  const cv = document.getElementById("colorWheel");
  if (!cv) return;
  let dragging = false;
  function pickAt(e) {
    const rect = cv.getBoundingClientRect();
    const cx = rect.width / 2, cy = rect.height / 2;
    const dx = e.clientX - rect.left - cx;
    const dy = e.clientY - rect.top - cy;
    const dist = Math.min(cx - 1, Math.hypot(dx, dy));
    let ang = Math.atan2(dy, dx) * (180 / Math.PI);
    if (ang < 0) ang += 360;
    const sat = Math.max(0, Math.min(1, dist / (cx - 1)));
    const [r, g, b] = hsvToRgb(ang, sat, Math.max(0.1, wheelVal));
    applyColorToActiveSlot(rgbToHex(r, g, b), false);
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
    applyColorToActiveSlot(rgbToHex(r, g, b), false);
  };
});
document.getElementById("rng-ch-v").oninput = e => {
  wheelVal = Math.max(0.05, +e.target.value / 100);
  const [r, g, b] = hexToRgb(document.getElementById("hx-active").value);
  const [h, s] = rgbToHsv(r, g, b);
  const [nr, ng, nb] = hsvToRgb(h, s, wheelVal);
  applyColorToActiveSlot(rgbToHex(nr, ng, nb), false);
};
document.getElementById("pk-active").oninput = e => applyColorToActiveSlot(e.target.value, false);
document.getElementById("hx-active").onchange = e => {
  const v = e.target.value.trim().toUpperCase();
  if (/^#[0-9A-F]{6}$/.test(v)) applyColorToActiveSlot(v, true);
};

// Onboarding wizard buttons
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
document.getElementById("rng-brightness").oninput = e => { document.getElementById("lbl-brightness").textContent = `${e.target.value}%`; pushLight("brightness", +e.target.value); };
document.getElementById("rng-speed").oninput = e => { document.getElementById("lbl-speed").textContent = `${e.target.value}%`; pushLight("speed", +e.target.value); };
document.getElementById("rng-spread").oninput = e => { document.getElementById("lbl-spread").textContent = `${e.target.value}%`; pushLight("waveSpread", +e.target.value); };
document.getElementById("rng-kelvin").oninput = e => { document.getElementById("lbl-kelvin").textContent = `${e.target.value} K`; pushLight("kelvin", +e.target.value); };

document.getElementById("btn-save-color").onclick = async () => { const n = await openModal(t("modalColorTitle")); if (n !== null) send({ action: "saveColor", hex: serverData.appState.globalState.primaryHex, name: n }); };
document.getElementById("btn-save-preset").onclick = async () => { const n = await openModal(t("modalPresetTitle")); if (n && n.trim()) send({ action: "savePreset", name: n.trim() }); };
document.getElementById("btn-save-palette").onclick = async () => { const n = await openModal(t("modalPaletteTitle")); if (n && n.trim()) send({ action: "savePalette", name: n.trim() }); };
document.getElementById("btn-clear-own").onclick = () => send({ action: "clearOwnColors" });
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
      groups: [{ id: "g-outer", name: "" }, { id: "g-inner", name: "" }],
      palettes: [
        { id: "pal-amber", name: "Kehribar Uyum", source: "preset", entries: [{ target: "group:g-outer", primaryHex: "#ECA946", secondaryHex: "#EE8568", tertiaryHex: "#D8C1A2" }, { target: "group:g-inner", primaryHex: "#EE8568", secondaryHex: "#EB92A6", tertiaryHex: "#ECA946" }] },
        { id: "pal-ocean", name: "Okyanus", source: "preset", entries: [{ target: "group:g-outer", primaryHex: "#5EC7D4", secondaryHex: "#7EB2F0", tertiaryHex: "#7EC99F" }, { target: "group:g-inner", primaryHex: "#7EB2F0", secondaryHex: "#5EC7D4", tertiaryHex: "#B9A6F0" }] }
      ],
      devices: [
        { id: "d1", name: "MSI · CPU Fan", groupId: "g-inner", useOwnColors: true, ownPrimaryHex: "#EE8568", ownSecondaryHex: "#EB92A6", ownTertiaryHex: "#ECA946", protocol: "msi", address: "MSI_MB|JRAINBOW1", ledCount: 24, enabled: true, connected: true, zoneOrder: 0, latencyOffsetMs: 0, calR: 1, calG: 1, calB: 1, liveHex: "#ECA946" },
        { id: "d2", name: "Desk Strip Left", groupId: "g-outer", useOwnColors: true, ownPrimaryHex: "#ECA946", ownSecondaryHex: "#EE8568", ownTertiaryHex: "#D8C1A2", protocol: "ble_melk", address: "00:00:00:00:01:A1", ledCount: 60, enabled: true, connected: true, zoneOrder: 1, latencyOffsetMs: 35, calR: 1, calG: 0.96, calB: 0.88, liveHex: "#E8934E" },
        { id: "d3", name: "Desk Strip Right", groupId: "g-outer", useOwnColors: true, ownPrimaryHex: "#ECA946", ownSecondaryHex: "#EE8568", ownTertiaryHex: "#D8C1A2", protocol: "ble_melk", address: "00:00:00:00:01:B2", ledCount: 60, enabled: true, connected: true, zoneOrder: 2, latencyOffsetMs: 35, calR: 1, calG: 0.96, calB: 0.88, liveHex: "#C97C72" },
        { id: "d4", name: "Monitor Backlight", groupId: "g-outer", protocol: "wled", address: "192.168.1.50", ledCount: 90, enabled: true, connected: true, zoneOrder: 3, latencyOffsetMs: -15, calR: 1, calG: 1, calB: 1, liveHex: "#78B2B8" },
        { id: "d5", name: "MSI · Case Fans", groupId: "g-inner", useOwnColors: true, ownPrimaryHex: "#EE8568", ownSecondaryHex: "#EB92A6", ownTertiaryHex: "#ECA946", protocol: "msi", address: "MSI_MB|JRAINBOW2", ledCount: 84, enabled: true, connected: true, zoneOrder: 4, latencyOffsetMs: 0, calR: 1, calG: 1, calB: 1, liveHex: "#5EC7D4" }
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
