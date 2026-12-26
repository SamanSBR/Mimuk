const { chromium } = require('playwright')
const assert = require('node:assert/strict')
const fs = require('node:fs/promises')
const path = require('node:path')

const baseURL = process.env.MIMUK_BROWSER_URL
if (!/^http:\/\/(localhost|127\.0\.0\.1):\d+$/.test(baseURL || ''))
  throw Error('Set MIMUK_BROWSER_URL to the local acceptance host.')
const output = path.resolve(__dirname, '../../output/playwright/mission-2b1')
const errors = []
const click = (page, name) => page.getByRole('button', { name, exact: true })
const listingCard = (page, title) => page.locator('section.form-card').filter({ hasText: title })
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
const cardLink = (page, title) => page.locator('a[href^="/listing/"]').filter({ hasText: title }).first().getAttribute('href')

async function main() {
  await fs.mkdir(output, { recursive: true })
  const browser = await chromium.launch()
  try {
    const admin = await login(browser, 'admin')
    const seller = await login(browser, 'seller')
    const buyer = await login(browser, 'buyer')
    const token = Date.now().toString(36)
    const category = `Lifecycle ${token}`
    const slug = `lifecycle-${token}`
    const title = `Lifecycle object ${token}`
    const archiveTitle = `Archive object ${token}`

    await visit(admin, '/admin')
    await admin.locator('#catalog').getByLabel('Category name').fill(category)
    await admin.locator('#catalog').getByLabel('Category slug').fill(slug)
    await click(admin, 'Add category').click()
    await admin.getByText('Category created.', { exact: true }).waitFor()

    await visit(seller, '/sell')
    await seller.locator('#listing-title').fill(title)
    await seller.locator('#listing-description').fill('Handmade listing used to verify moderation, reservation and sale.')
    await seller.locator('#listing-category').selectOption({ label: category })
    await seller.locator('#listing-condition').fill('New')
    await seller.locator('#listing-price').fill('31.50')
    await click(seller, 'Save draft').click()
    await seller.getByText(/Draft saved\./).waitFor()
    await seller.reload()
    await seller.getByRole('heading', { name: title, exact: true }).waitFor()
    await listingCard(seller, title).getByText(/^Draft ·/).waitFor()
    await listingCard(seller, title).getByRole('button', { name: 'Continue draft' }).click()
    await click(listingCard(seller, title), 'Preview listing').click()
    await click(seller, 'Submit for approval').click()
    await listingCard(seller, title).getByText(/^Pending review ·/).waitFor()
    await seller.reload()
    await listingCard(seller, title).getByText(/^Pending review ·/).waitFor()

    await visit(admin, '/admin')
    let row = admin.locator('#listings tr').filter({ hasText: title })
    await row.waitFor()
    await row.getByRole('textbox', { name: 'Rejection reason' }).fill('Please clarify the materials.')
    await row.getByRole('button', { name: 'Reject' }).click()
    await row.waitFor({ state: 'detached' })
    await visit(seller, '/sell')
    await listingCard(seller, title).getByText(/^Rejected ·/).waitFor()
    await listingCard(seller, title).getByText(/Please clarify the materials\./).waitFor()
    await listingCard(seller, title).getByRole('button', { name: 'Edit details' }).click()
    const edit = listingCard(seller, title).locator('form')
    await edit.locator('input:not([type="hidden"])').first().fill(title + ' reviewed')
    await edit.locator('textarea').fill('Materials clarified: ceramic, hand finished.')
    await edit.getByRole('button', { name: 'Preview listing' }).click()
    await click(seller, 'Submit for approval').click()
    const reviewedTitle = title + ' reviewed'
    await seller.getByRole('heading', { name: reviewedTitle, exact: true }).waitFor()
    await listingCard(seller, reviewedTitle).getByText(/^Pending review ·/).waitFor()
    await seller.reload()
    await listingCard(seller, reviewedTitle).getByText(/^Pending review ·/).waitFor()

    await visit(admin, '/admin')
    row = admin.locator('#listings tr').filter({ hasText: reviewedTitle })
    await row.getByRole('button', { name: 'Approve' }).click()
    await row.waitFor({ state: 'detached' })
    await visit(buyer, '/search?q=' + encodeURIComponent(token))
    await buyer.getByText(reviewedTitle, { exact: true }).waitFor()
    await visit(buyer, '/')
    await buyer.getByText(reviewedTitle, { exact: true }).waitFor()
    const listingRoute = await cardLink(buyer, reviewedTitle)
    await visit(buyer, listingRoute)
    await buyer.getByRole('heading', { name: reviewedTitle }).waitFor()
    await visit(buyer, '/search?q=' + encodeURIComponent(token))
    assert.equal(await buyer.getByText(reviewedTitle, { exact: true }).count(), 1)

    await visit(seller, '/sell')
    const mainCard = listingCard(seller, reviewedTitle)
    await mainCard.getByRole('button', { name: 'Reserve' }).click()
    await listingCard(seller, reviewedTitle).getByText(/^Reserved ·/).waitFor()
    await seller.reload()
    await listingCard(seller, reviewedTitle).getByText(/^Reserved ·/).waitFor()
    await visit(buyer, listingRoute)
    await buyer.getByText('This listing is not available', { exact: true }).waitFor()
    await visit(buyer, '/search?q=' + encodeURIComponent(token))
    await buyer.getByText('No matching listings').waitFor()
    await visit(buyer, '/')
    assert.equal(await buyer.getByText(reviewedTitle, { exact: true }).count(), 0)
    await mainCard.getByRole('button', { name: 'Make available' }).click()
    await listingCard(seller, reviewedTitle).getByText(/^Published ·/).waitFor()
    await seller.reload()
    const publishedCard = seller.locator('section.form-card').filter({ hasText: reviewedTitle })
    await publishedCard.getByRole('button', { name: 'Reserve' }).waitFor()
    await visit(buyer, listingRoute)
    await click(buyer, 'Buy securely').click()
    await click(buyer, 'Confirm simulated payment').click()
    await buyer.getByText(/Payment simulated successfully/).waitFor()
    await visit(seller, '/sell')
    const soldCard = listingCard(seller, reviewedTitle)
    await soldCard.getByText(/^Sold ·/).waitFor()
    await seller.reload()
    await listingCard(seller, reviewedTitle).getByText(/^Sold ·/).waitFor()
    await visit(buyer, listingRoute)
    await buyer.getByText('This listing is not available', { exact: true }).waitFor()

    await visit(seller, '/sell')
    await seller.locator('#listing-title').fill(archiveTitle)
    await seller.locator('#listing-description').fill('A second listing used to verify archival.')
    await seller.locator('#listing-category').selectOption({ label: category })
    await seller.locator('#listing-condition').fill('Used')
    await seller.locator('#listing-price').fill('18')
    await click(seller, 'Preview listing').click()
    await click(seller, 'Submit for approval').click()
    await listingCard(seller, archiveTitle).getByText(/^Pending review ·/).waitFor()
    await visit(admin, '/admin')
    row = admin.locator('#listings tr').filter({ hasText: archiveTitle })
    await row.getByRole('button', { name: 'Approve' }).click()
    await visit(buyer, '/search?q=' + encodeURIComponent(token))
    await buyer.getByText(archiveTitle, { exact: true }).waitFor()
    const archivedRoute = await cardLink(buyer, archiveTitle)
    await visit(seller, '/sell')
    await listingCard(seller, archiveTitle).getByRole('button', { name: 'Archive' }).click()
    await listingCard(seller, archiveTitle).getByText(/^Archived ·/).waitFor()
    await seller.reload()
    await listingCard(seller, archiveTitle).getByText(/^Archived ·/).waitFor()
    await visit(buyer, archivedRoute)
    await buyer.getByText('This listing is not available', { exact: true }).waitFor()
    await visit(buyer, '/search?q=' + encodeURIComponent(token))
    await buyer.getByText('No matching listings').waitFor()
    await visit(buyer, '/')
    assert.equal(await buyer.getByText(archiveTitle, { exact: true }).count(), 0)

    const evidence = []
    const pages = [
      { role: 'seller', page: seller, route: '/sell' },
      { role: 'admin', page: admin, route: '/admin' },
      { role: 'buyer', page: buyer, route: listingRoute },
      { role: 'search', page: buyer, route: '/search?q=' + encodeURIComponent(token) }
    ]
    for (const item of pages) {
      for (const locale of ['en', 'fa']) {
        const direction = locale === 'fa' ? 'rtl' : 'ltr'
        await visit(item.page, `/culture/${locale}?returnUrl=${encodeURIComponent(item.route)}`)
        await item.page.locator(`html[dir="${direction}"]`).waitFor()
        for (const theme of ['light', 'dark']) {
          const isDark = await item.page.locator('html.theme-dark').count() === 1
          if (isDark !== (theme === 'dark')) await item.page.locator('.theme-toggle').click()
          for (const width of [360, 390, 768, 1440]) {
            await item.page.setViewportSize({ width, height: width < 500 ? 820 : 1024 })
            const file = `${item.role}-${width}-${direction}-${theme}.png`
            const overflow = await item.page.evaluate(() => document.documentElement.scrollWidth > innerWidth)
            await item.page.screenshot({ path: path.join(output, file), fullPage: true, animations: 'disabled' })
            evidence.push({ file, route: item.route, width, direction, theme, horizontalOverflow: overflow })
          }
        }
      }
    }
    assert.equal(evidence.length, 64)
    assert.equal(evidence.filter(x => x.horizontalOverflow).length, 0)
    assert.deepEqual(errors, [])
    await fs.writeFile(path.join(output, 'matrix.json'), JSON.stringify(evidence, null, 2) + '\n')
    await fs.writeFile(path.join(output, 'workflow.txt'), [
      'PASS draft saved and persisted; seller submitted for review',
      'PASS administrator rejected with reason; seller edited and resubmitted',
      'PASS administrator approved; buyer discovered and opened listing',
      'PASS homepage and search showed only the published lifecycle fixture',
      'PASS seller reserved and released; public search and direct route were hidden while reserved',
      'PASS buyer checkout marked listing sold; direct route became unavailable',
      'PASS seller archived second listing; public search and direct route were hidden',
      'PASS 64 responsive captures across 360, 390, 768, 1440 px, LTR/RTL, light/dark; no horizontal overflow'
    ].join('\n') + '\n')
    console.log(`PASS browser lifecycle; ${evidence.length} responsive captures; evidence ${output}`)
    await Promise.all([admin.close(), seller.close(), buyer.close()])
  } finally {
    await browser.close()
  }
}

main().catch(e => { console.error(e); process.exitCode = 1 })
