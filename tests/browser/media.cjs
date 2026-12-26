const { chromium } = require('playwright')
const assert = require('node:assert/strict')
const path = require('node:path')
const fs = require('node:fs/promises')

const baseURL = process.env.MIMUK_BROWSER_URL
if (!/^http:\/\/(localhost|127\.0\.0\.1):\d+$/.test(baseURL))
  throw Error('Set MIMUK_BROWSER_URL to the local demo host, including its port.')
const output = path.resolve(__dirname, '../../output/playwright/mission-2a1')
const problems = []
const button = (page, name) => page.getByRole('button', { name, exact: true })
const ready = page => page.locator('.app-shell[data-interactive=true]').waitFor()
const visible = (page, text) => page.getByText(text, { exact: true }).first().waitFor()

async function visit(page, route) {
  const response = await page.goto(route,{waitUntil:"domcontentloaded"})
  assert.ok(response.status() < 400 || (new URL(page.url()).pathname === '/missing-page' && response.status() === 404), route)
  if (!page.url().includes('/Identity/')) await ready(page)
}

async function session(browser, role) {
  const page = await browser.newPage({ baseURL, colorScheme: 'light', viewport: { width: 1440, height: 900 } })
  page.setDefaultTimeout(30000)
  page.on('pageerror', e => problems.push([page.url(), e.message]))
  page.on('console', m => {
    if (m.type() === 'error' && !m.text().includes('404')) problems.push([page.url(), m.text()])
  })
  if (!role) return page
  await visit(page, '/Identity/Account/Login')
  await page.getByLabel('Email address').fill(role + '@market.test')
  await page.getByLabel('Password').fill(role)
  await button(page, 'Sign in').click()
  await ready(page)
  await button(page, 'Sign out').waitFor()
  console.log('Signed in', role)
  return page
}

async function main() {
  const browser = await chromium.launch()
  try {
    await fs.mkdir(output, { recursive:true })
    const [seller, admin, buyer] = await Promise.all(['seller','admin','buyer'].map(role => session(browser,role)))
    const title = 'Chart ' + Date.now()
    await visit(seller, '/sell')
    await seller.locator('#listing-title').fill(title)
    await seller.locator('#listing-description').fill('Synthetic test pattern')
    await seller.locator('#listing-category').selectOption({index:1})
    await seller.locator('#listing-condition').fill('New')
    await seller.locator('#listing-price').fill('42')
    await seller.locator('#listing-images').setInputFiles(path.join(__dirname,'../Mimuk.Tests/Fixtures/chart.png'))
    await visible(seller,'chart.png')
    await button(seller,'Submit for approval').click()
    await visible(seller,'Your listing is waiting for administrator approval.')
    await visit(admin, '/admin')
    const row = admin.locator('#listings tr').filter({hasText:title})
    await row.getByRole('button').click()
    await row.waitFor({state:'detached'})
    await visit(admin,'/admin/media')
    const card = admin.locator('article').first()
    const preview = card.locator('img')
    await preview.evaluate(img => img.decode())
    const url = await preview.getAttribute('src')
    const listing = (await card.innerText()).match(/Listing ([a-f0-9-]+)/)[1]
    const media = url.slice(6,-4)
    const capture = (page,name) => page.screenshot({path:path.join(output,name+'.png')})
    const check = async (state,status) => {
      const results = await buyer.evaluate(async prefix => Promise.all(['thumb','card','detail','large'].map(async variant => {
        const response = await fetch(prefix+variant)
        return response.status
      })),media)
      console.log(state,media,results)
      assert.deepEqual(results,Array(4).fill(status))
    }
    await capture(admin,'preview')
    assert.ok([302,403,404].includes((await buyer.request.get(url,{maxRedirects:0})).status()))
    await check('Pending',404)
    await card.getByText('Approve',{exact:true}).click()
    await card.getByText('Approved',{exact:true}).waitFor()
    await check('Approved',200)
    await visit(buyer,'/listing/'+listing)
    await buyer.locator('img[src="'+media+'detail"]').evaluate(img => img.decode())
    await capture(buyer,'approved')
    await visit(seller,'/sell')
    await seller.locator('label').filter({hasText:title}).locator('input[type=file]').setInputFiles(path.join(__dirname,'../Mimuk.Tests/Fixtures/chart.png'))
    await visible(seller,'Replacement submitted for review.')
    await visit(admin,'/admin/media')
    await card.locator('img').evaluate(img => img.decode())
    const candidate = (await card.locator('img').getAttribute('src')).slice(6,-4)
    assert.notEqual(candidate,media)
    await check('Replacement pending, original',200)
    await card.getByLabel('Rejection reason').fill('Test rejection')
    await card.getByText('Reject',{exact:true}).click()
    await card.getByText('Rejected',{exact:true}).waitFor()
    await check('Replacement rejected, original',200)
    for (const variant of ['thumb','card','detail','large'])
      assert.equal((await buyer.request.get(candidate+variant)).status(),404)
    const original = admin.locator('article').filter({has:admin.locator('img[src="'+url+'"]')})
    await original.getByText('Remove',{exact:true}).click()
    await original.waitFor({state:'detached'})
    await check('Removed',404)
    await visit(buyer,'/listing/'+listing)
    assert.equal(await buyer.locator('img[src^="/media/"]').count(),0)
    await capture(buyer,'removed')
    assert.deepEqual(problems,[])
  } finally { await browser.close() }
}
main().catch(e => { console.error(e,problems); process.exitCode=1 })
