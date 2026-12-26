const assert = require('node:assert/strict')
const path = require('node:path')
const fs = require('node:fs/promises')

module.exports = async function delivery({ buyer, seller, title, visit, button }) {
  const output = path.resolve(__dirname, '../../output/playwright/mission-2d')
  await fs.mkdir(output, { recursive: true })
  const matrix = []
  const row = seller.locator('.seller-orders tbody tr').filter({ hasText: title })
  const filter = seller.locator('#order-filter')
  const history = buyer.locator('.admin-table tr').filter({ hasText: title })
  const details = await history.locator('a').getAttribute('href')
  console.log('Delivery order', details)
  await visit(buyer, details)
  await buyer.getByText('Awaiting delivery', { exact: true }).waitFor()
  assert.equal(await button(buyer, 'Accept delivery').count(), 0)
  await filter.selectOption('AwaitingDelivery')
  await row.getByText('Not eligible', { exact: true }).waitFor()
  await button(row, 'Record delivery').click()
  await button(row, 'Go back').click()
  await button(row, 'Record delivery').waitFor()

  async function layouts(page, name, route, prepare, target) {
    for (const [locale, dir] of [['fa','rtl'], ['en','ltr']]) {
      await visit(page, '/culture/' + locale + '?returnUrl=' + encodeURIComponent(route))
      await page.locator('html[dir=' + dir + ']').waitFor()
      await prepare(locale)
      for (const theme of ['light', 'dark']) {
        if (await page.locator('html.theme-dark').count() !== Number(theme === 'dark'))
          await page.locator('.theme-toggle').click()
        await page.evaluate(() => document.fonts.ready)
        for (const width of [360,390,768,1440]) {
          await page.setViewportSize({ width, height: 900 })
          const overflow = await target.evaluate(node => {
            const elements = [node, ...node.querySelectorAll('button,select,.table-wrap,td,h1')]
            return document.documentElement.scrollWidth > innerWidth ||
              elements.some(el => el.clientWidth && el.scrollWidth > el.clientWidth + 2)
          })
          matrix.push({name, dir, theme, width, overflow})
          if (overflow) console.log('Overflow', name, dir, theme, width)
          if (width === 360 || width === 1440)
            await target.screenshot({path: path.join(output, [name,width,dir,theme].join('-') + '.png'), animations:'disabled'})
        }
      }
    }
  }

  await layouts(seller, 'seller', '/sell', async locale => {
    await filter.selectOption('AwaitingDelivery')
    await button(row, locale === 'fa' ? 'ثبت تحویل' : 'Record delivery').click()
    await button(row, locale === 'fa' ? 'تأیید تحویل' : 'Confirm delivery').waitFor()
  }, seller.locator('.seller-orders').first())
  await button(row, 'Confirm delivery').click()
  await seller.getByText(/Delivery recorded\. Only/).waitFor()
  await filter.selectOption('Delivered')
  await row.getByText('Awaiting buyer acceptance', { exact:true }).waitFor()
  await row.getByText('Not eligible', { exact:true }).waitFor()
  assert.equal(await button(row, 'Record delivery').count(), 0)
  console.log('PASS delivery confirmation, awaiting acceptance, ineligible')
  await button(buyer, 'Refresh status').click()
  await button(buyer, 'Accept delivery').click()
  await button(buyer, 'Go back').click()
  await button(buyer, 'Accept delivery').waitFor()
  await layouts(buyer, 'buyer', details, async locale => {
    await buyer.getByText(/makes the seller eligible for payout|واجد شرایط تسویه/).waitFor()
    await button(buyer, locale === 'fa' ? 'تأیید تحویل' : 'Accept delivery').click()
    await button(buyer, locale === 'fa' ? 'تأیید دریافت' : 'Confirm acceptance').waitFor()
  }, buyer.locator('.order-summary'))
  await button(buyer, 'Confirm acceptance').click()
  await buyer.getByText('Completed', { exact: true }).waitFor()
  await buyer.getByText(/Eligible for payout|واجد شرایط تسویه/).waitFor()
  await visit(buyer, '/account/orders')
  await history.getByText('Completed', { exact: true }).waitFor()
  await history.locator('a').click()
  await buyer.getByText(/Eligible for payout|واجد شرایط تسویه/).waitFor()
  assert.equal(await button(buyer, 'Accept delivery').count(), 0)
  await button(seller, 'Refresh orders').click()
  await filter.selectOption('Completed')
  await row.getByText(/Eligible for payout|واجد شرایط تسویه/).waitFor()
  await row.getByText('Accepted', { exact: false }).waitFor()
  console.log('PASS explicit acceptance, completed history on both accounts, eligibility only')
  await layouts(buyer, 'receipt', details, async locale => {
    await buyer.getByText(locale === 'fa' ? 'تکمیل شد' : 'Completed', { exact: true }).waitFor()
    await buyer.getByText(/Eligible for payout|واجد شرایط تسویه/).waitFor()
  }, buyer.locator('.order-summary'))
  await layouts(seller, 'completed', '/sell', async locale => {
    await filter.selectOption('Completed')
    await row.getByText(/Eligible for payout|واجد شرایط تسویه/).waitFor()
  }, seller.locator('.seller-orders').first())
  await fs.writeFile(path.join(output, 'matrix.json'), JSON.stringify(matrix, null, 2) + '\n')
  assert.equal(matrix.length, 64)
  assert.deepEqual(matrix.filter(x => x.overflow), [])
  console.log('PASS 64 delivery, acceptance and completed order layouts')
  for (const page of [buyer,seller]) await visit(page, '/culture/en?returnUrl=/')
}
