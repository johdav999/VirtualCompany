// Run with the repository's seeded Workspace.Uat host and the matching local Web build.
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'playwright');

const origin = new URL(process.argv[2] || 'http://localhost:5562');
if (!['localhost', '127.0.0.1'].includes(origin.hostname)) throw new Error('Use a local fixture host.');
const company = '11111111-1111-1111-1111-111111111111';
const campaign = '05050505-0505-0505-0505-050505050505';
const out = __dirname;
const findings = [];
const desktop = { width: 1440, height: 960 };
const mobile = { width: 390, height: 844 };

async function capture(page, name) {
    if (name !== 'browser-interruption') {
        const selector = name.startsWith('campaign-') && name !== 'campaign-results' ? '.decision-card' :
            name === 'campaign-results' ? '.acquisition' :
            name === 'journeys-desktop' ? '.acquisition' :
            name === 'calendar-prepare' ? '.draft-preview' :
            name === 'calendar-prepared' || name === 'calendar-rescheduled' ? '.post-preview' : '.week-grid';
        await page.waitForFunction(({selector, name}) => {
            const element = document.querySelector(selector);
            const campaign = name === 'campaign-desktop' || name === 'campaign-mobile';
            const ready = element && !document.querySelector('.marketing-state') &&
                (!campaign || document.querySelector('.campaign-main h2')?.innerText.includes('P05 renewal launch') &&
                    element.querySelector('a')?.innerText.trim() === 'Review delivery issue');
            if (!ready) { window.fixtureReadySince = null; return false; }
            if (window.fixtureReadySince?.name !== name || window.fixtureReadySince.element !== element)
                window.fixtureReadySince = {name, element, at: performance.now()};
            return performance.now() - window.fixtureReadySince.at >= 950;
        }, {selector, name}, {polling: 80});
    }
    await page.evaluate(() => document.fonts.ready);
    if (name === 'calendar-mobile' || name === 'calendar-desktop')
        await page.locator('.publish-calendar').evaluate(e => e.scrollIntoView({block: 'start', behavior: 'instant'}));
    else if (!name.includes('prepare') && !name.includes('rescheduled') && name !== 'browser-interruption')
        await page.evaluate(() => window.scrollTo(0, 0));
    await page.screenshot({path: path.join(out, name + '.png'), animations: 'disabled'});
    const state = await page.evaluate(() => ({
        path: location.pathname + location.search,
        title: document.title,
        cssWidth: document.documentElement.clientWidth,
        pageWidth: document.documentElement.scrollWidth,
        headings: [...document.querySelectorAll('main h1, main h2, main h3')].map(e => e.innerText.trim()),
        alerts: [...document.querySelectorAll('main [role="alert"]')].map(e => e.innerText.trim()),
        visibleActions: [...document.querySelectorAll('main a, main summary, main button')].filter(e => {
            const r = e.getBoundingClientRect();
            return r.width > 0 && r.height > 0 && r.top >= 0 && r.top < innerHeight;
        }).map(e => e.innerText.trim() || e.getAttribute('aria-label')).filter(Boolean),
        primaryDecisionTop: document.querySelector('.decision-card')?.getBoundingClientRect().top,
        primaryActionBottom: document.querySelector('.decision-card a')?.getBoundingClientRect().bottom
    }));
    findings.push({name, ...state});
    if (state.primaryActionBottom && state.primaryActionBottom > page.viewportSize().height)
        throw new Error('Campaign recovery action is below the first viewport.');
}

(async () => {
    const browser = await chromium.launch({channel: 'msedge', headless: true});
    const browserErrors = [];
    let page;
    try {
        page = await browser.newPage({viewport: desktop, locale: 'en-GB'});
        page.on('pageerror', e => browserErrors.push(e.message));
        page.setDefaultTimeout(45000);
        page.setDefaultNavigationTimeout(240000);
        const launch = new URL('/marketing?companyId=' + company, origin).href;
        await page.goto(launch, {waitUntil: 'domcontentloaded'});
        const selectedCampaign = page.locator('.campaign-choice[href*="' + campaign + '"]');
        await selectedCampaign.waitFor();
        await selectedCampaign.click();
        await page.waitForURL(/campaignId=/i);
        await page.locator('.campaign-choice[aria-current="page"]').waitFor();
        await page.locator('.decision-card').waitFor();
        const campaignUrl = page.url();
        await capture(page, 'campaign-desktop');
        await page.setViewportSize(mobile);
        await capture(page, 'campaign-mobile');
        const calendar = page.locator('nav.campaign-nav a[href*="section=Calendar"]').first();
        await calendar.click();
        await page.locator('.week-day').first().waitFor();
        if (await page.locator('.week-day').count() !== 7) throw new Error('Expected seven company-local dates.');
        await capture(page, 'calendar-mobile');
        await page.setViewportSize(desktop);
        await capture(page, 'calendar-desktop');
        const add = page.locator('.add-slot').last();
        await add.waitFor();
        {
            await add.click();
            await page.locator('.calendar-editor').waitFor();
            await page.locator('.calendar-editor select').nth(0).selectOption({index: 1});
            await page.locator('.calendar-editor select').nth(1).selectOption({index: 1});
            await page.locator('.draft-preview').waitFor();
            const timeInput = page.locator('.calendar-editor input[type="datetime-local"]');
            const chosenDate = (await timeInput.inputValue()).split('T')[0];
            await timeInput.fill(chosenDate + 'T09:' + String(new Date().getUTCMinutes()).padStart(2, '0'));
            await page.locator('.calendar-editor').scrollIntoViewIfNeeded();
            await capture(page, 'calendar-prepare');
            await page.locator('.calendar-editor button[type="submit"]').click();
            await page.locator('.post-preview').waitFor();
            await capture(page, 'calendar-prepared');
            await page.getByRole('button', {name: 'Change publishing time', exact: true}).click();
            const input = page.locator('.calendar-editor input[type="datetime-local"]');
            const scheduled = await input.inputValue();
            const [day, time] = scheduled.split('T');
            const [hours, minutes] = time.split(':').map(Number);
            await input.fill(day + 'T' + String(hours).padStart(2, '0') + ':' + String(minutes < 30 ? minutes + 15 : minutes - 15).padStart(2, '0'));
            await page.locator('.calendar-editor button[type="submit"]').click();
            await page.getByText('Time changed. The replacement post needs a new publishing approval.').waitFor();
            await capture(page, 'calendar-rescheduled');
        }
        await page.goto(campaignUrl);
        await page.locator('.campaign-choice[aria-current="page"]').waitFor();
        await page.locator('nav.campaign-nav a[href*="section=Performance"]').first().click();
        await page.locator('main .workspace-subnav').first().waitFor();
        await page.waitForFunction(() => !document.querySelector('.marketing-state[aria-live="polite"]') && document.querySelectorAll('main h2').length > 0);
        await capture(page, 'campaign-results');
        await page.locator('.campaign-more summary').click();
        await page.locator('.campaign-more a[href*="section=Journeys"]').click();
        await page.waitForURL(/section=Journeys/i);
        await page.getByRole('heading', {name: 'Welcome emails', exact: true}).waitFor();
        await capture(page, 'journeys-desktop');
    } catch (error) {
        browserErrors.push(error.message.split('\n')[0]);
        if (page && !page.isClosed()) await capture(page, 'browser-interruption').catch(() => {});
        throw error;
    } finally {
        await fs.writeFile(path.join(out, 'browser-results.json'), JSON.stringify({ findings, browserErrors }, null, 2));
        await browser.close();
    }
    if (browserErrors.length || findings.some(row => row.pageWidth > row.cssWidth + 1 || row.alerts.length)) process.exitCode = 1;
})().catch(err => { console.error(err.message); process.exitCode = 1; });
