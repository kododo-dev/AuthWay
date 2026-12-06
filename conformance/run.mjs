// Runs plans of the OpenID conformance suite against the server here; see README.md.
import { chromium } from 'playwright';
import fs from 'fs';

process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0';
const suite = 'https://localhost.emobix.co.uk:8443';
const issuer = process.env.ISSUER ?? 'https://host.docker.internal:5443';
const secret = 'only-for-the-conformance-suite-32-characters';
const only = process.argv[3];
const basic = { server_metadata: 'discovery', client_registration: 'static_client' };
const plans = {
  config: ['oidcc-config-certification-test-plan', {}],
  basic: ['oidcc-basic-certification-test-plan', basic],
  formpost: ['oidcc-formpost-basic-certification-test-plan', basic],
  logout: ['oidcc-rp-initiated-logout-certification-test-plan', { response_type: 'code', client_registration: 'static_client' }],
  backchannel: ['oidcc-backchannel-rp-initiated-logout-certification-test-plan', { response_type: 'code', client_registration: 'static_client' }],
};
const [name, variant] = plans[process.argv[2]];
const client = id => ({ client_id: id, client_secret: secret });
const config = {
  alias: 'authway', description: 'AuthWay', server: { discoveryUrl: issuer + '/.well-known/openid-configuration', login_hint: 'tester' },
  client: client('suite1'), client2: client('suite2'), client_secret_post: client('suite1'),
};
const out = new URL('./results/', import.meta.url);
fs.mkdirSync(out, { recursive: true });

const api = async (method, path, body) => {
  const r = await fetch(suite + '/api/' + path, {
    method, body: body && (typeof body === 'string' ? body : JSON.stringify(body)),
    headers: { 'Content-Type': typeof body === 'string' ? 'text/plain' : 'application/json', Accept: 'application/json' },
  });
  const text = await r.text();
  if (!r.ok) throw new Error(`${method} ${path}: ${r.status} ${text}`);
  return text ? JSON.parse(text) : null;
};
const query = o => new URLSearchParams(o).toString();
const sleep = ms => new Promise(r => setTimeout(r, ms));

// One page of the suite opens another in a pop-up or sends the browser on, so this only answers what AuthWay asks.
async function answer(page, show) {
  for (let i = 0; i < 40; i++) {
    await page.waitForLoadState('load').catch(() => {});
    const url = page.url();
    if (!url.startsWith(issuer)) return;
    if (await page.locator('[name=Password]').count()) {
      await show();
      await page.locator('[name=Name]').fill('tester').catch(() => {});
      await page.locator('[name=Password]').fill('Conformance-Passw0rd!');
      await page.locator('form:has([name=Password]) button').first().click();
    } else if (/\/account\/consent/.test(url)) {
      await page.locator('button[value=true]').click();
    } else if (/\/account\/logout/i.test(url)) {
      await page.locator('form:has([name=__RequestVerificationToken]) button').first().click();
    } else if (i > 3) return;
    await sleep(400);
  }
}

const shown = async (id, page) => {
  const missing = (await api('GET', 'log/' + id)).filter(l => l.upload);
  for (const m of missing) {
    const shot = await page.screenshot();
    fs.writeFileSync(new URL(`${process.argv[2]}-${id}.png`, out), shot);
    await api('POST', `log/${id}/images/${m.upload}`, 'data:image/png;base64,' + shot.toString('base64')).catch(e => console.log(String(e).slice(0, 200)));
  }
};

async function run(browser, plan, module) {
  const created = await api('POST', 'runner?' + query({ test: module.testModule, plan, variant: JSON.stringify(module.variant ?? {}) }));
  const id = created.id;
  const context = await browser.newContext({ ignoreHTTPSErrors: true, locale: 'en-US' });
  const page = await context.newPage();
  const visited = new Set();
  let info, waiting = 0;
  for (let i = 0; i < 400; i++) {
    info = await api('GET', 'info/' + id);
    if (['FINISHED', 'INTERRUPTED'].includes(info.status)) break;
    if (info.status === 'CONFIGURED') await api('POST', 'runner/' + id).catch(() => {});
    if (info.status === 'WAITING') {
      const b = await api('GET', 'runner/browser/' + id).catch(() => ({ urls: [] }));
      const url = b.urls.find(u => !visited.has(u));
      if (url) {
        waiting = 0;
        visited.add(url);
        await api('POST', 'runner/browser/' + id + '/visit?' + query({ url })).catch(() => {});
        await page.goto(url).catch(() => {});
        await answer(page, () => shown(id, page));
      } else if (++waiting > 8) {
        // What a person would see goes to whoever reads the results.
        await shown(id, page);
        if (waiting > 100) {
          await page.screenshot({ path: `results/stuck-${module.testModule}.png` });
          break;
        }
      }
    }
    await sleep(500);
  }
  await context.close();
  const log = await api('GET', 'log/' + id);
  const bad = log.filter(l => ['FAILURE', 'WARNING', 'REVIEW', 'INTERRUPTED'].includes(l.result));
  console.log(`${(info.result ?? info.status).padEnd(9)} ${module.testModule}${info.status === 'FINISHED' ? '' : ' (' + info.status + ')'}`);
  for (const l of bad) console.log(`          ${l.result} ${l.src}: ${String(l.msg).slice(0, 260)}`);
  if (info.status !== 'FINISHED') await api('DELETE', 'runner/' + id).catch(() => {});
  fs.writeFileSync(new URL(`${process.argv[2]}-${module.testModule}.json`, out), JSON.stringify(log, null, 1));
  return info.status === 'FINISHED' ? info.result : info.status;
}

const plan = await api('POST', 'plan?' + query({ planName: name, variant: JSON.stringify(variant) }), config);
const browser = await chromium.launch({ channel: process.env.BROWSER ?? 'chrome', args: [`--host-resolver-rules=MAP ${new URL(issuer).hostname} 127.0.0.1`] });
const totals = {};
for (const module of plan.modules.filter(m => !only || m.testModule.includes(only))) {
  let result;
  try {
    result = await run(browser, plan.id, module);
  } catch (e) {
    console.log('ERROR     ' + module.testModule + ' ' + e);
    result = 'ERROR';
  }
  totals[result] = (totals[result] ?? 0) + 1;
}
console.log(JSON.stringify(totals), `${suite}/plan-detail.html?plan=${plan.id}`);
await browser.close();
