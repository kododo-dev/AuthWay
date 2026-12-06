// Roles of programs without a user, in the panel. The demo has to run with the server:
//   dotnet run -- --PublicUrl=http://localhost:5093 --Sample:Secret=<32 characters or more>
//   node app-roles.mjs http://localhost:5093 [chrome|msedge] [screenshots-dir]
import { chromium } from 'playwright';
const base = process.argv[2].replace(/\/$/, '');
const browser = await chromium.launch({ channel: process.argv[3] ?? 'chrome' });
const shots = process.argv[4];
const page = await (await browser.newContext({ locale: 'en-US', viewport: { width: 1360, height: 900 } })).newPage();
const errors = [];
page.on('pageerror', (e) => errors.push(e.message));
page.on('response', (r) => { if (r.status() >= 500) errors.push(`${r.status()} ${r.url()}`); });
const results = [];
const record = (name, ok, detail = '') => results.push({ name, ok, detail });
const visible = (l) => l.waitFor({ timeout: 10000 }).then(() => true, () => false);
const confirmWho = async () => {
  const dialog = page.getByRole('dialog').filter({ hasText: 'First confirm that it is you' });
  if (await visible(dialog)) {
    await dialog.getByLabel('Password').fill('Demo-Passw0rd!');
    await dialog.getByRole('button', { name: 'Confirm', exact: true }).click();
  }
};
const suffix = Date.now().toString(36);
const openApp = async (name) => {
  await page.getByText(name).waitFor();
  await page.getByText(name).locator('xpath=ancestor::div[.//button][1]').getByRole('button', { name: 'Open' }).click();
};

// The program from the code: its role is shown, and set there.
await page.goto(`${base}/auth/#/apps`);
await openApp('Order importer');
const roles = page.getByTestId('app-roles');
record('code app shows its role', await visible(roles) && await roles.getByRole('checkbox', { name: 'Editor' }).isChecked());

record('code app roles are read only', await roles.getByRole('checkbox', { name: 'Editor' }).isDisabled());
if (shots) await page.screenshot({ path: `${shots}/r1-importer.png`, fullPage: true });

// A program of the panel gets a role there.
await page.goto(`${base}/auth/#/apps`);
await page.getByRole('button', { name: 'Add an application' }).click();
const dialog = page.getByRole('dialog');
await dialog.getByText('Program without a user').click();
await dialog.getByLabel('Name', { exact: true }).fill(`Robot ${suffix}`);
await dialog.getByLabel('Client id').fill(`robot-${suffix}`);
await dialog.getByRole('button', { name: 'Add' }).click();
await confirmWho();
await page.getByRole('button', { name: /copied/i }).click();
await page.waitForTimeout(800);
if (!await visible(page.getByTestId('app-roles'))) await openApp(`Robot ${suffix}`);
record('role with all permissions cannot be chosen', await page.getByTestId('app-roles').getByRole('checkbox', { name: 'Admin (all permissions)' }).isDisabled());
await page.getByTestId('app-roles').getByRole('checkbox', { name: 'Viewer' }).check();
await page.getByRole('button', { name: 'Save roles' }).click();
await confirmWho();
await page.waitForTimeout(1000);
await page.reload();
record('role saved for the app', await page.getByTestId('app-roles').getByRole('checkbox', { name: 'Viewer' }).isChecked());
if (shots) await page.screenshot({ path: `${shots}/r2-robot.png`, fullPage: true });

await page.goto(`${base}/auth/#/roles`);
await page.getByText('Viewer', { exact: true }).first().click();
const members = page.getByTestId('role-members');
record('role page lists the app', await visible(members.getByText(`Robot ${suffix}`)));
record('code app with another role not listed', !await members.getByText('Order importer').isVisible());
if (shots) await page.screenshot({ path: `${shots}/r3-role.png`, fullPage: true });
await members.getByRole('button', { name: `Revoke from Robot ${suffix}` }).click().catch(() => {});
const ask = page.getByRole('dialog');
if (await visible(ask)) await ask.getByRole('button').last().click();
await confirmWho();
record('role revoked from the app', await members.getByText(`Robot ${suffix}`).waitFor({ state: 'detached', timeout: 10000 }).then(() => true, () => false));

record('no errors', errors.length === 0, errors.join(' | '));
await browser.close();
for (const r of results) console.log(`${r.ok ? 'OK  ' : 'FAIL'} ${r.name}${r.detail ? `  (${r.detail})` : ''}`);
process.exit(results.every(r => r.ok) ? 0 : 1);
