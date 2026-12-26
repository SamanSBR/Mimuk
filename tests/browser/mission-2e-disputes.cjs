const assert = require('node:assert/strict')
const path = require('node:path')
const fs = require('node:fs/promises')

module.exports = async function disputes({ admin, buyer, seller, title, visit, button }) {
  const output = process.env.MIMUK_BROWSER_EVIDENCE_DIR || path.resolve(__dirname, '../../output/playwright/mission-2e')
  await fs.mkdir(output, { recursive:true })
  const purchase = buyer.locator('.admin-table tbody tr').filter({ hasText:title })
  const details = await purchase.locator('a').getAttribute('href')
  const orderId = details.split('/').pop()
  await visit(buyer, details)
  await button(buyer, 'Open a dispute').click()
  await buyer.getByLabel('Reason').selectOption({ label:'NotReceived' })
  await buyer.getByLabel('Explanation').fill('I have not received this purchase and need the seller to review it.')
  await button(buyer, 'Submit dispute').click()
  await buyer.getByText('Dispute history', { exact:true }).waitFor()
  await buyer.getByText(/Item not received · Open/).waitFor()
  assert.equal(await button(buyer, 'Accept delivery').count(), 0)
  console.log('PASS buyer opened dispute; acceptance is blocked')

  await visit(seller, '/account/notifications')
  await seller.locator('.notice a').filter({ hasText:'Dispute opened' }).first().click()
  await seller.waitForURL('**/sell?order='+orderId)
  const sellerCase = seller.locator('[aria-labelledby="seller-disputes-title"] article').filter({ hasText:title })
  await sellerCase.waitFor()
  assert.equal(await button(sellerCase, 'Record delivery').count(), 0)
  await sellerCase.getByLabel('Your response').fill('I will check the delivery and provide the requested information.')
  await button(sellerCase, 'Submit response').click()
  await seller.getByText('Your response was recorded for administrator review.', { exact:true }).waitFor()
  console.log('PASS seller response is recorded; delivery remains blocked')

  await visit(buyer, '/account/notifications')
  await buyer.locator('.notice a').filter({ hasText:'Seller replied to dispute' }).first().click()
  await buyer.waitForURL('**'+details)
  await buyer.getByText(/I will check the delivery/).waitFor()
  console.log('PASS dispute and response notifications open the correct seller and buyer records')
  await visit(admin, '/admin')
  const financial = admin.locator('#financial-operations')
  const pendingOperation = financial.locator('tbody tr').filter({ hasText:'No persisted provider idempotency key; manual review required' }).filter({ hasText:/Pending/ }).first()
  await pendingOperation.waitFor()
  assert.match(await pendingOperation.innerText(), /Pending/)
  const failedOperation = financial.locator('tbody tr').filter({ hasText:/Failed/ }).first()
  await failedOperation.waitFor()
  assert.match(await failedOperation.innerText(), /Failed/)
  console.log('PASS administrator financial operations distinguish pending and failed outcomes and show saved history controls')
  const adminCase = admin.locator('#disputes article').filter({ hasText:title })
  await adminCase.waitFor()
  await adminCase.getByLabel('Administrator reason').fill('Seller response and buyer explanation reviewed; approve the full simulated refund.')
  await button(adminCase, 'Approve full refund').click()
  await button(adminCase, 'Confirm resolution').click()
  await admin.getByText(/full simulated refund was confirmed/).waitFor()
  await adminCase.getByRole('heading', { name:/Item not received · Refunded/ }).waitFor()
  console.log('PASS administrator confirmed refund; dispute history retained')

  await visit(buyer, details)
  await buyer.getByText('Refunded', { exact:true }).waitFor()
  await buyer.getByText(/full simulated refund of 42\.75 EUR is confirmed/).waitFor()
  const history = buyer.locator('.admin-table tbody tr').filter({ hasText:title })
  await visit(buyer, '/account/orders')
  await history.getByText('Refunded', { exact:true }).first().waitFor()
  await visit(seller, '/sell')
  const sellerOrder = seller.locator('.seller-orders tbody tr').filter({ hasText:title })
  await sellerOrder.getByText('Refunded', { exact:true }).first().waitFor()
  await sellerOrder.getByText('Not eligible', { exact:true }).waitFor()
  console.log('PASS buyer and seller history show refund; payout stays ineligible')

  const matrix = []
  const routes = [
    { page:buyer, role:'buyer', route:details, selector:'.order-summary', ready:async p => p.locator('[role=status]').getByText(/full simulated refund|بازپرداخت آزمایشی کامل/).waitFor() },
    { page:seller, role:'seller', route:'/sell', selector:'.seller-orders', ready:async p => p.getByRole('heading', { name:/^(Disputed orders|سفارش‌های دارای اختلاف)$/ }).waitFor() },
    { page:admin, role:'admin', route:'/admin#disputes', selector:'#disputes', ready:async p => p.getByText('Dispute review', { exact:true }).waitFor() }
  ]
  for (const item of routes) {
    for (const [locale, direction] of [['en','ltr'],['fa','rtl']]) {
      await visit(item.page, '/culture/' + locale + '?returnUrl=' + encodeURIComponent(item.route))
      await item.page.locator('html[dir=' + direction + ']').waitFor()
      await item.ready(item.page)
      for (const theme of ['light','dark']) {
        if (await item.page.locator('html.theme-dark').count() !== Number(theme === 'dark'))
          await item.page.locator('.theme-toggle').click()
        await item.page.evaluate(() => document.fonts.ready)
        for (const width of [360,390,768,1440]) {
          await item.page.setViewportSize({ width, height:900 })
          const overflow = await item.page.evaluate(() => document.documentElement.scrollWidth > innerWidth)
          matrix.push({ role:item.role, direction, theme, width, overflow })
          if (width === 360 || width === 1440)
            await item.page.screenshot({ path:path.join(output, `${item.role}-${width}-${direction}-${theme}.png`), fullPage:true, animations:'disabled' })
        }
      }
    }
  }
  assert.equal(matrix.length, 48)
  assert.deepEqual(matrix.filter(x => x.overflow), [])
  await fs.writeFile(path.join(output, 'matrix.json'), JSON.stringify(matrix, null, 2) + '\n')
  await fs.writeFile(path.join(output, 'workflow.txt'), 'PASS buyer dispute, seller response, administrator-confirmed full refund, buyer and seller histories, no payout eligibility, 48 responsive layout checks without horizontal overflow.\n')
  await fs.writeFile(path.join(output, 'order_id.txt'), orderId + '\n')
  console.log('PASS 48 dispute and refund responsive layouts across roles, LTR/RTL, light/dark')
}
