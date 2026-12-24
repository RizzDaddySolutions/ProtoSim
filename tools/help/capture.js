// Takes the help's screenshots from a running protosim-server and puts them into src/ProtoSim.App/Help/index.html.
//
// The pictures come from demo-project.psim, which only uses generic names (Line 1 PLC, Tank 1, Remote PLC…), so no
// customer's endpoints or tags end up in the help. The script REPLACES the server's project with it, so use a scratch
// server, never a real one:
//
//   dotnet run --project src/ProtoSim.Server -- run --home /tmp/protosim-help --port 5899
//   dotnet run --project src/ProtoSim.Server -- info --home /tmp/protosim-help        (shows the access token)
//   node tools/help/capture.js https://localhost:5899 <access token> [shot name…]     (names: only replace those)
//
// Needs Node and Playwright with Chromium (npm i -D playwright && npx playwright install chromium). Each picture in the
// help is an <img data-shot="name">; this script sets its src to a WebP data URL, so the help stays one file. Add a
// shot by adding an <img data-shot="…"> to the help and an entry to SHOTS below.

const fs = require('fs');
const path = require('path');
const { chromium, request } = require('playwright');

const [server, token, ...only] = process.argv.slice(2);
if (!server || !token) {
  console.error('Usage: node tools/help/capture.js <server address> <access token> [shot name...]');
  process.exit(1);
}
const root = path.resolve(__dirname, '..', '..');
const helpFile = path.join(root, 'src', 'ProtoSim.App', 'Help', 'index.html');
const demo = fs.readFileSync(path.join(__dirname, 'demo-project.psim'), 'utf8');

let http; // the server's certificate is self-signed
async function api(method, route, body) {
  http ??= await request.newContext({ ignoreHTTPSErrors: true, extraHTTPHeaders: { Authorization: `Bearer ${token}` } });
  const response = await http.fetch(`${server}/api${route}`, { method, data: body, headers: body ? { 'Content-Type': 'application/json' } : {} });
  if (!response.ok()) throw new Error(`${method} ${route}: ${response.status()} ${await response.text()}`);
}

const item = async (p, name) => { await p.click(`.nav-item:has-text("${name}")`); await p.waitForTimeout(700); };
const tab = async (p, name) => { await p.click(`.tabs .tab:text-is("${name}")`); await p.waitForTimeout(900); };
const main = '#main';

// name: [what to do first, what to photograph: a selector, or a clip { x, y, width, height }, or nothing for the window]
const SHOTS = {
  'main-window': [async p => { await item(p, 'Line 1 PLC'); await tab(p, 'Tags & Simulation'); }],
  'tags-tab': [async p => { await item(p, 'Line 1 PLC'); await tab(p, 'Tags & Simulation'); }, main],
  'record': [async p => { await p.click('button:has-text("Record")'); await p.waitForTimeout(400); }, { x: 300, y: 250, width: 640, height: 505 }],
  'data-tab': [async p => { await p.keyboard.press('Escape'); await tab(p, 'Data'); }, main],
  'scenario': [async p => { await tab(p, 'Scenario'); }, main],
  'traffic': [async p => { await tab(p, 'Traffic'); await p.waitForTimeout(1500); }, main],
  'connections': [async p => { await tab(p, 'Connections'); }, main],
  'program-tab': [async p => {
    await item(p, 'Packaging PLC'); await tab(p, 'Program');
    await p.click('#main .dg-row >> nth=0').catch(() => {});
    await p.waitForTimeout(500);
  }, main],
  'remote-tags': [async p => { await item(p, 'Remote PLC'); await tab(p, 'Tags'); }, main],
  // The designer, the dashboards and the wide tag grid get the whole width: the left panel is hidden (Ctrl+B) for them.
  'string-tags': [async p => {
    await item(p, 'Line 2 Controller'); await tab(p, 'Tags & Simulation');
    await p.keyboard.press('Control+b');
    await p.waitForTimeout(400);
    await p.locator('#main .dg').first().evaluate(grid => { grid.scrollLeft = 228; }); // from the Type column on
    await p.waitForTimeout(500);
  }, '#main .dg'],
  'lookups': [async p => {
    await p.click('.menubar >> text="Simulation"'); await p.click('.flyout >> text="Lookup Tables"');
    await p.waitForTimeout(1500);
  }, main],
  'logic': [async p => {
    await p.keyboard.press('Control+l'); await p.waitForTimeout(1200);
    await p.click('#main button:has-text("Run")'); await p.waitForTimeout(1500);
  }, main],
  'instance-values': [async p => { await p.click('#main button:has-text("Values…") >> nth=0'); await p.waitForTimeout(800); }, '.modal'],
  'equipment': [async p => {
    await p.keyboard.press('Escape');
    await p.keyboard.press('Control+e'); await p.waitForTimeout(1000);
    await p.click('#main :text-is("Tank 1") >> nth=0'); await p.waitForTimeout(600);
  }, main],
  'file-menu-restore': [async p => { await api('POST', '/logic/stop'); await p.keyboard.press('Control+b'); await p.waitForTimeout(400); }, null],
  'file-menu': [async p => { await p.click('.menubar >> text="File"'); await p.waitForTimeout(300); }, { x: 0, y: 0, width: 420, height: 230 }],
};

(async () => {
  await api('PUT', '/project', demo);
  await api('PUT', '/simulation', JSON.stringify({ enabled: true }));
  await api('POST', '/devices/start-all');
  await api('POST', '/devices/Packaging%20PLC/program/run').catch(() => {});

  const browser = await chromium.launch();
  const context = await browser.newContext({ viewport: { width: 1200, height: 760 }, ignoreHTTPSErrors: true, colorScheme: 'light' });
  const page = await context.newPage();
  await page.goto(server);
  await page.fill('#loginToken', token);
  await page.press('#loginToken', 'Enter');
  await page.waitForSelector('#app:not([hidden])');
  await page.waitForTimeout(4000); // let values, counters and traffic build up

  const pictures = {};
  for (const [name, [prepare, target]] of Object.entries(SHOTS)) {
    await prepare(page);
    if (target === null) continue; // a step between pictures
    const png = typeof target === 'string'
      ? await page.locator(target).first().screenshot()
      : await page.screenshot(target ? { clip: target } : {});
    // WebP keeps the help small; the browser that took the picture encodes it.
    pictures[name] = await page.evaluate(async b64 => {
      const img = new Image();
      img.src = `data:image/png;base64,${b64}`;
      await img.decode();
      const canvas = Object.assign(document.createElement('canvas'), { width: img.width, height: img.height });
      canvas.getContext('2d').drawImage(img, 0, 0);
      return canvas.toDataURL('image/webp', 0.85);
    }, png.toString('base64'));
    console.log(`${name}: ${Math.round(pictures[name].length / 1024)} KB`);
  }
  await page.keyboard.press('Escape');
  await browser.close();

  let html = fs.readFileSync(helpFile, 'utf8');
  html = html.replace(/<img data-shot="([^"]+)"( src="[^"]*")?/g, (m, name) => {
    if (only.length && !only.includes(name)) return m;
    if (!pictures[name]) { console.warn(`No shot named ${name}`); return m; }
    return `<img data-shot="${name}" src="${pictures[name]}"`;
  });
  fs.writeFileSync(helpFile, html);
  console.log(`Updated ${path.relative(root, helpFile)}`);
})().catch(e => { console.error(e); process.exit(1); });
