// Browser scenarios of the administrators of groups, against the running demo:
//   node groups.mjs http://localhost:5093 [chrome|msedge] [screenshots-dir]
// Needs the playwright package (npm i --no-save playwright). Changes the demo's data: creates groups and their members.
import { chromium } from 'playwright';

const base = process.argv[2].replace(/\/$/, '');
const browser = await chromium.launch({ channel: process.argv[3] ?? 'chrome' });
const shots = process.argv[4];
let failed = 0;
const record = (name, ok) => { if (!ok) failed++; console.log(`${ok ? 'ok' : 'FAIL'} ${name}`); };
const visible = (l) => l.first().waitFor({ timeout: 10000 }).then(() => true, () => false);
const gone = (l) => l.first().waitFor({ state: 'detached', timeout: 10000 }).then(() => true, () => false);
const errors = [];
const suffix = Date.now().toString(36);
const password = 'Demo-Passw0rd!';

const signIn = async (user, options = {}) => {
  const context = await browser.newContext({ locale: 'en-US', colorScheme: 'light', viewport: { width: 1360, height: 860 }, ...options });
  const page = await context.newPage();
  page.on('pageerror', (e) => errors.push(e.message));
  page.on('response', (r) => { if (r.status() >= 500) errors.push(`${r.status()} ${r.url()}`); });
  if (user) await context.request.post(`${base}/sign-in`, { form: { user } });
  return page;
};
const shot = async (page, name) => { if (shots) await page.screenshot({ path: `${shots}/${name}.png`, fullPage: true }); };
const confirmWho = async (page) => {
  const dialog = page.getByTestId('confirm-who');
  if (await dialog.waitFor({ timeout: 3000 }).then(() => true, () => false)) {
    await dialog.getByRole('textbox').or(dialog.locator('input[type=password]')).first().fill(password);
    await dialog.getByRole('button', { name: 'Confirm', exact: true }).click();
    await dialog.waitFor({ state: 'detached' });
    return true;
  }
  return false;
};
const api = async (request, body) => {
  const response = await (await admin.context().request.post(`${base}/auth/api/${request}`, { data: body })).text();
  return response ? JSON.parse(response) : null;
};

const admin = await signIn(null); // The demo's panel is open to everyone, without asking who they are.
const users = (await api('GetUsers', { search: '', filter: 'all', page: 1, pageSize: 20 })).items.filter(u => !u.locked);
const [eve, bob, carol] = users.slice(4);
const top = (await api('CreateGroup', { name: `Finance ${suffix}` })).id;
const below = (await api('CreateGroup', { name: `Gdansk ${suffix}`, parentId: top })).id;
await api('SetGroupMember', { id: top, userId: eve.id, member: true });
await api('SetGroupMember', { id: top, userId: bob.id, member: true });

const page = await signIn(eve.userName);
await page.goto(`${base}/auth/`);
await page.waitForTimeout(1500);
record('no page for a plain member', await page.getByText('My groups').count() === 0);

await admin.goto(`${base}/auth/#/users`);
await visible(admin.getByRole('heading', { name: 'Accounts' }));
await admin.getByTestId('way-menu').getByText('Groups').click();
await admin.getByTestId('groups').getByText(`Finance ${suffix}`).click();
const row = admin.getByTestId('members').locator('> div').filter({ hasText: eve.userName });
await row.getByLabel('Administrator').click();
record('a member becomes the administrator', await visible(row.locator('input:checked')));
await shot(admin, 'groups-1-panel');

await page.goto(`${base}/my-groups/`);
record('the page has the name of the group', await visible(page.getByRole('heading', { name: `Finance ${suffix}` })));
const list = page.getByTestId('my-members');
record('members listed', await visible(list.getByText(bob.userName)));
record('own membership cannot be changed',
  await list.locator('> div').filter({ hasText: eve.userName }).getByRole('button').count() === 0);
await shot(page, 'groups-2-mine');

await page.getByRole('button', { name: 'Add a person' }).click();
await page.getByLabel('User name or email').fill('nobody-like-that');
await page.getByRole('button', { name: 'Add', exact: true }).click();
const asked = await confirmWho(page);
record('asked who they are', asked);
record('unknown account', await visible(page.getByText('There is no account with this')));
await page.getByLabel('User name or email').fill(carol.userName);
await page.getByRole('button', { name: 'Add', exact: true }).click();
record('a person added', await visible(page.getByText('Added to the group.')) && await visible(list.getByText(carol.userName)));

await list.locator('> div').filter({ has: page.getByText(carol.userName, { exact: true }) }).getByRole('button', { name: 'Move', exact: true }).click();
await page.getByRole('dialog').getByRole('button', { name: 'Move', exact: true }).click();
record('moved to the subgroup', await visible(page.getByText('Moved to another group.'))
  && await visible(list.locator('> div').filter({ has: page.getByText(carol.userName, { exact: true }) }).getByText(`Gdansk ${suffix}`)));

await page.getByLabel('Search in the group').fill(carol.userName);
record('search', await gone(list.getByText(bob.userName, { exact: true })) && await visible(list.getByText(carol.userName)));
await page.getByLabel('Search in the group').fill('zzzz');
record('nobody found', await visible(page.getByText('Nobody found')));
await page.getByLabel('Search in the group').fill('');
await list.locator('> div').filter({ has: page.getByText(bob.userName, { exact: true }) }).getByRole('button', { name: 'Remove from the group' }).click();
await page.getByRole('dialog').getByRole('button', { name: 'Remove from the group' }).click();
record('removed', await visible(page.getByText('Removed from the group.')) && await gone(list.getByText(bob.userName, { exact: true })));

const request = (path) => page.context().request.post(`${base}/my-groups/api/${path}`, { data: {} });
record('nothing else of the panel there', [404, 405].includes((await request('GetUsers')).status()));

const phone = await signIn(eve.userName, { locale: 'pl-PL', colorScheme: 'dark', viewport: { width: 390, height: 800 } });
await phone.goto(`${base}/my-groups/`);
record('in Polish', await visible(phone.getByRole('button', { name: 'Dodaj osobę' })));
record('fits a phone', await phone.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth));
await shot(phone, 'groups-3-phone');

await api('SetGroupAdmin', { id: top, userId: eve.id, admin: false });
record('closed when no longer an administrator', (await request('GetMyGroups')).status() >= 300 || !(await (await request('GetMyGroups')).text()).startsWith('['));
await api('DeleteGroup', { id: top, deleteChildren: true });
record('no errors in the browser', errors.length === 0);
if (errors.length) console.log(errors.join('\n'));
await browser.close();
process.exit(failed ? 1 : 0);
