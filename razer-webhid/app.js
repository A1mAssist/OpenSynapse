import { RazerHidDevice, RAZER_VENDOR_ID } from "./razer.js";
import { resolveDeviceImage } from "./images.js";

const $ = (id) => document.getElementById(id);

const dom = {
  supportBadge: $("supportBadge"),
  browserWarning: $("browserWarning"),
  connectBtn: $("connectBtn"),
  emptyConnectBtn: $("emptyConnectBtn"),
  refreshBtn: $("refreshBtn"),
  deviceCount: $("deviceCount"),
  deviceList: $("deviceList"),
  emptyState: $("emptyState"),
  deviceView: $("deviceView"),
  deviceName: $("deviceName"),
  deviceThumb: $("deviceThumb"),
  deviceMeta: $("deviceMeta"),
  deviceCategory: $("deviceCategory"),
  deviceError: $("deviceError"),
  diagnoseBtn: $("diagnoseBtn"),
  infoFirmware: $("infoFirmware"),
  infoSerial: $("infoSerial"),
  infoBattery: $("infoBattery"),
  infoTransaction: $("infoTransaction"),
  infoZone: $("infoZone"),
  infoInterface: $("infoInterface"),
  dpiCard: $("dpiCard"),
  dpiX: $("dpiX"),
  dpiY: $("dpiY"),
  dpiXReadout: $("dpiXReadout"),
  dpiYReadout: $("dpiYReadout"),
  dpiReadBtn: $("dpiReadBtn"),
  dpiApplyBtn: $("dpiApplyBtn"),
  pollingCard: $("pollingCard"),
  pollingRate: $("pollingRate"),
  pollingReadBtn: $("pollingReadBtn"),
  pollingApplyBtn: $("pollingApplyBtn"),
  lightingCard: $("lightingCard"),
  lightingZone: $("lightingZone"),
  lightingEffect: $("lightingEffect"),
  lightingColor: $("lightingColor"),
  lightingBrightness: $("lightingBrightness"),
  lightingBrightnessValue: $("lightingBrightnessValue"),
  lightPreview: $("lightPreview"),
  lightingReadBtn: $("lightingReadBtn"),
  lightingApplyBtn: $("lightingApplyBtn"),
  keyboardCard: $("keyboardCard"),
  profileCard: $("profileCard"),
  saveProfileBtn: $("saveProfileBtn"),
  applyProfileBtn: $("applyProfileBtn"),
  driverCard: $("driverCard"),
  driverMode: $("driverMode"),
  driverRestoreBtn: $("driverRestoreBtn"),
  clearLogBtn: $("clearLogBtn"),
  logList: $("logList"),
  toast: $("toast"),
};

const state = {
  manifest: {},
  devices: [],
  selected: null,
  busy: false,
  logs: [],
};

let toastTimer = null;

function manifestFor(productId) {
  return state.manifest[String(productId)] || {};
}

function displayName(entry) {
  return entry.razer.manifest.name || entry.razer.name;
}

function initialFrom(name) {
  const trimmed = (name || "").trim();
  return trimmed ? trimmed[0].toUpperCase() : "?";
}

function applyDeviceThumb(container, entry) {
  const key = String(entry.hid.productId);
  if (container.dataset.thumbKey === key && container.dataset.thumbState) return;

  container.dataset.thumbKey = key;
  container.dataset.thumbState = "loading";
  container.dataset.category = entry.razer.category || "";
  delete container.dataset.kind;
  container.classList.remove("has-image");
  container.replaceChildren();

  const fallback = document.createElement("span");
  fallback.className = "device-thumb-fallback";
  fallback.textContent = initialFrom(displayName(entry));
  container.appendChild(fallback);

  const coverId = Number(manifestFor(entry.hid.productId).coverId) || entry.hid.productId;
  resolveDeviceImage(entry.hid.productId, coverId, entry.razer.category).then((image) => {
    if (!image) {
      if (container.dataset.thumbKey === key) container.dataset.thumbState = "failed";
      return;
    }
    if (!container.isConnected || container.dataset.thumbKey !== key) return;

    container.dataset.kind = image.kind;
    const img = document.createElement("img");
    img.className = "device-thumb-img";
    img.alt = "";
    img.referrerPolicy = "no-referrer";
    img.decoding = "async";
    img.onload = () => {
      if (!container.isConnected || container.dataset.thumbKey !== key) return;
      container.dataset.thumbState = "loaded";
      container.replaceChildren(img);
      container.classList.add("has-image");
    };
    img.onerror = () => {
      if (container.dataset.thumbKey === key) container.dataset.thumbState = "failed";
    };
    img.src = image.url;
  });
}

function formatTime(date) {
  const value = date instanceof Date ? date : new Date(date);
  const base = value.toLocaleTimeString("zh-CN", { hour12: false });
  return `${base}.${String(value.getMilliseconds()).padStart(3, "0")}`;
}

function toast(message, type = "") {
  dom.toast.textContent = message;
  dom.toast.className = `toast show ${type}`.trim();
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => {
    dom.toast.className = "toast";
  }, 3800);
}

function appendLog(entry) {
  state.logs.push({
    time: entry.time || new Date(),
    direction: entry.direction || "out",
    label: entry.label || "",
    hex: entry.hex || "",
  });
  if (state.logs.length > 240) state.logs.shift();
  renderLogs();
}

function renderLogs() {
  dom.logList.replaceChildren();
  if (state.logs.length === 0) {
    const empty = document.createElement("div");
    empty.className = "log-empty";
    empty.textContent = "连接设备后显示读写报文。";
    dom.logList.appendChild(empty);
    return;
  }

  for (const item of state.logs) {
    const row = document.createElement("div");
    row.className = "log-row";

    const time = document.createElement("span");
    time.className = "log-time";
    time.textContent = formatTime(item.time);

    const direction = document.createElement("span");
    direction.className = `log-dir ${item.direction}`;
    direction.textContent = item.direction;

    const label = document.createElement("span");
    label.className = "log-label";
    label.textContent = item.label;

    const hex = document.createElement("code");
    hex.className = "log-hex";
    hex.textContent = item.hex;
    hex.title = item.hex;

    row.append(time, direction, label, hex);
    dom.logList.appendChild(row);
  }
  dom.logList.scrollTop = dom.logList.scrollHeight;
}

function checkSupport() {
  const hasHid = "hid" in navigator && typeof navigator.hid?.requestDevice === "function";
  const secure = window.isSecureContext;

  if (!hasHid) {
    dom.supportBadge.textContent = "无 WebHID";
    dom.supportBadge.className = "badge bad";
    dom.browserWarning.textContent =
      "当前浏览器没有 WebHID。请使用 Chrome / Edge / Chromium 89+，并通过 HTTPS 或 localhost 打开本页。";
    dom.browserWarning.classList.remove("hidden");
    dom.connectBtn.disabled = true;
    dom.emptyConnectBtn.disabled = true;
    return;
  }

  if (!secure) {
    dom.supportBadge.textContent = "需要 HTTPS";
    dom.supportBadge.className = "badge bad";
    dom.browserWarning.textContent =
      "WebHID 只在安全上下文可用。请用 http://localhost 或 HTTPS 打开本页，不要直接双击 index.html。";
    dom.browserWarning.classList.remove("hidden");
    dom.connectBtn.disabled = true;
    dom.emptyConnectBtn.disabled = true;
    return;
  }

  dom.supportBadge.textContent = "WebHID 就绪";
  dom.supportBadge.className = "badge ok";
  dom.browserWarning.textContent =
    "纯网页模式仅支持 Chrome / Edge。雷云可能覆盖网页写入，部分雷蛇控制接口会被 Chromium 的保护规则拦截。";
  dom.browserWarning.classList.remove("hidden");
}

async function loadManifest() {
  try {
    const response = await fetch("./devices.json", { cache: "no-store" });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    state.manifest = await response.json();
  } catch (error) {
    console.warn("Device manifest failed to load", error);
    state.manifest = {};
  }
}

function renderDeviceList() {
  dom.deviceCount.textContent = String(state.devices.length);
  dom.deviceList.replaceChildren();

  if (state.devices.length === 0) {
    const empty = document.createElement("div");
    empty.className = "device-empty";
    empty.textContent = "还没有设备。点击「连接设备」并在浏览器弹窗里选择雷蛇设备。";
    dom.deviceList.appendChild(empty);
    return;
  }

  for (const entry of state.devices) {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "device-card";
    button.title = displayName(entry);
    if (entry === state.selected) button.classList.add("active");
    if (entry.error) button.classList.add("error");
    if (entry.busy) {
      button.classList.add("busy");
      button.setAttribute("aria-busy", "true");
    }
    button.addEventListener("click", () => selectDevice(entry));

    const top = document.createElement("div");
    top.className = "device-card-top";

    const name = document.createElement("span");
    name.className = "device-card-name";
    name.textContent = displayName(entry);

    const dot = document.createElement("span");
    dot.className = "device-state";
    if (entry.error) dot.classList.add("error");
    else if (entry.razer.hid.opened) dot.classList.add("online");

    top.append(name, dot);

    const meta = document.createElement("div");
    meta.className = "device-card-meta";
    meta.textContent = `PID 0x${entry.hid.productId.toString(16).padStart(4, "0")} · ${entry.razer.category}`;

    const thumb = document.createElement("span");
    thumb.className = "device-thumb";
    thumb.setAttribute("aria-hidden", "true");

    button.append(thumb, top, meta);
    applyDeviceThumb(thumb, entry);
    dom.deviceList.appendChild(button);
  }
}

function show(element, visible) {
  element.classList.toggle("hidden", !visible);
}

function zoneName(zone) {
  return {
    0: "All / default",
    1: "Scroll wheel",
    4: "Logo",
    5: "Backlight",
  }[zone] || "--";
}

function maskSerial(serial) {
  if (!serial) return "--";
  if (serial.length <= 8) return serial;
  return `${serial.slice(0, 4)}…${serial.slice(-4)}`;
}

function rgbToHex(color) {
  if (!color) return "#44d62c";
  return `#${[color.r, color.g, color.b].map((value) => value.toString(16).padStart(2, "0")).join("")}`;
}

function hexToRgb(hex) {
  const value = hex.replace("#", "");
  return {
    r: parseInt(value.slice(0, 2), 16),
    g: parseInt(value.slice(2, 4), 16),
    b: parseInt(value.slice(4, 6), 16),
  };
}

function syncDpiReadout() {
  dom.dpiXReadout.textContent = dom.dpiX.value || "--";
  dom.dpiYReadout.textContent = dom.dpiY.value || "--";
}

function syncLightPreview() {
  const color = dom.lightingColor.value || "#44d62c";
  const brightness = Number(dom.lightingBrightness.value) || 0;
  const off = dom.lightingEffect.value === "off";
  dom.lightPreview.style.setProperty("--light-color", color);
  dom.lightPreview.style.opacity = String(off ? 0.08 : 0.14 + (brightness / 255) * 0.86);
}

function renderDevice() {
  const entry = state.selected;
  if (!entry) {
    show(dom.emptyState, true);
    show(dom.deviceView, false);
    return;
  }

  show(dom.emptyState, false);
  show(dom.deviceView, true);

  const info = entry.info || {};
  const description = entry.razer.describe();
  const collections = description.collections || [];

  dom.deviceName.textContent = displayName(entry);
  dom.deviceName.title = displayName(entry);
  applyDeviceThumb(dom.deviceThumb, entry);
  dom.deviceMeta.textContent =
    `VID 0x${entry.hid.vendorId.toString(16).padStart(4, "0")} · ` +
    `PID 0x${entry.hid.productId.toString(16).padStart(4, "0")} · ` +
    `${collections.length} 个 HID 集合`;
  dom.deviceCategory.textContent = entry.razer.category;

  if (entry.error) {
    dom.deviceError.textContent = entry.error;
    show(dom.deviceError, true);
  } else {
    dom.deviceError.textContent = "";
    show(dom.deviceError, false);
  }

  dom.infoFirmware.textContent = info.firmware?.text || "--";
  dom.infoSerial.textContent = maskSerial(info.serial);
  dom.infoBattery.textContent =
    info.battery == null ? "--" : `${info.battery}%${info.charging ? " · 充电中" : ""}`;
  dom.infoTransaction.textContent =
    entry.razer.transactionId == null ? "--" : `0x${entry.razer.transactionId.toString(16).padStart(2, "0")}`;
  dom.infoZone.textContent = info.zone == null ? "--" : zoneName(info.zone);
  dom.infoInterface.textContent =
    collections.length === 0
      ? "--"
      : collections
          .map((collection) => `0x${collection.usagePage.toString(16).padStart(2, "0")}`)
          .join(" / ");

  const isMouse = entry.razer.category === "mouse";
  const isKeyboard = entry.razer.category === "keyboard";
  const isSystem = entry.razer.category === "system";

  show(dom.dpiCard, isMouse && Boolean(info.dpi));
  show(dom.pollingCard, !isSystem && info.polling != null);
  show(dom.lightingCard, !isSystem && info.zone != null);
  show(dom.keyboardCard, isKeyboard);
  show(dom.profileCard, !isSystem);
  show(dom.driverCard, !isSystem);

  if (info.dpi) {
    dom.dpiX.value = String(info.dpi.x);
    dom.dpiY.value = String(info.dpi.y);
    syncDpiReadout();
  }
  if (info.polling != null) {
    const value = String(info.polling);
    if ([...dom.pollingRate.options].some((option) => option.value === value)) {
      dom.pollingRate.value = value;
    }
  }
  if (info.zone != null) {
    dom.lightingZone.value = String(info.zone);
  }
  if (info.ledColor) {
    dom.lightingColor.value = rgbToHex(info.ledColor);
  }
  if (info.brightness != null) {
    dom.lightingBrightness.value = String(info.brightness);
    dom.lightingBrightnessValue.textContent = String(info.brightness);
  }
  syncLightPreview();

  if (isSystem) {
    dom.deviceError.textContent = "Blade 整机控制没有在浏览器版实现；当前页面只处理外设 HID。";
    show(dom.deviceError, true);
  }
}

function render() {
  renderDeviceList();
  renderDevice();
}

async function probeEntry(entry) {
  if (!entry || entry.busy) return;
  entry.busy = true;
  entry.error = null;
  render();

  try {
    await entry.razer.open();
    entry.info = await entry.razer.probe();
    entry.probed = true;
  } catch (error) {
    entry.error = error.message;
    entry.probed = false;
    appendLog({
      direction: "error",
      label: "probe",
      hex: error.message,
    });
  } finally {
    entry.busy = false;
    render();
  }
}

async function selectDevice(entry) {
  state.selected = entry;
  render();
  if (!entry.probed && !entry.busy) await probeEntry(entry);
}

async function addDevice(hid, { probe = false } = {}) {
  const existing = state.devices.find((entry) => entry.hid === hid);
  if (existing) {
    state.selected = existing;
    render();
    return existing;
  }

  const razer = new RazerHidDevice(hid, manifestFor(hid.productId));
  razer.onLog = appendLog;

  const entry = {
    hid,
    razer,
    info: null,
    error: null,
    probed: false,
    busy: false,
  };

  state.devices.push(entry);
  if (!state.selected) state.selected = entry;
  render();
  if (probe) await probeEntry(entry);
  return entry;
}

async function connectDevices(button) {
  if (!("hid" in navigator)) {
    toast("当前浏览器没有 WebHID。", "error");
    return;
  }

  try {
    const granted = await navigator.hid.requestDevice({
      filters: [
        { vendorId: RAZER_VENDOR_ID, usagePage: 0x01 },
        { vendorId: RAZER_VENDOR_ID, usagePage: 0x0c },
        { vendorId: RAZER_VENDOR_ID },
      ],
    });
    if (granted.length === 0) {
      toast("没有选择设备。", "error");
      return;
    }
    for (const hid of granted) await addDevice(hid, { probe: true });
  } catch (error) {
    toast(error.message, "error");
    appendLog({ direction: "error", label: "connect", hex: error.message });
  }
}

async function refreshGranted({ notify = false } = {}) {
  if (!("hid" in navigator)) return;
  try {
    const granted = await navigator.hid.getDevices();
    const razerDevices = granted.filter((device) => device.vendorId === RAZER_VENDOR_ID);
    for (const hid of razerDevices) await addDevice(hid, { probe: false });
    if (state.selected && !state.selected.probed) await probeEntry(state.selected);
    if (razerDevices.length === 0 && notify) {
      toast("没有已授权的雷蛇设备。点击「连接设备」。", "");
    }
  } catch (error) {
    console.warn("getDevices failed", error);
  }
}

function selectedEntry() {
  if (!state.selected) {
    toast("先连接并选择一台设备。", "error");
    return null;
  }
  return state.selected;
}

async function ensureReady(entry) {
  if (!entry) throw new Error("先连接并选择一台设备。");
  if (!entry.razer.hid.opened || !entry.probed) await probeEntry(entry);
  if (entry.error) throw new Error(entry.error);
  if (!entry.info) throw new Error("设备尚未完成探测。");
  return entry;
}

async function runAction(button, action) {
  if (state.busy) {
    toast("上一个操作还没完成。", "error");
    return false;
  }

  state.busy = true;
  const previous = button ? button.textContent : null;
  if (button) {
    button.disabled = true;
    button.textContent = "处理中…";
  }

  try {
    await action();
    return true;
  } catch (error) {
    toast(error.message, "error");
    appendLog({ direction: "error", label: "action", hex: error.message });
    return false;
  } finally {
    state.busy = false;
    if (button) {
      button.disabled = false;
      button.textContent = previous;
    }
  }
}

function bindEvents() {
  dom.connectBtn.addEventListener("click", () =>
    runAction(dom.connectBtn, () => connectDevices(dom.connectBtn)),
  );
  dom.emptyConnectBtn.addEventListener("click", () =>
    runAction(dom.emptyConnectBtn, () => connectDevices(dom.emptyConnectBtn)),
  );
  dom.refreshBtn.addEventListener("click", () =>
    runAction(dom.refreshBtn, () => refreshGranted({ notify: true })),
  );

  for (const chip of document.querySelectorAll("[data-dpi]")) {
    chip.addEventListener("click", () => {
      const value = chip.getAttribute("data-dpi");
      dom.dpiX.value = value;
      dom.dpiY.value = value;
      syncDpiReadout();
    });
  }

  dom.dpiX.addEventListener("input", syncDpiReadout);
  dom.dpiY.addEventListener("input", syncDpiReadout);

  dom.dpiReadBtn.addEventListener("click", () =>
    runAction(dom.dpiReadBtn, async () => {
      const entry = await ensureReady(selectedEntry());
      const dpi = await entry.razer.readDpi();
      entry.info.dpi = dpi;
      renderDevice();
      toast(`DPI ${dpi.x} × ${dpi.y}${dpi.legacy ? "（legacy）" : ""}`, "ok");
    }),
  );

  dom.dpiApplyBtn.addEventListener("click", () =>
    runAction(dom.dpiApplyBtn, async () => {
      const entry = await ensureReady(selectedEntry());
      const result = await entry.razer.writeDpi(Number(dom.dpiX.value), Number(dom.dpiY.value));
      entry.info.dpi = result;
      renderDevice();
      toast(
        result.match ? "DPI 已写入并读回一致。" : `已写入，读回 ${result.x} × ${result.y}。`,
        result.match ? "ok" : "error",
      );
    }),
  );

  dom.pollingReadBtn.addEventListener("click", () =>
    runAction(dom.pollingReadBtn, async () => {
      const entry = await ensureReady(selectedEntry());
      const polling = await entry.razer.readPolling();
      entry.info.polling = polling;
      renderDevice();
      toast(`轮询率 ${polling} Hz`, "ok");
    }),
  );

  dom.pollingApplyBtn.addEventListener("click", () =>
    runAction(dom.pollingApplyBtn, async () => {
      const entry = await ensureReady(selectedEntry());
      const result = await entry.razer.writePolling(Number(dom.pollingRate.value));
      entry.info.polling = result.hertz;
      renderDevice();
      toast(
        result.match ? `轮询率已写入 ${result.hertz} Hz。` : `已写入，读回 ${result.hertz} Hz。`,
        result.match ? "ok" : "error",
      );
    }),
  );

  dom.lightingBrightness.addEventListener("input", () => {
    dom.lightingBrightnessValue.textContent = dom.lightingBrightness.value;
    syncLightPreview();
  });

  dom.lightingColor.addEventListener("input", syncLightPreview);
  dom.lightingEffect.addEventListener("change", syncLightPreview);

  dom.lightingZone.addEventListener("change", () => {
    const entry = state.selected;
    if (entry?.info?.zone != null) {
      entry.info.zone = Number(dom.lightingZone.value);
      renderDevice();
    }
  });

  dom.lightingReadBtn.addEventListener("click", () =>
    runAction(dom.lightingReadBtn, async () => {
      const entry = await ensureReady(selectedEntry());
      const zone = Number(dom.lightingZone.value);
      const brightness = await entry.razer.readBrightness(zone);
      const color = await entry.razer.readLedColor(zone).catch(() => null);
      entry.info.zone = zone;
      entry.info.brightness = brightness;
      entry.info.ledColor = color;
      renderDevice();
      toast(`亮度 ${brightness}${color ? ` · ${rgbToHex(color)}` : ""}`, "ok");
    }),
  );

  dom.lightingApplyBtn.addEventListener("click", () =>
    runAction(dom.lightingApplyBtn, async () => {
      const entry = await ensureReady(selectedEntry());
      const result = await entry.razer.writeLighting({
        zone: Number(dom.lightingZone.value),
        color: hexToRgb(dom.lightingColor.value),
        brightness: Number(dom.lightingBrightness.value),
        effect: dom.lightingEffect.value,
      });
      entry.info.zone = Number(dom.lightingZone.value);
      entry.info.brightness = result.brightness ?? entry.info.brightness;
      entry.info.ledColor = result.color ?? entry.info.ledColor;
      renderDevice();
      toast("灯光已写入。", "ok");
    }),
  );

  dom.driverMode.addEventListener("change", async () => {
    const enabled = dom.driverMode.checked;
    const entry = state.selected;
    if (!entry) {
      dom.driverMode.checked = !enabled;
      toast("先连接设备。", "error");
      return;
    }
    const ok = await runAction(null, async () => {
      await ensureReady(entry);
      await entry.razer.setDriverMode(enabled);
      toast(enabled ? "已进入驱动模式。" : "已恢复普通模式。", "ok");
    });
    if (!ok) dom.driverMode.checked = !enabled;
  });

  dom.driverRestoreBtn.addEventListener("click", () =>
    runAction(dom.driverRestoreBtn, async () => {
      const entry = await ensureReady(selectedEntry());
      await entry.razer.setDriverMode(false);
      dom.driverMode.checked = false;
      toast("已恢复普通模式。", "ok");
    }),
  );

  dom.saveProfileBtn.addEventListener("click", () => {
    const entry = selectedEntry();
    if (!entry) return;
    const profile = {
      dpiX: Number(dom.dpiX.value),
      dpiY: Number(dom.dpiY.value),
      polling: Number(dom.pollingRate.value),
      zone: Number(dom.lightingZone.value),
      effect: dom.lightingEffect.value,
      color: dom.lightingColor.value,
      brightness: Number(dom.lightingBrightness.value),
    };
    localStorage.setItem(`razer-webhid:${entry.hid.productId}`, JSON.stringify(profile));
    toast("配置已保存到此浏览器。", "ok");
  });

  dom.applyProfileBtn.addEventListener("click", () =>
    runAction(dom.applyProfileBtn, async () => {
      const entry = await ensureReady(selectedEntry());
      const raw = localStorage.getItem(`razer-webhid:${entry.hid.productId}`);
      if (!raw) throw new Error("这个 PID 还没有保存过配置。");
      const profile = JSON.parse(raw);
      dom.dpiX.value = String(profile.dpiX ?? dom.dpiX.value);
      dom.dpiY.value = String(profile.dpiY ?? dom.dpiY.value);
      dom.pollingRate.value = String(profile.polling ?? dom.pollingRate.value);
      dom.lightingZone.value = String(profile.zone ?? dom.lightingZone.value);
      dom.lightingEffect.value = profile.effect ?? dom.lightingEffect.value;
      dom.lightingColor.value = profile.color ?? dom.lightingColor.value;
      dom.lightingBrightness.value = String(profile.brightness ?? dom.lightingBrightness.value);
      dom.lightingBrightnessValue.textContent = dom.lightingBrightness.value;
      syncDpiReadout();
      syncLightPreview();

      if (entry.info.dpi) {
        entry.info.dpi = await entry.razer.writeDpi(Number(dom.dpiX.value), Number(dom.dpiY.value));
      }
      if (entry.info.polling != null) {
        entry.info.polling = (await entry.razer.writePolling(Number(dom.pollingRate.value))).hertz;
      }
      if (entry.info.zone != null) {
        const result = await entry.razer.writeLighting({
          zone: Number(dom.lightingZone.value),
          color: hexToRgb(dom.lightingColor.value),
          brightness: Number(dom.lightingBrightness.value),
          effect: dom.lightingEffect.value,
        });
        entry.info.brightness = result.brightness ?? entry.info.brightness;
        entry.info.ledColor = result.color ?? entry.info.ledColor;
      }
      renderDevice();
      toast("已应用保存的配置。", "ok");
    }),
  );

  dom.diagnoseBtn.addEventListener("click", () => {
    const entry = selectedEntry();
    if (!entry) return;
    const description = entry.razer.describe();
    console.log("Razer WebHID diagnostics", description);
    appendLog({
      direction: "out",
      label: "diagnose",
      hex: JSON.stringify(description, null, 2),
    });
    toast("诊断信息已写入日志和浏览器控制台。", "ok");
  });

  dom.clearLogBtn.addEventListener("click", () => {
    state.logs = [];
    renderLogs();
  });

  window.addEventListener("pagehide", () => {
    const entry = state.selected;
    if (entry?.razer?.hid?.opened && dom.driverMode.checked) {
      entry.razer.setDriverMode(false).catch(() => {});
    }
  });
}

async function init() {
  bindEvents();
  await loadManifest();
  checkSupport();
  render();
  await refreshGranted();
}

init();
