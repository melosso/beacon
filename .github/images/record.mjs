import assert from 'node:assert/strict';
import { chromium } from 'playwright';

const { WORK, API_PORT, ADMIN_PORT, ADMIN_API_KEY } = process.env;
const admin = `http://localhost:${ADMIN_PORT}`;
const fps = 25;
const view = { width: 1100, height: 680 };

const browser = await chromium.launch();
const context = await browser.newContext({
    viewport: view,
    deviceScaleFactor: 2,
    colorScheme: 'light',
    reducedMotion: 'reduce'
});
context.setDefaultTimeout(10000);
const page = await context.newPage();

let now = 0;
const shots = [];
const moves = [{ from: 0, to: 0, x: 640, y: 560 }];
const clicks = [];
const zooms = [{ from: 0, to: 0, scale: 1, x: 550, y: 340 }];

const hold = (ms) => (now += ms);
const snap = async (fade = 0, settle = 250) => {
    await page.waitForTimeout(settle);
    shots.push({ at: now, fade, png: (await page.screenshot()).toString('base64') });
};
const zoom = (scale, x, y, ms) => zooms.push({ from: now, to: now + ms, scale, x, y });
const moveTo = async (target, ms = 640) => {
    const box = await target.boundingBox();
    const x = box.x + Math.min(box.width / 2, 120);
    const y = box.y + box.height / 2;
    moves.push({ from: now, to: now + ms, x, y });
    hold(ms);
    await page.mouse.move(x, y);
    await snap(80);
    hold(120);
};
const click = async (target, fade = 160, settle = 500) => {
    await moveTo(target);
    clicks.push(now);
    await target.click();
    hold(100);
    await snap(fade, settle);
};
const type = async (text) => {
    for (const key of text) {
        await page.keyboard.type(key);
        hold(64);
        await snap(0, 60);
    }
};

const post = async (path, data, method = 'post') => {
    const response = await context.request[method](admin + path, { data, headers: { 'X-Api-Key': ADMIN_API_KEY } });
    assert.ok(response.ok(), `${path}: ${response.status()} ${await response.text()}`);
    return response.json();
};
const people = ['Emma de Vries', 'Noah Jansen', 'Mila Bakker', 'Liam Visser', 'Sara Smit', 'Daan Meijer', 'Julia Mulder', 'Finn Bos', 'Anna Vos', 'Lucas Peters', 'Sem Dekker', 'Eva Brouwer', 'Levi de Wit', 'Nora Dijkstra'];
const buckets = { events: ['invitations'], newsletter: ['weekly_digest', 'product_news'], product_tips: ['tutorials', 'webinars'], webshop: ['promotions', 'sale_alerts', 'loyalty'] };
for (const [b, [bucket, names]] of Object.entries(buckets).entries())
    await post(
        '/api/tokens/generate',
        people.slice(b * 2).map((name, i) => ({
            bucket,
            name,
            email: `${name.toLowerCase().replace(/ /g, '.')}@example.com`,
            permissions: Object.fromEntries(names.map((permission, p) => [permission, (i + p * 2) % 4 !== 3])),
            allowReplay: true,
            expiryDays: 30
        }))
    );

await page.goto(`${admin}/admin/login`);
await page.evaluate(
    (apiKey) => fetch('/api/admin/auth', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ apiKey }) }),
    ADMIN_API_KEY
);
await page.goto(`${admin}/admin/?view=overview`);
await page.locator('#overviewBody tr').first().waitFor();

const clearToasts = () => page.evaluate(() => document.querySelectorAll('.toast').forEach((toast) => toast.remove()));

// Bucket: records and a signed preference link
await snap(0, 800);
hold(900);
await click(page.locator('#overviewBody').getByText('Webshop', { exact: true }), 200, 700);
hold(1500);
const adminStill = now;
await click(page.locator('#view-bucket').getByRole('button', { name: 'Add subscriber' }), 200, 700);
hold(300);
await click(page.locator('#tokenEmail'));
await type('sophie@example.com');
await click(page.locator('#tokenName'));
await type('Sophie Kok');
hold(200);
const generate = page.locator('#generateTokenBtn');
await click(generate, 200, 900);
await clearToasts();
const link = page.locator('#tokenOutput');
const token = new URL(await link.textContent()).pathname;
await link.evaluate((node, path) => (node.textContent = `https://consent.companyname.com${path}`), token);
await link.scrollIntoViewIfNeeded();
await snap(120);
hold(1100);

// Recipient: preference page
await moveTo(link);
clicks.push(now);
await page.goto(`http://localhost:${API_PORT}${token}`);
hold(100);
await snap(320, 900);
hold(1300);
const recipientStill = now;
await click(page.locator('label').filter({ hasText: 'Promotions' }).last(), 140, 400);
hold(500);
await click(page.getByRole('button', { name: 'Save preferences' }), 240, 900);
await page.getByText('Preferences updated').waitFor();
hold(1600);

// Audit: the change with its source
await page.goto(`${admin}/admin/?view=audit`);
await page.locator('#auditBody tr').nth(3).waitFor();
await snap(320, 900);
hold(700);
await click(page.locator('#auditSearch'));
await type('sophie');
await page.waitForTimeout(700);
await snap(160);
hold(2200);

// Form builder: live preview
await click(page.locator('.sidebar, aside, nav').getByText('Forms', { exact: true }).first(), 200, 700);
hold(400);
await click(page.locator('#view-submissions').getByRole('button', { name: 'Add form' }), 200, 900);
hold(500);
await click(page.locator('#nlName'));
await type('Shop signup');
hold(300);
await click(page.locator('#view-submission-create summary').filter({ hasText: 'Text and language' }), 160, 300);
const title = page.locator('#nlTitle');
await click(title, 120, 200);
await title.fill('');
await type('Get our offers first');
const button = page.locator('#nlButtonText');
await click(button, 120, 200);
await button.fill('');
await type('Sign me up');
hold(1800);

moves.push({ from: now, to: now + 700, x: moves[0].x, y: moves[0].y });
hold(100);
shots.push({ at: now, fade: 500, png: shots[0].png });
hold(600);

const openStage = async (deviceScaleFactor) => {
    const stage = await browser.newPage({ viewport: { width: 1200, height: 795 }, deviceScaleFactor });
    await stage.setContent(`<!doctype html><style>
* { margin: 0; box-sizing: border-box; }
body { width: 1200px; height: 795px; overflow: hidden; background:
  radial-gradient(60% 70% at 12% 4%, #f7b8d3 0%, #f7b8d300 100%),
  radial-gradient(55% 60% at 100% 100%, #f3a3c6 0%, #f3a3c600 100%),
  radial-gradient(60% 60% at 95% 0%, #fdf0f6 0%, #fdf0f600 100%), #fadce9; }
#window { position: absolute; left: 90px; top: 69px; width: 1020px; height: 657px; border-radius: 12px; overflow: hidden; background: #fff; }
#shade { position: absolute; left: 90px; top: 69px; width: 1020px; height: 657px; border-radius: 12px; box-shadow: 0 24px 56px -8px #4a1d3359; }
#bar { height: 26px; background: #f6e9ef; display: flex; align-items: center; gap: 7px; padding-left: 12px; }
#bar i { width: 8px; height: 8px; border-radius: 50%; background: #dcbfcc; }
#screen { position: relative; width: 1020px; height: 631px; }
#screen img { position: absolute; inset: 0; width: 100%; height: 100%; }
#cursor { position: absolute; left: 0; top: 0; width: 24px; height: 24px; transform-origin: 4px 3px; filter: drop-shadow(0 1px 2px #0006); }
#ring { position: absolute; width: 32px; height: 32px; margin: -16px; border-radius: 50%; background: #cd226d; }
#camera { position: absolute; inset: 0; }
</style><div id="camera"><div id="shade"></div><div id="window"><div id="bar"><i></i><i></i><i></i></div>
<div id="screen"><img id="under"><img id="over"><div id="ring"></div>
<svg id="cursor" viewBox="0 0 24 24"><path d="M4 3v16.5l4.3-4 2.7 6.2 3-1.3-2.7-6.1H17z" fill="#200f18" stroke="#fff" stroke-width="1.5" stroke-linejoin="round"/></svg></div></div></div>`);
    await stage.evaluate(
        async (data) => {
            const images = await Promise.all(
                data.shots.map(async ({ png }) => {
                    const image = new Image();
                    image.src = `data:image/png;base64,${png}`;
                    await image.decode();
                    return image.src;
                })
            );
            const $ = (id) => document.getElementById(id);
            const ease = (p) => (p < 0.5 ? 4 * p ** 3 : 1 - (2 - 2 * p) ** 3 / 2);
            const at = (keys, time, props) => {
                const index = keys.findLastIndex((key) => key.from <= time);
                const key = keys[index];
                const previous = keys[index - 1] ?? key;
                const p = key.to > key.from ? ease(Math.min(1, (time - key.from) / (key.to - key.from))) : 1;
                return props.map((prop) => previous[prop] + (key[prop] - previous[prop]) * p);
            };
            const ratio = 1020 / data.width;
            window.render = async (time) => {
                const index = data.shots.findLastIndex((shot) => shot.at <= time);
                const { at: start, fade } = data.shots[index];
                $('under').src = images[Math.max(0, index - 1)];
                $('over').src = images[index];
                $('over').style.opacity = fade ? Math.min(1, (time - start) / fade) : 1;
                const [x, y] = at(data.moves, time, ['x', 'y']);
                const since = time - (data.clicks.findLast((click) => click <= time) ?? -1e9);
                const press = since < 200 ? 1 - 0.14 * Math.sin((Math.PI * since) / 200) : 1;
                $('cursor').style.transform = `translate(${x * ratio - 4}px, ${y * ratio - 3}px) scale(${press})`;
                $('ring').style.cssText =
                    `left:${x * ratio}px;top:${y * ratio}px;opacity:${since < 360 ? 0.28 * (1 - since / 360) : 0};transform:scale(${0.4 + Math.min(1, since / 360) * 0.8})`;
                const [scale, cx, cy] = at(data.zooms, time, ['scale', 'x', 'y']);
                $('camera').style.transformOrigin = `${90 + cx * ratio}px ${95 + cy * ratio}px`;
                $('camera').style.transform = `scale(${scale})`;
                await Promise.all([$('under').decode(), $('over').decode()]);
            };
        },
        { shots, moves, clicks, zooms, width: view.width }
    );
    return stage;
};

const poster = await openStage(2);
await poster.addStyleTag({ content: '#cursor, #ring { display: none; }' });
for (const [name, time] of Object.entries({ screenshot: adminStill, screenshot2: recipientStill })) {
    await poster.evaluate((at) => window.render(at), time);
    await poster.screenshot({ path: `${WORK}/${name}.png` });
}

const stage = await openStage(1);
const frames = Math.floor((now / 1000) * fps);
for (let frame = 0; frame < frames; frame++) {
    await stage.evaluate((time) => window.render(time), (frame * 1000) / fps);
    await stage.screenshot({ path: `${WORK}/frames/${String(frame).padStart(4, '0')}.png` });
}
await browser.close();
console.log(`${frames} frames, ${(now / 1000).toFixed(1)} s`);
