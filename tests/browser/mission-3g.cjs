const { chromium } = require('playwright')
const fs = require('node:fs/promises')
const baseURL = process.env.MIMUK_BROWSER_URL || 'http://localhost:5307'
const phase = process.argv[2]
if (!['before','after'].includes(phase) || !/^http:\/\/(localhost|127\.0\.0\.1):\d+$/.test(baseURL)) throw Error('Expected local host and before or after')
const dir = 'output/playwright/mission-3g/' + phase
const ready = page => page.locator('.app-shell[data-interactive=true]').waitFor()
async function run(browser) {
  await fs.mkdir(dir,{recursive:true})
  const rows = []
  const page = await browser.newPage({baseURL,viewport:{width:390,height:844},colorScheme:'light'})
  await page.context().route('https://fonts.googleapis.com/**',r=>r.fulfill({body:''}))
  await page.addInitScript(()=>{ window.shiftScore = 0; new PerformanceObserver(list=>{
    for(const entry of list.getEntries()) if(!entry.hadRecentInput) window.shiftScore += entry.value
  }).observe({type:'layout-shift',buffered:true}) })
  async function visit(path) {
    await page.goto(path)
    if(!page.url().includes('/Identity/')) await ready(page)
    await page.evaluate(()=>document.fonts.ready)
    await page.waitForTimeout(300)
  }
  async function capture(name) {
    await page.screenshot({path:dir+'/'+name+'.jpg',quality:76})
    rows.push({name,...await page.evaluate(()=>{
      const cards = [...document.querySelectorAll('.product-card')].map(e=>e.getBoundingClientRect())
      const header=document.querySelector('.main-nav')?.getBoundingClientRect()
      const bottom=header && getComputedStyle(document.querySelector('.main-nav')).position==='fixed'?header.top:innerHeight
      return {overflow:document.documentElement.scrollWidth-innerWidth,completeCards:cards.filter(r=>r.top>=0&&r.bottom<=bottom).length,firstCardY:Math.round(cards[0]?.top??-1),cls:window.shiftScore,domMs:Math.round(performance.getEntriesByType('navigation')[0].domContentLoadedEventEnd),controls:document.querySelectorAll('main input:not([type=hidden]),main select,main textarea').length}
    })})
  }
  for(const lang of ['en','fa']){
    await visit('/culture/'+lang+'?returnUrl=/')
    for(const theme of ['light','dark']){
      await page.emulateMedia({colorScheme:theme})
      for(const width of [320,360,390,430,768,1024,1440]){
        await page.setViewportSize({width,height:844})
        for(const [name,path] of [['home','/'],['search','/search']]){
          await visit(path);await capture([name,width,lang,theme].join('-'))
        }
      }
    }
  }
  await page.setViewportSize({width:390,height:844})
  await page.emulateMedia({colorScheme:'light'})
  await visit('/culture/en?returnUrl=/')
  const listing=await page.locator('.product-card a').first().getAttribute('href')
  await visit(listing);await capture('listing')
  const shop=await page.locator('a[href^="/seller/"]').first().getAttribute('href')
  await visit(shop);await capture('shop')
  for(const role of ['buyer','seller','admin']){
    await visit('/Identity/Account/Register');if(role==='buyer')await capture('register')
    await visit('/Identity/Account/Login');if(role==='buyer')await capture('login')
    await page.getByLabel('Email address').fill(role+'@market.test');await page.getByLabel('Password',{exact:true}).fill(role)
    await page.getByRole('button',{name:'Sign in',exact:true}).click();await ready(page)
    const paths=role==='buyer'?['/account/orders','/account/saved','/account/notifications','/messages','/messages/new/'+listing.split('/').pop()]:role==='seller'?['/sell']:['/admin','/admin/media']
    for(const path of paths){
      await visit(path);await capture(path.startsWith('/messages/new')?'compose':path.slice(1).replaceAll('/','-'))
      if(path==='/account/orders'){const a=page.locator('td a').first();if(await a.count()){await a.click();await page.locator('.order-summary h1').waitFor();await capture('order')}}
    }
    await page.context().clearCookies()
  }
  await fs.writeFile(dir+'/metrics.json',JSON.stringify(rows,null,2))
}
;(async()=>{const b=await chromium.launch();try{await run(b)}finally{await b.close()}})().catch(e=>{console.error(e);process.exitCode=1})
