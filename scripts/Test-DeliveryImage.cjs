const fs = require('node:fs');
const path = require('node:path');
const zlib = require('node:zlib');
const crypto = require('node:crypto');
const root = path.resolve(__dirname, '..');
const imageFile = process.argv[2] ? path.resolve(process.argv[2]) : path.join(root, '.local/delivery/image.tar');
const secrets = [];
for (const directory of ['.local/secrets', '.local/delivery/secrets']) {
  const full = path.join(root, directory);
  if (!fs.existsSync(full)) continue;
  for (const file of fs.readdirSync(full, { withFileTypes: true })) {
    if (!file.isFile()) continue;
    const value = fs.readFileSync(path.join(full, file.name), 'utf8').trim();
    if (value.length >= 12) secrets.push(Buffer.from(value), Buffer.from(value, 'utf16le'));
  }
}
let entries = 0, layers = 0, secretMatches = 0, jwtMatches = 0;
const unexpectedFiles = [];
function scanBytes(bytes) {
  for (const value of secrets) if (bytes.includes(value)) secretMatches++;
  if (/eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}/.test(bytes.toString('latin1'))) jwtMatches++;
}
// Read tar entries without extracting any path. GNU/PAX metadata is scanned too.
function scanTar(bytes, isLayer = false) {
  for (let offset = 0; offset + 512 <= bytes.length;) {
    const header = bytes.subarray(offset, offset + 512);
    if (header.every(byte => byte === 0)) break;
    const name = header.subarray(0, 100).toString().split('\0')[0];
    const prefix = header.subarray(345, 500).toString().split('\0')[0];
    const filename = prefix ? prefix + '/' + name : name;
    const rawSize = header.subarray(124, 136).toString().replace(/\0/g, '').trim();
    const size = parseInt(rawSize || '0', 8);
    if (!Number.isSafeInteger(size) || size < 0 || offset + 512 + size > bytes.length) throw Error('Invalid image tar entry bounds');
    const body = bytes.subarray(offset + 512, offset + 512 + size);
    entries++; scanBytes(body);
    if (isLayer && (/(^|\/)(\.git|\.local|node_modules|obj)(\/|$)/.test(filename) || /^app\/(?:src|tests|database)\//.test(filename) || /(^|\/)\.env(?:\.|$)/.test(filename) || /^usr\/share\/dotnet\/sdk\//.test(filename))) unexpectedFiles.push(filename);
    if (!isLayer && size > 512) {
      if (body[0] === 0x1f && body[1] === 0x8b) { const plain = zlib.gunzipSync(body); layers++; scanTar(plain, true); }
      else if (name.endsWith('.tar') || body.subarray(257, 262).toString() === 'ustar') { layers++; scanTar(body, true); }
    }
    offset += 512 + Math.ceil(size / 512) * 512;
  }
}
const bytes = fs.readFileSync(imageFile);
scanTar(bytes);
if (layers < 1) throw Error('No actual image layers scanned');
const Passed = secretMatches === 0 && jwtMatches === 0 && unexpectedFiles.length === 0;
const report = { Command: 'node scripts/Test-DeliveryImage.cjs (saved image config and decompressed layer tar content; no extraction)', Passed, entries, layers, knownSecretMatches: secretMatches, jwtMatches, unexpectedFiles, imageArchiveBytes: bytes.length, imageArchiveSha256: crypto.createHash('sha256').update(bytes).digest('hex'), limitation: 'Known local values and literal JWT patterns; no exhaustive arbitrary-secret or vulnerability guarantee' };
fs.mkdirSync(path.join(root, 'docs/evidence/rebranding/delivery'), { recursive: true });
fs.writeFileSync(path.join(root, 'docs/evidence/rebranding/delivery/image-content-scan.json'), JSON.stringify(report, null, 2));
console.log(JSON.stringify(report));
if (!Passed) process.exitCode = 1;
