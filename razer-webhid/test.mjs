import assert from "node:assert/strict";
import { buildReport, crc, RazerHidDevice } from "./razer.js";
import { imageCandidates } from "./images.js";

class FakeRazerHid {
  constructor() {
    this.vendorId = 0x1532;
    this.productId = 0x00c5;
    this.productName = "Mock Razer Mouse";
    this.opened = false;
    this.collections = [
      {
        usagePage: 1,
        usage: 0,
        featureReports: [{ reportId: 0 }],
        inputReports: [],
        outputReports: [],
      },
    ];
    this.state = {
      dpiX: 800,
      dpiY: 800,
      polling: 1000,
      brightness: 204,
      color: { r: 0x44, g: 0xd6, b: 0x2c },
      ledOn: true,
      effect: 0,
    };
    this.response = new Uint8Array(90);
    this.requests = 0;
  }

  async open() {
    this.opened = true;
  }

  async close() {
    this.opened = false;
  }

  async sendFeatureReport(reportId, data) {
    assert.equal(reportId, 0);
    assert.equal(data.length, 90);
    this.requests += 1;

    const transactionId = data[1];
    const commandClass = data[6];
    const commandId = data[7];
    const args = data.slice(8);
    const response = new Uint8Array(90);
    response[0] = 0x02;
    response[1] = transactionId;
    response[6] = commandClass;
    response[7] = commandId;

    let out = [];
    if (commandClass === 0x00 && commandId === 0x81) {
      out = [1, 2];
    } else if (commandClass === 0x00 && commandId === 0x82) {
      out = [...new TextEncoder().encode("TEST1234")];
    } else if (commandClass === 0x07 && commandId === 0x80) {
      out = [0, 204];
    } else if (commandClass === 0x07 && commandId === 0x84) {
      out = [0, 0];
    } else if (commandClass === 0x04 && commandId === 0x85) {
      out = [
        0x01,
        (this.state.dpiX >> 8) & 0xff, this.state.dpiX & 0xff,
        (this.state.dpiY >> 8) & 0xff, this.state.dpiY & 0xff,
      ];
    } else if (commandClass === 0x04 && commandId === 0x05) {
      this.state.dpiX = (args[1] << 8) | args[2];
      this.state.dpiY = (args[3] << 8) | args[4];
      out = [0, 0, 0, 0, 0];
    } else if (commandClass === 0x00 && commandId === 0x85) {
      out = [this.state.polling === 500 ? 0x02 : this.state.polling === 125 ? 0x08 : 0x01];
    } else if (commandClass === 0x00 && commandId === 0x05) {
      this.state.polling = { 0x01: 1000, 0x02: 500, 0x08: 125 }[args[0]] || this.state.polling;
      out = [args[0]];
    } else if (commandClass === 0x00 && commandId === 0xc0) {
      out = [0x01, this.state.polling === 1000 ? 0x08 : 0x10];
    } else if (commandClass === 0x00 && commandId === 0x40) {
      this.state.polling = args[1] === 0x08 ? 1000 : 500;
      out = [0x01, args[1]];
    } else if (commandClass === 0x03 && commandId === 0x83) {
      out = [0x01, args[1], this.state.brightness];
    } else if (commandClass === 0x03 && commandId === 0x81) {
      out = [0x01, args[1], this.state.color.r, this.state.color.g, this.state.color.b];
    } else if (commandClass === 0x03 && commandId === 0x01) {
      this.state.color = { r: args[2], g: args[3], b: args[4] };
      out = [0x01, args[1], args[2], args[3], args[4]];
    } else if (commandClass === 0x03 && commandId === 0x02) {
      this.state.effect = args[2];
      out = [0x01, args[1], args[2]];
    } else if (commandClass === 0x03 && commandId === 0x03) {
      this.state.brightness = args[2];
      out = [0x01, args[1], args[2]];
    } else if (commandClass === 0x03 && commandId === 0x00) {
      this.state.ledOn = args[2] !== 0;
      out = [0x01, args[1], args[2]];
    } else if (commandClass === 0x00 && commandId === 0x04) {
      out = [args[0], args[1]];
    } else {
      out = [0, 0];
    }

    response[5] = out.length;
    response.set(out, 8);
    response[88] = crc(response);
    this.response = response;
  }

  async receiveFeatureReport(reportId) {
    assert.equal(reportId, 0);
    const extended = new Uint8Array(91);
    extended[0] = 0;
    extended.set(this.response, 1);
    return new DataView(extended.buffer);
  }
}

const originalDebug = console.debug;
console.debug = () => {};

try {
  const request = buildReport({
    transactionId: 0x1f,
    dataSize: 2,
    commandClass: 0x00,
    commandId: 0x81,
    args: [],
  });
  assert.equal(request.length, 90);
  assert.equal(request[88], crc(request));

  const candidates = imageCandidates(197, 196);
  assert.equal(candidates.length, 3);
  assert.equal(candidates[0].kind, "dashboard");
  assert.equal(
    candidates[0].url,
    "https://apps.razer.com/synapse/products/196/ui/196_0/PluginImages/196_0_0_dashboard1x.png",
  );
  assert.equal(
    candidates[1].url,
    "https://apps.razer.com/synapse/products/196/ui/196_0/PluginImages/196_0_1_dashboard1x.png",
  );
  assert.equal(candidates[2].kind, "cover");
  assert.equal(
    candidates[2].url,
    "https://app-assets.razer.com/files/synapse/devices/196/cover.png",
  );
  const keyboardCandidates = imageCandidates(719, 719, "keyboard");
  assert.equal(
    keyboardCandidates[0].url,
    "https://apps.razer.com/synapse/products/719/ui/719_0/PluginImages/719_0_1_dashboard1x.png",
  );
  assert.equal(
    keyboardCandidates[1].url,
    "https://apps.razer.com/synapse/products/719/ui/719_0/PluginImages/719_0_0_dashboard1x.png",
  );
  assert.deepEqual(imageCandidates(0, 0), []);

  const hid = new FakeRazerHid();
  const device = new RazerHidDevice(hid, {
    name: "Mock Razer Mouse",
    category: "mouse",
    transactions: [0x1f],
  });

  await device.open();
  assert.equal(device.transactionId, 0x1f);

  const info = await device.probe();
  assert.equal(info.firmware.text, "1.2");
  assert.equal(info.serial, "TEST1234");
  assert.equal(info.battery, 80);
  assert.equal(info.charging, false);
  assert.deepEqual(info.dpi, { x: 800, y: 800, legacy: false });
  assert.equal(info.polling, 1000);
  assert.equal(info.zone, 0x05);
  assert.equal(info.brightness, 204);
  assert.deepEqual(info.ledColor, { r: 0x44, g: 0xd6, b: 0x2c });

  const dpi = await device.writeDpi(1600, 1600);
  assert.equal(dpi.match, true);
  assert.equal(dpi.x, 1600);

  const polling = await device.writePolling(500);
  assert.equal(polling.match, true);
  assert.equal(polling.hertz, 500);

  const lighting = await device.writeLighting({
    zone: 0x05,
    color: { r: 255, g: 0, b: 0 },
    brightness: 200,
    effect: "static",
  });
  assert.equal(lighting.brightness, 200);
  assert.deepEqual(lighting.color, { r: 255, g: 0, b: 0 });

  await device.setDriverMode(true);
  await device.setDriverMode(false);
  console.log("RAZER_WEBHID_TEST_OK");
} finally {
  console.debug = originalDebug;
}
