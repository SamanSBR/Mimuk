const { chromium } = require('playwright')
const assert = require('node:assert/strict')
const fs = require('node:fs/promises')
const baseURL = process.env.MIMUK_BROWSER_URL
const listing = process.env.MIMUK_LISTING
assert.match(baseURL, /^http:\/\/(localhost|127\.0\.0\.1):\d+$/)
assert.match(listing, /^[a-f0-9-]{36}$/)
const output = process.env.MIMUK_BROWSER_EVIDENCE_DIR || 'output/playwright/mission-3a'
const ready = p => p.locator('.app-shell[data-interactive=true]').waitFor()
const visit = async (p, url) => { await p.goto(url); await ready(p) }
const send = async (p, body) => {
  await p.locator('.composer textarea').fill(body)
  await p.locator('.composer button').click()
  await p.locator('article.mine div').filter({hasText:body}).first().waitFor()
}
async function run(browser) {
  await fs.mkdir(output, {recursive:true})
  const errors = []
  async function login(name) {
    const ctx = await browser.newContext({baseURL, colorScheme:'light', viewport:{width:1440,height:850}})
    const p = await ctx.newPage()
    p.context().setDefaultTimeout(12000)
    p.on('pageerror', e => errors.push(e.message))
    await p.context().route('https://fonts.googleapis.com/**', r => r.abort())
    await p.goto('/Identity/Account/Login')
    await p.getByLabel('Email address').fill(name + '@market.test')
    await p.getByLabel('Password').fill(name.replace(/\d/g,''))
    await p.getByRole('button',{name:'Sign in'}).click()
    await ready(p)
    return p
  }
  const [b,s,x] = await Promise.all(['buyer','seller','buyer001'].map(login))
  const tab = await s.context().newPage()
  await visit(tab,'/messages')
  let socket, paused = false, connections = 0
  await s.route("**/_blazor**", r => paused ? r.abort() : r.continue())
  await s.routeWebSocket(/_blazor/, ws => {
    if (paused) return ws.close()
    socket = ws
    connections++
    ws.connectToServer()
  })
  await visit(s,'/messages')
  const baseline = Number(await s.locator('.message-link').innerText())
  await visit(b,'/listing/'+listing)
  await b.getByText('Message seller').click()
  await b.locator('.starters button').first().click()
  await b.waitForFunction(()=>document.querySelector("textarea").value.length>0)
  assert.equal(await b.locator('textarea').inputValue(),'Is this still available?')

  assert.equal(await b.locator('article').count(),0)
  await b.locator('.composer button').click()
  await b.waitForURL(/messages\/[a-f0-9-]+$/)
  const url = new URL(b.url()).pathname
  const badge = (p,n) => p.waitForFunction(n => Number(document.querySelector('.message-link').innerText)===n,n)
  await Promise.all([badge(s,baseline+1),badge(tab,baseline+1)])
  await visit(s,'/messages')
  await badge(s,baseline+1)
  await s.locator('a[href="'+url+'"]').click()
  await badge(tab,baseline)
  await b.locator('article small').filter({hasText:'Read'}).waitFor()
  console.log('PASS draft, live inbox, refresh persistence, cross-tab read and receipt', listing)
  await send(s,'Yes, it is! سلام 42')
  await b.locator('article').getByText('Yes, it is! سلام 42',{exact:true}).waitFor()
  await visit(x,url)
  await x.getByText('Conversation unavailable').waitFor()
  await visit(x,'/messages/new/'+listing)
  await send(x,'Another buyer')
  await s.locator('.threads').getByText('Another buyer',{exact:true}).first().waitFor()
  await s.locator('a[href="'+url+'"] + button').click()
  await s.waitForFunction(() => document.querySelectorAll('.thread').length===2)
  await s.locator('.inbox form button').click()
  await s.waitForFunction(() => document.querySelectorAll('.thread').length===1)
  await s.locator('.inbox form button').click()
  await s.locator('.inbox input').fill('Buyer 001')
  await s.locator('.threads').getByText('Buyer 001',{exact:true}).waitFor()
  await s.locator('.inbox input').fill('')
  console.log('PASS seller reply, unauthorized route, two buyers, filters and search')
  const prior = connections
  paused = true
  await socket.close({code:1011,reason:'test interruption'})
  await s.locator('#components-reconnect-modal').waitFor()
  await send(b,'While disconnected')
  assert.equal(await s.locator("article div").filter({hasText:"While disconnected"}).count(),0)
  paused = false
  await s.locator('article div').filter({hasText:'While disconnected'}).waitFor({timeout:30000})
  await s.locator("#components-reconnect-modal").waitFor({state:"hidden"})
  console.log("WebSocket connections before and after",prior,connections)
  assert.equal(await s.locator('article div').filter({hasText:'While disconnected'}).count(),1)
  console.log('PASS interrupted websocket, automatic recovery and single delivery')
  for (const body of ['<script>alert(1)</script> '+ 'long'.repeat(480), 'گفتگو '.repeat(300)+'end']) {
    await send(b,body)
    await s.locator('article div').filter({hasText:body}).waitFor()
  }
  await send(s,'می‌تونیم فردا ساعت 10 همدیگه رو ببینیم؟')
  await send(b,'Sounds good. فردا می‌بینمت!')
  for (const lang of ['en','fa']) {
    await visit(s,'/culture/'+lang+'?returnUrl='+url)
    assert.equal(await s.locator('html').getAttribute('dir'),lang==='fa'?'rtl':'ltr')
    for (const theme of ['light','dark']) {
      if (await s.evaluate(()=>document.documentElement.classList.contains('theme-dark')) !== (theme==='dark'))
        await s.evaluate(()=>MimukTheme.toggle())
      for (const width of [1440,768,390,360]) {
        await s.setViewportSize({width,height:800})
        const check = async screen => {
          await s.waitForTimeout(150)
          const overflow = await s.evaluate(()=>[document.documentElement,...document.querySelectorAll('.messages,.room,.composer,chat-history,.inbox,.threads')].some(e=>e.scrollWidth>e.clientWidth+1))
          assert(!overflow,[lang,theme,width,screen].join(' '))
          await s.screenshot({path:output+'/'+lang+'-'+theme+'-'+width+'-'+screen+'.png'})
        }
        await s.locator('.composer').waitFor()
        await check('chat')
        if(width<=800) {
          await s.locator('.chat-back').click()
          await s.locator('.threads').waitFor()
          await check('inbox')
          await s.locator('a[href="'+url+'"]').click()
          await s.locator('.composer').waitFor()
        }
      }
    }
  }
  console.log('PASS 28 screenshots, long English and Persian, mixed directions, escaped HTML')
  await visit(s,'/culture/en?returnUrl='+url)
  await s.locator('.room header button').click()
  await s.getByText('Report conversation').click()
  await s.getByText('Reported',{exact:true}).waitFor()
  await s.getByText('Block user').click()
  await b.getByText('Messaging blocked').waitFor()
  await s.getByText('Unblock').click()
  await b.locator('.composer').waitFor()
  await s.setViewportSize({width:390,height:420})
  const composer = await s.locator('.composer textarea').boundingBox()
  assert(composer.y+composer.height<=420)
  await s.setViewportSize({width:390,height:800})
  for (let i=0;i<32;i++) await send(i%2 ? b : s,'History '+String(i).padStart(2,'0'))
  await visit(s,url)
  await s.locator('chat-history button').waitFor({state:'attached'})
  assert.equal(await s.locator('article').count(),30)
  await s.locator('chat-history').evaluate(el=>el.scrollTop=0)
  await s.waitForTimeout(150)
  const anchor = s.locator('article').filter({hasText:'History 02'})
  const y = (await anchor.boundingBox()).y
  await s.locator('chat-history button').click()
  await s.waitForFunction(()=>document.querySelectorAll('article').length>30)
  await s.waitForTimeout(150)
  assert(Math.abs((await anchor.boundingBox()).y-y)<2)
  await send(b,'Incoming during history')
  await s.locator('article div').filter({hasText:'Incoming during history'}).waitFor()
  assert(Math.abs((await anchor.boundingBox()).y-y)<2)
  console.log('PASS reduced viewport, older page anchor, no jump for incoming message')
  assert.deepEqual(errors,[])
  console.log('PASS report, block, unblock')
}
chromium.launch().then(async browser => {
  try { await run(browser) } finally { await browser.close() }
}).catch(e=>{console.error(e);process.exitCode=1})
