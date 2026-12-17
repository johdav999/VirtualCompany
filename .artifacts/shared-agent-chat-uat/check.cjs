const assert = require('node:assert/strict');
const http = require('node:http');
const path = require('node:path');
const { randomUUID } = require('node:crypto');
const { chromium } = require('C:/Users/Johan/.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/playwright');

const companyId = '11111111-1111-1111-1111-111111111111';
const userId = '33333333-3333-3333-3333-333333333333';
const access = { companyId, companyName: 'Atlas Co.', membershipRole: 'owner', status: 'active', timezone: 'Europe/Stockholm' };
const agents = [
    { displayName: 'Finley', roleName: 'Ekonomi', department: 'Finance', avatarUrl: '/avatars/agents/finance-manager.png' },
    { displayName: 'Sierra', roleName: 'Försäljning', department: 'Sales', avatarUrl: '/avatars/agents/sales-manager.png' },
    { displayName: 'Noah', roleName: 'Support', department: 'Support', avatarUrl: '/avatars/agents/support-lead.png' }
].map((agent, index) => ({...agent, id: '22222222-2222-2222-2222-22222222222' + index, canReceive: true, status: 'active'}));
const ago = minutes => new Date(Date.now() - minutes * 60_000).toISOString();
const workRoute = '/agents/work/task/aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa?companyId=' + companyId;
const messages = [
    { id: randomUUID(), senderType: 'user', senderId: userId, senderName: 'Teamägare', body: 'Vad behöver jag prioritera idag?', createdAt: ago(12) },
    { id: randomUUID(), senderType: 'agent', senderId: agents[0].id, senderName: agents[0].displayName,
        body: 'Jag har gått igenom dagens betalningar. CloudServe behöver ditt godkännande före förfallotiden.', createdAt: ago(10) },
    { id: randomUUID(), senderType: 'agent', senderId: agents[1].id, senderName: agents[1].displayName,
        body: 'Acme väntar på besked om sin rabatt. Jag har lagt förslaget i beslutslistan.', createdAt: ago(8) }
];
const activity = [{
    id: 'task:current', agentId: agents[2].id, title: 'Kontrollera supportkön', status: 'working',
    body: 'Jag går igenom supportkön nu. Två ärenden närmar sig gränsen för svarstid.',
    occurredAt: ago(7), workUrl: workRoute
}];
const fixtureToday = {
    companyId, header: { companyName: access.companyName, title: 'Idag', subtitle: '' }, activeLens: 'company',
    availableLenses: ['Företag','Ekonomi','Försäljning','Marknad','Kunder'].map((label, index) => ({
        label, value: ['company','finance','sales','marketing','customers'][index], availabilityReason: '', isDefault: index === 0 })),
    situationSummary: { headline: 'Verksamheten har en stabil utveckling',
        summary: 'Likviditeten är god. En betalning och två kundärenden kräver uppmärksamhet.', asOfUtc: ago(8), freshness: 'fresh' },
    priorities: [
        ['Godkänn betalning till CloudServe','Betalningen förfaller idag.','Finley'],
        ['Granska rabatt för Acme','Kunden väntar på besked.','Sierra'],
        ['Följ upp två supportärenden','Ärendena närmar sig svarstiden.','Noah']
    ].map(([whatHappened,whyItMatters,workingAgent], index) => ({
        key: String(index), rank: index + 1, lens: 'company', whatHappened, whyItMatters, workingAgent,
        responsiblePerson: 'Teamägare', requiredHumanAction: 'Granska', observedAtUtc: ago(index + 8),
        freshness: 'fresh', evidenceSourceType: 'task', deepLink: workRoute, decisionRequired: index === 0
    })),
    metrics: [
        ['cash', 'Likvida medel', 4200000, '4,2 Mkr'], ['pipeline', 'Pipelinevärde', 18700000, '18,7 Mkr'],
        ['new-leads', 'Nya leads', 12, '12']
    ].map(([key,label,value,displayValue]) => ({key,label,value,displayValue,status:'current',
        observedAtUtc:ago(8),evidenceSourceType:'task',deepLink:workRoute})),
    decisions: [], agentUpdates: [], generatedAtUtc: ago(8), diagnostics: []
};
const posts = [];
const calls = [];
const fixture = http.createServer(async (req, res) => {
    const url = new URL(req.url, 'http://127.0.0.1:5638');
    const route = url.pathname;
    calls.push(route);
    let payload = {};
    if (route === '/api/auth/me') {
        payload = {user:{id:userId,displayName:'Teamägare',email:'chat@example.invalid',uiCulture:'sv-SE'},memberships:[access],activeCompany:access};
    } else if (route.endsWith('/access')) {
        payload = access;
    } else if (route.endsWith('/dashboard-entry')) {
        payload = {companyId,companyName:access.companyName,requiresOnboarding:false,starterGuidance:[]};
    } else if (route.endsWith('/workspace/today')) {
        payload = fixtureToday;
    } else if (route.endsWith('/agent-chat/activity')) {
        payload = activity;
    } else if (route.endsWith('/agent-chat')) {
        if (req.method === 'POST') {
            let body = '';
            for await (const chunk of req) body += chunk;
            const sent = JSON.parse(body);
            posts.push(sent);
            messages.push({id:randomUUID(), senderType:'user',senderId:userId,senderName:'Teamägare',
                body:sent.body,agentId:sent.agentId,createdAt:new Date().toISOString()});
            res.writeHead(202).end();
            return;
        }
        payload = {agents, messages, hasOlder:false, currentUserId:userId};
    } else if (route.endsWith('/agents/roster')) {
        payload = {items:agents,departments:agents.map(agent=>agent.department),statuses:['active']};
    } else if (route.endsWith('/status-cards')) {
        payload = {items:[],generatedUtc:ago(0)};
    } else if (/\/(agents|templates|documents|priorities|handoffs|memory-candidates)$/.test(route)) {
        payload = [];
    }
    res.writeHead(200, {'Content-Type':'application/json'}).end(JSON.stringify(payload));
});

async function check() {
    await new Promise(resolve => fixture.listen(5638, '127.0.0.1', resolve));
    const browser = await chromium.launch({channel: 'msedge', headless: true});
    const context = await browser.newContext({locale:'sv-SE', viewport:{width:1536,height:1024}});
    const page = await context.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));

    try {
        const url = 'http://127.0.0.1:5639/dashboard?companyId=' + companyId + '&lens=company';
        await page.goto(url);
        const panel = page.locator('#vc-agent-chat');
        await panel.waitFor({timeout:4000}).catch(() => {});
        if (!(await panel.isVisible())) {
            const toggle = page.locator('.nav-chat-toggle:visible').first();
            await toggle.waitFor();
            for (let attempt = 0; attempt < 8 && !(await panel.isVisible()); attempt++) {
                await toggle.click();
                await panel.waitFor({timeout:1500}).catch(() => {});
            }
        }
        await panel.getByText(activity[0].body, {exact:true}).waitFor();
        await page.getByTestId('today-workspace').waitFor();
        await page.waitForFunction(() => [...document.querySelectorAll('#vc-agent-chat .agents-avatar img')]
            .filter(image => image.complete && image.naturalWidth > 0).length === 3);
        assert.ok((await panel.boundingBox()).x < (await page.getByTestId('today-workspace').boundingBox()).x);
        assert.ok(await panel.getByRole('link', {name:'Öppna arbetsdetaljer'}).getAttribute('href'));
        await page.screenshot({path:path.join(__dirname, 'desktop.png')});

        await panel.locator('#vc-chat-recipient').selectOption(agents[0].id);
        await panel.locator('textarea').fill('Finley, kan du sammanfatta läget?');
        await panel.getByRole('button', {name:'Skicka meddelande'}).click();
        await panel.getByText('Finley, kan du sammanfatta läget?', {exact:true}).waitFor();
        assert.equal(posts[0].agentId, agents[0].id);
        assert.ok(posts[0].clientRequestId);
        const reply = 'Jag har sammanfattat läget i arbetsdetaljerna.';
        messages.push({id:randomUUID(), senderType:'agent',senderId:agents[0].id,senderName:'Finley',body:reply,createdAt:new Date().toISOString()});
        activity.push({...activity[0],id:'task:finished',body:'Jag har kontrollerat supportkön. Båda ärendena är tilldelade.',status:'completed',occurredAt:new Date().toISOString()});
        await panel.getByText(reply, {exact:true}).waitFor({timeout:25000});
        await panel.getByText(activity[1].body, {exact:true}).waitFor();

        await panel.locator('[data-chat-close]').click();
        await panel.waitFor({state:'hidden'});

        await page.setViewportSize({width:390,height:844});
        await page.screenshot({path:path.join(__dirname, 'mobile-closed.png')});
        await page.locator('.nav-chat-toggle--mobile:visible').click();
        await panel.getByText(reply, {exact:true}).waitFor();
        const bounds = await panel.boundingBox();
        assert.ok(bounds.x >= 0 && bounds.width <= 390 && bounds.y + bounds.height <= 845);
        await page.screenshot({path:path.join(__dirname, 'mobile.png')});
        assert.deepEqual(errors, []);
        console.log('PASS left panel with Today, three rendered portraits, targeted send, reply and autonomous update polling, mobile open and close');
    } catch (error) {
        console.log(await page.locator('body').innerText().then(text => text.slice(0, 1700)).catch(() => 'No body'), calls, errors);
        await page.screenshot({path:path.join(__dirname, 'failure.png')}).catch(() => {});
        throw error;
    } finally {
        await browser.close();
        fixture.closeAllConnections();
        fixture.close();
    }
}

check().catch(error => {
    console.error(error);
    fixture.closeAllConnections();
    fixture.close();
    process.exitCode = 1;
});
