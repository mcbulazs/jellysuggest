// Dev helper: open JellySuggest's settings page and screenshot it.
import { chromium } from 'playwright';
const base = process.env.JF || 'http://jellyfin:8096';
const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1400, height: 1000 }, locale: 'en-US' });
page.on('pageerror', e => console.log('pageerror:', e.message));
await page.goto(base + '/web/#/login.html');
await page.waitForSelector('#txtManualName', { timeout: 20000 });
await page.fill('#txtManualName', 'dev');
await page.fill('#txtManualPassword', 'devpass');
await page.keyboard.press('Enter');
await page.waitForTimeout(3000);
await page.goto(base + '/web/#/configurationpage?name=JellySuggest');
await page.waitForTimeout(4000);
console.log('status:', await page.locator('#jsStatus').textContent().catch(() => 'NOT FOUND'));
console.log('languages field:', await page.locator('#jsLanguages').inputValue().catch(() => 'NOT FOUND'));
await page.screenshot({ path: '/out/settings.png' });
await browser.close();
