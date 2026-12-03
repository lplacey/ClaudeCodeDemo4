// Validates the Docker-edition YAML files: they parse, and the release compose file and the TrueNAS
// template (template as shipped, and as rendered by install.sh) declare the same services, env keys,
// container mount targets and healthchecks.
// Usage: node yaml-check.js <deployDir> <renderedTruenasYamlWithCaddy>
const fs = require('fs');
const path = require('path');
const YAML = require('yaml');

const [deployDir, renderedPath] = process.argv.slice(2);
let failures = 0;
const check = (name, ok, detail = '') => {
  if (!ok) failures++;
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  — ' + detail : ''}`);
};
const load = file => {
  const doc = YAML.parseDocument(fs.readFileSync(file, 'utf8'));
  check(`parses: ${path.relative(deployDir, file) || file}`, doc.errors.length === 0, doc.errors.map(e => e.message).join('; '));
  return doc.toJS();
};

const compose = load(path.join(deployDir, 'compose', 'compose.yaml'));
const dev = load(path.join(deployDir, 'compose', 'compose.dev.yaml'));
const truenas = load(path.join(deployDir, 'truenas', 'tomefoundry.yaml'));
const rendered = load(renderedPath);

const shape = (svc) => ({
  env: Object.keys(svc.environment || {}).sort(),
  targets: (svc.volumes || []).map(v => v.split(':').slice(-1)[0]).sort(),
  health: JSON.stringify(svc.healthcheck?.test ?? null),
  containerPorts: (svc.ports || []).map(p => String(p).split(':').slice(-1)[0]).sort(),
});

const core = ['mssql', 'web'];
check('release compose has mssql, web and an optional caddy (https profile)',
  JSON.stringify(Object.keys(compose.services).sort()) === JSON.stringify(['caddy', 'mssql', 'web']) &&
  JSON.stringify(compose.services.caddy.profiles) === JSON.stringify(['https']));
check('TrueNAS template has mssql and web (caddy commented out)', JSON.stringify(Object.keys(truenas.services).sort()) === JSON.stringify(core));
check('rendered TrueNAS YAML with --https caddy adds caddy', JSON.stringify(Object.keys(rendered.services).sort()) === JSON.stringify(['caddy', 'mssql', 'web']));
for (const name of [...core, 'caddy']) {
  const a = shape(compose.services[name]);
  const b = shape(rendered.services[name]);
  check(`'${name}' matches between compose.yaml and TrueNAS YAML`, JSON.stringify(a) === JSON.stringify(b),
    JSON.stringify(a) === JSON.stringify(b) ? '' : `compose=${JSON.stringify(a)} truenas=${JSON.stringify(b)}`);
}
check('rendered TrueNAS YAML has no CHANGE_ME placeholders left', !fs.readFileSync(renderedPath, 'utf8').includes('CHANGE_ME'));
check('SQL Server port is not published', !compose.services.mssql.ports && !rendered.services.mssql.ports);
check('web depends on a healthy mssql', compose.services.web.depends_on?.mssql?.condition === 'service_healthy' &&
  rendered.services.web.depends_on?.mssql?.condition === 'service_healthy' && dev.services.web.depends_on?.mssql?.condition === 'service_healthy');
check('Express edition everywhere', [compose, dev, rendered].every(d => d.services.mssql.environment.MSSQL_PID === 'Express'));
check('SQL password identical in both TrueNAS places', (() => {
  const pw = rendered.services.mssql.environment.MSSQL_SA_PASSWORD;
  return rendered.services.web.environment.ConnectionStrings__Default.includes(`Password=${pw};`);
})());
check('dev compose builds the image from the repository root', dev.services.web.build?.context === '../..' &&
  fs.existsSync(path.join(deployDir, '..', dev.services.web.build.dockerfile)));

console.log(failures ? `\n${failures} check(s) failed` : '\nAll YAML checks passed');
process.exit(failures ? 1 : 0);
