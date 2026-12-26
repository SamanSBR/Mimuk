const { chromium } = require('playwright')
const assert = require('node:assert/strict')
const path = require('node:path')
const fs = require('node:fs/promises')

const baseURL = process.env.MIMUK_BROWSER_URL
if (!/^http:\/\/(localhost|127\.0\.0\.1):\d+$/.test(baseURL))
  throw Error('Set MIMUK_BROWSER_URL to the local demo host, including its port.')
const output = process.env.MIMUK_BROWSER_EVIDENCE_DIR || path.resolve(__dirname, '../../output/playwright/mission-1c')
const problems = []
const button = (page, name) => page.getByRole('button', { name, exact: true })
const ready = page => page.locator('.app-shell[data-interactive=true]').waitFor()
const visible = (page, text) => page.getByText(text, { exact: true }).first().waitFor()

async function visit(page, route) {
  const response = await page.goto(route)
  assert.ok(response.status() < 400 || (new URL(page.url()).pathname === '/missing-page' && response.status() === 404), route)
  if (!page.url().includes('/Identity/')) await ready(page)
}

async function session(browser, role) {
  const page = await browser.newPage({ baseURL, colorScheme: 'light', viewport: { width: 1440, height: 900 } })
  page.setDefaultTimeout(10000)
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

async function exercise({ admin, seller, buyer, guest }) {
  const token = Date.now().toString(36)
  const category = 'Studio pottery ' + token
  const title = 'Glazed stoneware bowl · ' + token
  await visit(guest, '/')
  const banner = (await guest.locator('.hero h1').innerText()) === 'Handmade finds for your home' ? 'Fresh picks for the kitchen' : 'Handmade finds for your home'
  await admin.getByText('Admin studio', { exact: true }).click()
  await admin.locator('.admin-sidebar a[href="/admin#catalog"]').click()
  await admin.getByLabel('Category name').fill(category)
  await admin.getByLabel('Category slug').fill('pottery-' + token)
  await button(admin, 'Add category').click()
  await visible(admin, 'Category created.')
  console.log('Created category', category)

  await seller.getByText('Sell on Mimuk', { exact: true }).click()
  await seller.locator('#listing-title').fill(title)
  await seller.locator('#listing-description').fill('Hand thrown and finished in a soft green glaze.')
  await seller.locator('#listing-category').selectOption({ label: category })
  await seller.locator('#listing-condition').fill('New')
  await seller.locator('#listing-price').fill('42.75')
  await button(seller, 'Preview listing').click()
  await button(seller, 'Submit for approval').click()
  await seller.getByText(/Listing submitted for review/).waitFor()
  await visit(guest, '/search?q=' + token)
  await visible(guest, 'No matching listings')
  console.log('Submitted listing, hidden before approval')

  await visit(admin, '/admin')
  const row = admin.locator('#listings tr').filter({ hasText: title })
  await row.getByRole('button', { name: 'Approve' }).click()
  await row.waitFor({ state: 'detached' })
  await buyer.locator('#header-query').fill(token)
  await button(buyer, 'Submit search').click()
  await buyer.getByText(title, { exact: true }).click()
  await visible(buyer, '42.75 EUR')
  const listing = new URL(buyer.url()).pathname
  await button(buyer, 'Buy securely').dblclick()
  await button(buyer, 'Confirm simulated payment').dblclick()
  await buyer.getByText(/Payment simulated successfully/).waitFor()
  assert.equal(await button(buyer, 'Confirm simulated payment').count(), 0)
  console.log('Approved, discovered, purchased', listing)

  await buyer.locator('.avatar-link').click()
  await visit(seller, '/sell?task=orders')
  await visit(admin, '/admin')
  for (const [page, table] of [[buyer,'.admin-table'],[seller,'.seller-orders'],[admin,'#orders']]) {
    const order = page.locator(table + ' tbody tr').filter({ hasText: title })
    await order.waitFor()
    assert.equal(await order.count(), 1)
    for (const value of ['Confirmed', 'Awaiting delivery', 'Awaiting seller', '42.75 EUR'])
      assert.ok((await order.innerText()).includes(value), value)
  }
  console.log('Confirmed once on all three dashboards')
  if (process.argv.includes('--disputes')) await require('./mission-2e-disputes.cjs')({ admin, buyer, seller, title, visit, button })
  else if (process.argv.includes('--delivery')) await require('./mission-2d-delivery.cjs')({ buyer, seller, title, visit, button })
  await admin.locator('#banner-Title').fill(banner)
  await admin.locator('#banner-Body').fill('Explore ceramics, textiles and everyday objects from independent shops.')
  await admin.getByLabel('Publish this banner').check()
  await button(admin, 'Save banner').click()
  await visible(admin, 'Banner published on the homepage.')
  await visit(guest, '/')
  await visible(guest, banner)
  console.log('Published banner visible to guest')

  for (const page of [seller,buyer]) {
    await visit(page, '/admin')
    await page.waitForURL('**/Identity/Account/AccessDenied**')
    assert.equal(await page.locator('#catalog').count(), 0)
  }
  await visit(seller, '/account/orders')
  assert.equal(await seller.getByText(title).count(), 0)
  await visit(buyer, '/sell')
  await visible(buyer, await buyer.locator('html').getAttribute('dir') === 'rtl' ? 'ساخت فروشگاه' : 'Start your shop')
  assert.equal(await buyer.locator('#listing-title').count(), 0)
  await visit(guest, listing)
  await visible(guest, 'This listing is not available')
  await guest.setViewportSize({ width: 360, height: 800 })
  await button(guest, 'Open search').click()
  assert.ok(await guest.locator('#header-query').evaluate(el => el === document.activeElement))
  await guest.keyboard.press('Escape')
  await button(guest, 'Open search').waitFor()
  await button(guest, 'Switch to dark theme').click()
  await guest.reload()
  await ready(guest)
  await button(guest, 'Switch to light theme').waitFor()
  await guest.getByLabel('Switch language').click()
  await guest.locator('html[dir=rtl]').waitFor()
  assert.equal(new URL(guest.url()).pathname, listing)
  await button(guest, 'Switch to light theme').click()
  await guest.getByLabel('Switch language').click()
  await guest.locator('html[dir=ltr]').waitFor()
  console.log('Role boundaries, mobile search, theme and direction passed')
  return listing
}

async function logout(page, route) {
  await visit(page, route)
  await button(page, await page.locator('html').getAttribute('dir') === 'rtl' ? 'خروج' : 'Sign out').click()
  await page.waitForURL(baseURL + '/')
  await ready(page)
  await visit(page, route)
  await page.waitForURL('**/Identity/Account/Login**')
  console.log('Signed out, challenged on', route)
}

async function main() {
  const browser = await chromium.launch()
  try {
    const pages = {}
    for (const role of ['guest','admin','seller','buyer'])
      pages[role] = await session(browser, role === 'guest' ? null : role)
    const listing = await exercise(pages)
    if (process.argv.includes('--screenshots')) await capture(pages, listing)
    await logout(pages.buyer, '/account/orders')
    await logout(pages.seller, '/sell')
    await logout(pages.admin, '/admin')
    assert.deepEqual(problems, [])
  } finally {
    if (problems.length) console.log(problems.slice(0, 5))
    await browser.close()
  }
}

main().catch(e => { console.error(e); process.exitCode = 1 })

async function capture(pages, listing) {
  const routes = {
    guest: { home:'/', search:'/search', login:'/Identity/Account/Login', register:'/Identity/Account/Register', recovery:'/Identity/Account/ForgotPassword' },
    buyer: { listing, orders:'/account/orders', application:'/sell', denied:'/admin' },
    seller: { seller:'/sell', error:'/Error', missing:'/missing-page' },
    admin: { admin:'/admin', manage:'/Identity/Account/Manage', logout:'/Identity/Account/Logout' }
  }
  await fs.mkdir(output, { recursive:true })
  const results = []
  await Promise.all(Object.entries(routes).map(async ([role, locations]) => {
    const page = pages[role]
    for (const [name, route] of Object.entries(locations)) {
      for (const [locale, direction] of [['en','ltr'],['fa','rtl']]) {
        await visit(page, '/culture/' + locale + '?returnUrl=' + encodeURIComponent(route))
        await page.locator('html[dir=' + direction + ']').waitFor()
        if (name === 'denied') assert.match(page.url(), /AccessDenied/)
        else assert.equal(new URL(page.url()).pathname, route)
        await page.locator('h1').first().waitFor()
        for (const theme of ['light','dark']) {
          if (await page.locator('html.theme-dark').count() !== Number(theme === 'dark'))
            await page.locator('.theme-toggle').click()
          await page.evaluate(() => document.fonts.ready)
          for (const [width, height] of [[360,800],[390,844],[768,1024],[1440,900]]) {
            await page.setViewportSize({ width, height })
            const file = [name,width,direction,theme].join('-') + '.jpg'
            const issue = await page.evaluate(dark => {
              if (document.documentElement.classList.contains('theme-dark') !== dark) return 'theme'
              if (document.documentElement.scrollWidth > innerWidth) return 'document overflow'
              for (const node of document.querySelectorAll('h1,h2,.metric-value,.topbar,.admin-table,.form-card,.identity-card,.detail-panel,.product-info,.admin-card,.button')) {
                if (node.scrollWidth > node.clientWidth + 2 && node.clientWidth) return node.className || node.tagName
              }
              return null
            }, theme === 'dark')
            if (issue) problems.push([file, issue])
            await page.screenshot({path:path.join(output,file),fullPage:true,animations:'disabled',quality:84})
            results.push({file,role,route:name,width,direction,theme,issue})
          }
        }
      }
      console.log('Captured', name, results.length, 'issues', problems.length)
    }
  }))
  assert.equal(results.length,16 * Object.values(routes).flatMap(Object.keys).length)
  await fs.writeFile(path.join(output, 'matrix.json'), JSON.stringify(results.sort((a,b) => a.file.localeCompare(b.file)), null, 2) + '\n')
}
