// Dev helper: log in to the local Jellyfin, type into the search box, screenshot the
// suggestion row, click the first suggestion and screenshot again.
import { chromium } from 'playwright';
const base = process.env.JF || 'http://jellyfin:8096';
const query = process.argv[2] || 'glaa';
const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1400, height: 800 }, locale: 'en-US' });
page.on('console', m => { if (m.type() === 'error' || m.text().includes('jellysuggest')) console.log('console:', m.type(), m.text()); });
page.on('pageerror', e => console.log('pageerror:', e.message));
await page.goto(base + '/web/#/login.html');
await page.waitForSelector('#txtManualName', { timeout: 20000 });
await page.fill('#txtManualName', 'dev');
await page.fill('#txtManualPassword', 'devpass');
await page.keyboard.press('Enter');
await page.waitForTimeout(3000);
await page.goto(base + '/web/#/search.html');
const input = page.locator('#searchTextInput');
await input.waitFor();
await input.pressSequentially(query, { delay: 120 });
await page.waitForSelector('.jellysuggest:not([hidden]) .jellysuggest-chip', { timeout: 10000 });
const chips = await page.locator('.jellysuggest-chip').allTextContents();
console.log('chips:', JSON.stringify(chips));
await page.screenshot({ path: '/out/typed.png' });
await page.locator('.jellysuggest-chip').first().click();
await page.waitForTimeout(2500);
console.log('after click: input =', await input.inputValue(), '| url =', page.url());
console.log('result cards:', JSON.stringify(await page.locator('.card .cardText-first, .card .cardText').allTextContents()));
await page.screenshot({ path: '/out/clicked.png' });
await browser.close();
