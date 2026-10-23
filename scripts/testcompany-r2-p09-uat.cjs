const { chromium } = require('C:/Users/Johan/.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/playwright');
const fs = require('fs'), path = require('path'), assert = require('assert/strict');
const evidence = path.resolve(process.env.TESTCOMPANY_UAT_EVIDENCE || 'docs/verification/testcompany-r2/evidence/p09');
fs.mkdirSync(evidence,{recursive:true});
const web = 'http://localhost:5259', api = 'http://localhost:5260';
const headers = {'X-Dev-Auth-Subject':'p04-owner','X-Dev-Auth-Email':'p04-owner@example.invalid'};
const stateFile = path.join(evidence,'browser-state.json');
const state = fs.existsSync(stateFile) ? JSON.parse(fs.readFileSync(stateFile)) : { scenarios: {} };
const save = () => fs.writeFileSync(stateFile,JSON.stringify(state,null,2));
let activeBrowser;
(async () => {
 const browser = activeBrowser = await chromium.launch({channel:'chrome',headless:true});
 const context = await browser.newContext({viewport:{width:1440,height:1000}});
 const p = await context.newPage();
 p.on('pageerror',error=>fs.appendFileSync(path.join(evidence,'browser-errors.log'),error.stack+'\n'));
 const supplier = () => p.locator('[data-testid=supplier-controls]');
 const fresh = () => p.locator('[data-testid=fresh-controls]');
 const controls = company => `${web}/settings/test-company?companyId=${company}`;
 const get = async (company, suffix) => { const response = await context.request.get(`${api}/api/test-companies/${company}/${suffix}`,{headers:{...headers,'X-Company-Id':company}}); assert(response.ok(),await response.text()); return response.json(); };
 const ready = async () => {await p.locator('#test-template option').nth(1).waitFor({state:'attached'});await p.waitForFunction(()=>!!document.querySelector('#supplier-scenario')&&!document.querySelector('[data-testid=supplier-controls] fieldset')?.disabled);await p.waitForTimeout(400);};
 const refresh = async () => {await p.locator('.vc-page-header button').click();await ready();};
 const capture = async name => {await p.screenshot({path:path.join(evidence,name),fullPage:true});};
 const poll = async (read, accept, label) => {for(let i=0;i<35;i++){const value=await read();if(accept(value))return value;await p.waitForTimeout(500);}throw Error('Timed out: '+label);};
 const language = async culture => {await p.goto(`${web}/settings/profile`);await p.locator('#ui-culture').waitFor();await p.waitForTimeout(500);if(await p.locator('#ui-culture').inputValue()!==culture){await p.locator('#ui-culture').selectOption(culture);await p.locator('.user-preferences-form button[type=submit]').click();await p.waitForTimeout(1000);}};
 await language('en-GB');
 if(!state.company){
  await p.goto(`${web}/test-companies/new`);await p.locator('#test-name').fill('R2 workshop scenario practice');await p.locator('.test-create input[type=checkbox]').check();await p.locator('.test-create button[type=submit]').click();await p.waitForURL('**/settings/test-company?companyId=*');state.company=new URL(p.url()).searchParams.get('companyId');save();
 } else await p.goto(controls(state.company));
 await ready();
 if(!state.populated){await p.locator('#test-template').selectOption('fictional-workshop/1');await p.locator('#test-start').fill('2026-10-01');await p.locator('#test-end').fill('2026-10-14');await p.locator('.test-populate button[type=submit]').click();await poll(()=>get(state.company,'runs'),runs=>runs.some(x=>x.status==='completed'&&x.templateVersion==='fictional-workshop/1'),'workshop population');state.populated=true;save();await refresh();}
 assert.equal((await get(state.company,'runs'))[0].templateVersion,'fictional-workshop/1');
 await p.locator('#test-template').focus();await p.keyboard.press('ArrowDown');assert.equal(await p.locator('#test-template').evaluate(x=>x===document.activeElement),true);
 if(!state.mailboxes){const fixture=await context.request.post(`${api}/_uat/supplier-mailboxes?companyId=${state.company}`);assert(fixture.ok());state.mailboxes=true;save();}
 await refresh();
 if(!state.permissions){await p.locator('.test-policy form input[type=checkbox]').first().check();await p.locator('#test-recipients').fill('receiver@example.invalid');await p.locator('.test-policy label').filter({hasText:'sender@example.invalid'}).locator('input').check();await p.getByRole('button',{name:'Save permissions',exact:true}).click();await p.getByText('Permissions saved.',{exact:false}).waitFor();state.permissions=true;save();}
 await refresh();await capture('desktop-templates.png');
 for(const scenario of ['normal','duplicate','missing-reference','high-value','overdue','credit-note']){
  if(state.scenarios[scenario]?.observed && state.scenarios[scenario]?.pdf)continue;
  if(!state.scenarios[scenario]){
   await supplier().locator('#supplier-scenario').selectOption(scenario);
   await supplier().locator('#supplier-sender').selectOption({label:'sender@example.invalid'});await supplier().locator('#supplier-receiver').selectOption({label:'receiver@example.invalid'});
   await supplier().locator('#supplier-net').fill(scenario==='high-value'?'500000':scenario==='credit-note'?'100':'1000');
   if(scenario!=='missing-reference')await supplier().locator('#supplier-reference').fill('PO-R2-'+scenario);
   await supplier().locator('#supplier-invoice-date').fill(scenario==='overdue'?'2026-09-01':'2026-10-14');await supplier().locator('#supplier-due-date').fill(scenario==='overdue'?'2026-09-30':'2026-11-13');
   if(scenario==='credit-note'){assert(state.originalBill);await supplier().locator('#supplier-original').fill(state.originalBill);}
   await supplier().locator('button[type=submit]').click();
   const queued=await poll(()=>get(state.company,'supplier-scenarios'),runs=>runs.some(x=>x.parameters.scenario===scenario),'queue '+scenario);state.scenarios[scenario]={id:queued.find(x=>x.parameters.scenario===scenario).run.id};save();
  }
  const id=state.scenarios[scenario].id;
  let outcome=await poll(()=>get(state.company,'supplier-scenarios/'+id),run=>run.run.steps.some(x=>x.records.some(y=>y.recordType==='detected_bill')),'ordinary intake '+scenario);
  if(['normal','overdue','credit-note'].includes(scenario)&&outcome.run.status!=='completed'){
   const detected=outcome.run.steps.flatMap(x=>x.records).find(x=>x.recordType==='detected_bill').recordId;
   await p.goto(`${web}/finance/bill-inbox/${detected}?companyId=${state.company}&financeSource=operational`);await p.locator('#bill-action-rationale').waitFor();await capture('review-'+scenario+'.png');
   await p.locator('#bill-action-rationale').fill('Reviewed retained fictional PDF, amounts, references and ordinary validation.');await p.getByRole('button',{name:'Approve invoice',exact:true}).click();await p.getByText('Reviewed retained fictional PDF, amounts, references and ordinary validation.',{exact:true}).waitFor();
   await p.goto(controls(state.company));await ready();
   const rows=supplier().locator('.supplier-run');for(let i=0;i<await rows.count();i++){if((await rows.nth(i).textContent()).includes('supplier-'+scenario+'/1')){if(await rows.nth(i).getAttribute('open')===null)await rows.nth(i).locator('summary').click();await rows.nth(i).getByRole('button',{name:'Observe again',exact:true}).click();break;}}
   outcome=await poll(()=>get(state.company,'supplier-scenarios/'+id),run=>run.run.status==='completed','ordinary approval observation '+scenario);
  }
  if(['duplicate','missing-reference','high-value'].includes(scenario)){outcome=await poll(()=>get(state.company,'supplier-scenarios/'+id),run=>run.observedOutcome==='expected_exception_observed','expected exception '+scenario);assert.equal(outcome.run.status,'waiting');}
  if(scenario==='normal')state.originalBill=outcome.run.steps.flatMap(x=>x.records).find(x=>x.recordType==='finance_bill').recordId;
  state.scenarios[scenario].observed=outcome.observedOutcome;save();
  await p.goto(controls(state.company));await ready();await supplier().screenshot({path:path.join(evidence,'scenario-'+scenario+'.png')});
  if(!state.scenarios[scenario].pdf){const rows=supplier().locator('.supplier-run');for(let i=0;i<await rows.count();i++){if((await rows.nth(i).textContent()).includes('supplier-'+scenario+'/1')){if(await rows.nth(i).getAttribute('open')===null)await rows.nth(i).locator('summary').click();const [download]=await Promise.all([p.waitForEvent('download'),rows.nth(i).getByRole('button',{name:'Download retained PDF',exact:true}).first().click()]);await download.saveAs(path.join(evidence,scenario+'.pdf'));state.scenarios[scenario].pdf=true;save();break;}}}
 }
 if(!state.fresh){await fresh().locator('#fresh-name').fill('R2 fresh services practice');await fresh().locator('#fresh-template').selectOption('fictional-services/1');await fresh().locator('#fresh-start').fill('2026-10-01');await fresh().locator('#fresh-end').fill('2026-10-14');await fresh().locator('#fresh-confirm').check();await fresh().locator('button[type=submit]').click();const rows=await poll(()=>get(state.company,'fresh-companies'),rows=>rows.some(x=>x.status==='completed'),'fresh services population');state.fresh=rows[0].newCompanyId;save();}
 await refresh();await fresh().evaluate(x=>window.scrollTo(0,window.scrollY+x.getBoundingClientRect().top-90));await p.screenshot({path:path.join(evidence,'fresh-recovery.png')});
 if(!state.freshRecovery){
  await context.request.post(`${api}/_uat/fail-storage`);
  await fresh().locator('#fresh-name').fill('R2 recovery practice');await fresh().locator('#fresh-template').selectOption('fictional-workshop/1');await fresh().locator('#fresh-start').fill('2026-10-01');await fresh().locator('#fresh-end').fill('2026-10-14');await fresh().locator('#fresh-confirm').check();await fresh().locator('button[type=submit]').click();
  const rows=await poll(()=>get(state.company,'fresh-companies'),rows=>rows.some(x=>x.parameters.name==='R2 recovery practice'&&x.population?.steps.some(s=>s.failureMessage)),'fresh storage failure');
  const recovery=rows.find(x=>x.parameters.name==='R2 recovery practice');await refresh();
  const card=fresh().locator('.fresh-operation').filter({hasText:'R2 recovery practice'}).first();await card.getByRole('button',{name:'Resume original operation',exact:true}).click();
  await poll(()=>get(state.company,'fresh-companies'),rows=>rows.some(x=>x.id===recovery.id&&x.newCompanyId===recovery.newCompanyId&&x.status==='completed'),'fresh recovery');state.freshRecovery={operation:recovery.id,company:recovery.newCompanyId};save();
 }
 assert.equal((await get(state.fresh,'runs'))[0].templateVersion,'fictional-services/1');assert.equal((await get(state.fresh,'policy')).emailReady,false);
 await fresh().locator('.fresh-operation').filter({hasText:'R2 fresh services practice'}).getByRole('button',{name:'Select and inspect new company',exact:true}).click();await p.waitForURL('**/settings/test-company?companyId='+state.fresh+'*');await ready();assert.equal(await p.locator('#test-recipients').inputValue(),'');state.freshSelected=true;save();
 await p.goto(controls(state.company));await ready();await capture('desktop-final.png');
 if(!state.duplicateCopy){const row=supplier().locator('.supplier-run').filter({hasText:'supplier-duplicate/1'});if(await row.getAttribute('open')===null)await row.locator('summary').click();const [download]=await Promise.all([p.waitForEvent('download'),row.getByRole('button',{name:'Download retained PDF',exact:true}).nth(1).click()]);await download.saveAs(path.join(evidence,'duplicate-copy.pdf'));state.duplicateCopy=true;save();}
 if(!state.recoveredSnapshot){
  const snapshot=await get(state.company,'supplier-scenarios/'+state.scenarios.duplicate.id);
  const auth=await (await context.request.get(`${api}/api/auth/me`,{headers})).json();
  const key=`vc:test-controls:${auth.user.id}:${state.company}:supplier-scenario`;
  await p.evaluate(([key,value])=>sessionStorage.setItem(key,JSON.stringify(value)),[key,snapshot.parameters]);
  await p.goto(controls(state.fresh));await ready();
  assert.deepEqual(await p.evaluate(key=>JSON.parse(sessionStorage.getItem(key)),key),snapshot.parameters);
  assert.equal(await supplier().locator('fieldset').isDisabled(),false);
  await p.goto(controls(state.company));await p.waitForFunction(()=>document.querySelector('#supplier-scenario')?.value==='duplicate'&&document.querySelector('[data-testid=supplier-controls] fieldset')?.disabled===true);
  await supplier().locator('button[type=submit]').waitFor();
  assert.equal(await supplier().locator('#supplier-scenario').inputValue(),'duplicate');
  const before=(await get(state.company,'supplier-scenarios')).length;
  await supplier().evaluate(x=>window.scrollTo(0,window.scrollY+x.getBoundingClientRect().top-90));await p.screenshot({path:path.join(evidence,'recovered-request.png')});
  await supplier().locator('button[type=submit]').click();await ready();
  assert.equal((await get(state.company,'supplier-scenarios')).length,before);
  assert.equal(await p.evaluate(key=>sessionStorage.getItem(key),key),null);state.recoveredSnapshot=true;state.companyChangeRecovery=true;save();
 }
 await p.setViewportSize({width:390,height:844});await supplier().locator('#supplier-scenario').selectOption('credit-note');await supplier().evaluate(x=>window.scrollTo(0,window.scrollY+x.getBoundingClientRect().top-90));await p.screenshot({path:path.join(evidence,'mobile-supplier.png')});assert.equal(await p.evaluate(()=>document.documentElement.scrollWidth>innerWidth+2),false);await fresh().evaluate(x=>window.scrollTo(0,window.scrollY+x.getBoundingClientRect().top-90));await p.screenshot({path:path.join(evidence,'mobile-fresh.png')});
 await language('sv-SE');await p.goto(controls(state.company));await ready();assert((await supplier().innerText()).includes('Leverantörsscenarier'));await supplier().evaluate(x=>window.scrollTo(0,window.scrollY+x.getBoundingClientRect().top-90));await p.waitForTimeout(400);await p.screenshot({path:path.join(evidence,'mobile-swedish.png')});state.mobile=true;state.swedish=true;save();await language('en-GB');
 const member=await browser.newContext({extraHTTPHeaders:{'X-Dev-Auth-Subject':'p04-member','X-Dev-Auth-Email':'p04-member@example.invalid'}});const memberPage=await member.newPage();await memberPage.goto(controls(state.company));await memberPage.getByRole('alert').filter({hasText:'Active owner access'}).waitFor();assert.equal(await memberPage.locator('[data-testid=test-company-controls] form').count(),0);const forbidden=await member.request.get(`${api}/api/test-companies/${state.company}/supplier-scenarios/capabilities`,{headers:{'X-Company-Id':state.company}});assert.equal(forbidden.status(),403);await memberPage.screenshot({path:path.join(evidence,'non-owner.png')});state.nonOwner=true;save();
 state.mode='Real API/services; disposable SQLite; controlled local mailbox transport; no live sends or provider acceptance';save();await browser.close();console.log('P09 browser flows passed:',JSON.stringify(state));
})().catch(async error=>{console.error(error);if(activeBrowser)await activeBrowser.close();process.exitCode=1;});
