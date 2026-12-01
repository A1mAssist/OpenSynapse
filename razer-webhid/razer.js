export const RAZER_VENDOR_ID = 0x1532;
export const REPORT_ID = 0;
export const REPORT_LENGTH = 90;
export const STORAGE = 0x01;

const TX_CANDIDATES = [0x1f, 0xff, 0x3f, 0x9f, 0x08, 0x80];

const LEGACY_POLLING = new Map([
  [1000, 0x01], [500, 0x02], [333, 0x03], [250, 0x04],
  [200, 0x05], [125, 0x08], [100, 0x0a],
]);
const LEGACY_POLLING_REVERSE = new Map([...LEGACY_POLLING].map(([hz, code]) => [code, hz]));

const HIGH_POLLING = new Map([
  [8000, 0x01], [4000, 0x02], [2000, 0x04], [1000, 0x08],
  [500, 0x10], [250, 0x20], [125, 0x40],
]);
const HIGH_POLLING_REVERSE = new Map([...HIGH_POLLING].map(([hz, code]) => [code, hz]));

const LIGHTING_ZONES = [0x05, 0x04, 0x01, 0x00];
const FIRMWARE_PROBES = [
  { commandId: 0x81, dataSize: 0x02 },
  { commandId: 0x87, dataSize: 0x02 },
  { commandId: 0x93, dataSize: 0x02 },
  { commandId: 0x87, dataSize: 0x04 },
  { commandId: 0x93, dataSize: 0x04 },
];

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function withTimeout(promise, milliseconds, message) {
  let timer = null;
  const timeout = new Promise((_, reject) => {
    timer = setTimeout(() => reject(new Error(message)), milliseconds);
  });
  return Promise.race([promise, timeout]).finally(() => {
    if (timer != null) clearTimeout(timer);
  });
}

export function crc(bytes) {
  let value = 0;
  for (let index = 2; index <= 87; index += 1) value ^= bytes[index];
  return value;
}

export function buildReport({ transactionId, dataSize, commandClass, commandId, args = [] }) {
  if (args.length > 80) throw new Error("Razer command arguments cannot exceed 80 bytes.");
  const report = new Uint8Array(REPORT_LENGTH);
  report[0] = 0x00;
  report[1] = transactionId & 0xff;
  report[5] = dataSize & 0xff;
  report[6] = commandClass & 0xff;
  report[7] = commandId & 0xff;
  report.set(args.slice(0, 80), 8);
  report[88] = crc(report);
  report[89] = 0x00;
  return report;
}

function normalizeResponse(view) {
  let bytes = new Uint8Array(view.buffer, view.byteOffset, view.byteLength);
  // Some Chromium builds return the report id as the first byte of a 91-byte
  // feature report. Razer's logical report is the last 90 bytes.
  if (bytes.length === 91 && bytes[0] === REPORT_ID) bytes = bytes.slice(1);
  return bytes;
}

function toHex(bytes, limit = 32) {
  const visible = Array.from(bytes.slice(0, limit), (byte) => byte.toString(16).padStart(2, "0"));
  return visible.join(" ") + (bytes.length > limit ? " …" : "");
}

function describeCollections(device) {
  return (device.collections || []).map((collection) => ({
    usagePage: collection.usagePage ?? 0,
    usage: collection.usage,
    featureReports: (collection.featureReports || []).map((report) => report.reportId),
    inputReports: (collection.inputReports || []).map((report) => report.reportId),
    outputReports: (collection.outputReports || []).map((report) => report.reportId),
  }));
}

export function inferCategory(name) {
  const value = String(name || "").toLowerCase();
  if (/(huntsman|blackwidow|deathstalker|ornata|cynosa|keyboard|tartarus|keypad)/.test(value)) {
    return "keyboard";
  }
  if (/(blade|book)/.test(value)) return "system";
  return "mouse";
}

export class RazerHidDevice {
  constructor(hidDevice, manifest = {}) {
    this.hid = hidDevice;
    this.manifest = manifest || {};
    this.transactionId = null;
    this.dpiMode = null;
    this.pollingMode = null;
    this.lightingZone = null;
    this.lastProbeErrors = {};
    this.onLog = null;
  }

  get name() {
    return this.hid.productName || this.manifest.name || `Razer 0x${this.hid.productId.toString(16).padStart(4, "0")}`;
  }

  get category() {
    return this.manifest.category || inferCategory(this.name);
  }

  get key() {
    return `${this.hid.vendorId}:${this.hid.productId}:${this.name}`;
  }

  trace(direction, label, bytes) {
    const entry = {
      time: new Date(),
      direction,
      label,
      hex: toHex(bytes),
      length: bytes.length,
    };
    if (this.onLog) this.onLog(entry);
    const method = direction === "error" ? "error" : "debug";
    console[method](`[razer ${direction}] ${label} ${entry.hex}`);
  }

  async open() {
    if (!this.hid.opened) await this.hid.open();
    await sleep(80);
    if (this.transactionId == null) await this.detectTransaction();
    return this;
  }

  async close() {
    try {
      if (this.hid.opened) await this.hid.close();
    } catch (error) {
      console.warn("Razer HID close failed", error);
    }
  }

  async detectTransaction() {
    const candidates = [...new Set([...(this.manifest.transactions || []), ...TX_CANDIDATES])];
    const failures = [];
    for (const transactionId of candidates) {
      for (const probe of FIRMWARE_PROBES) {
        try {
          const response = await this.query({
            transactionId,
            commandClass: 0x00,
            commandId: probe.commandId,
            dataSize: probe.dataSize,
            args: [],
          }, { retries: 1 });
          if (response.status === 0x02) {
            this.transactionId = transactionId;
            return transactionId;
          }
        } catch (error) {
          const message = String(error?.message || error);
          if (
            error?.name === "NotAllowedError" ||
            message.includes("Chromium blocked") ||
            message.includes("rejected the 90-byte")
          ) {
            throw error;
          }
          failures.push(`0x${transactionId.toString(16)}/0x${probe.commandId.toString(16)}: ${error.message}`);
          if (failures.length > 8) failures.shift();
        }
      }
    }
    throw new Error(
      "No Razer control response. Select another HID interface (the current one may be a mouse/keyboard collection) " +
      "or close Razer Synapse. " + failures.join(" | "),
    );
  }

  async query(command, { retries = 3 } = {}) {
    const transactionId = command.transactionId ?? this.transactionId;
    if (transactionId == null) throw new Error("Razer transaction id is not detected.");

    const request = buildReport({
      transactionId,
      dataSize: command.dataSize,
      commandClass: command.commandClass,
      commandId: command.commandId,
      args: command.args || [],
    });

    let lastError = null;
    for (let attempt = 0; attempt < retries; attempt += 1) {
      try {
        this.trace("out", `${command.commandClass.toString(16).padStart(2, "0")}:${command.commandId.toString(16).padStart(2, "0")}`, request);
        await withTimeout(
          this.hid.sendFeatureReport(REPORT_ID, request),
          500,
          "Feature report write timed out.",
        );
        await sleep(70);

        let view;
        try {
          view = await withTimeout(
            this.hid.receiveFeatureReport(REPORT_ID),
            500,
            "Feature report read timed out.",
          );
        } catch (error) {
          lastError = new Error(`No feature report response (${error.message}).`);
          await sleep(60);
          continue;
        }

        const response = normalizeResponse(view);
        this.trace("in", `${command.commandClass.toString(16).padStart(2, "0")}:${command.commandId.toString(16).padStart(2, "0")}`, response);
        if (response.length < REPORT_LENGTH) {
          lastError = new Error(`Short HID response (${response.length} bytes).`);
          continue;
        }

        const status = response[0];
        if (status === 0x01) {
          lastError = new Error("Device is busy.");
          await sleep(80);
          continue;
        }
        if (response[6] !== command.commandClass || response[7] !== command.commandId) {
          lastError = new Error("HID response command does not match the request.");
          continue;
        }
        if (status === 0x05) throw new Error("Device does not support this command.");
        if (status === 0x03) throw new Error("Device rejected this command.");
        if (status !== 0x02) throw new Error(`Device returned status 0x${status.toString(16)}.`);

        if (response[88] !== crc(response)) {
          this.trace("error", "crc-mismatch", response);
        }
        return {
          status,
          bytes: response,
          args: response.slice(8, 88),
        };
      } catch (error) {
        lastError = error;
        const message = String(error?.message || error);
        if (error?.name === "NotAllowedError" || message.includes("NotAllowedError") || message.includes("not allowed")) {
          throw new Error(
            "Chromium blocked this HID interface. Choose another Razer interface or a device whose control collection is exposed.",
          );
        }
        if (message.includes("buffer too long") || message.includes("report is too long")) {
          throw new Error(
            "This HID interface rejected the 90-byte feature report. Select another Razer interface; some interfaces expose only a 5-byte feature report.",
          );
        }
        await sleep(60);
      }
    }
    throw lastError || new Error("Razer device did not answer.");
  }

  async readFirmware() {
    let lastError = null;
    for (const probe of FIRMWARE_PROBES) {
      try {
        const response = await this.query({
          commandClass: 0x00,
          commandId: probe.commandId,
          dataSize: probe.dataSize,
          args: [],
        });
        return {
          major: response.args[0],
          minor: response.args[1],
          text: `${response.args[0]}.${response.args[1]}`,
        };
      } catch (error) {
        lastError = error;
      }
    }
    throw lastError || new Error("Firmware read failed.");
  }

  async readSerial() {
    let lastError = null;
    for (const commandId of [0x82, 0x92]) {
      try {
        const response = await this.query({ commandClass: 0x00, commandId, dataSize: 0x16, args: [] });
        let end = response.args.indexOf(0);
        if (end < 0) end = response.args.length;
        return new TextDecoder().decode(response.args.slice(0, end)).trim();
      } catch (error) {
        lastError = error;
      }
    }
    throw lastError || new Error("Serial read failed.");
  }

  async readBattery() {
    const response = await this.query({ commandClass: 0x07, commandId: 0x80, dataSize: 0x02, args: [] });
    if (!Number.isFinite(response.args[1])) throw new Error("Battery response is too short.");
    return Math.floor((response.args[1] * 100) / 255);
  }

  async readCharging() {
    const response = await this.query({ commandClass: 0x07, commandId: 0x84, dataSize: 0x02, args: [] });
    if (!Number.isFinite(response.args[1])) throw new Error("Charging response is too short.");
    return response.args[1] !== 0;
  }

  async readDpi() {
    try {
      const response = await this.query({
        commandClass: 0x04,
        commandId: 0x85,
        dataSize: 0x07,
        args: [STORAGE],
      });
      const x = (response.args[1] << 8) | response.args[2];
      const y = (response.args[3] << 8) | response.args[4];
      if (x > 0 && y > 0) {
        this.dpiMode = "modern";
        return { x, y, legacy: false };
      }
    } catch (error) {
      this.lastProbeErrors.dpiModern = error.message;
    }

    const response = await this.query({ commandClass: 0x04, commandId: 0x81, dataSize: 0x03, args: [] });
    const x = Math.round((response.args[0] / 255) * 6750);
    const y = Math.round((response.args[1] / 255) * 6750);
    this.dpiMode = "legacy";
    return { x, y, legacy: true };
  }

  async writeDpi(x, y) {
    const nextX = Number(x);
    const nextY = Number(y);
    if (!Number.isInteger(nextX) || !Number.isInteger(nextY) || nextX < 100 || nextY < 100 || nextX > 45000 || nextY > 45000) {
      throw new Error("DPI must be an integer between 100 and 45000.");
    }
    if (!this.dpiMode) await this.readDpi();

    if (this.dpiMode === "legacy") {
      await this.query({
        commandClass: 0x04,
        commandId: 0x01,
        dataSize: 0x03,
        args: [
          Math.round((nextX / 6750) * 255),
          Math.round((nextY / 6750) * 255),
          0x00,
        ],
      });
    } else {
      await this.query({
        commandClass: 0x04,
        commandId: 0x05,
        dataSize: 0x07,
        args: [
          STORAGE,
          (nextX >> 8) & 0xff, nextX & 0xff,
          (nextY >> 8) & 0xff, nextY & 0xff,
          0x00, 0x00,
        ],
      });
    }

    const readback = await this.readDpi();
    return {
      ...readback,
      match: Math.abs(readback.x - nextX) <= 2 && Math.abs(readback.y - nextY) <= 2,
    };
  }

  async readPolling() {
    try {
      const response = await this.query({ commandClass: 0x00, commandId: 0x85, dataSize: 0x01, args: [] });
      const hertz = LEGACY_POLLING_REVERSE.get(response.args[0]);
      if (hertz) {
        this.pollingMode = "legacy";
        return hertz;
      }
    } catch (error) {
      this.lastProbeErrors.pollingLegacy = error.message;
    }

    const response = await this.query({
      commandClass: 0x00,
      commandId: 0xc0,
      dataSize: 0x02,
      args: [0x01],
    });
    if (!Number.isFinite(response.args[1])) throw new Error("High polling response is too short.");
    const hertz = HIGH_POLLING_REVERSE.get(response.args[1]);
    if (!hertz) throw new Error(`Unknown polling-rate code 0x${response.args[1].toString(16)}.`);
    this.pollingMode = "high";
    return hertz;
  }

  async writePolling(hertz) {
    const next = Number(hertz);
    if (!this.pollingMode) await this.readPolling();

    if (this.pollingMode === "high") {
      const code = HIGH_POLLING.get(next);
      if (code == null) throw new Error(`This device's high-polling family does not list ${next} Hz.`);
      await this.query({
        commandClass: 0x00,
        commandId: 0x40,
        dataSize: 0x02,
        args: [0x01, code],
      });
    } else {
      const code = LEGACY_POLLING.get(next);
      if (code == null) throw new Error(`This device's polling family does not list ${next} Hz.`);
      await this.query({
        commandClass: 0x00,
        commandId: 0x05,
        dataSize: 0x01,
        args: [code],
      });
    }

    const readback = await this.readPolling();
    return { hertz: readback, match: readback === next };
  }

  async readBrightness(zone) {
    const response = await this.query({
      commandClass: 0x03,
      commandId: 0x83,
      dataSize: 0x03,
      args: [STORAGE, zone],
    });
    if (!Number.isFinite(response.args[2])) throw new Error("Brightness response is too short.");
    return response.args[2];
  }

  async readLedColor(zone) {
    const response = await this.query({
      commandClass: 0x03,
      commandId: 0x81,
      dataSize: 0x05,
      args: [STORAGE, zone],
    });
    if (!Number.isFinite(response.args[2]) || !Number.isFinite(response.args[3]) || !Number.isFinite(response.args[4])) {
      throw new Error("LED color response is too short.");
    }
    return { r: response.args[2], g: response.args[3], b: response.args[4] };
  }

  async writeLighting({ zone, color, brightness, effect }) {
    if (effect === "off") {
      await this.query({
        commandClass: 0x03,
        commandId: 0x00,
        dataSize: 0x03,
        args: [STORAGE, zone, 0x00],
      });
      return { off: true };
    }

    try {
      await this.query({
        commandClass: 0x03,
        commandId: 0x00,
        dataSize: 0x03,
        args: [STORAGE, zone, 0x01],
      });
    } catch (error) {
      this.trace("error", "led-state", new TextEncoder().encode(error.message));
    }

    if (effect === "static") {
      await this.query({
        commandClass: 0x03,
        commandId: 0x01,
        dataSize: 0x05,
        args: [STORAGE, zone, color.r, color.g, color.b],
      });
      await this.query({
        commandClass: 0x03,
        commandId: 0x02,
        dataSize: 0x03,
        args: [STORAGE, zone, 0x00],
      });
    } else if (effect === "spectrum") {
      await this.query({
        commandClass: 0x03,
        commandId: 0x02,
        dataSize: 0x03,
        args: [STORAGE, zone, 0x04],
      });
    } else if (effect === "breathing") {
      await this.query({
        commandClass: 0x03,
        commandId: 0x01,
        dataSize: 0x05,
        args: [STORAGE, zone, color.r, color.g, color.b],
      });
      await this.query({
        commandClass: 0x03,
        commandId: 0x02,
        dataSize: 0x03,
        args: [STORAGE, zone, 0x02],
      });
    } else {
      throw new Error(`Unknown lighting effect: ${effect}`);
    }

    if (Number.isInteger(brightness)) {
      await this.query({
        commandClass: 0x03,
        commandId: 0x03,
        dataSize: 0x03,
        args: [STORAGE, zone, Math.max(0, Math.min(255, brightness))],
      });
    }

    return {
      brightness: await this.readBrightness(zone).catch(() => null),
      color: await this.readLedColor(zone).catch(() => null),
    };
  }

  async setDriverMode(enabled) {
    try {
      await this.query({
        commandClass: 0x00,
        commandId: 0x04,
        dataSize: 0x02,
        args: [enabled ? 0x03 : 0x00, 0x00],
      });
    } catch (error) {
      // Protocol-25 devices such as the DeathAdder V4 Pro answer the class-01 pair.
      await this.query({
        commandClass: 0x01,
        commandId: 0x02,
        dataSize: 0x02,
        args: [enabled ? 0x03 : 0x00, 0x00],
      });
    }
  }

  async probe() {
    this.lastProbeErrors = {};
    const info = {
      firmware: null,
      serial: null,
      battery: null,
      charging: null,
      dpi: null,
      polling: null,
      brightness: null,
      ledColor: null,
      zone: null,
      category: this.category,
    };

    try { info.firmware = await this.readFirmware(); } catch (error) { this.lastProbeErrors.firmware = error.message; }
    try { info.serial = await this.readSerial(); } catch (error) { this.lastProbeErrors.serial = error.message; }
    try { info.battery = await this.readBattery(); } catch (error) { this.lastProbeErrors.battery = error.message; }
    try { info.charging = await this.readCharging(); } catch (error) { this.lastProbeErrors.charging = error.message; }
    try { info.dpi = await this.readDpi(); } catch (error) { this.lastProbeErrors.dpi = error.message; }
    try { info.polling = await this.readPolling(); } catch (error) { this.lastProbeErrors.polling = error.message; }

    for (const zone of LIGHTING_ZONES) {
      try {
        const brightness = await this.readBrightness(zone);
        info.brightness = brightness;
        info.zone = zone;
        this.lightingZone = zone;
        try { info.ledColor = await this.readLedColor(zone); } catch (error) { this.lastProbeErrors.ledColor = error.message; }
        break;
      } catch (error) {
        this.lastProbeErrors[`brightness_${zone}`] = error.message;
      }
    }

    return info;
  }

  describe() {
    return {
      productName: this.name,
      vendorId: `0x${this.hid.vendorId.toString(16).padStart(4, "0")}`,
      productId: `0x${this.hid.productId.toString(16).padStart(4, "0")}`,
      category: this.category,
      opened: this.hid.opened,
      transactionId: this.transactionId == null ? null : `0x${this.transactionId.toString(16).padStart(2, "0")}`,
      dpiMode: this.dpiMode,
      pollingMode: this.pollingMode,
      lightingZone: this.lightingZone,
      collections: describeCollections(this.hid),
      probeErrors: this.lastProbeErrors,
    };
  }
}
