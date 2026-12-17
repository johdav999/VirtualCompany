const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');

const { chromium } = require(process.env.PLAYWRIGHT_MODULE || 'C:/Users/Johan/.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/playwright');
const web = 'http://localhost:5542';
const api = 'http://localhost:5541';
const dest = path.resolve('docs/verification/support-sme/browser');
fs.mkdirSync(dest, {recursive: true});

(async () => {
    const browser = await chromium.launch({channel: 'chrome', headless: true});
    try {
        const operator = await browser.newContext({locale: 'en-GB', viewport: {width: 1440, height: 960}});
        const info = await (await operator.request.get(api + '/_uat/customer-profile')).json();
        async function operatorCulture(locale) {
            const response = await operator.request.put(api + '/api/auth/preferences', {
                headers:{'X-Dev-Auth-Subject':'discord-owner','X-Dev-Auth-Email':'discord-owner@example.com','X-Company-Id':info.company},
                data:{uiCulture:locale,formattingCulture:locale}
            });
            assert.equal(response.status(),200);
        }
        await operatorCulture('en-GB');
        const page = await operator.newPage();
        async function toggleUntil(page, control, result) {
            for (let attempt = 0; attempt < 8 && !await result.isVisible(); attempt++) {
                await control.click();
                await result.waitFor({ timeout: 1500 }).catch(() => {});
            }
            await result.waitFor();
        }
        const errors = [];
        page.on('pageerror', e => errors.push(e.message));
        await page.goto(web + '/support?companyId=' + info.company);
        await page.getByText('Update the billing contact', {exact:true}).first().waitFor();
        const filters = page.locator('button[aria-controls="support-advanced-filters"]');
        await toggleUntil(page,filters,page.locator('#support-advanced-filters'));
        await filters.click();
        await page.locator('#support-advanced-filters').waitFor({state:'hidden'});
        await page.screenshot({path: path.join(dest, 'queue-desktop.png')});
        await page.setViewportSize({width:390,height:844});
        const firstCase = await page.locator('.queue-subject-button').first().boundingBox();
        assert(firstCase && firstCase.y + firstCase.height <= 844, 'First mobile case is below the fold');
        const closed = page.getByRole('row').filter({hasText:'Archived billing question'});
        assert.equal(await closed.getByRole('button',{name:/review/i}).count(),0);
        await page.getByRole('row').filter({hasText:'New sender on an invoice conversation'}).getByRole('link',{name:/sender/i}).waitFor();
        await page.screenshot({path: path.join(dest,'queue-mobile.png')});
        assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'Queue overflows on mobile');
        await page.getByText('Update the billing contact', {exact:true}).first().scrollIntoViewIfNeeded();
        await page.screenshot({path:path.join(dest,'queue-mobile-cases.png')});
        await page.locator('button[aria-controls="queue-filter-form"]').click();
        await page.locator('#support-search').fill('billing contact');
        await page.locator('#queue-filter-form button[type=submit]').click();
        await page.getByText('Archived billing question',{exact:true}).waitFor({state:'hidden'});
        await page.getByText('Update the billing contact',{exact:true}).waitFor();
        await page.getByRole('button',{name:/Clear filters/i}).first().click();
        await page.getByText('Archived billing question',{exact:true}).waitFor();
        const held = page.getByRole('row').filter({hasText:'New sender on an invoice conversation'});
        assert.equal(await held.locator('.queue-chevron').count(),0);
        await held.locator('.queue-subject-button').click();
        await page.locator('.case-next-action a[href="#case-mail-evidence"]').waitFor();
        await page.getByRole('heading',{name:'Review sender',exact:true}).waitFor();
        await page.goto(web+'/support?companyId='+info.company);
        await page.getByText('Archived billing question',{exact:true}).waitFor();
        await toggleUntil(page,page.locator('button[aria-controls="queue-filter-form"]'),page.locator('#support-search'));
        await page.locator('button[aria-controls="queue-filter-form"]').click();
        await page.locator('#support-search').waitFor({state:'hidden'});
        assert.equal(await closed.locator('.queue-chevron').count(),0);
        await closed.locator('.queue-subject-button').click();
        await page.getByRole('heading',{name:'Archived billing question',exact:true}).waitFor();
        await page.goto(web + '/support/cases/' + info.caseId + '?companyId=' + info.company);
        await page.getByRole('heading', {name:'Unable to download my invoice',exact:true}).first().waitFor();
        await toggleUntil(page,page.getByTestId('case-section-Conversation'),page.locator('#case-conversation-title'));
        await page.evaluate(() => window.scrollTo(0,0));
        assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'Staff case overflows on mobile');
        await page.screenshot({path: path.join(dest,'case-mobile.png')});
        await page.setViewportSize({width:1440,height:960});
        await page.screenshot({path:path.join(dest,'case-desktop.png')});
        const client = await browser.newContext({ locale:'en-GB', viewport:{width:390,height:844} });
        const customer = await client.newPage();
        customer.on('pageerror', e => errors.push(e.message));
        await customer.goto(info.receipt);
        await customer.getByRole('heading',{name:'Unable to download my invoice',exact:true}).waitFor();
        assert.equal(new URL(customer.url()).hash,'');
        assert(await customer.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'Customer page overflows');
        await customer.screenshot({path:path.join(dest,'customer-mobile.png')});
        await customer.setViewportSize({width:1200,height:900});
        await customer.screenshot({path:path.join(dest,'customer-desktop.png')});
        for(const [locale,action,filterLabel] of [['sv-SE','Skriv ett meddelande','Sök och filtrera'],['es-ES','Añadir un mensaje','Buscar y filtrar'],['fr-FR','Ajouter un message','Rechercher et filtrer']]) {
            const translated = await browser.newContext({locale, viewport:{width:390,height:844}});
            try {
                await translated.addCookies([{name:'.AspNetCore.Culture',value:`c=${locale}|uic=${locale}`,url:web}]);
                const localized = await translated.newPage();
                await localized.goto(info.receipt);
                await localized.getByRole('button',{name:action,exact:true}).waitFor();
                assert.equal(new URL(localized.url()).hash,'');
                assert(await localized.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
                await localized.screenshot({path:path.join(dest,'customer-'+locale+'.png')});
                await operatorCulture(locale);
                await localized.goto(web+'/support?companyId='+info.company);
                const menu = localized.getByRole('button',{name:filterLabel,exact:true});
                await toggleUntil(localized,menu,localized.locator('#support-search'));
                await menu.click();
                await localized.locator('#support-search').waitFor({state:'hidden'});
                await localized.getByText('Update the billing contact',{exact:true}).waitFor();
                assert(await localized.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
                await localized.screenshot({path:path.join(dest,'queue-'+locale+'.png')});
            } finally { await translated.close(); }
        }
        await operatorCulture('en-GB');
        await customer.locator('#customer-score').selectOption('5');
        await customer.locator('#customer-score + button').click();
        await customer.getByText(/5 (of|av|sur|de) 5/i).first().waitFor();
        await customer.locator('#customer-reply').fill('I still need a corrected PDF.');
        await customer.locator('#reply button').click();
        await customer.getByText('I still need a corrected PDF.', {exact:true}).waitFor();
        assert.equal(await customer.locator('#customer-score').count(),0);
        await customer.goto(web + '/help/' + info.company);
        const noMatches = customer.getByText('No articles found.',{exact:true});
        for(let i=0;i<5 && !await noMatches.isVisible();i++) {
            await customer.locator('#help-search').fill('zz-unpublished-answer');
            await customer.locator('form button').click();
            await noMatches.waitFor({timeout:1500}).catch(()=>{});
        }
        await noMatches.waitFor();
        await customer.locator('#help-search').fill('account');
        await customer.locator('form button').click();
        await customer.getByText('Where can I find my account details?',{exact:true}).click();
        await customer.getByText(/Open your account profile/).waitFor();
        assert.equal(await customer.locator('#help-search').inputValue(), 'account');
        await customer.screenshot({path:path.join(dest,'customer-help.png')});
        await customer.goto(info.expiredReceipt);
        await customer.getByRole('alert').filter({hasText:/expired|gått ut|caducado|expiré/i}).waitFor();
        await customer.screenshot({path:path.join(dest,'expired-customer-link.png')});
        await page.goto(web + '/support/cases/' + info.caseId + '?companyId=' + info.company);
        const access = page.getByRole('button',{name:/Customer case link|Kundens ärendelänk|enlace del caso|lien client/i});
        const disclosure = access.locator('xpath=ancestor::details[1]/summary');
        if(await disclosure.count() && !await access.isVisible()) await disclosure.click();
        await access.click();
        await page.getByRole('button',{name:/Revoke access|Återkalla åtkomst|Revocar acceso|Révoquer l’accès/i}).click();
        await page.getByRole('button',{name:/Enable link in next reply|Aktivera länk|Habilitar el enlace|Activer le lien/i}).waitFor();
        await customer.goto(info.receipt);
        await customer.getByRole('alert').filter({hasText:/expired|gått ut|caducado|expiré/i}).waitFor();
        await page.goto(web + '/support/reports/quality?companyId=' + info.company);
        const feedback = page.getByRole('button',{name:/Customer satisfaction/});
        await toggleUntil(page,feedback,page.getByText('Survey response rate',{exact:true}));
        await page.getByText('Ratings received (1) · Eligible cases (1)',{exact:true}).waitFor();
        await feedback.locator('..').screenshot({path:path.join(dest,'staff-satisfaction.png')});
        await page.goto(web + '/support/knowledge?companyId=' + info.company);
        const publishPanel = page.getByRole('button',{name:'Manage public help articles'});
        await toggleUntil(page,publishPanel,page.locator('#help-source'));
        await page.locator('#help-source').selectOption({index:1});
        await page.locator('#help-question').fill('How can I change my billing email?');
        await page.locator('#help-answer').fill('Open your billing settings and update your email address.');
        await page.getByRole('button',{name:'Publish answer',exact:true}).click();
        const added = page.getByText('How can I change my billing email?',{exact:true});
        await added.waitFor();
        await customer.goto(web + '/help/' + info.company);
        await customer.getByText('How can I change my billing email?',{exact:true}).waitFor();
        await added.locator('..').getByRole('button',{name:'Unpublish'}).click();
        await added.waitFor({state:'hidden'});
        await customer.reload();
        await customer.getByText('Where can I find my account details?',{exact:true}).waitFor();
        assert.equal(await customer.getByText('How can I change my billing email?',{exact:true}).count(),0);
        await page.goto(web + '/support/settings/sla?companyId=' + info.company);
        const editSignature = page.getByRole('button',{name:/edit.*signature|redigera.*signatur|modifier.*signature|editar.*firma/i});
        await toggleUntil(page,editSignature,page.locator('#support-brand-signature'));
        await page.locator('#support-brand-signature').fill('Nordholm Customer Support');
        await page.locator('#support-brand-signature').locator('..').getByRole('button').first().click();
        await page.locator('#support-brand-signature').locator('..').getByRole('status').waitFor();
        await page.locator('#support-brand-signature').scrollIntoViewIfNeeded();
        await page.screenshot({path:path.join(dest,'staff-signature-settings.png')});
        assert.deepEqual(errors,[]);
        fs.writeFileSync(path.join(dest,'result.json'), JSON.stringify({fixture:'Disposable SQLite and local test API. Controlled receipt. External providers unused.',firstMobileCaseTopPx:Math.round(firstCase.y),viewports:{staff:[[1440,960],[390,844]],customer:[[1200,900],[390,844]]},cultures:['en-GB','sv-SE','es-ES','fr-FR'],checks:['desktop queue','mobile queue and case widths','first case above fold','sender review and closed row actions','filter and clear','case conversation at two widths','private case link and fragment removal','localized mobile customer views','customer rating','customer follow-up','public help search and no matches','expired link rejected','operator revocation invalidates original link','staff satisfaction score and response rate','staff publication and withdrawal','staff signature saved','no browser page errors']},null,2));
    } finally { await browser.close(); }
})().catch(err => { console.error(err.message.replace(/#[A-Za-z0-9_-]{20,}/g,'#[redacted]')); process.exitCode = 1; });
