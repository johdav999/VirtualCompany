// Render the markup exported by MarketingAcquisitionPanelTests with the production Web styles.
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');
const repo = path.resolve(__dirname, '../../..');
const web = path.join(repo, 'src/VirtualCompany.Web');
const input = path.resolve(process.argv[2] || path.join(repo, '.codex-build/acquisition-render/markup'));

async function main() {
    const styles = await Promise.all([
        'wwwroot/lib/bootstrap/dist/css/bootstrap.min.css',
        'wwwroot/css/app.css',
        'obj/Debug/net9.0/scopedcss/bundle/VirtualCompany.Web.styles.css'
    ].map(file => fs.readFile(path.join(web, file), 'utf8')));
    const browser = await chromium.launch({ channel: 'msedge', headless: true });
    const findings = [];
    try {
        for (const [view, width, height] of [['desktop', 1440, 960], ['mobile', 390, 844]]) {
            const page = await browser.newPage({ viewport: { width, height } });
            await page.route('http://**/*', route => route.abort());
            await page.route('https://**/*', route => route.abort());
            for (const surface of ['offer', 'welcome-editor']) {
                const markup = await fs.readFile(path.join(input, surface + '.html'), 'utf8');
                const shell = surface === 'offer' ? 'public-shell' : 'container-xl pt-3';
                await page.setContent('<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"></head><body><main class="' + shell + '">' + markup + '</main></body></html>');
                for (const css of styles) await page.addStyleTag({ content: css });
                await page.evaluate(async () => {
                    // Blazor sets the textarea DOM value at hydration. Restore that value when rendering its exported static markup.
                    for (const area of document.querySelectorAll('textarea[value]')) area.value = area.getAttribute('value');
                    await document.fonts.ready;
                    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
                    await Promise.allSettled(document.getAnimations().map(animation => animation.finished));
                });
                const section = page.locator(surface === 'offer' ? '.offer-page' : '.acquisition');
                await section.waitFor({ state: 'visible' });
                const inputs = await section.locator('input, textarea, select').count();
                const overflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth);
                if (!inputs || overflow) throw new Error(surface + ' ' + view + ' missing controls or horizontal overflow');
                if (surface === 'offer') {
                    if (await section.locator('input[type=checkbox]').isChecked()) throw new Error('Public form opted in by default');
                    if (!await section.locator('input[type=email]').evaluate(e => e.required)) throw new Error('Email must be required');
                }
                if (surface === 'welcome-editor' && !await section.locator('textarea').isVisible()) throw new Error('Editor is hidden');
                await page.screenshot({path:path.join(__dirname,surface + '-' + view + '.png'), fullPage:true});
                findings.push({ surface, view, width, height, controls: inputs, horizontalOverflow: overflow });
            }
            await page.close();
        }
    } finally { await browser.close(); }
    await fs.writeFile(path.join(__dirname,'acquisition-browser-results.json'),JSON.stringify(findings,null,2) + '\n');
    console.log(findings);
}
main().catch(error => { console.error(error); process.exitCode = 1; });
