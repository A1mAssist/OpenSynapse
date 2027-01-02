// Pure filesystem/process fixtures: never launches OpenSynapse or touches devices.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import test from 'node:test';

const scripts = path.dirname(fileURLToPath(import.meta.url));
const write = (file, value) => {
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, value);
};
const json = (file, value) => write(file, JSON.stringify(value));
function fixture(t) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'opensynapse-governance-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  return root;
}
function run(command, args, env = {}) {
  const result = spawnSync(command, args, { encoding: 'utf8', windowsHide: true, env: { ...process.env, ...env } });
  assert.ifError(result.error);
  assert.equal(result.signal, null, result.stderr);
  return { code: result.status, output: result.stdout + result.stderr };
}
const ps = (script, args, env) => run('pwsh', ['-NoProfile', '-File', script, ...args], env);

test('device preparation rejects partial sources and preserves local protocol inputs', t => {
  const root = fixture(t);
  const name = 'prepare-device-data.ps1';
  const script = path.join(root, 'scripts', name);
  write(script, fs.readFileSync(path.join(scripts, name)));
  const windows = path.join(root, 'device-data/src/OpenSynapse.Windows');
  const report = path.join(windows, 'Protocols/RazerFeatureReport.cs');
  write(report, 'local');
  const partial = ps(script, []);
  assert.notEqual(partial.code, 0);
  assert.match(partial.output, /Incomplete device-data/);
  for (const file of ['Devices/RazerCalibrationCatalogData.cs', 'Lighting/RazerIot/RazerIotProtocol.cs',
    'Macros/RazerOnboardMacroProtocol.cs']) write(path.join(windows, file), 'local');
  json(path.join(root, 'device-data/src/OpenSynapse.Core/DevicePacks/TrustedHid/razer-lighting.json'),
    { products: [] });
  for (const name of ['mice', 'keyboards', 'accessories'])
    json(path.join(windows, 'Devices/RazerHid', `${name}.json`), { devices: [], capabilitySets: {} });
  const existing = ps(script, []);
  assert.equal(existing.code, 0, existing.output);
  assert.match(existing.output, /existing local sources/);
  assert.equal(fs.readFileSync(report, 'utf8'), 'local');
});

function structure(t, files, budget) {
  const root = fixture(t);
  for (const [name, text] of Object.entries(files)) write(path.join(root, 'src', name), text);
  json(path.join(root, '.structure-budget.json'), { newFileLineLimit: 600, newFilePublicMemberLimit: 100, files: [], groups: [], ...budget });
  return ps(path.join(scripts, 'check-structure.ps1'), ['-Root', root]);
}
test('structure rejects a new 601-line file despite a matching group', t => {
  const result = structure(t, { 'Example.New.cs': 'line\n'.repeat(601) }, { groups: [{ pattern: 'src/Example*.cs', maxLines: 5000 }] });
  assert.equal(result.code, 1, result.output);
  assert.match(result.output, /601 > 600/);
});
test('structure enforces aggregate group line and public budgets', t => {
  const result = structure(t, { 'Example.A.cs': '    public int A;\n    public int B;\n', 'Example.B.cs': '    public int C;\n    public int D;\n' }, { groups: [{ pattern: 'src/Example*.cs', maxLines: 3, maxPublicMembers: 3 }] });
  assert.equal(result.code, 1, result.output);
  assert.equal((result.output.match(/4 > 3/g) ?? []).length, 2);
});
test('a saved line budget does not bypass the default public budget', t => {
  const result = structure(t, { 'Example.cs': '    public int A;\n'.repeat(101) }, { files: [{ path: 'src/Example.cs', maxLines: 200 }] });
  assert.equal(result.code, 1, result.output);
  assert.match(result.output, /101 > 100/);
  const upper = structure(t, { 'Example.CS': '    public int A;\n'.repeat(101) }, {});
  assert.equal(upper.code, 1, upper.output);
  assert.match(upper.output, /101 > 100/);
});
test('structure honors saved default limits', t => {
  const result = structure(t, { 'Example.cs': 'line\n'.repeat(6) }, { newFileLineLimit: 5 });
  assert.equal(result.code, 1, result.output);
  assert.match(result.output, /6 > 5/);
});
test('structure accepts bounded files and rejects stale groups', t => {
  assert.equal(structure(t, { 'Example.cs': 'line\n' }, {}).code, 0);
  assert.equal(structure(t, { 'Example.cs': 'line\n' }, { groups: [{ pattern: 'src/Missing*.cs', maxLines: 100 }] }).code, 1);
});
test('structure excludes temporary build workspaces', t => {
  const result = structure(t, { 'Setup/.work/preview/Generated.cs': 'line\n'.repeat(601) }, {});
  assert.equal(result.code, 0, result.output);
});
test('structure applies the same budget to external protocol sources', t => {
  const result = structure(t, { 'Example.cs': 'line', '../device-data/src/Codec.cs': 'line\n'.repeat(3) },
    { files: [{ path: 'src/Codec.cs', maxLines: 2 }] });
  assert.equal(result.code, 1, result.output);
  assert.match(result.output, /src\/Codec.cs over budget: 3 > 2/);
});
