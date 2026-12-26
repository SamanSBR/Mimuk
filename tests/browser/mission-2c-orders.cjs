const { chromium } = require('playwright')
const assert = require('node:assert/strict')
const fs = require('node:fs/promises')
const path = require('node:path')

const baseURL = process.env.MIMUK_BROWSER_URL
if (!/^http:\/\/(localhost|127\.0\.0\.1):\d+$/.test(baseURL || ''))
  throw Error('Set MIMUK_BROWSER_URL to the local acceptance host.')
const output = path.resolve(__dirname, '../../output/playwright/mission-2c')
const errors = []
const click = (page, name) => page.getByRole('button', { name, exact: true })
const visit = async (page, route) => {
  await page.goto(route)
  if (!page.url().includes('/Identity/')) await page.locator('.app-shell[data-interactive=true]').waitFor()
}
const login = async (browser, role) => {
  const page = await browser.newPage({ baseURL, viewport: { width: 1440, height: 900 } })
  page.setDefaultTimeout(12000)
  page.on('pageerror', e => errors.push(`${role}: ${e.message}`))
  await visit(page, '/Identity/Account/Login')
  await page.getByLabel('Email address').fill(`${role}@market.test`)
  await page.getByLabel('Password').fill(role)
  await click(page, 'Sign in').click()
  await page.locator('.app-shell[data-interactive=true]').waitFor()
  return page
}

// Use Orders__ExpirationMinutes=1 on the disposable acceptance host.
async function main() {
  const browser = await chromium.launch()
  try {
    await fs.mkdir(output, { recursive: true })
    const buyer = await login(browser, 'buyer')
    const seller = await login(browser, 'seller')
    await visit(buyer, '/search')
    const listing = await buyer.locator('a[href^="/listing/"]').first().getAttribute('href')
    const start = async () => {
      await visit(buyer, listing)
      await click(buyer, 'Buy securely').click()
      await buyer.getByRole('timer').waitFor()
      await buyer.getByText(/Agreed price/).waitFor()
      await buyer.getByText(/Payment deadline/).waitFor()
      return new URL(buyer.url()).pathname
    }
    const original = await start()
    await visit(seller, original)
    await seller.getByText('Order unavailable.', { exact: true }).waitFor()
    await visit(buyer, '/account/orders')
    await buyer.locator('a[href="' + original + '"]').click()
    await click(buyer, 'Cancel order').click()
    await click(buyer, 'Keep order').click()
    await click(buyer, 'Cancel order').click()
    await click(buyer, 'Confirm cancellation').click()
    await buyer.getByText('Cancelled', { exact: true }).waitFor()
    await visit(buyer, original)
    assert.equal(await click(buyer, 'Confirm simulated payment').count(), 0)
    console.log('PASS private details, history, keep and cancel, reload')
    const expired = await start()
    const rows = []
    for (const [locale, dir] of [['fa','rtl'], ['en','ltr']]) {
      await visit(buyer, '/culture/' + locale + '?returnUrl=' + encodeURIComponent(expired))
      await buyer.locator('html[dir=' + dir + ']').waitFor()
      for (const theme of ['light','dark']) {
        if (await buyer.locator('html.theme-dark').count() !== Number(theme === 'dark'))
          await buyer.locator('.theme-toggle').click()
        for (const width of [360,390,768,1440]) {
          await buyer.setViewportSize({ width, height: 850 })
          await buyer.getByRole('timer').waitFor()
          const overflow = await buyer.evaluate(() => document.documentElement.scrollWidth > innerWidth ||
            Array.from(document.querySelectorAll('.order-summary,.order-summary button')).some(n => n.scrollWidth > n.clientWidth + 1))
          assert.equal(overflow, false)
          rows.push({width, dir, theme, overflow})
          if (width === 360 || width === 1440)
            await buyer.screenshot({animations: "disabled", path: path.join(output, [width,dir,theme].join('-') + '.png')})
        }
      }
    }
    await fs.writeFile(path.join(output, 'orders.json'), JSON.stringify(rows, null, 2) + '\n')
    console.log('PASS 16 responsive order layouts')
    await buyer.getByText('Expired', { exact: true }).waitFor({ timeout: 70000 })
    await visit(buyer, expired)
    await buyer.getByText('Expired', { exact: true }).waitFor()
    assert.equal(await click(buyer, 'Confirm simulated payment').count(), 0)
    console.log('PASS countdown expired, reload kept payment unavailable')
    await start()
    const other = await login(browser, 'admin')
    await visit(other, listing)
    await click(other, 'Buy securely').click()
    await click(other, 'Confirm simulated payment').click()
    await other.getByText(/Payment simulated successfully/).waitFor()
    await click(buyer, 'Confirm simulated payment').click()
    await buyer.getByText('No longer available', { exact: true }).waitFor()
    assert.equal(await click(buyer, 'Confirm simulated payment').count(), 0)
    assert.deepEqual(errors, [])
    console.log('PASS competing purchase blocked a stale open tab')
  } finally { await browser.close() }
}
main().catch(e => { console.error(e); process.exitCode = 1 })
