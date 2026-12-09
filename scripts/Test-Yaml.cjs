// Tooling only: npm install --prefix .local/yaml-parser --no-save --package-lock=false --ignore-scripts yaml@2.9.1
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const root = path.resolve(__dirname, '..');
const YAML = require(path.join(root, '.local/yaml-parser/node_modules/yaml'));
const files = ['compose.yaml', 'compose.delivery.yaml', 'contracts/verification-contract.yaml'];
const results = files.map(file => {
  const document = YAML.parseDocument(fs.readFileSync(path.join(root, file), 'utf8'), { strict: true, uniqueKeys: true, merge: true });
  if (document.errors.length) throw new Error(file + ': ' + document.errors.map(e => e.message).join('; '));
  document.toJS();
  return { file, sha256: crypto.createHash('sha256').update(fs.readFileSync(path.join(root, file))).digest('hex'), parsed: true, warnings: document.warnings.map(w => w.message) };
});
const report = { parser: 'yaml', version: require(path.join(root, '.local/yaml-parser/node_modules/yaml/package.json')).version, results };
const evidenceRoot = path.join(root, 'docs/evidence/rebranding/runs');
fs.mkdirSync(evidenceRoot, { recursive: true });
fs.writeFileSync(path.join(evidenceRoot, 'yaml-parser-' + Date.now() + '.json'), JSON.stringify(report, null, 2), { flag: 'wx' });
console.log(JSON.stringify(report));
