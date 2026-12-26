const { chromium } = require('playwright')
const assert = require('node:assert/strict')
const crypto = require('node:crypto')
const fs = require('node:fs/promises')
const path = require('node:path')

const baseURL = process.env.MIMUK_BROWSER_URL
if (!/^http:\/\/(localhost|127\.0\.0\.1):\d+$/.test(baseURL))
  throw Error('Set MIMUK_BROWSER_URL to the local demo host, including its port.')
const output = path.resolve(__dirname, '../../output/playwright/mission-3h')
const ready = page => page.locator('.app-shell[data-interactive=true]').waitFor()

function demoGuid(value) {
  const bytes = crypto.createHash('sha256').update('Mimuk:demo:' + value).digest().subarray(0, 16)
  const hex = bytes.toString('hex')
  return `${hex.slice(6, 8)}${hex.slice(4, 6)}${hex.slice(2, 4)}${hex.slice(0, 2)}-${hex.slice(10, 12)}${hex.slice(8, 10)}-${hex.slice(14, 16)}${hex.slice(12, 14)}-${hex.slice(16, 20)}-${hex.slice(20, 32)}`
}

async function visit(page, route) {
  const response = await page.goto(route)
  assert.ok(response.status() < 400, route)
  if (!page.url().includes('/Identity/')) await ready(page)
}

;(async () => {
  await fs.mkdir(output, { recursive: true })
  const browser = await chromium.launch()
  try {
    const page = await browser.newPage({ baseURL, viewport: { width: 390, height: 844 }, colorScheme: 'light' })
    page.setDefaultTimeout(10000)
    const problems = []
    page.on('pageerror', error => problems.push(error.message))
    page.on('console', message => {
      if (message.type() === 'error' && !message.text().includes('404')) problems.push(message.text())
    })

    await visit(page, '/Identity/Account/Login')
    await page.getByLabel('Email address').fill('seller@market.test')
    await page.getByLabel('Password').fill('seller')
    await page.getByRole('button', { name: 'Sign in', exact: true }).click()
    await ready(page)

    await visit(page, '/sell?task=new')
    assert.equal(await page.evaluate(() => typeof window.mimukSeller), 'object')
    const newTask = page.locator('.seller-shortcuts a[href="/sell?task=new"]')
    assert.equal(await newTask.getAttribute('aria-current'), 'page')
    await page.locator('.seller-shortcuts a[href="/sell?task=mine"]').click()
    await page.locator('#mine').waitFor()
    assert.equal(await page.locator('.seller-shortcuts a[href="/sell?task=mine"]').getAttribute('aria-current'), 'page')
    await page.locator('.seller-shortcuts a[href="/sell?task=new"]').click()
    await page.locator('#listing-title').waitFor()

    const title = 'Continuity draft ' + Date.now().toString(36)
    await page.locator('#listing-title').fill(title)
    await page.locator('#listing-title').blur()
    const category = await page.locator('#listing-category option').nth(1).getAttribute('value')
    await page.locator('#listing-category').selectOption(category)
    await page.evaluate(() => window.scrollTo(0, 240))
    const before = await page.evaluate(() => window.scrollY)
    await page.getByRole('button', { name: 'Save draft', exact: true }).evaluate(button => button.click())
    await page.getByText(/Draft saved/).waitFor()
    await page.waitForTimeout(100)
    assert.equal(await page.evaluate(() => window.scrollY), before)
    assert.equal(await newTask.getAttribute('aria-current'), 'page')
    assert.ok(page.url().includes('task=new'))

    await page.locator('.seller-shortcuts a[href="/sell?task=mine"]').click()
    const continueDraft = page.locator('section.form-card').filter({ hasText: title }).getByRole('button', { name: 'Continue draft' })
    await continueDraft.click()
    await page.locator('#edit-title').waitFor()
    assert.equal(await page.locator('#edit-title').inputValue(), title)

    await page.setViewportSize({ width: 360, height: 800 })
    await visit(page, '/culture/fa?returnUrl=' + encodeURIComponent('/sell?task=new'))
    assert.equal(await page.locator('html').getAttribute('dir'), 'rtl')
    assert.equal(await page.locator('.seller-shortcuts a[href="/sell?task=new"]').getAttribute('aria-current'), 'page')
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth))
    await page.screenshot({ path: output + '/seller-rtl-mobile.jpg', quality: 76 })

    const orderId = demoGuid('order:0')
    await visit(page, '/sell?order=' + orderId)
    const filter = page.locator('#order-filter')
    await filter.waitFor()
    assert.equal(await filter.inputValue(), 'Completed')
    assert.equal(await page.locator('.order-filter.is-focused').count(), 1)
    assert.equal(await page.locator('#focused-order-filter').count(), 1)
    assert.equal(await page.locator('.seller-shortcuts a[href="/sell?task=orders"]').getAttribute('aria-current'), 'page')
    await page.screenshot({ path: output + '/seller-focused-order.jpg', quality: 76 })

    assert.deepEqual(problems, [])
    console.log('Mission 3H browser checks passed')
  } finally {
    await browser.close()
  }
})().catch(error => {
  console.error(error)
  process.exitCode = 1
})
