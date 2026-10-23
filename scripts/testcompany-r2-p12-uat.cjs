// Run after P10 against the same disposable host. P10 supplies real native
// supplier, receipt, approval, payment and settlement records in one company.
const {chromium}=require('C:/Users/Johan/.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/playwright');
const fs=require('fs'),path=require('path'),assert=require('assert/strict');
const evidence=path.resolve(process.env.TESTCOMPANY_UAT_EVIDENCE);
const source=JSON.parse(fs.readFileSync(path.join(evidence,'browser-state.json')));
const api='http://localhost:5260',web='http://localhost:5259',company=source.company;
const headers={'X-Dev-Auth-Subject':'p04-owner','X-Dev-Auth-Email':'p04-owner@example.invalid','X-Company-Id':company};
let browser;
(async()=>{
 browser=await chromium.launch({channel:'chrome',headless:true});
 const context=await browser.newContext({viewport:{width:1440,height:1000}}),p=await context.newPage();
 p.on('pageerror',e=>fs.appendFileSync(path.join(evidence,'p12-page-errors.log'),e.stack+'\n'));
 const call=async(method,url,data)=>{const r=await context.request.fetch(api+url,{method,headers,...(data===undefined?{}:{data})});assert(r.ok(),`${r.status()} ${await r.text()}`);return r.status()===204?null:r.json();};
 const root=`/api/test-companies/${company}`,get=suffix=>call('GET',root+'/'+suffix);
 const poll=async(read,accept,label)=>{for(let i=0;i<80;i++){const r=await read();if(accept(r))return r;await p.waitForTimeout(500);}throw Error('Timed out '+label);};
 const supplier=await get('supplier-scenarios'),customer=await get('customer-scenarios');
 assert(supplier.some(r=>r.run.status==='completed'),'native supplier outcome');
 for(const scenario of ['customer_partial_receipt','customer_full_receipt','customer_overdue']) assert(customer.some(r=>JSON.stringify(r).includes(scenario)&&r.status==='completed'),scenario);
 const execution=await call('GET',`/internal/companies/${company}/finance/payment-executions/batch/${source.financePrepared.batchId}`);
 assert.equal(execution.status,'settled');
 await p.goto(web+'/settings/profile');await p.locator('#ui-culture').waitFor();await p.waitForTimeout(800);
 if(await p.locator('#ui-culture').inputValue()!=='en-GB'){await p.locator('#ui-culture').selectOption('en-GB');await p.locator('.user-preferences-form button[type=submit]').click();await p.waitForTimeout(900);}
 // Add an actual draft source and create a paused schedule via the owner surface.
 await p.goto(`${web}/settings/test-company?companyId=${company}`);await p.locator('#test-invoice-customer').waitFor();await p.waitForTimeout(1200);
 await p.locator('#test-invoice-customer').selectOption(await p.locator('#test-invoice-customer option').nth(1).getAttribute('value'));
 await p.locator('#test-invoice-count').fill('1');await p.locator('#test-invoice-description').fill('P12 combined reset scope');
 await p.locator('#test-invoice-tax').selectOption('se_domestic_sales_25');await p.locator('#test-invoice-classification').fill('standard_goods_or_services');await p.locator('#test-invoice-evidence').fill('operator_classified_domestic_standard_25');
 await p.locator('[data-testid=customer-invoice-controls] button.btn-primary').click();
 const runs=await poll(()=>get('customer-invoices'),rs=>rs.some(r=>r.parameters?.description==='P12 combined reset scope'&&r.status==='completed'),'combined draft source');
 const run=runs.find(r=>r.parameters?.description==='P12 combined reset scope');
 await p.goto(`${web}/settings?companyId=${company}`);await p.getByRole('link',{name:'Activity and reset',exact:true}).click();await p.locator('#activity-source').waitFor();await p.waitForTimeout(1000);
 assert((await p.locator('[data-testid=test-company-schedules]').innerText()).includes('Maximum records per UTC day'));
 await p.locator('#activity-source').selectOption(run.id);
 const clock=await call('POST','/_uat/activity-tick'),now=new Date(clock.utcNow),due=new Date(now.getTime()+60000);
 const local=new Intl.DateTimeFormat('sv-SE',{timeZone:'Europe/Stockholm',year:'numeric',month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit',hour12:false}).format(due).split(' ');
 await p.locator('#activity-first').fill(local[0]);await p.locator('#activity-time').fill(local[1]);await p.locator('#activity-start').fill(now.toISOString().slice(0,16));await p.locator('#activity-end').fill(new Date(now.getTime()+7*86400000).toISOString().slice(0,16));
 await p.locator('[data-testid=test-company-schedules] form').evaluate(f=>f.requestSubmit());
 const schedules=await poll(()=>get('schedules'),r=>r.length===1,'combined paused schedule');assert.equal(schedules[0].state,'paused');
 await call('POST',`/_uat/activity-provider-dependency?companyId=${company}`);
 await p.reload();await p.locator('[data-testid=test-company-reset] details').first().waitFor();await p.waitForTimeout(1200);
 const preview=await get('reset-preview');assert.equal(preview.supported,false);assert.equal(preview.participants.length,10);
 for(const key of ['supplier-scenario-history','finance.simulated-bank','finance.customer-receipts','accounting-test-organisation'])assert.equal(preview.participants.find(x=>x.participant===key)?.supported,false,key);
 assert.equal(preview.participants.find(x=>x.participant==='test_company_schedules')?.supported,true);
 const before=JSON.stringify({supplier:await get('supplier-scenarios'),customer:await get('customer-scenarios'),schedules:await get('schedules'),resets:await get('resets'),execution:await call('GET',`/internal/companies/${company}/finance/payment-executions/batch/${source.financePrepared.batchId}`)});
 const saved=await call('POST',root+'/reset-previews');
 const denied=await context.request.post(api+root+'/resets',{headers,data:{previewId:saved.previewId,fingerprint:saved.fingerprint,confirmDestructive:true}});assert.equal(denied.status(),409);
 const after=JSON.stringify({supplier:await get('supplier-scenarios'),customer:await get('customer-scenarios'),schedules:await get('schedules'),resets:await get('resets'),execution:await call('GET',`/internal/companies/${company}/finance/payment-executions/batch/${source.financePrepared.batchId}`)});assert.equal(after,before,'refusal preserves native business history and schedule');
 const reset=p.locator('[data-testid=test-company-reset]');await reset.evaluate(x=>x.scrollIntoView({block:'start',behavior:'instant'}));await p.screenshot({path:path.join(evidence,'p12-combined-reset-blocked.png')});
 await reset.getByText('Create a fresh company instead',{exact:true}).click();await p.locator('#fresh-name').waitFor();
 assert(p.url().includes(company),'fresh alternative retains source scope');
 await p.setViewportSize({width:390,height:844});assert(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));await p.screenshot({path:path.join(evidence,'p12-combined-mobile.png')});
 fs.writeFileSync(path.join(evidence,'p12-combined-state.json'),JSON.stringify({company,mode:'Local controlled mailbox; actual simulated bank; disabled accounting connection without credentials',preview,schedules,execution,confirmationStatus:denied.status(),nativeStateUnchanged:true,freshAlternative:true,mobileNoOverflow:true},null,2));
 console.log('P12 combined supplier/bank/customer/accounting/schedule reset refusal passed');
 await browser.close();
})().catch(async error=>{fs.writeFileSync(path.join(evidence,'p12-failure.log'),error.stack);if(browser)await browser.close();console.error(error);process.exitCode=1;});
